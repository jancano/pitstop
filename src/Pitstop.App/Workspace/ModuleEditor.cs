using System.Text.RegularExpressions;
using Pitstop.App.CSharp;
using Pitstop.App.Editors;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Lsp;
using Pitstop.Text;
using Pitstop.Modules;

namespace Pitstop.App.Workspace;

internal static partial class ModuleEditor
{
    internal static bool IsCode(OpenDocument file, int caret) => file.Language.Id == LanguageIds.Cpp && caret > 0
        && file.Highlighter?.GetSpans(file.Text.Snapshot, caret - 1, 1).Any(span => span.Kind is TokenKind.Comment or TokenKind.DocComment
            or TokenKind.String or TokenKind.StringEscape or TokenKind.Excluded or TokenKind.Preprocessor) != true;

    internal static CodeCompletion.OwnItems? Autoimport(ModuleWorkspaceSession? session, string path, string? target,
        TextSnapshot text, int caret)
    {
        if (session?.Semantics is not { } semantics || target is null || !WorkspaceTrust.Trusts(semantics.Dependencies.Workspace.Root)
            || text.Length > 512 * 1024)
        {
            return null;
        }
        ModuleWorkspace graph = semantics.Dependencies;
        TranslationUnit[] units = [.. Units(graph, path, target).Take(2)];
        if (units is not [TranslationUnit unit])
        {
            return null;
        }
        string? owner = semantics.For(unit)?.ModuleName;
        TextPosition position = text.GetPosition(caret);
        int line = text.GetLineStart(position.Line);
        Match input = SymbolPrefix().Match(text.GetLineText(position.Line)[..(caret - line)]);
        if (!input.Success || input.Groups["name"].Length < 2 || ModuleImportPlacement.Find(text.ToString(), caret, owner) is not { } placement)
        {
            return null;
        }
        Group prefix = input.Groups["name"];
        string scope = input.Groups["scope"].Value;
        LspPosition at = ServerLines.Of(text).PositionOf(placement.Offset);
        HashSet<ModuleIdentity> imported = [];
        HashSet<ModuleIdentity> visible = [.. graph.Dependencies.Where(edge => edge.Consumer.Context.Target == target)
            .Select(edge => edge.Provider?.Identity).OfType<ModuleIdentity>()];
        HashSet<string> packageDirectories = [.. graph.Workspace.InstalledPackages.Where(package => package.Target == target).Select(package => package.Directory)];
        foreach (string name in placement.ExistingImports)
        {
            ModuleProvider[] providers = [.. graph.Named(name).Where(Accessible).Take(2)];
            if (providers is [ModuleProvider existing])
            {
                imported.Add(existing.Identity);
                imported.UnionWith(semantics.ReexportedProviders(existing).Select(provider => provider.Identity));
            }
        }
        List<CompletionItem> suggestions = [];
        foreach (IGrouping<string, ModuleProvider> group in graph.Providers.Where(provider => provider.Kind == ModuleUnitKind.PrimaryInterface
            && (provider.Origin != ModuleOrigin.StandardLibrary || provider.Name == "std")
            && provider.PrimaryName != owner?.Split(':', 2)[0] && Accessible(provider)).GroupBy(provider => provider.Name, StringComparer.Ordinal))
        {
            if (group.Take(2).Count() != 1 || placement.ExistingImports.Contains(group.Key) || imported.Contains(group.First().Identity))
            {
                continue;
            }
            ModuleProvider provider = group.First();
            foreach (ModuleApiSymbol entry in semantics.Api(provider).Where(entry => entry.Symbol.Visibility == ModuleSymbolVisibility.Exported
                && !imported.Contains(entry.Owner.Identity) && entry.Symbol.Name.StartsWith(prefix.Value, StringComparison.OrdinalIgnoreCase)
                && (scope.Length == 0 || entry.Symbol.QualifiedName == scope.TrimStart(':') + entry.Symbol.Name))
                .DistinctBy(entry => (entry.Symbol.QualifiedName, entry.Symbol.Signature, entry.Symbol.Kind)))
            {
                ModuleSymbol symbol = entry.Symbol;
                suggestions.Add(new()
                {
                    Label = symbol.Name,
                    Kind = symbol.Kind switch
                    {
                        "FunctionDecl" or "FunctionTemplateDecl" => CompletionItemKind.Function,
                        "CXXRecordDecl" or "ClassTemplateDecl" => CompletionItemKind.Class,
                        "EnumDecl" => CompletionItemKind.Enum,
                        "NamespaceDecl" => CompletionItemKind.Module,
                        _ => CompletionItemKind.Reference,
                    },
                    InsertText = scope.Length == 0 && symbol.QualifiedName.Contains("::", StringComparison.Ordinal) ? "::" + symbol.QualifiedName : symbol.Name,
                    Detail = $"{symbol.Signature ?? symbol.QualifiedName} · import {provider.Name};",
                    AdditionalTextEdits = [new(new(at, at), $"import {provider.Name};\n")],
                });
                if (suggestions.Count == 100)
                {
                    break;
                }
            }
            if (suggestions.Count == 100)
            {
                break;
            }
        }
        if (suggestions.Count == 0)
        {
            return null;
        }
        int start = line + prefix.Index;
        string before = text.GetText(0, start);
        HashSet<CompletionItem> offered = [.. suggestions];
        return new(start, suggestions, null)
        {
            Accept = (item, current) => !offered.Contains(item) || ReferenceEquals(session.Semantics, semantics)
                && current.Length >= start && current.GetText(0, start) == before && WorkspaceTrust.Trusts(graph.Workspace.Root),
        };

        bool Accessible(ModuleProvider provider) => provider.Unit.Context.Target == target || visible.Contains(provider.Identity)
            || provider.Origin == ModuleOrigin.StandardLibrary && provider.Unit.Context.Standard == unit.Context.Standard
                && graph.Workspace.SupportsStandardLibraryModules(target, unit.Context.Standard)
            || provider.Package is { } package && packageDirectories.Contains(package.Directory);
    }

