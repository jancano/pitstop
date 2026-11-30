using System.Collections.Immutable;

namespace Pitstop.Modules;

public enum ModuleDirectiveKind { GlobalFragment, Declaration, PrivateFragment, Import, Reexport, HeaderImport, HeaderReexport }
public enum ModuleSymbolVisibility { Unknown, Exported, Internal }

/// <summary>UTF-16 offsets in the saved source used by the analysis.</summary>
public readonly record struct ModuleSourceRange(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>A source-spelled directive observed in Clang's active preprocessor output.</summary>
public sealed record ModuleDirective(ModuleDirectiveKind Kind, string? Name, ModuleSourceRange Range,
    ModuleSourceRange? NameRange, bool ExportedDeclaration);

/// <summary>A source declaration observed in a successful Clang AST dump. A linkage identity is available only when Clang provides one.</summary>
public sealed record ModuleSymbol(string Name, string QualifiedName, string Kind, string? Signature, string? LinkageIdentity,
    ModuleSymbolVisibility Visibility, ModuleSourceRange Declaration, ModuleSourceRange? Definition)
{
    public (string File, string Digest)? ExternalDeclaration { get; init; }
}

public sealed record ModuleUnitSemantics(TranslationUnit Unit, ModuleUnitKind Kind, string? ModuleName, string SourceDigest,
    ImmutableArray<ModuleDirective> Directives, bool DirectivesComplete, ImmutableArray<ModuleSymbol> Symbols, string? Problem);

public sealed record ModuleApiSymbol(ModuleProvider Owner, ModuleUnitSemantics Source, ModuleSymbol Symbol, bool Reexported)
{
    public string DeclarationFile => Symbol.ExternalDeclaration?.File ?? Source.Unit.Source;
}

public sealed class ModuleSemantics
{
    private readonly ImmutableDictionary<int, ModuleUnitSemantics> units;

    internal ModuleSemantics(ModuleWorkspace dependencies, IEnumerable<ModuleUnitSemantics> analysis)
    {
        Dependencies = dependencies;
        units = analysis.ToImmutableDictionary(item => item.Unit.Id);
    }

    public ModuleWorkspace Dependencies { get; }
    public Guid Generation { get; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
    public int ReusedAsts { get; internal init; }
    public IEnumerable<ModuleUnitSemantics> Units => units.Values;
    public ModuleUnitSemantics? For(TranslationUnit unit) =>
        units.GetValueOrDefault(unit.Id) is { } facts && facts.Unit == unit ? facts : null;

    public IEnumerable<ModuleUnitSemantics> Implementations(ModuleProvider provider) => Units.Where(unit =>
        unit.Kind == ModuleUnitKind.Implementation && unit.ModuleName == provider.PrimaryName
        && Dependencies.Imports(unit.Unit).Any(edge => edge.Name == unit.ModuleName && edge.Provider == provider));

    public IEnumerable<ModuleDependency> Reexports(TranslationUnit unit) => Dependencies.Imports(unit).Where(edge =>
        For(unit) is { } source && source.Directives.Any(directive => directive.Kind == ModuleDirectiveKind.Reexport
            && ResolveName(source.ModuleName, directive.Name!) == edge.Name));

    public IEnumerable<ModuleProvider> ReexportedProviders(ModuleProvider root)
    {
        HashSet<int> seen = [root.Unit.Id];
        Queue<ModuleProvider> queue = new([root]);
        while (queue.TryDequeue(out ModuleProvider? current))
        {
            foreach (ModuleDependency edge in Reexports(current.Unit))
            {
                if (edge.Provider is { } provider && seen.Add(provider.Unit.Id))
                {
                    yield return provider;
                    queue.Enqueue(provider);
                }
            }
        }
    }

    public IEnumerable<ModuleApiSymbol> Api(ModuleProvider root)
    {
        if (For(root.Unit) is { } source && source.ModuleName == root.Name)
        {
            foreach (ModuleSymbol symbol in source.Symbols)
            {
                yield return new(root, source, symbol, false);
            }
        }
        foreach (ModuleProvider provider in ReexportedProviders(root))
        {
            if (For(provider.Unit) is { } reexported && reexported.ModuleName == provider.Name)
            {
                foreach (ModuleSymbol symbol in reexported.Symbols.Where(symbol => symbol.Visibility == ModuleSymbolVisibility.Exported))
                {
                    yield return new(provider, reexported, symbol, true);
                }
            }
        }
    }

    public IEnumerable<(ModuleUnitSemantics Source, ModuleSourceRange Range)> Definitions(ModuleApiSymbol selected)
    {
        if (selected.Symbol.Definition is { } local)
        {
            yield return (selected.Source, local);
        }
        if (selected.Symbol.LinkageIdentity is { } identity)
        {
            foreach (ModuleUnitSemantics unit in Implementations(selected.Owner))
            {
                foreach (ModuleSymbol symbol in unit.Symbols.Where(symbol => symbol.LinkageIdentity == identity && symbol.Definition is not null))
                {
                    yield return (unit, symbol.Definition!.Value);
                }
            }
        }
    }

    public static string? ResolveName(string? owner, string name) => name.StartsWith(':')
        ? owner is null ? null : owner.Split(':', 2)[0] + name
        : name;
}
