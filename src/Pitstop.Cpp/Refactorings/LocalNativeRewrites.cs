using System.Collections.Immutable;
using Pitstop.Lsp;
using Pitstop.Text;

namespace Pitstop.Cpp.Refactorings;

/// <summary>Source ranges come from the selection AST. Spelling checks refuse forms whose semantics are outside these rules.</summary>
public sealed class LocalNativeRewrites(TextSnapshot source, ClangAstNode subject, string eol)
{
    private readonly ServerLines lines = ServerLines.Of(source);

    public async Task<ImmutableArray<TextEdit>> PlanAsync(string operation, TextRange selection, LspDocument lsp, CancellationToken cancel,
        string? name = null)
    {
        return operation switch
        {
            "cpp.introduce-constant" => Introduce(selection, name ?? "extracted_constant"),
            "cpp.extract-lambda" => ExtractLambda(selection, name ?? "extracted_function"),
            "cpp.extract-free-function" => ExtractFreeFunction(selection, name ?? "extracted_function"),
            "cpp.inline-variable" or "cpp.safe-delete" => await LocalVariableAsync(operation, selection, lsp, cancel),
            "cpp.inline-function" => await InlineFunctionAsync(selection, lsp, cancel),
            "cpp.change-signature" => await SwapParametersAsync(selection, lsp, cancel),
            "cpp.generate-definition" => await DefineAsync(selection, lsp, cancel),
            "cpp.generate-equality" or "cpp.generate-accessor" => Record(operation, selection),
            _ => [],
        };
    }

    private async Task<ImmutableArray<TextEdit>> InlineFunctionAsync(TextRange selection, LspDocument lsp, CancellationToken cancel)
    {
        ClangAstNode? call = Nodes(subject).FirstOrDefault(node => node is { Kind: "Call", Children: [
                { Kind: "ImplicitCast", Detail: "FunctionToPointerDecay", Children: [{ Kind: "DeclRef" } reference] }] }
            && Range(reference) is { } name && Contains(name, selection));
        if (call is not { Children: [{ Children: [{ Detail: { } functionName } called] }] }
            || Range(called) is not { } callee || Range(call) is not { } invocation
            || source.GetText(invocation) != functionName + "()")
        {
            return [];
        }

        IReadOnlyList<LspLocation> definitions = await lsp.DefinitionAsync(callee.Start, cancel);
        if (definitions is not [var site] || !DocumentUris.Same(site.Uri, lsp.Uri)
            || (await lsp.OutlineAsync(cancel)).FirstOrDefault(item =>
                item.Kind == SymbolKind.Function && item.SelectionRange == site.Range) is not { } definition)
        {
            return [];
        }
        TextRange scope = At(definition.Range);
        if (scope.Length > 4096 || await lsp.ClangAstAsync(scope, cancel) is not
            { Kind: "Function", Children: [{ Kind: "FunctionProto", Children: [{ Kind: "Builtin", Detail: "int" }] },
                { Kind: "Compound", Children: [{ Kind: "Return", Children: [{ Kind: "IntegerLiteral" } literal] }] }] } body
            || Range(body) != scope || Number(literal) is not { } value || Range(literal) is not { } spelled)
        {
            return [];
        }
        // Check the spelling so an attribute, macro, or conditional cannot add behavior outside the literal AST.
        string declaration = "static int " + functionName + "()";
        string lead = source.GetText(scope.Start, spelled.Start - scope.Start);
        string tail = source.GetText(spelled.End, scope.End - spelled.End).TrimStart();
        if (!lead.StartsWith(declaration, StringComparison.Ordinal)
            || !lead[declaration.Length..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).SequenceEqual(["{", "return"])
            || !tail.StartsWith(';') || tail[1..].Trim() != "}")
        {
            return [];
        }
        return [new(invocation.Start, invocation.Length, value)];
    }

