using System.ComponentModel;
using ModelContextProtocol.Server;
using Pitstop.App.Editors;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Modules;

namespace Pitstop.App.Mcp;

public sealed partial class PitstopTools
{
    [McpServerTool(Name = McpTools.ModuleRenamePlan, Title = "Preview C++ module rename", ReadOnly = true), Description(
        "Prepare a read-only module or partition rename preview using current compiler evidence. For a partition, provide its full name and the replacement suffix. Limit the reported files to 1–100 (default 30). Apply through the IDE rename dialog.")]
    public Task<object> PrepareModuleRename(string name, string newName, string? target = null, int limit = 30, CancellationToken cancel = default) => OnUi<object>(cancel, async () =>
    {
        if (!Session.Trusted || Session.Folder is not { } folder || !WorkspaceTrust.Trusts(folder) || Session.Modules?.Semantics is not { } semantics)
        {
            return new { status = "Open a trusted module workspace and wait for analysis." };
        }
        ModuleProvider[] providers = [.. semantics.Dependencies.Named(name).Where(provider => target is null || provider.Unit.Context.Target == target).Take(2)];
        if (providers is not [ModuleProvider subject])
        {
            return new { status = "Select one unambiguous module or partition and its owning target." };
        }
        OpenTexts texts = Editors.Texts();
        try
        {
            ModuleRenamePlan plan = await BackgroundWork.Run(() => ModuleRename.Prepare(semantics, subject, newName, texts.Text,
                path => ModuleRenameDialog.Editable(semantics, path), cancel), cancel);
            cancel.ThrowIfCancellationRequested();
            if (!Session.Trusted || !WorkspaceTrust.Trusts(folder) || !ReferenceEquals(Session.Modules?.Semantics, semantics))
            {
                return new { status = "Module evidence changed. Request a new preview." };
            }
            int most = Math.Clamp(limit, 1, 100);
            return new { status = "Preview of the current evaluated configuration", plan.Generation, plan.OldName, plan.NewName, plan.Configuration, plan.Targets,
                fileCount = plan.Files.Length, truncated = plan.Files.Length > most || plan.Files.Any(file => file.Edits.Length > 100),
                files = plan.Files.Take(most).Select(file => new { path = Path.GetRelativePath(folder, file.Path), edits = file.Edits.Take(100).ToArray() }).ToArray() };
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or UntrustedFolderException)
        {
            return new { status = error.Message };
        }
    }, projects: false);

    [McpServerTool(Name = McpTools.ModuleSemantics, Title = "Inspect C++ module API", ReadOnly = true), Description(
        "Inspect saved C++ module API, re-exports and implementation units in the current trusted workspace. Supply a full module name, optionally an owning target or symbol filter. Limit each result list to 1–200 entries (default 50).")]
    public Task<object> DescribeModuleSemantics(string name, string? target = null, string? query = null, int limit = 50, CancellationToken cancel = default) => OnUi<object>(cancel, async () =>
    {
        cancel.ThrowIfCancellationRequested();
        if (!Session.Trusted || Session.Folder is not { } folder || !WorkspaceTrust.Trusts(folder))
        {
            return new { status = "Open a trusted native workspace." };
        }
        if (Session.Modules?.Semantics is not { } semantics)
        {
            return new { status = "Module source analysis is unavailable or still running." };
        }
        ModuleProvider[] providers = [.. semantics.Dependencies.Named(name).Where(provider => target is null || provider.Unit.Context.Target == target
            || provider.Origin == ModuleOrigin.StandardLibrary && semantics.Dependencies.Workspace.SupportsStandardLibraryModules(target, provider.Unit.Context.Standard)).Take(201)];
        int count = Math.Clamp(limit, 1, 200);
        if (providers is not [ModuleProvider selected])
        {
            return new { status = providers.Length == 0 ? "No matching module provider in the current configuration." : "Choose a unique module provider.",
                candidates = providers.Take(count).Select(provider => new { provider.Name, target = provider.Unit.Context.Target, source = PathOf(provider.Unit.Source) }),
                truncated = providers.Length > count };
        }
        object answer = await BackgroundWork.Run(() => DescribeSelected(selected), cancel);
        cancel.ThrowIfCancellationRequested();
        return Session.Trusted && WorkspaceTrust.Trusts(folder) && ReferenceEquals(Session.Modules?.Semantics, semantics)
            ? answer : new { status = "Module analysis changed. Query the current workspace again." };

        object DescribeSelected(ModuleProvider provider)
        {
            string match = query?.Trim() ?? "";
            ModuleApiSymbol[] symbols = [.. semantics.Api(provider).Where(entry => entry.Symbol.QualifiedName.Contains(match, StringComparison.OrdinalIgnoreCase)).Take(count + 1)];
            ModuleUnitSemantics[] implementations = [.. semantics.Implementations(provider).Take(count + 1)];
            ModuleDependency[] reexports = [.. semantics.Reexports(provider.Unit).Take(count + 1)];
            ModuleUnitSemantics? source = semantics.For(provider.Unit);
            return new
            {
                status = source?.Problem ?? (source is null ? "No source evidence is available for this provider." : "Saved source analysis"),
                semantics.Generation, semantics.CreatedAt, provider.Name, provider.Kind, target = provider.Unit.Context.Target,
                configuration = semantics.Dependencies.Workspace.Configuration.Mode,
                standard = provider.Unit.Context.Standard, package = provider.Package is { } package ? new { package.Name, package.Version } : null,
                evidence = provider.Origin == ModuleOrigin.StandardLibrary && semantics.Dependencies.Workspace.ProviderId == "cmake"
                    ? "Clang 23.1.6 active libc++ export declarations and consumer AST resolved against the evaluated BMI"
                    : "Clang 23.1.6 active directives and JSON AST; provider bindings from the evaluated compilation context and P1689",
                source?.DirectivesComplete,
                truncated = symbols.Length > count || implementations.Length > count || reexports.Length > count,
                symbols = symbols.Take(count).Select(entry => new { entry.Symbol.QualifiedName, entry.Symbol.Kind, entry.Symbol.Signature,
                    entry.Symbol.Visibility, entry.Reexported, owner = entry.Owner.Name, source = PathOf(entry.DeclarationFile),
                    declaration = entry.Symbol.Declaration, definitions = semantics.Definitions(entry).Take(Math.Min(count, 8))
                        .Select(item => new { source = PathOf(item.Source.Unit.Source), item.Range }).ToArray() }).ToArray(),
                implementations = implementations.Take(count).Select(unit => new { source = PathOf(unit.Unit.Source), target = unit.Unit.Context.Target }).ToArray(),
                reexports = reexports.Take(count).Select(edge => new { edge.Name, edge.Resolution, edge.Evidence }).ToArray(),
            };
        }

        string PathOf(string path) => PathNames.Within(path, folder) ? Path.GetRelativePath(folder, path) : Path.GetFileName(path);
    }, projects: false);

