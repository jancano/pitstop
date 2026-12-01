using System.Collections.Immutable;
using System.Text.Json;
using Pitstop.App.CSharp;
using Pitstop.App.Editors;
using Pitstop.Core;
using Pitstop.Cpp;
using Pitstop.Cpp.Refactorings;
using Pitstop.Lsp;
using Pitstop.Modules;
using Pitstop.ProjectSystem;
using Pitstop.Text;

namespace Pitstop.App.Workspace;

internal sealed class CppRefactoringSession(CppLanguageService cpp, EditorArea editors, OpenDocument document,
    ModuleWorkspaceSession? modules = null)
{
    private const int SourceLimit = 1024 * 1024;
    private const int SubjectLimit = 24 * 1024;
    private readonly TextSnapshot source = document.Text.Snapshot;
    private readonly int version = document.Text.Version;
    private readonly INativeWorkspace? workspace = cpp.RefactoringWorkspace;
    private readonly LspDocument? lsp = cpp.For(document)?.Lsp;
    private readonly string? target = cpp.TargetFor(document.Path);
    private LocalNativeRewrites? local;
    internal string? UnavailableReason { get; private set; }

    internal bool Current => workspace is not null && ReferenceEquals(cpp.RefactoringWorkspace, workspace)
        && WorkspaceTrust.Trusts(workspace.Root) && ReferenceEquals(cpp.For(document)?.Lsp, lsp) && lsp is not null
        && cpp.TargetFor(document.Path) == target && DocumentCurrent(document, source, version);

    internal bool Claims(CodeAction action, TextRange selection) => lsp is not null
        && NativeRefactoringCatalog.FromAction(action, lsp.Uri, ServerLines.Of(source).RangeOf(Trim(selection))) is not null;

    internal string? SuggestedName(NativeRefactoringOffer offer)
    {
        string? basis = offer.Operation.Id switch
        {
            "cpp.extract-variable" => "extracted_value",
            "cpp.introduce-constant" => "extracted_constant",
            "cpp.extract-lambda" => "extracted_function",
            "cpp.extract-free-function" => "extracted_function",
            _ => null,
        };
        if (basis is null)
        {
            return null;
        }
        string contents = source.ToString();
        string result = basis;
        for (int index = 2; contents.Contains(result, StringComparison.Ordinal); index++)
        {
            result = basis + "_" + index;
        }
        return result;
    }

    internal string? NameProblem(string name) =>
        name.Length is 0 or > 64 || !char.IsAsciiLetter(name[0]) || !name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
            || name.Contains("__", StringComparison.Ordinal) ? "Enter a non-reserved C++ identifier."
            : source.ToString().Contains(name, StringComparison.Ordinal) ? "This name already occurs in the source." : null;

    internal async Task<IReadOnlyList<NativeRefactoringOffer>> OfferAsync(TextRange selection, IReadOnlyList<CodeAction>? known,
        CancellationToken cancel)
    {
        UnavailableReason = null;
        if (!Current || !Editable(document) || source.Length > SourceLimit || target is null || lsp is null || Context(document) is not { } context)
        {
            return [];
        }
        string[] owners = Owners(document);
        if (owners.Length > 1 && (workspace is null || !await BackgroundWork.Run(
            () => ModuleSemanticAnalyzer.EquivalentRewriteContextsAsync(workspace, document.Path, owners, cancel), cancel)))
        {
            UnavailableReason = "The selected source has different or unverified compile commands across its targets.";
            return [];
        }
        selection = Trim(selection);
        LspRange serverRange = ServerLines.Of(source).RangeOf(selection);
        IReadOnlyList<CodeAction> actions = known ?? await lsp.CodeActionsAsync(selection, [], cancel);
        List<NativeRefactoringOffer> result = [];
        foreach (CodeAction action in actions)
        {
            if (NativeRefactoringCatalog.FromAction(action, lsp.Uri, serverRange) is { } operation
                && NativeRefactoringCatalog.SupportsStandard(operation, context.Standard))
            {
                result.Add(new(operation, action));
            }
        }
        DocumentSymbol? subject = Subject(await lsp.OutlineAsync(cancel), serverRange);
        if (Current && subject is not null)
        {
            TextRange span = At(source, subject.Range);
            TextRange query = subject.Kind is SymbolKind.Class or SymbolKind.Struct ? At(source, subject.SelectionRange) : span;
            if (span.Length is > 0 and <= SubjectLimit && await lsp.ClangAstAsync(query, cancel) is { } evidence
                && Current && evidence.Range is { } covered && At(source, covered).Start == span.Start
                && At(source, covered).End <= span.End)
            {
                local = new(source, evidence, document.Text.LineEnding);
                foreach (NativeRefactoring operation in NativeRefactoringCatalog.Operations.Where(item => item.Tweak is null
                    && NativeRefactoringCatalog.SupportsStandard(item, context.Standard)))
                {
                    if (operation.Id == "cpp.move-module-definition" ? ModulePlacement(selection) is not null
                        : !(await local.PlanAsync(operation.Id, selection, lsp, cancel)).IsEmpty)
                    {
                        result.Add(new(operation));
                    }
                }
            }
        }
        if (local?.CanExtractVariable(selection) != true)
        {
            result.RemoveAll(offer => offer.Operation.Id == "cpp.extract-variable");
        }
        return Current ? result.Where(item => owners.Length <= 1 || SelectionLocal(item.Operation))
            .DistinctBy(item => item.Operation.Id).ToArray() : [];
    }

    internal async Task<NativeRefactoringPlan> PlanAsync(NativeRefactoringOffer offer, TextRange selection, CancellationToken cancel)
    {
        if (!Current || workspace is null || lsp is null || target is null || Context(document) is not { } context)
        {
            throw new IOException("The source or active analysis context changed. Request the refactoring again.");
        }
        string[] owners = Owners(document);
        FileStamp? databaseStamp = workspace.CompilationDatabases is { } databases ? FileStamp.Of(databases.EvaluatedBindings) : null;
        if (owners.Length > 1 && (databaseStamp is null || !SelectionLocal(offer.Operation)
            || !await BackgroundWork.Run(() => ModuleSemanticAnalyzer.EquivalentRewriteContextsAsync(workspace, document.Path, owners, cancel), cancel)))
        {
            throw new IOException("The targets do not share one verified compilation context for this action.");
        }
        selection = Trim(selection);
        string? suggestion = SuggestedName(offer);
        string? name = offer.Name ?? suggestion;
        if (name is not null && (suggestion is null || NameProblem(name) is not null))
        {
            throw new IOException(suggestion is null ? "This operation does not accept a name." : NameProblem(name));
        }
        Guid? moduleGeneration = null;
        ModuleRewritePair? moduleRewrite = null;
        Dictionary<string, (OpenDocument Document, TextSnapshot Before, int Version)> captured = editors.Documents
            .Where(item => item.HoldsText).DistinctBy(item => item.Path, PathNames.Comparer)
            .ToDictionary(item => item.Path, item => (item, item.Text.Snapshot, item.Text.Version), PathNames.Comparer);
        ImmutableArray<NativeRefactoringFile>.Builder files = ImmutableArray.CreateBuilder<NativeRefactoringFile>();
        if (offer.Action is { Command: { } command })
        {
            if (NativeRefactoringCatalog.FromAction(offer.Action, lsp.Uri, ServerLines.Of(source).RangeOf(selection)) != offer.Operation)
            {
                throw new IOException("The clangd action was not issued for this selection.");
            }
            List<JsonElement> answers = [];
            await lsp.ExecuteCommandAsync(command, new CommandRun(edit =>
            {
                if (answers.Count >= 8)
                {
                    return Task.FromResult<string?>("The preview has too many server edits.");
                }
                answers.Add(edit.Clone());
                return Task.FromResult<string?>(null);
            }), cancel);
            IReadOnlyList<FileEdits> proposed = [.. answers.SelectMany(Shapes.WorkspaceEdit)];
            if (proposed.Count is 0 or > 16 || proposed.Any(change => change.Operation is not null
                || !Uri.TryCreate(change.Uri, UriKind.Absolute, out Uri? uri) || !uri.IsFile))
            {
                throw new IOException("This compiler action needs unsupported file operations or returned no edit.");
            }
            if (offer.Operation.Id == "cpp.extract-variable")
            {
                proposed = NameExtractedVariable(proposed, lsp.Uri, selection, name!);
            }
            foreach (IGrouping<string, FileEdits> changes in proposed.GroupBy(change => DocumentUris.ToPath(change.Uri), PathNames.Comparer))
            {
                if (!captured.TryGetValue(changes.Key, out (OpenDocument Document, TextSnapshot Before, int Version) file)
                    || !Editable(file.Document) || !DocumentCurrent(file.Document, file.Before, file.Version)
                    || Context(file.Document) is not { } other || other.Target != context.Target
                    || !ReferenceEquals(file.Document, document) && Owners(file.Document).Length != 1)
                {
                    throw new IOException("Open each affected editable source in the same target context before previewing.");
                }
                IEnumerable<TextEdit> edits = changes.SelectMany(change => change.Edits).Take(129).Select(edit =>
                {
                    TextRange range = At(file.Before, edit.Range);
                    return new TextEdit(range.Start, range.Length, offer.Operation.Id == "cpp.implement-virtual-methods"
                        ? Declarations(edit.NewText) : edit.NewText);
                });
                files.Add(File(file.Document, file.Before, file.Version, other, [.. LineEndings.Fit(file.Before, edits, file.Document.Text.LineEnding)]));
            }
        }
        else if (offer.Operation.Id == "cpp.move-module-definition" && ModulePlacement(selection) is { } move)
        {
            if (Context(move.Destination) is not { } destination)
            {
                throw new IOException("The module implementation context changed.");
            }
            TextSnapshot text = move.Destination.Text.Snapshot;
            string definition = source.GetText(move.Definition);
            int semicolon = move.Body.Start;
            while (semicolon > move.Definition.Start && source[semicolon - 1] is ' ' or '\t' or '\n' or '\r')
            {
                semicolon--;
            }
            files.Add(File(document, source, version, context, [new(semicolon, move.Body.End - semicolon, ";")]));
            string eol = move.Destination.Text.LineEnding;
            TextEdit append = new(text.Length, 0, eol + definition + eol);
            files.Add(File(move.Destination, text, move.Destination.Text.Version, destination, [.. LineEndings.Fit(text, [append], eol)]));
            moduleGeneration = modules!.Semantics!.Generation;
            moduleRewrite = new(move.Name, document.Path, move.Destination.Path);
        }
        else if (local is not null)
        {
            files.Add(File(document, source, version, context, await local.PlanAsync(offer.Operation.Id, selection, lsp, cancel, name)));
        }
        NativeRefactoringPlan plan = new(Guid.NewGuid(), offer.Operation, workspace.Root, workspace.ProviderName, target, selection, files.ToImmutable(), moduleGeneration)
        {
            EquivalentTargets = owners.Length > 1 ? [.. owners] : [],
            EvaluatedDatabaseStamp = owners.Length > 1 ? databaseStamp : null,
        };
        if (owners.Length > 1 && (plan.Files is not [var filePlan] || !PathNames.Same(filePlan.Path, document.Path)))
        {
            throw new IOException("A shared source supports only a selection-local edit.");
        }
        if (plan.Files.IsEmpty || !IsCurrent(plan))
        {
            throw new IOException("The source or active analysis context changed. Request the refactoring again.");
        }
        Dictionary<string, string> rewritten = plan.Files.ToDictionary(file => file.Path,
            file => file.Before.Apply(file.Edits).ToString(), PathNames.Comparer);
        string? failure = await BackgroundWork.Run(
            () => ModuleSemanticAnalyzer.ValidateRewriteAsync(workspace, target, rewritten, cpp.RefactoringState, cancel, moduleRewrite), cancel);
        if (failure is not null || !IsCurrent(plan))
        {
            throw new IOException(failure ?? "The validation context changed. Request the refactoring again.");
        }
        return plan;
    }

    private IReadOnlyList<FileEdits> NameExtractedVariable(IReadOnlyList<FileEdits> proposed, string uri, TextRange selection, string name)
    {
        string declaration = "auto placeholder = " + source.GetText(selection) + ";";
        LspRange range = ServerLines.Of(source).RangeOf(selection);
        if (proposed is [FileEdits changed] && DocumentUris.Same(changed.Uri, uri) && changed.Edits.Count is >= 2 and <= 16
            && changed.Edits.Where(edit => edit.Range == range && edit.NewText == "placeholder").ToArray() is [var use]
            && changed.Edits.Where(edit => edit.NewText.Trim() == declaration).ToArray() is [var definition]
            && changed.Edits.All(edit => edit == use || string.IsNullOrWhiteSpace(source.GetText(At(source, edit.Range)))
                && (edit == definition || string.IsNullOrWhiteSpace(edit.NewText))))
        {
            int insert = At(source, definition.Range).End;
            int lineStart = source.GetLineStart(source.GetLineFromOffset(insert));
            string indent = source.GetText(lineStart, insert - lineStart);
            if (insert <= selection.Start && indent.All(character => character is ' ' or '\t'))
            {
                LspRange point = new(definition.Range.End, definition.Range.End);
                return [changed with { Edits = [definition with { Range = point,
                    NewText = "auto " + name + declaration["auto placeholder".Length..] + document.Text.LineEnding + indent },
                    use with { NewText = name }] }];
            }
        }
        throw new IOException("Clangd returned an extraction shape whose generated name cannot be changed safely.");
    }

    internal bool IsCurrent(NativeRefactoringPlan plan) => Current
        && (plan.ModuleGeneration is null || modules?.Semantics?.Generation == plan.ModuleGeneration)
        && (plan.EquivalentTargets.IsEmpty || workspace?.CompilationDatabases is { } databases
            && plan.EvaluatedDatabaseStamp == FileStamp.Of(databases.EvaluatedBindings)
            && plan.EquivalentTargets.SequenceEqual(Owners(document), StringComparer.Ordinal))
        && plan.Files.All(file => editors.Find(file.Path) is { } open
        && Editable(open) && DocumentCurrent(open, file.Before, file.Version) && Context(open) is { } context && ContextKey(context) == file.Context);

    internal void Apply(NativeRefactoringPlan plan)
    {
        if (!IsCurrent(plan))
        {
            throw new IOException("The preview is stale. Review a new plan before applying.");
        }
        using CommandHistory.Recording recording = editors.Commands.RecordWrites(plan.Operation.Title);
        foreach (NativeRefactoringFile file in plan.Files)
        {
            recording.Watch(file.Path);
            WorkspaceEdits.ApplyTo(editors, editors.Find(file.Path)!, file.Edits);
        }
    }

    private bool Editable(OpenDocument open) => workspace is { } native && !open.IsReadOnly && open.HoldsText
        && PathNames.Within(open.Path, native.Root) && PathNames.Same(open.Path, PathNames.Canonical(open.Path))
        && !ReadOnlyFiles.Holds(open.Path) && !FileText.IsReadOnly(open.Path)
        && !native.Targets.Any(item => item.IsGeneratedSource(open.Path))
        && (native.BuildDirectory is null || !PathNames.Within(open.Path, native.BuildDirectory))
        && !PathNames.Within(open.Path, Path.Combine(native.Root, ".xmake"));

    private CppAnalysisContext? Context(OpenDocument open)
    {
        string[] owners = Owners(open);
        CppAnalysisContext[] contexts = [.. cpp.AnalysisContextsFor(open.Path).Take(5)];
        return owners.Length is > 0 and <= 4 && contexts.Length == owners.Length
            && contexts.Select(item => item.Target).ToHashSet(StringComparer.Ordinal).SetEquals(owners)
            ? contexts.FirstOrDefault(item => item.Target == cpp.TargetFor(open.Path)) : null;
    }

    private string[] Owners(OpenDocument open) => workspace is null ? [] : [.. workspace.Targets
        .Where(item => item.SourceFiles.Contains(open.Path, PathNames.Comparer))
        .Select(item => item.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(5)];

    private static bool SelectionLocal(NativeRefactoring operation) => operation.Id is "cpp.extract-variable" or "cpp.introduce-constant"
        or "cpp.extract-lambda" or "cpp.inline-variable" or "cpp.safe-delete";

    private (string Name, TextRange Definition, TextRange Body, OpenDocument Destination)? ModulePlacement(TextRange selection)
    {
        if (local?.ModuleDefinition(selection) is not { } found || modules?.Semantics is not { } semantics
            || !ReferenceEquals(semantics.Dependencies.Workspace, workspace)
            || semantics.Dependencies.Providers.Where(provider => provider is { Kind: ModuleUnitKind.PrimaryInterface, Origin: ModuleOrigin.Workspace }
                && provider.Unit.Context.Target == target && PathNames.Same(provider.Unit.Source, document.Path)).Take(2).ToArray() is not [var owner]
            || semantics.For(owner.Unit) is not { DirectivesComplete: true, Directives: [{ Kind: ModuleDirectiveKind.Declaration }] } validated
            || validated.SourceDigest != ModuleSemanticAnalyzer.Digest(source.ToString())
            || !validated.Symbols.Any(symbol => symbol.Name == found.Name && symbol.Visibility == ModuleSymbolVisibility.Exported
                && symbol.Definition is { } at && at.Start >= found.Definition.Start && at.Start < found.Body.Start)
            || semantics.Implementations(owner).Where(unit => unit.Unit.Context.Target == target).Take(2).ToArray() is not [var implementation]
            || editors.Find(implementation.Unit.Source) is not { } opened || !Editable(opened) || Owners(opened).Length != 1
            || Context(opened)?.Target != target || opened.Text.Snapshot.ToString().Trim() != $"module {owner.Name};"
            || implementation.SourceDigest != ModuleSemanticAnalyzer.Digest(opened.Text.Snapshot.ToString()))
        {
            return null;
        }
        return (owner.Name, found.Definition, found.Body, opened);
    }

    private static string ContextKey(CppAnalysisContext context) => string.Join("\n", context.Target, context.Configuration.ToString(),
        context.Standard, string.Join("\u0000", context.Arguments));

    private static string Declarations(string clangdEdit)
    {
        string[] lines = clangdEdit.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        List<string> result = [];
        int stubs = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd();
            if (line.EndsWith(" {", StringComparison.Ordinal) && i + 3 < lines.Length
                && lines[i + 1].Trim() == "// TODO: Implement this pure virtual method."
                && lines[i + 2].TrimStart().StartsWith("static_assert(false, \"Method `", StringComparison.Ordinal)
                && lines[i + 2].TrimEnd().EndsWith("` is not implemented.\");", StringComparison.Ordinal) && lines[i + 3].Trim() == "}")
            {
                result.Add(line[..^2] + ";");
                stubs++;
                i += 3;
            }
            else
            {
                result.Add(lines[i]);
            }
        }
        if (stubs == 0 || result.Any(line => line.Contains("static_assert(false", StringComparison.Ordinal)))
        {
            throw new IOException("Clangd emitted a virtual stub whose declaration could not be separated safely.");
        }
        return string.Join('\n', result);
    }

    private bool DocumentCurrent(OpenDocument open, TextSnapshot text, int? revision) => ReferenceEquals(editors.Find(open.Path), open)
        && open.Text.Version == revision && ReferenceEquals(open.Text.Snapshot, text);

    private static NativeRefactoringFile File(OpenDocument open, TextSnapshot before, int version, CppAnalysisContext context, ImmutableArray<TextEdit> proposed)
    {
        ImmutableArray<TextEdit> edits = [.. proposed.Distinct().OrderBy(edit => edit.Start)];
        if (edits.IsEmpty || edits.Length > 128 || edits.Sum(edit => (long)edit.Text.Length) > 65_536)
        {
            throw new IOException("The action returned no changes or exceeded the preview size limit.");
        }
        int end = -1;
        int previous = -1;
        foreach (TextEdit edit in edits)
        {
            if (edit.Start < 0 || edit.Length < 0 || edit.Start > before.Length - edit.Length || edit.Start < end || edit.Start == previous)
            {
                throw new IOException("The action returned overlapping or invalid edit ranges.");
            }
            previous = edit.Start;
            end = edit.Start + edit.Length;
        }
        return new(open.Path, before, version, ContextKey(context), edits);
    }

    private TextRange Trim(TextRange selection) => TextRange.Trimmed(source, selection) is { Length: > 0 } trimmed ? trimmed : selection;

    private static TextRange At(TextSnapshot text, LspRange range)
    {
        ServerLines lines = ServerLines.Of(text);
        int start = lines.OffsetOf(range.Start);
        int end = lines.OffsetOf(range.End);
        if (start > end || lines.RangeOf(TextRange.FromBounds(start, end)) != range)
        {
            throw new IOException("The server returned a range outside the current document.");
        }
        return TextRange.FromBounds(start, end);
    }

    private static DocumentSymbol? Subject(IReadOnlyList<DocumentSymbol> symbols, LspRange range)
    {
        foreach (DocumentSymbol symbol in symbols)
        {
            if (!symbol.Range.Holds(range.Start) || !symbol.Range.Holds(range.End))
            {
                continue;
            }
            return Subject(symbol.Children ?? [], range) ?? (symbol.Kind is SymbolKind.Function or SymbolKind.Method or SymbolKind.Struct or SymbolKind.Class
                ? symbol : null);
        }
        return null;
    }
}