    private async Task<ImmutableArray<TextEdit>> SwapParametersAsync(TextRange selection, LspDocument lsp, CancellationToken cancel)
    {
        if (subject is not { Kind: "Function", Detail: { } name, Children: [
                { Kind: "FunctionProto", Children: [{ Kind: "Builtin", Detail: "int" },
                    { Kind: "ParmVar", Detail: { } firstName, Children: [{ Kind: "Builtin", Detail: "int" }] } first,
                    { Kind: "ParmVar", Detail: { } lastName, Children: [{ Kind: "Builtin", Detail: "int" }] } last] },
                { Kind: "Compound" }] }
            || Range(subject) is not { } function || Range(first) is not { } a || Range(last) is not { } b
            || source.GetText(a) != "int " + firstName || source.GetText(b) != "int " + lastName
            || source.GetText(a.End, b.Start - a.End).Trim() != ","
            || NamedStatic(function.Start, "int", name, selection) is not { } declared
            || source.GetText(function.Start, a.Start - function.Start) != "static int " + name + "(")
        {
            return [];
        }
        IReadOnlyList<LspLocation> references = await lsp.ReferencesAsync(declared, cancel);
        if (references.Count is 0 or > 32)
        {
            return [];
        }
        List<TextEdit> edits = [new(a.Start, a.Length, source.GetText(b)), new(b.Start, b.Length, source.GetText(a))];
        foreach (LspLocation reference in references)
        {
            if (!DocumentUris.Same(reference.Uri, lsp.Uri))
            {
                return [];
            }
            TextRange use = At(reference.Range);
            if (use.Start == declared)
            {
                continue;
            }
            LineSpan line = source.GetLine(source.GetLineFromOffset(use.Start));
            int closing = source.GetText(use.End, line.End - use.End).IndexOf(')');
            if (closing < 0 || closing > 64 || source.GetText(use) != name)
            {
                return [];
            }
            TextRange call = TextRange.FromBounds(use.Start, use.End + closing + 1);
            if (await lsp.ClangAstAsync(call, cancel) is not { Kind: "Call", Children: [
                    { Kind: "ImplicitCast", Detail: "FunctionToPointerDecay", Children: [{ Kind: "DeclRef" } callee] },
                    { Kind: "IntegerLiteral" } one, { Kind: "IntegerLiteral" } two] } ast || Range(ast) != call
                || Range(callee) != use || Range(one) is not { } x || Range(two) is not { } y
                || Number(one) is not { } left || Number(two) is not { } right
                || source.GetText(use.End, x.Start - use.End).Trim() != "(" || source.GetText(x.End, y.Start - x.End).Trim() != ","
                || source.GetText(y.End, call.End - y.End).Trim() != ")")
            {
                return [];
            }
            edits.Add(new(x.Start, x.Length, right));
            edits.Add(new(y.Start, y.Length, left));
        }
        return edits.Count > 2 ? [.. edits] : [];
    }

    private async Task<ImmutableArray<TextEdit>> DefineAsync(TextRange selection, LspDocument lsp, CancellationToken cancel)
    {
        if (subject is not { Kind: "Function", Detail: { } name, Children: [
                { Kind: "FunctionProto", Children: [{ Kind: "Builtin", Detail: "void" }, ..] }] }
            || Range(subject) is not { } declaration || NamedStatic(declaration.Start, "void", name, selection) is not { } declared
            || declaration.End >= source.Length || source[declaration.End] != ';' || !OwnLine(declaration.Start, out string indent))
        {
            return [];
        }
        IReadOnlyList<LspLocation> definitions = await lsp.DefinitionAsync(declared, cancel);
        if (definitions.Any(site => !DocumentUris.Same(site.Uri, lsp.Uri) || At(site.Range).Start != declared))
        {
            return [];
        }
        return [new(declaration.End, 1, $"{eol}{indent}{{{eol}{indent}    // TODO: Implement {name}.{eol}{indent}}}")];
    }

    private int? NamedStatic(int start, string type, string name, TextRange selection)
    {
        string prefix = $"static {type} ";
        int at = start + prefix.Length;
        return at + name.Length < source.Length && source.GetText(start, prefix.Length) == prefix
            && source.GetText(at, name.Length) == name && Contains(new(at, name.Length), selection) ? at : null;
    }

