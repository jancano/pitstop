using System.Collections.Immutable;
using System.Text.Json;
using Pitstop.Core;
using Pitstop.Lsp;
using Pitstop.Text;

namespace Pitstop.Cpp.Refactorings;

public enum NativeRewriteEvidence { ClangdAction, ClangdAstAndReferences }

public sealed record NativeRefactoring(string Id, string Title, string Description, NativeRewriteEvidence Evidence,
    string? Tweak = null, int MinimumCpp = 0, bool ChangesInterface = false);

public sealed record NativeRefactoringOffer(NativeRefactoring Operation, CodeAction? Action = null)
{
    public string? Name { get; init; }
}

public sealed record NativeRefactoringFile(string Path, TextSnapshot Before, int? Version, string Context,
    ImmutableArray<TextEdit> Edits);

public sealed record NativeRefactoringPlan(Guid Id, NativeRefactoring Operation, string Root, string Provider,
    string Target, TextRange Selection, ImmutableArray<NativeRefactoringFile> Files, Guid? ModuleGeneration = null)
{
    public ImmutableArray<string> EquivalentTargets { get; init; } = [];
    public FileStamp? EvaluatedDatabaseStamp { get; init; }
}

/// <summary>Clangd emits stable tweak IDs inside its command argument. Local actions use bounded source AST evidence.</summary>
public static class NativeRefactoringCatalog
{
    public static ImmutableArray<NativeRefactoring> Operations { get; } =
    [
        Tweak("extract-variable", "Extract Variable", "Extract a selected expression with clangd.", "ExtractVariable"),
        Tweak("extract-function", "Extract Function", "Extract statements when clangd can establish inputs and placement.", "ExtractFunction"),
        Local("extract-free-function", "Extract Function", "Extract a complete arithmetic return into an internal free function."),
        Local("extract-lambda", "Extract Local Function", "Extract a complete arithmetic return expression into a local lambda.", 11),
        Local("introduce-constant", "Introduce Constant", "Introduce a local constexpr int while preserving the original expression type.", 11),
        Local("inline-variable", "Inline Variable", "Inline an integer local in its single value use."),
        Local("inline-function", "Inline Function Call", "Replace a resolved same-file static integer function call with its literal result."),
        Local("change-signature", "Swap Parameters", "Swap two int parameters and all verified calls with integer literals."),
        Local("safe-delete", "Safe Delete", "Remove an unused local with a side-effect-free initializer."),
        Tweak("generate-constructor", "Generate Constructor", "Generate member initialization from the class declaration.", "MemberwiseConstructor", changesInterface: true),
        Tweak("generate-special-members", "Generate Special Members", "Declare selected implicit copy and move operations explicitly.", "SpecialMembers", 11, changesInterface: true),
        Tweak("implement-virtual-methods", "Declare Virtual Overrides", "Declare inherited pure virtual methods for implementation.", "OverridePureVirtuals", changesInterface: true),
        Tweak("move-definition", "Move Definition", "Move an eligible definition where clangd finds its declaration or implementation file.", "DefineOutline"),
        Local("move-module-definition", "Move Definition to Implementation Unit", "Move an exported definition to the confirmed implementation unit.", 20),
        Local("generate-definition", "Generate Definition", "Give a static void declaration an empty body to complete."),
        Local("generate-equality", "Generate Equality", "Default equality for a simple record with integer data members.", 20, changesInterface: true),
        Local("generate-accessor", "Generate Getter", "Generate a value getter for an integer data member.", changesInterface: true),
    ];

    public static NativeRefactoring? FromAction(CodeAction action, string uri, LspRange selection)
    {
        if (action is not { Disabled: null, Command: { Command: "clangd.applyTweak", Arguments: [var argument] } }
            || JsonMembers.Text(argument, "file") is not { } target || !DocumentUris.Same(target, uri)
            || JsonMembers.Object(argument, "selection") is not { } range || !At(range, "start", selection.Start) || !At(range, "end", selection.End))
        {
            return null;
        }
        string? tweak = JsonMembers.Text(argument, "tweakID");
        return tweak is null ? null : Operations.FirstOrDefault(operation => operation.Tweak == tweak);
    }

    private static bool At(JsonElement range, string key, LspPosition expected) =>
        JsonMembers.Object(range, key) is { } position && JsonMembers.Number(position, "line") == expected.Line
            && JsonMembers.Number(position, "character") == expected.Character;

    private static NativeRefactoring Tweak(string id, string title, string description, string tweak, int minimum = 0, bool changesInterface = false) =>
        new("cpp." + id, title, description, NativeRewriteEvidence.ClangdAction, tweak, minimum, changesInterface);

    private static NativeRefactoring Local(string id, string title, string description, int minimum = 0, bool changesInterface = false) =>
        new("cpp." + id, title, description, NativeRewriteEvidence.ClangdAstAndReferences, MinimumCpp: minimum, ChangesInterface: changesInterface);

    public static bool SupportsStandard(NativeRefactoring operation, string standard)
    {
        if (operation.MinimumCpp == 0)
        {
            return true;
        }
        return standard.ToLowerInvariant() switch
        {
            "c++0x" or "gnu++0x" => operation.MinimumCpp <= 11,
            "c++1y" or "gnu++1y" => operation.MinimumCpp <= 14,
            "c++1z" or "gnu++1z" => operation.MinimumCpp <= 17,
            "c++2a" or "gnu++2a" => operation.MinimumCpp <= 20,
            "c++2b" or "gnu++2b" => operation.MinimumCpp <= 23,
            "c++2c" or "gnu++2c" => operation.MinimumCpp <= 26,
            _ => standard.Split("++", StringSplitOptions.None) is ["c" or "gnu", { } number]
                && int.TryParse(number, out int version) && version < 98 && version >= operation.MinimumCpp,
        };
    }
}
