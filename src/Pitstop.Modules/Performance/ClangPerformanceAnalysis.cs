using System.Collections.Immutable;
using Pitstop.Core;

namespace Pitstop.Modules.Performance;

internal sealed class ClangPerformanceAnalysis(ClangPerformanceAst ast, string file, string text, ImmutableArray<DeclaredLibraryEffect> models)
{
    private const int MostFindings = 2_000;
    private readonly int[] offsets = ClangModuleSymbols.ByteOffsets(text);
    private readonly Dictionary<(string Id, int Start, int Length, string? Type, string? Function), PerformanceFinding> findings = [];
    private readonly ILookup<string?, ClangDeclaration> constructors = ast.Declarations.Values.Where(declaration => declaration.Kind == "CXXConstructorDecl")
        .ToLookup(declaration => declaration.Owner, StringComparer.Ordinal);
    private readonly ILookup<string, ClangDeclaration> types = ast.Declarations.Values.Where(declaration => declaration.Kind is "CXXRecordDecl"
        or "ClassTemplateDecl" or "ClassTemplateSpecializationDecl" or "TypedefDecl" or "TypeAliasDecl").ToLookup(declaration => LibraryEffects.Normalize(declaration.QualifiedName), StringComparer.Ordinal);
    private readonly Dictionary<string, ClangNode> variables = new(StringComparer.Ordinal);
    private readonly List<(ClangNode Call, ClangDeclaration Declaration, string Id, string? Caller)> calls = [];
    private readonly Dictionary<string, PerformanceFinding> localAllocations = new(StringComparer.Ordinal);
    private bool limited;

    internal (ImmutableArray<PerformanceFinding> Findings, bool Limited) Analyze(CancellationToken cancel)
    {
        Visit(ast.Unit, null, null, null, cancel);
        PropagateCalls(cancel);
        return ([.. findings.Values.OrderBy(item => item.Range.Start).ThenBy(item => item.Range.Length).ThenBy(item => item.Id, StringComparer.Ordinal)], limited);
    }