    public bool CanExtractVariable(TextRange selection)
    {
        return Body() is { Children: { } statements }
            && statements.Any(statement => statement.Kind is "Decl" or "Return" && Range(statement) is { } span && Contains(span, selection)
                && Nodes(statement).Any(node => node.Kind == "BinaryOperator" && Range(node) == selection && Arithmetic(node))
                && !Nodes(statement).Any(node => node.Role == "expression" && !Arithmetic(node)));
    }

    public (string Name, TextRange Definition, TextRange Body)? ModuleDefinition(TextRange selection)
    {
        if (subject is not { Kind: "Function", Detail: { } name, Children: [
                { Kind: "FunctionProto", Children: [{ Kind: "Builtin", Detail: "int" }, ..] } type,
                { Kind: "Compound" } body] }
            || Range(subject) is not { } definition || Range(body) is not { } bodyRange
            || type.Children!.Skip(1).Any(parameter => parameter is not
                { Kind: "ParmVar", Children: [{ Kind: "Builtin", Detail: "int" }] })
            || bodyRange.End != definition.End || !Contains(definition, selection))
        {
            return null;
        }
        string prefix = source.GetText(source.GetLineStart(source.GetLineFromOffset(definition.Start)),
            definition.Start - source.GetLineStart(source.GetLineFromOffset(definition.Start))).Trim();
        string spelling = source.GetText(definition);
        if (prefix != "export" || !spelling.StartsWith("int " + name + "(", StringComparison.Ordinal)
            || spelling.Contains('#') || spelling.Contains("constexpr", StringComparison.Ordinal))
        {
            return null;
        }
        return (name, definition, bodyRange);
    }

    private ImmutableArray<TextEdit> ExtractLambda(TextRange selection, string name)
    {
        if (selection.Length == 0 || Body() is not { Children: { } statements }
            || statements.FirstOrDefault(statement => statement is { Kind: "Return", Children: [{ } expression] }
                && Range(expression) == selection && Arithmetic(expression) && expression.Kind != "DeclRef") is not { } returned
            || Range(returned) is not { } span || !OwnLine(span.Start, out string indent)
            || source.GetText(span.Start, selection.Start - span.Start).Trim() != "return")
        {
            return [];
        }
        return [new(span.Start, 0, $"auto {name} = [&]() {{ return {source.GetText(selection)}; }};{eol}{indent}"),
            new(selection.Start, selection.Length, $"{name}()")];
    }

    private ImmutableArray<TextEdit> ExtractFreeFunction(TextRange selection, string name)
    {
        if (selection.Length == 0 || subject is not { Kind: "Function", Detail: { } functionName, Children: [
                { Kind: "FunctionProto", Children: [{ Kind: "Builtin", Detail: "int" }, ..] } type,
                { Kind: "Compound", Children: { } statements }] }
            || Range(subject) is not { } function || !OwnLine(function.Start, out string indent)
            || !source.GetText(function).StartsWith($"static int {functionName}(", StringComparison.Ordinal)
            || statements.FirstOrDefault(statement => statement is { Kind: "Return", Children: [{ } expression] }
                && Range(expression) == selection && Arithmetic(expression) && expression.Kind != "DeclRef") is not { } returned
            || Range(returned) is not { } span || source.GetText(span.Start, selection.Start - span.Start).Trim() != "return")
        {
            return [];
        }
        HashSet<string> parameters = new(StringComparer.Ordinal);
        foreach (ClangAstNode parameter in type.Children!.Skip(1))
        {
            if (parameter is not { Kind: "ParmVar", Detail: { Length: > 0 } parameterName, Children: [{ Kind: "Builtin", Detail: "int" }] }
                || Range(parameter) is not { } at || source.GetText(at) != "int " + parameterName)
            {
                return [];
            }
            parameters.Add(parameterName);
        }
        string?[] used = [.. Nodes(returned).Where(node => node.Kind == "DeclRef").Select(node => node.Detail).Distinct(StringComparer.Ordinal)];
        if (used.Any(item => item is null || !parameters.Contains(item)))
        {
            return [];
        }
        string signature = string.Join(", ", used.Select(item => "int " + item));
        string invocation = string.Join(", ", used);
        string expressionText = source.GetText(selection);
        string helper = $"static int {name}({signature}){eol}{indent}{{{eol}{indent}    return {expressionText};{eol}{indent}}}{eol}{eol}{indent}";
        return [new(function.Start, 0, helper), new(selection.Start, selection.Length, $"{name}({invocation})")];
    }