    internal static CodeCompletion.OwnItems? Complete(ModuleWorkspace? snapshot, string path, string? activeTarget, TextSnapshot text, int caret)
    {
        int line = text.GetPosition(caret).Line;
        int start = text.GetLineStart(line);
        Match input = ImportPrefix().Match(text.GetLineText(line)[..(caret - start)]);
        if (!input.Success || snapshot is null || Units(snapshot, path, activeTarget).FirstOrDefault() is not { Context.Target: { } target } unit)
        {
            return null;
        }
        Group prefix = input.Groups["name"];
        string? owner = Owner(snapshot, path, target);
        bool relative = prefix.Value.StartsWith(':');
        bool reexport = input.Groups["export"].Success;
        HashSet<ModuleIdentity> imported = [.. snapshot.Dependencies.Where(edge => edge.Consumer.Context.Target == target)
            .Select(edge => edge.Provider).OfType<ModuleProvider>().Select(provider => provider.Identity)];
        HashSet<string> installed = snapshot.Workspace.InstalledPackages.Where(package => package.Target == target)
            .Select(package => package.Directory).ToHashSet(PathNames.Comparer);
        List<CompletionItem> items = [];
        foreach (IGrouping<string, ModuleProvider> group in snapshot.Providers.Where(provider => relative
            ? owner is not null && provider.PrimaryName == owner && provider.Unit.Context.Target == target
                && (provider.Kind == ModuleUnitKind.InterfacePartition || !reexport && provider.Kind == ModuleUnitKind.InternalPartition)
                && !PathNames.Same(provider.Unit.Source, path)
            : provider.Kind == ModuleUnitKind.PrimaryInterface && (provider.Unit.Context.Target == target || imported.Contains(provider.Identity)
                || provider.Origin == ModuleOrigin.StandardLibrary && provider.Unit.Context.Standard == unit.Context.Standard
                    && snapshot.Workspace.SupportsStandardLibraryModules(target, unit.Context.Standard)
                || (provider.Package is { } package && installed.Contains(package.Directory))))
            .GroupBy(provider => provider.Name, StringComparer.Ordinal))
        {
            if (group.Take(2).Count() != 1)
            {
                continue;
            }
            ModuleProvider provider = group.First();
            string label = relative ? provider.Name[provider.PrimaryName.Length..] : provider.Name;
            items.Add(new CompletionItem { Label = label, Kind = CompletionItemKind.Module,
                Detail = $"C++ module · {provider.Unit.Context.Target ?? provider.Origin.ToString()}" });
        }
        return items.Count == 0 ? null : new CodeCompletion.OwnItems(start + prefix.Index, items, null) { WordCharacters = ".:" };
    }

    internal static ModuleProvider? ProviderAt(ModuleWorkspace snapshot, string path, string? target, TextSnapshot text, int caret)
    {
        Match input = ImportPrefix().Match(text.GetLineText(text.GetPosition(caret).Line).TrimEnd().TrimEnd(';'));
        if (input.Success && input.Groups["name"].Value is { Length: > 0 } name)
        {
            if (name.StartsWith(':'))
            {
                name = Owner(snapshot, path, target) + name;
            }
            ModuleProvider[] found = [.. Units(snapshot, path, target).SelectMany(snapshot.Imports).Where(edge => edge.Name == name)
                .Select(edge => edge.Provider).OfType<ModuleProvider>().Distinct().Take(2)];
            return found is [ModuleProvider provider] ? provider : null;
        }
        ModuleProvider[] own = [.. snapshot.Providers.Where(provider => PathNames.Same(provider.Unit.Source, path)
            && (target is null || provider.Unit.Context.Target == target)).Take(2)];
        return own is [ModuleProvider single] ? single : null;
    }

    private static IEnumerable<TranslationUnit> Units(ModuleWorkspace snapshot, string path, string? target)
    {
        TranslationUnit[] units = [.. snapshot.UnitsFor(path)];
        string? selected = target ?? units.Select(unit => unit.Context.Target).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).FirstOrDefault();
        return units.Where(unit => unit.Context.Target == selected);
    }

    private static string? Owner(ModuleWorkspace snapshot, string path, string? target)
    {
        string[] names = [.. snapshot.Providers.Where(provider => PathNames.Same(provider.Unit.Source, path)
            && (target is null || provider.Unit.Context.Target == target)).Select(provider => provider.PrimaryName).Distinct(StringComparer.Ordinal).Take(2)];
        return names is [string name] ? name : null;
    }

    // Editor input context only. Provider and dependency facts come from the scanner.
    [GeneratedRegex(@"^\s*(?<export>export\s+)?import\s+(?<name>[a-zA-Z0-9_.:]*)$")]
    private static partial Regex ImportPrefix();

    [GeneratedRegex(@"(?<![\p{L}\p{N}_:.>])(?<scope>(?:::)?(?:[A-Za-z_][A-Za-z_0-9]*::)*)(?<name>[A-Za-z_][A-Za-z_0-9]*)$")]
    private static partial Regex SymbolPrefix();
}