    private void Visit(ClangNode node, ClangNode? parent, ClangNode? function, ClangNode? returning, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (node.Kind is "UnaryExprOrTypeTraitExpr" or "CXXNoexceptExpr" or "RequiresExpr" or "StaticAssertDecl" or "CXXTypeidExpr"
            || node.Has(ClangFlags.Implicit) && node.Kind.EndsWith("Decl", StringComparison.Ordinal))
        {
            return;
        }
        if (node.Kind is "FunctionDecl" or "CXXMethodDecl" or "CXXConstructorDecl" or "CXXDestructorDecl" or "CXXConversionDecl")
        {
            function = node;
            returning = null;
        }
        string? owner = FunctionName(function);
        switch (node.Kind)
        {
            case "VarDecl" or "ParmVarDecl" or "FieldDecl":
                if (node.Id is { } id)
                {
                    variables[id] = node;
                }
                Storage(node, function, owner);
                if (node.Kind == "VarDecl" && !IsReference(node.ObjectType) && node.Children.FirstOrDefault() is { } initializer)
                {
                    DirectConstruction(initializer, node.ObjectType, owner);
                }
                break;
            case "CXXConstructExpr" or "CXXTemporaryObjectExpr":
                Construction(node, returning, owner, function);
                break;
            case "CXXNewExpr":
                Allocation(node, owner, function);
                break;
            case "CXXDeleteExpr":
                Emit(node, "clang.delete", PerformanceCategory.Lifetime, node.Has(ClangFlags.Array) ? "Array delete expression" : "Delete expression",
                    "A non-null operand can trigger destruction and deallocation. The selected deallocator can manage its own storage.", owner,
                    effect: PerformanceEffect.Conditional, visible: false, declaration: Resolve(node.Operator));
                break;
            case "CXXOperatorCallExpr" or "CXXMemberCallExpr" or "CallExpr":
                Call(node, owner, function);
                break;
            case "ReturnStmt":
                if (node.Children.FirstOrDefault() is { } expression)
                {
                    returning = Unwrap(expression);
                    DirectConstruction(expression, ResultType(function?.ObjectType), owner);
                    if (returning.Kind == "CXXConstructExpr" && returning.Children.FirstOrDefault() is { } argument
                        && TryMoveCall(argument, out ClangNode? moved) && moved is not null && BaseType(moved.ObjectType) == BaseType(ResultType(function?.ObjectType))
                        && DeclaredVariable(Unwrap(moved)) is { Kind: "VarDecl", Storage: not ("static" or "extern") } local
                        && !local.Has(ClangFlags.Thread) && !IsReference(local.ObjectType) && local.Location.Offset >= (function?.Begin.Offset ?? int.MaxValue))
                    {
                        Emit(argument, "clang.move.return", PerformanceCategory.IneffectiveMove, "Explicit move in return",
                            "The returned expression is a cast call rather than the name of the local object. This prevents the named return value rule for this expression. Review all return paths before changing it.",
                            owner, effect: PerformanceEffect.OptimizationOpportunity);
                    }
                }
                break;
            case "MaterializeTemporaryExpr":
                Emit(node, "clang.materialize", PerformanceCategory.Temporary, node.Reference is null ? "Materialized temporary" : "Lifetime-extended temporary",
                    node.Reference is null ? "Clang materializes this prvalue as an object. Its storage and destruction may be optimized."
                        : "Clang ties this temporary's lifetime to the shown reference declaration.", owner, declaration: Resolve(node.Reference), visible: node.Reference is not null);
                break;
            case "CXXBindTemporaryExpr":
                Emit(node, "clang.destroy.temporary", PerformanceCategory.Lifetime, "Temporary cleanup",
                    "Clang records non-trivial cleanup for this temporary. Its associated lifetime and optimization determine when cleanup is observable.", owner, visible: false);
                break;
            case "ImplicitCastExpr" when node.Cast is "ConstructorConversion" or "UserDefinedConversion":
                Emit(node, "clang.conversion", PerformanceCategory.Temporary, "Implicit user-defined conversion",
                    "Clang selected a user-defined conversion. Its body may have costs that the conversion alone cannot establish.", owner,
                    declaration: Resolve(node.Reference), visible: false);
                break;
            case "ImplicitCastExpr" when node.Cast == "DerivedToBase" && parent?.Kind == "CXXConstructExpr":
                Emit(node, "clang.slice", PerformanceCategory.Copy, "Possible object slicing",
                    "The selected base object construction takes a converted derived object. It creates a base object and does not carry the derived subobject state.", owner);
                break;
            case "LambdaExpr":
                Lambda(node, owner);
                break;
            case "CoroutineBodyStmt":
                Emit(function ?? node, "clang.coroutine", PerformanceCategory.Lifetime, "Coroutine frame storage",
                    "Suspended state needs storage that can survive a suspension. Clang may elide the coroutine's frame allocation, and promise-specific behavior may apply.", owner,
                    effect: PerformanceEffect.Potential);
                // The additional children are implementation-generated suspension and cleanup machinery.
                if (node.Children.FirstOrDefault() is { } body)
                {
                    Visit(body, node, function, null, cancel);
                }
                return;
            case "CXXDynamicCastExpr":
                Emit(node, "clang.dynamic-cast", PerformanceCategory.Dispatch, "Dynamic cast",
                    "Depending on the source and destination types, this cast can use a runtime type check. Its cost and lowering are not established here.", owner,
                    effect: PerformanceEffect.Potential, visible: false);
                break;
        }
        foreach (ClangNode child in node.Children)
        {
            if (node.Kind == "FunctionTemplateDecl" && (child.Kind is "FunctionDecl" or "CXXMethodDecl" or "CXXConstructorDecl")
                && !child.Children.Any(item => item.Kind == "TemplateArgument"))
            {
                continue;
            }
            Visit(child, node, function, returning, cancel);
        }
    }

    private void Storage(ClangNode node, ClangNode? function, string? owner)
    {
        if (IsReference(node.ObjectType))
        {
            if (node.Kind != "ParmVarDecl" && node.Children.Count > 0)
            {
                Emit(node, "clang.reference", PerformanceCategory.Reference, "Reference binding",
                    "A reference aliases another object. Binding alone does not copy or move it, and its referent has a separate lifetime and storage.", owner, atName: true, visible: false);
            }
            return;
        }
        (string title, string detail) = node switch
        {
            { Kind: "FieldDecl" } => ("Subobject storage", "This member's storage is part of its containing object. Any resource it manages has separate storage."),
            _ when node.Has(ClangFlags.Thread) => ("Thread storage duration", "Each thread has its own instance. This describes the lifetime of the object, including a possible handle that owns other storage."),
            { Storage: "static" or "extern" } => ("Static storage duration", "The object has static storage duration. Separately managed resources can have different lifetimes."),
            _ when function is null => ("Static storage duration", "This nonlocal object has static storage duration. Separately managed resources can have different lifetimes."),
            _ => ("Automatic storage duration", "This object belongs to a call or block. It can be kept in a register, materialized in memory or optimized away. Storage owned by the object has its own duration."),
        };
        Emit(node, "clang.storage", PerformanceCategory.Storage, title, detail, owner, atName: true, visible: false);
    }