    private bool Arithmetic(ClangAstNode expression) => (expression.Kind, expression.Detail) switch
    {
        ("IntegerLiteral", _) => Number(expression) is not null,
        ("DeclRef", _) => true,
        ("ImplicitCast", "LValueToRValue") or ("Paren", _) => expression.Children is [{ } child] && Arithmetic(child),
        ("BinaryOperator", "+" or "-" or "*") => expression.Children is [{ } left, { } right] && Arithmetic(left) && Arithmetic(right),
        _ => false,
    };

    private ImmutableArray<TextEdit> Introduce(TextRange selection, string name)
    {
        if (Body() is not { Children: { } statements }
            || statements.FirstOrDefault(statement => Range(statement) is { } span && Contains(span, selection)) is not { } enclosing
            || enclosing.Kind is not ("Return" or "Decl") || Range(enclosing) is not { } statementRange)
        {
            return [];
        }
        ClangAstNode? literal = Nodes(enclosing).FirstOrDefault(node => node.Kind == "IntegerLiteral"
            && Range(node) is { } at && Contains(at, selection));
        if (literal is null || Number(literal) is not { } value || Range(literal) is not { } range
            || !SimpleLiteral(enclosing, statementRange, range)
            || !OwnLine(statementRange.Start, out string indent))
        {
            return [];
        }
        // A nonzero integer literal and int(constant) are both int prvalues. Keep that category for overload resolution.
        return [new(statementRange.Start, 0, $"constexpr int {name} = {value};{eol}{indent}"), new(range.Start, range.Length, $"int({name})")];
    }

    private async Task<ImmutableArray<TextEdit>> LocalVariableAsync(string operation, TextRange selection, LspDocument lsp, CancellationToken cancel)
    {
        if (Body() is not { Children: { } statements })
        {
            return [];
        }
        foreach (ClangAstNode statement in statements)
        {
            if (statement is not { Kind: "Decl", Children: [{ Kind: "Var", Detail: { } name, Children: [
                { Kind: "Builtin", Detail: "int" } type, { Kind: "IntegerLiteral" } initializer] }] }
                || Range(statement) is not { } span || !Contains(span, selection)
                || Range(type) is not { } typeRange || Range(initializer) is not { } valueRange || Number(initializer) is not { } value
                || typeRange.Start != span.Start || source.GetText(typeRange) != "int")
            {
                continue;
            }
            string between = source.GetText(typeRange.End, valueRange.Start - typeRange.End);
            int equals = between.IndexOf('=');
            if (equals < 0 || between[..equals].Trim() != name || between[(equals + 1)..].Trim().Length != 0
                || source.GetText(valueRange.End, span.End - valueRange.End).Trim() != ";")
            {
                return [];
            }
            int declared = typeRange.End + between.IndexOf(name, StringComparison.Ordinal);
            if (selection.Start < declared || selection.End > declared + name.Length)
            {
                return [];
            }
            IReadOnlyList<LspLocation> references = await lsp.ReferencesAsync(declared, cancel);
            List<TextRange> uses = [];
            foreach (LspLocation reference in references)
            {
                if (!DocumentUris.Same(reference.Uri, lsp.Uri))
                {
                    return [];
                }
                TextRange use = At(reference.Range);
                if (use.Start != declared)
                {
                    uses.Add(use);
                }
            }
            TextEdit remove = new(span.Start, span.Length, "");
            if (operation == "cpp.safe-delete")
            {
                return uses.Count == 0 && !Nodes(subject).Any(node => node.Kind == "DeclRef" && node.Detail == name) ? [remove] : [];
            }
            if (uses is not [var site] || source.GetText(site) != name || site.Start <= span.End
                || Nodes(subject).Count(node => node.Kind == "DeclRef" && node.Detail == name) != 1
                || !statements.Any(item => item is { Kind: "Return", Children: [
                    { Kind: "ImplicitCast", Detail: "LValueToRValue", Children: [{ } valueExpression] }] }
                    && (valueExpression is { Kind: "DeclRef" } && Range(valueExpression) == site
                        || valueExpression is { Kind: "ImplicitCast", Detail: "NoOp", Children: [{ Kind: "DeclRef" } reference] }
                            && Range(reference) == site)))
            {
                return [];
            }
            return [remove, new(site.Start, site.Length, value)];
        }
        return [];
    }