    [McpServerTool(Name = McpTools.ModuleWorkspace, Title = "C++ module dependencies", ReadOnly = true), Description(
        "Read the current trusted native module scan. Supply a module name and optional target to inspect providers, direct dependencies, consumers and potential transitive impact. Limit each result list to 1–500 entries (default 100).")]
    public Task<object> DescribeModules(string? name = null, string? target = null, int limit = 100, CancellationToken cancel = default) => OnUi<object>(cancel, async () =>
    {
        cancel.ThrowIfCancellationRequested();
        if (!Session.Trusted || Session.Folder is not { } folder || !WorkspaceTrust.Trusts(folder))
        {
            return new { status = "Open a trusted native workspace." };
        }
        if (Session.Modules?.Snapshot is not { } graph)
        {
            return new { status = Session.Modules?.Status ?? "No module workspace is open." };
        }
        string status = Session.Modules.Status;
        int count = Math.Clamp(limit, 1, 500);
        object answer = await BackgroundWork.Run(() => Describe(graph, status, folder, name, target, count, cancel), cancel);
        cancel.ThrowIfCancellationRequested();
        if (!ReferenceEquals(Session.Modules?.Snapshot, graph) || !Session.Trusted || !WorkspaceTrust.Trusts(folder))
        {
            return new { status = "The module workspace changed. Query the current workspace again." };
        }
        return answer;
    }, projects: false);

    private static object Describe(ModuleWorkspace graph, string status, string folder, string? name, string? target, int limit, CancellationToken cancel)
    {
        bool truncated = false;
        IEnumerable<ModuleProvider> providers = name is null ? graph.Providers : graph.Named(name);
        var modules = Bounded(providers.Where(provider => target is null || provider.Unit.Context.Target == target)).Select(provider => new
        {
            provider.Name, provider.Kind, provider.Origin, target = provider.Unit.Context.Target, provider.Unit.Context.TargetEvidence, source = PathOf(provider.Unit.Source),
            package = provider.Package is { } package ? new { name = package.Name, version = package.Version } : null,
            dependencies = name is null ? null : Bounded(graph.Imports(provider.Unit)).Select(edge => new
            {
                edge.Name, edge.Resolution, edge.Evidence,
                candidates = Bounded(edge.Candidates).Select(candidate => new { target = candidate.Unit.Context.Target, source = PathOf(candidate.Unit.Source) }).ToArray(),
            }).ToArray(),
            consumers = name is null ? null : Bounded(graph.Consumers(provider.Unit).Select(edge => PathOf(edge.Consumer.Source)).Distinct()),
            potentialImpact = name is null ? null : Bounded(graph.Reachable(provider.Unit, consumers: true).Select(unit => PathOf(unit.Source)).Distinct()),
        }).ToArray();
        var unresolved = Bounded(graph.Dependencies.Where(edge => edge.Provider is null && (target is null || edge.Consumer.Context.Target == target)))
            .Select(edge => new { edge.Name, edge.Resolution, source = PathOf(edge.Consumer.Source), target = edge.Consumer.Context.Target }).ToArray();
        string[] missing = Bounded(graph.Missing);
        return new
        {
            status, complete = graph.IsComplete, limit, truncated, configuration = graph.Workspace.Configuration.Mode,
            platform = graph.Workspace.Configuration.Platform, architecture = graph.Workspace.Configuration.Architecture,
            modules, unresolved, missing,
        };

        T[] Bounded<T>(IEnumerable<T> input)
        {
            List<T> items = [];
            foreach (T value in input)
            {
                cancel.ThrowIfCancellationRequested();
                if (items.Count == limit)
                {
                    truncated = true;
                    break;
                }
                items.Add(value);
            }
            return [.. items];
        }

        string PathOf(string path) => PathNames.Within(path, folder) ? Path.GetRelativePath(folder, path) : path;
    }
}