    private void Construction(ClangNode node, ClangNode? returning, string? owner, ClangNode? function)
    {
        if (node.Constructor is not { } signature || BaseType(node.ObjectType) is not { Length: > 0 } type)
        {
            return;
        }
        string[] parameters = Parameters(signature);
        ClangDeclaration? ctor = constructors[type].FirstOrDefault(candidate => candidate.Type == signature);
        bool templated = constructors[type].Any(candidate => candidate.Type == signature && (candidate.Flags & ClangFlags.FunctionTemplate) != 0);
        string libraryType = LibraryEffects.StandardType(type);
        bool knownLibrary = KnownStandard(libraryType);
        bool uniqueType = knownLibrary || types[type].Where(declaration => (declaration.Flags & ClangFlags.Definition) != 0)
            .Select(declaration => declaration.Location).Distinct().Take(2).Count() == 1;
        (bool special, bool moved) = parameters.Length > 0 && parameters.Skip(1).Count() == node.Children.Skip(1).Count(child => child.Kind == "CXXDefaultArgExpr")
            ? SpecialMember(type, parameters[0], knownLibrary) : default;
        if (special && uniqueType && !templated)
        {
            ClangNode? argument = node.Children.FirstOrDefault();
            ClangNode? underlying = argument is null ? null : DeclaredVariable(Unwrap(argument));
            bool returnTransfer = ReferenceEquals(node, returning);
            bool nrvo = returnTransfer && underlying?.Has(ClangFlags.Nrvo) == true;
            bool implicitMove = returnTransfer && moved && !nrvo && argument is { Kind: "ImplicitCastExpr", ValueCategory: "xvalue" } && underlying is not null;
            string title = nrvo ? $"{(moved ? "Move" : "Copy")} if NRVO is not applied" : moved ? implicitMove ? "Implicit move construction" : "Move construction" : "Copy construction";
            bool trivial = types[type].Any(decl => (decl.Flags & (moved ? ClangFlags.TrivialMove : ClangFlags.TrivialCopy)) != 0);
            Emit(node, moved ? "clang.move.construct" : "clang.copy.construct", moved ? PerformanceCategory.Move : PerformanceCategory.Copy, title,
                (moved ? "Clang selected the same-type rvalue-reference constructor. Its implementation can allocate or perform other work."
                    : "Clang selected the same-type lvalue-reference constructor. The operation alone does not establish a deep copy or allocation.")
                    + (trivial ? " Clang marks this special member as trivial." : ""), owner, signature: signature, declaration: ctor, visible: !trivial);
            if (nrvo)
            {
                Emit(node, "clang.nrvo", PerformanceCategory.Elision, "Named return value candidate",
                    "Clang marks this local declaration as an NRVO candidate. Elision is optional. The selected construction is the fallback, not evidence of generated code.", owner,
                    effect: PerformanceEffect.OptimizationOpportunity, declaration: Resolve(Unwrap(argument!).Reference));
            }
            if (!moved && argument is not null && TryMoveCall(argument, out ClangNode? operand))
            {
                Emit(Unwrap(argument), "clang.move.copy", PerformanceCategory.IneffectiveMove, "Rvalue cast still selects a copy",
                    "Clang resolved std::move, then selected a copy constructor for this expression. Overloads and cv qualification control the result.", owner, signature: signature, declaration: ctor,
                    rewrite: operand is null ? null : SuggestMoveRemoval(node, Unwrap(argument), Unwrap(operand), ctor, signature));
            }
        }
        if (knownLibrary)
        {
            Apply(node, LibraryEffects.Construct(libraryType, parameters, special && !moved, special && moved), owner, function, ctor);
            if (libraryType == "std::weak_ptr" && parameters is [var parameter] && LibraryEffects.StandardType(BaseType(parameter)).EndsWith("shared_ptr", StringComparison.Ordinal))
            {
                Emit(node, "std.weak.observe", PerformanceCategory.Ownership, "Create a weak observer", "The selected weak pointer observes shared ownership state without acquiring strong ownership.",
                    owner, PerformanceEvidence.LibraryContract, PerformanceEffect.Conditional);
            }
        }
    }