    private ImmutableArray<TextEdit> Record(string operation, TextRange selection)
    {
        if (subject is not { Kind: "CXXRecord", Detail: { Length: > 0 } name, Children: { Count: > 0 } members }
            || members.Any(member => member is not { Kind: "Field", Detail: { Length: > 0 }, Children: [{ Kind: "Builtin", Detail: "int" }] })
            || Range(subject) is not { } record || !source.GetText(record).StartsWith("struct ", StringComparison.Ordinal))
        {
            return [];
        }
        int close = record.End - 1;
        if (close < 0 || source[close] != '}')
        {
            return [];
        }
        string declaration;
        if (operation == "cpp.generate-equality")
        {
            declaration = $"bool operator==(const {name}&) const = default;";
        }
        else if (members.FirstOrDefault(member => Range(member) is { } field && Contains(field, selection)) is { Detail: { } fieldName }
            && members.All(member => member.Detail != "get_" + fieldName))
        {
            declaration = $"int get_{fieldName}() const {{ return {fieldName}; }}";
        }
        else
        {
            return [];
        }
        string closeIndent = OwnLine(close, out string indent) ? indent : "";
        string memberIndent = Range(members[0]) is { } member && OwnLine(member.Start, out string existing)
            ? existing : closeIndent + "    ";
        int insert = close - closeIndent.Length;
        return [new(insert, 0, (insert == close && !OwnLine(close, out _) ? eol : "") + memberIndent + declaration + eol)];
    }

    private ClangAstNode? Body() => subject.Kind is "Function" or "CXXMethod"
        ? subject.Children?.FirstOrDefault(node => node.Kind == "Compound") : null;

    private bool SimpleLiteral(ClangAstNode statement, TextRange span, TextRange value)
    {
        string prefix = source.GetText(span.Start, value.Start - span.Start).Trim();
        string suffix = source.GetText(value.End, span.End - value.End).Trim();
        return statement.Kind == "Return" && prefix == "return" && suffix.Length == 0
            || statement is { Kind: "Decl", Children: [{ Kind: "Var", Detail: { } name, Children: [
                { Kind: "Builtin", Detail: "int" }, { Kind: "IntegerLiteral" }] }] }
                && suffix == ";" && prefix.EndsWith('=') && prefix[..^1].TrimEnd().StartsWith("int ", StringComparison.Ordinal)
                && prefix[4..^1].Trim() == name;
    }

    private static IEnumerable<ClangAstNode> Nodes(ClangAstNode node)
    {
        yield return node;
        foreach (ClangAstNode child in node.Children ?? [])
        {
            foreach (ClangAstNode found in Nodes(child))
            {
                yield return found;
            }
        }
    }

    private string? Number(ClangAstNode node)
    {
        if (Range(node) is not { } range)
        {
            return null;
        }
        string spelling = source.GetText(range);
        return spelling.Length is > 0 and <= 9 && spelling[0] is >= '1' and <= '9' && spelling.All(char.IsAsciiDigit)
            && node.Detail == spelling ? spelling : null;
    }

    private bool OwnLine(int offset, out string indent)
    {
        int start = source.GetLineStart(source.GetLineFromOffset(offset));
        indent = source.GetText(start, offset - start);
        return indent.All(character => character is ' ' or '\t');
    }

    private TextRange? Range(ClangAstNode node) => node.Range is { } range ? At(range) : null;
    private TextRange At(LspRange range) => TextRange.FromBounds(lines.OffsetOf(range.Start), lines.OffsetOf(range.End));
    private static bool Contains(TextRange outer, TextRange inner) => outer.Start <= inner.Start && inner.End <= outer.End;
}
