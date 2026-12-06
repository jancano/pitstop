using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Modules;
using Pitstop.ProjectSystem;

namespace Pitstop.App.Explorer;

public sealed partial class ExplorerTree
{
    private bool moduleView;
    internal bool IsModuleView => moduleView;

    internal void LoadModules(string root, ModuleWorkspaceSession index)
    {
        xmakeView = false;
        moduleView = true;
        IsSolutionView = false;
        solution = null;
        programs = [];
        Take([]);
        Show(new(NodeKind.ModuleGroup, "C++ Modules", root, 0, false, _ => ModuleChildren(index)) { ViewKey = "modules:root" });
    }

    private static List<ExplorerNode> ModuleChildren(ModuleWorkspaceSession index)
    {
        List<ExplorerNode> rows = [];
        if (index.Snapshot is not { } snapshot)
        {
            rows.Add(XmakeStatus(index.Status, null));
            return rows;
        }
        NativeConfiguration configuration = snapshot.Workspace.Configuration;
        rows.Add(XmakeStatus(string.Join(" · ", new[] { configuration.Mode, configuration.Platform, configuration.Architecture }
            .Where(value => !string.IsNullOrWhiteSpace(value))), index.Status));
        if (!snapshot.IsComplete)
        {
            rows.Add(XmakeStatus(snapshot.Problem is null ? "Incomplete graph" : "Module scan failed", index.Status));
        }
        else if (snapshot.Providers.IsEmpty && snapshot.Dependencies.IsEmpty)
        {
            rows.Add(XmakeStatus("No named modules", null));
        }
        foreach (IGrouping<string, ModuleProvider> group in snapshot.Providers.GroupBy(provider => provider.Origin switch
        {
            ModuleOrigin.StandardLibrary => "Standard Library",
            ModuleOrigin.External => provider.Package is { } package ? $"Package: {package.Name}" : "External Modules",
            _ => provider.Unit.Context.Target ?? "Unknown target",
        }))
        {
            rows.Add(new(NodeKind.ModuleGroup, group.Key, null, 1, false,
                _ => [.. group.GroupBy(provider => provider.PrimaryName, StringComparer.Ordinal)
                    .Select(module => ModuleRowWithImplementations(module.Key, group.Key, module, index.Semantics))])
            { ViewKey = $"modules:target:{group.Key}" });
        }
        ModuleDependency[] unresolved = [.. snapshot.Dependencies.Where(edge => edge.Provider is null)];
        if (unresolved.Length + snapshot.Missing.Length > 0)
        {
            rows.Add(new(NodeKind.ModuleGroup, "Unresolved or missing", null, 1, false,
                _ => [.. unresolved.Select(edge => new ExplorerNode(NodeKind.File, edge.Name, edge.Consumer.Source, 2, false, null,
                    edge.Resolution.ToString()) { Tip = edge.Consumer.Source }),
                    .. snapshot.Missing.Select(source => new ExplorerNode(NodeKind.XmakeStatus, Path.GetFileName(source), null, 2, false, null, "Unscanned") { Tip = source })])
            { ViewKey = "modules:unresolved" });
        }
        IGrouping<(string Name, string? Target), ModuleProvider>[] duplicates = [.. snapshot.Providers
            .Where(provider => provider.Kind == ModuleUnitKind.PrimaryInterface && provider.Unit.Context.Target is not null)
            .GroupBy(provider => (provider.Name, provider.Unit.Context.Target))
            .Where(group => group.Select(provider => provider.Unit.Source).Distinct(PathNames.Comparer).Take(2).Count() > 1)];
        if (duplicates.Length > 0)
        {
            rows.Add(new(NodeKind.ModuleGroup, "Conflicting providers", null, 1, false, _ => [.. duplicates.SelectMany(group =>
                group.Select(provider => new ExplorerNode(NodeKind.File, provider.Name, provider.Unit.Source, 2, false, null,
                    $"Several primary interfaces in {group.Key.Target}") { ModuleProvider = provider, Tip = provider.Unit.Source }))])
            { ViewKey = "modules:conflicts" });
        }
        return rows;
    }

    private static ExplorerNode ModuleRowWithImplementations(string name, string group, IEnumerable<ModuleProvider> providers, ModuleSemantics? semantics)
    {
        ModuleProvider[] primary = [.. providers.Where(provider => provider.Kind == ModuleUnitKind.PrimaryInterface).Take(2)];
        return new(NodeKind.NamedModule, name, null, 2, false, _ => [.. providers.Select(provider =>
            new ExplorerNode(NodeKind.File, provider.Name, provider.Unit.Source, 3, false, null, ModuleLabel(provider.Kind))
            {
                Tip = provider.Unit.Source,
                ModuleKind = provider.Kind,
                ModuleProvider = provider,
                ViewKey = $"modules:unit:{group}:{provider.Name}:{provider.Unit.Output}",
            }), .. implementations()]) { ViewKey = $"modules:name:{group}:{name}", ModuleProvider = primary is [ModuleProvider single] ? single : null };

        IEnumerable<ExplorerNode> implementations() => (semantics is null ? Enumerable.Empty<ModuleUnitSemantics>() : providers.SelectMany(semantics.Implementations).DistinctBy(item => item.Unit.Id))
            .Select(item => new ExplorerNode(NodeKind.File, Path.GetFileName(item.Unit.Source), item.Unit.Source, 3, false, null, ModuleLabel(item.Kind))
            { Tip = item.Unit.Source, ModuleKind = item.Kind, ViewKey = $"modules:implementation:{group}:{item.Unit.Output}" });
    }

    internal static string ModuleLabel(ModuleUnitKind kind) => kind switch
    {
        ModuleUnitKind.PrimaryInterface => "Primary interface",
        ModuleUnitKind.InterfacePartition => "Interface partition",
        ModuleUnitKind.InternalPartition => "Internal partition",
        ModuleUnitKind.Implementation => "Implementation unit",
        _ => "Unit kind unknown",
    };

    private ExplorerNode? FindModuleFile(string path, Action<ExplorerNode> through)
    {
        if (Root is not { } root)
        {
            return null;
        }
        foreach (ExplorerNode group in root.Children ?? [])
        {
            foreach (ExplorerNode module in group.Children ?? [])
            {
                ExplorerNode? file = module.IsFile ? module : module.Children?.FirstOrDefault(row => row.Path is { } source && PathNames.Same(path, source));
                if (file?.Path is { } candidate && PathNames.Same(path, candidate))
                {
                    through(root);
                    through(group);
                    if (file != module)
                    {
                        through(module);
                    }
                    return file;
                }
            }
        }
        return null;
    }
}