    private void Allocation(ClangNode node, string? owner, ClangNode? function)
    {
        ClangDeclaration? target = Resolve(node.Operator);
        string? signature = node.Operator?.Type;
        string[] parameters = Parameters(signature);
        if (node.Operator is { Kind: "FunctionDecl" } && node.Has(ClangFlags.Placement) && parameters is [_, var storage]
            && storage == "void *" && target is { InSdk: true })
        {
            Emit(node, "clang.new.placement", PerformanceCategory.Storage, "Placement construction",
                "The selected standard placement overload constructs the object in supplied storage and does not obtain dynamic storage itself.", owner,
                PerformanceEvidence.LibraryContract, signature: signature, declaration: target, visible: true);
            return;
        }
        bool custom = node.Operator?.Kind == "CXXMethodDecl" || target is { InSdk: false }
            || node.Has(ClangFlags.Placement) && !parameters.Any(value => value.Contains("std::nothrow_t", StringComparison.Ordinal)
                || target is { InSdk: true } && value == "std::align_val_t");
        string explanation = custom ? "Clang selected a custom allocation function. It may use a pool, supplied storage or another strategy. Its allocation behavior is unknown."
            : "The selected new-expression requests dynamic storage for the object. The allocator and optimizer determine the physical storage and generated behavior.";
        if (!custom && parameters.Any(value => value.Contains("std::nothrow_t", StringComparison.Ordinal)))
        {
            explanation += " The selected nothrow overload can return null.";
        }
        if (!custom && parameters.Any(value => value.Contains("std::align_val_t", StringComparison.Ordinal)))
        {
            explanation += " The selected overload requests aligned storage.";
        }
        PerformanceFinding? finding = Emit(node, custom ? "clang.new.custom" : "clang.new", PerformanceCategory.Allocation,
            custom ? "Custom allocation function" : node.Has(ClangFlags.Array) ? "Dynamic array storage request" : "Dynamic storage request", explanation,
            owner, effect: custom ? PerformanceEffect.Unknown : PerformanceEffect.ConfirmedOperation, signature: signature, declaration: target);
        RememberAllocation(function, finding);
    }

    private void Call(ClangNode node, string? owner, ClangNode? function)
    {
        if (node.Children.Count == 0)
        {
            return;
        }
        ClangNode callee = Unwrap(node.Children[0]);
        ClangDeclaration? target = Resolve(callee.Reference) ?? (callee.Found is { } found ? ast.Declarations.GetValueOrDefault(found) : null);
        if (node.Kind == "CXXOperatorCallExpr" && callee.Reference is { Name: "operator=", Kind: "CXXMethodDecl" } assignment && node.Children.Count >= 3)
        {
            ClangNode receiver = node.Children[1];
            ClangNode argument = node.Children[2];
            string type = BaseType(receiver.ObjectType);
            bool knownLibrary = KnownStandard(LibraryEffects.StandardType(type));
            string[] parameters = Parameters(assignment.Type);
            if (parameters is [var parameter] && SpecialMember(type, parameter, knownLibrary, allowValue: true) is (true, var moved)
                && target is not null && (target.Flags & ClangFlags.FunctionTemplate) == 0)
            {
                bool trivial = types[type].Any(decl => (decl.Flags & (moved ? ClangFlags.TrivialMoveAssignment : ClangFlags.TrivialCopyAssignment)) != 0);
                Emit(node, moved ? "clang.move.assign" : "clang.copy.assign", moved ? PerformanceCategory.Move : PerformanceCategory.Copy,
                    moved ? "Move assignment" : "Copy assignment", "Clang selected a same-type assignment overload. Assignment can replace resources already managed by the destination.",
                    owner, signature: assignment.Type, declaration: target, visible: !trivial);
                if (!moved && TryMoveCall(argument, out _))
                {
                    Emit(Unwrap(argument), "clang.move.copy-assign", PerformanceCategory.IneffectiveMove, "Rvalue cast still selects copy assignment",
                        "Clang selected copy assignment after resolving std::move in the right-hand operand.", owner, declaration: target);
                }
                if (knownLibrary && LibraryEffects.StandardType(type) is "std::unique_ptr" or "std::shared_ptr" or "std::weak_ptr")
                {
                    Emit(node, "std.owner.assign", PerformanceCategory.Ownership, moved ? "Move ownership state by assignment" : "Copy ownership state by assignment",
                        "The selected smart pointer assignment replaces ownership state. It may release the resource previously managed by the destination.", owner,
                        PerformanceEvidence.LibraryContract, PerformanceEffect.Conditional, declaration: target);
                }
            }
        }
        if (target is null)
        {
            return;
        }
        Apply(node, LibraryEffects.Call(target), owner, function, target);
        foreach (DeclaredLibraryEffect model in models)
        {
            if (model.Function == target.QualifiedName && model.Signature == target.Type)
            {
                Apply(node, model.Effect, owner, function, target, PerformanceEvidence.DeclaredLibraryModel);
            }
        }
        if (LibraryEffects.IsMove(target))
        {
            Emit(node, "std.move.cast", PerformanceCategory.Reference, "Rvalue cast",
                "std::move casts its operand. Any copy, move, or reference binding is selected by the surrounding expression.", owner,
                PerformanceEvidence.LibraryContract, declaration: target, visible: false);
            return;
        }
        if (node.Kind == "CallExpr" && callee.Reference?.Id is { } called && !target.InSdk)
        {
            calls.Add((node, target, called, function?.Id));
        }
        if (node.Kind == "CXXMemberCallExpr" && (target.Flags & ClangFlags.Virtual) != 0)
        {
            Emit(node, "clang.virtual", PerformanceCategory.Dispatch, "Call to a virtual member", "The resolved member is virtual. Qualification, object type and optimization determine whether the call dispatches indirectly.",
                owner, effect: PerformanceEffect.Potential, declaration: target, visible: false);
        }
        if (node.Kind != "CallExpr" || target.Parameters.Count != node.Children.Count - 1)
        {
            return;
        }
        foreach ((ClangNode argument, string? parameter) in node.Children.Skip(1).Zip(target.Parameters))
        {
            if (IsReference(parameter))
            {
                Emit(argument, "clang.argument.reference", PerformanceCategory.Reference, "Bind reference parameter",
                    "The selected parameter is a reference. This binding alone does not construct an object and says nothing about the function body's effects.", owner,
                    signature: parameter, declaration: target, visible: false);
                if (parameter is not null && !parameter.EndsWith("&&", StringComparison.Ordinal) && TryMoveCall(argument, out _))
                {
                    Emit(Unwrap(argument), "clang.move.reference", PerformanceCategory.IneffectiveMove, "Rvalue cast binds to a reference", "The selected overload binds an lvalue reference rather than constructing an object. Removing the cast can change overload resolution.",
                        owner, declaration: target);
                }
            }
            else
            {
                DirectConstruction(argument, parameter, owner);
            }
        }
    }

    private void DirectConstruction(ClangNode expression, string? destination, string? owner)
    {
        ClangNode actual = Unwrap(expression);
        if (destination is null || IsReference(destination) || actual.ValueCategory != "prvalue" || BaseType(destination) != BaseType(actual.ObjectType)
            || actual.Kind is not ("CXXTemporaryObjectExpr" or "CXXFunctionalCastExpr" or "CallExpr")
            || !types[BaseType(destination)].Any(type => type.Kind is "CXXRecordDecl" or "ClassTemplateDecl" or "ClassTemplateSpecializationDecl"))
        {
            return;
        }
        Emit(actual, "clang.prvalue", PerformanceCategory.Elision, "Direct construction from a prvalue",
            "The same-type class prvalue initializes the result object directly under the current language standard. Clang does not select an intervening copy or move here.", owner);
    }

    private void Lambda(ClangNode node, string? owner)
    {
        foreach (ClangNode capture in node.Children.Where(child => child.Kind is not ("CXXRecordDecl" or "CompoundStmt")))
        {
            ClangNode expression = Unwrap(capture);
            if (expression.Kind is "DeclRefExpr" or "CXXThisExpr")
            {
                Emit(capture, "clang.lambda.capture", PerformanceCategory.Reference, "Closure capture", "This capture supplies a value or reference to the closure. A lambda expression alone does not allocate dynamic storage.",
                    owner, visible: false);
            }
        }
    }

    private void Apply(ClangNode node, LibraryEffect? effect, string? owner, ClangNode? function, ClangDeclaration? target,
        PerformanceEvidence evidence = PerformanceEvidence.LibraryContract)
    {
        if (effect is not { } found)
        {
            return;
        }
        PerformanceFinding? finding = Emit(node, found.Id, found.Category, found.Title, found.Explanation, owner, evidence, found.Effect,
            declaration: target, visible: found.Visible);
        if (found.Category is PerformanceCategory.Allocation or PerformanceCategory.Reallocation && evidence != PerformanceEvidence.DeclaredLibraryModel)
        {
            RememberAllocation(function, finding);
        }
    }

    private void RememberAllocation(ClangNode? function, PerformanceFinding? finding)
    {
        if (function?.Id is { } id && finding is { Effect: not PerformanceEffect.Unknown })
        {
            localAllocations.TryAdd(id, finding);
        }
    }

    private void PropagateCalls(CancellationToken cancel)
    {
        Dictionary<string, PerformanceFinding> effects = new(localAllocations, StringComparer.Ordinal);
        for (int depth = 0; depth < 2; depth++)
        {
            Dictionary<string, PerformanceFinding> reached = new(effects, StringComparer.Ordinal);
            foreach ((ClangNode call, ClangDeclaration declaration, string id, string? caller) in calls)
            {
                cancel.ThrowIfCancellationRequested();
                if (id == caller || !effects.TryGetValue(id, out PerformanceFinding? origin))
                {
                    continue;
                }
                Emit(call, "clang.call.allocation", PerformanceCategory.Allocation, "Potential allocation in a direct call",
                    "A resolved function in this translation unit reaches a known storage-request site. Control flow, runtime state and optimization determine whether the site executes.",
                    caller is null ? null : ast.Declarations.GetValueOrDefault(caller)?.QualifiedName, effect: PerformanceEffect.Potential, declaration: declaration);
                if (caller is not null)
                {
                    reached.TryAdd(caller, origin);
                }
            }
            if (reached.Count == effects.Count)
            {
                break;
            }
            effects = reached;
        }
    }

    private PerformanceFinding? Emit(ClangNode node, string id, PerformanceCategory category, string title, string explanation, string? owner,
        PerformanceEvidence evidence = PerformanceEvidence.ClangSemantic, PerformanceEffect effect = PerformanceEffect.ConfirmedOperation,
        string? signature = null, ClangDeclaration? declaration = null, bool visible = true, bool atName = false, PerformanceRewrite? rewrite = null)
    {
        if (Range(atName ? node.Location : node.Begin, atName ? node.Location : node.End) is not { } range)
        {
            return null;
        }
        if (findings.Count >= MostFindings)
        {
            limited = true;
            return null;
        }
        PerformanceLocation? target = DeclarationLocation(declaration);
        string? type = PublicType(node.ObjectType);
        PerformanceFinding finding = new(id, category, title, explanation, range, type, owner, PublicType(signature ?? declaration?.Type), target, evidence, effect, visible)
        {
            Rewrite = rewrite,
        };
        findings.TryAdd((id, range.Start, range.Length, type, owner), finding);
        return finding;
    }

    private PerformanceRewrite? SuggestMoveRemoval(ClangNode copy, ClangNode move, ClangNode operand, ClangDeclaration? constructor, string signature)
    {
        if (operand is not { Kind: "DeclRefExpr", ValueCategory: "lvalue", ObjectType: { } type } || !type.StartsWith("const ", StringComparison.Ordinal)
            || DeclarationLocation(constructor) is not { } declaration || !PathNames.Same(declaration.File, file)
            || Range(copy.Begin, copy.End) is not { } operation || Range(move.Begin, move.End) is not { } wrapper
            || Range(operand.Begin, operand.End) is not { } inner || wrapper.Start > inner.Start || inner.End >= wrapper.End
            || !text.AsSpan(wrapper.Start, inner.Start - wrapper.Start).SequenceEqual("std::move(")
            || !text.AsSpan(inner.End, wrapper.End - inner.End).SequenceEqual(")"))
        {
            return null;
        }
        return new(wrapper, text.Substring(inner.Start, inner.Length), operation.Start, signature, declaration);
    }

    private static PerformanceLocation? DeclarationLocation(ClangDeclaration? declaration) =>
        declaration is { Location: var location } && location.Valid && location.File is { } path ? new(path, location.Offset, location.Bytes) : null;

    private ModuleSourceRange? Range(ClangPoint begin, ClangPoint end)
    {
        if (!begin.Valid || !end.Valid || begin.Indirect || end.Indirect || !PathNames.Same(begin.File!, file) || !PathNames.Same(end.File!, file)
            || begin.Offset >= offsets.Length || end.Offset >= offsets.Length || end.Bytes >= offsets.Length - end.Offset)
        {
            return null;
        }
        int start = offsets[begin.Offset];
        int finish = offsets[end.Offset + end.Bytes];
        return start >= 0 && finish > start ? new(start, finish - start) : null;
    }

    private bool KnownStandard(string type) => type.StartsWith("std::", StringComparison.Ordinal) && types[type].Any(declaration => declaration.InSdk);
    private ClangDeclaration? Resolve(ClangReference? reference) => reference?.Id is { } id ? ast.Declarations.GetValueOrDefault(id) : null;
    private ClangNode? DeclaredVariable(ClangNode decl) => decl.Reference?.Id is { } id ? variables.GetValueOrDefault(id) : null;

    private bool TryMoveCall(ClangNode node, out ClangNode? operand)
    {
        ClangNode actual = Unwrap(node);
        operand = null;
        if (actual.Kind == "CallExpr" && actual.Children is [var callee, var argument])
        {
            ClangNode declaration = Unwrap(callee);
            if (LibraryEffects.IsMove(Resolve(declaration.Reference) ?? (declaration.Found is { } id ? ast.Declarations.GetValueOrDefault(id) : null)))
            {
                operand = argument;
            }
        }
        return operand is not null;
    }

    private static ClangNode Unwrap(ClangNode node)
    {
        while (node.Children is [var child] && node.Kind is "ImplicitCastExpr" or "ExprWithCleanups" or "MaterializeTemporaryExpr" or "CXXBindTemporaryExpr" or "ParenExpr")
        {
            node = child;
        }
        return node;
    }

    private static string? FunctionName(ClangNode? function) => function?.Scope is { } scope ? $"{scope}::{function.Name}" : function?.Name;
    private static bool IsReference(string? type) => type?.EndsWith('&') == true;
    private static string? PublicType(string? type) => type is { Length: > 0 and <= 400 } && !type.Contains(" at ", StringComparison.Ordinal) ? type : null;
    private static string? ResultType(string? signature) => signature?.IndexOf('(') is int start and > 0 ? signature[..start].TrimEnd() : null;

    private static (bool Special, bool Moved) SpecialMember(string type, string parameter, bool knownLibrary, bool allowValue = false)
    {
        string other = BaseType(parameter);
        if (knownLibrary && !other.Contains("::", StringComparison.Ordinal) && type.StartsWith("std::", StringComparison.Ordinal))
        {
            other = "std::" + other;
        }
        return ((allowValue || IsReference(parameter)) && type.Length != 0 && LibraryEffects.Normalize(other) == LibraryEffects.Normalize(type), parameter.EndsWith("&&", StringComparison.Ordinal));
    }

    private static string BaseType(string? type)
    {
        string basis = (type ?? "").Trim().TrimEnd('&').TrimEnd();
        while (basis.StartsWith("const ", StringComparison.Ordinal) || basis.StartsWith("volatile ", StringComparison.Ordinal))
        {
            basis = basis[(basis.IndexOf(' ') + 1)..];
        }
        while (basis.EndsWith(" const", StringComparison.Ordinal) || basis.EndsWith(" volatile", StringComparison.Ordinal))
        {
            basis = basis[..basis.LastIndexOf(' ')];
        }
        return basis;
    }

    /// <summary>Separates the arguments in Clang's rendered function type, leaving nested template and callable types intact.</summary>
    internal static string[] Parameters(string? signature)
    {
        int first = signature?.IndexOf('(') ?? -1;
        if (signature is null || first < 0)
        {
            return [];
        }
        List<string> parts = [];
        int start = first + 1;
        int brackets = 0;
        int parentheses = 0;
        for (int index = start; index < signature.Length; index++)
        {
            char token = signature[index];
            if (token == ')' && parentheses == 0 && brackets == 0)
            {
                if (index > start)
                {
                    parts.Add(signature[start..index].Trim());
                }
                return [.. parts];
            }
            if (token == ',' && parentheses == 0 && brackets == 0)
            {
                parts.Add(signature[start..index].Trim());
                start = index + 1;
            }
            brackets += token is '<' or '[' ? 1 : token is '>' or ']' ? -1 : 0;
            parentheses += token == '(' ? 1 : token == ')' ? -1 : 0;
        }
        return [];
    }
}
