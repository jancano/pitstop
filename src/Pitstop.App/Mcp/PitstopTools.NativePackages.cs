using System.Collections.Immutable;
using System.ComponentModel;
using ModelContextProtocol.Server;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.ProjectSystem;
using Pitstop.Xmake;

namespace Pitstop.App.Mcp;

public sealed partial class PitstopTools
{
    [McpServerTool(Name = McpTools.NativePackages, Title = "Inspect native package declarations or catalog", ReadOnly = true), Description(
        "Inspect a trusted evaluated Xmake workspace. Operations: declared, installed, catalog, sources. Results are bounded. Catalog search reads local repository filenames without loading package recipes.")]
    public Task<object> NativePackages(string operation = "declared", string? query = null, int offset = 0, int limit = 50,
        CancellationToken cancel = default) => OnUi<object>(cancel, async () =>
        {
            if (!NativeTrusted(out _) || Session.Xmake is not { } current || current.Snapshot is not { } workspace)
            {
                return new { status = "Open a trusted, evaluated Xmake workspace." };
            }
            int take = Math.Clamp(limit, 1, 100);
            int skip = Math.Max(0, offset);
            if (operation == "declared")
            {
                return new
                {
                    packages = workspace.DeclaredPackages.Skip(skip).Take(take).Select(package => new
                    {
                        name = package.Name, repository = package.Repository,
                    }).ToArray(),
                    targets = workspace.Targets.Skip(skip).Take(take).Select(target =>
                        new { name = target.Name, packages = target.Packages.Take(take).Select(package => package.Name).ToArray() }).ToArray(),
                    mode = workspace.Configuration.Mode, platform = workspace.Configuration.Platform, arch = workspace.Configuration.Architecture,
                };
            }
            if (operation == "installed")
            {
                return new
                {
                    packages = workspace.InstalledPackages.Skip(skip).Take(take).Select(package => new
                    {
                        name = package.Name, target = package.Target, version = package.Version,
                        modules = package.Modules.Take(take).Select(module => module.Name).ToArray(),
                    }).ToArray(),
                    mode = workspace.Configuration.Mode, platform = workspace.Configuration.Platform, arch = workspace.Configuration.Architecture,
                };
            }
            if (operation is not ("catalog" or "sources") || current.BeginOperation() is not { } gate)
            {
                return new { status = current.WhyNotOperate ?? "Choose declared, installed, catalog or sources." };
            }
            using (gate)
            using (CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(cancel, gate.Stopping))
            {
                try
                {
                    ImmutableArray<NativePackageSource> sources = await new XrepoService().ReadSourcesAsync(workspace, request.Token);
                    if (operation == "sources" && gate.IsCurrent && Session.Xmake == current)
                    {
                        return new { sources = sources.Skip(skip).Take(take).Select(source => new
                            { provider = source.Provider, name = source.Name, global = source.Global,
                                branch = source.Branch, local = Directory.Exists(source.Directory) }).ToArray() };
                    }
                    ImmutableArray<NativeCatalogPackage> catalog = await BackgroundWork.Run(() => XrepoService.ReadLocalCatalog(sources, request.Token), request.Token);
                    if (gate.IsCurrent && Session.Xmake == current)
                    {
                        return new { packages = catalog.Where(package => string.IsNullOrEmpty(query) ||
                                package.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                            .Skip(skip).Take(take).Select(package => new { name = package.Name, repository = package.Source.Name }).ToArray() };
                    }
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                }
                catch (Exception error) when (error is XmakeException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    return new { status = "Xmake could not read the configured package sources." };
                }
            }
            return new { status = "The evaluated workspace changed." };
        }, projects: false);

    [McpServerTool(Name = McpTools.NativePackageRestore, Title = "Restore native packages", Destructive = true), Description(
        "Runs Xmake package resolution and installs dependencies already declared in the trusted workspace. This executes package recipes. Upgrade uses Xmake's existing project constraints.")]
    public Task<object> NativePackageRestore(bool upgrade = false, CancellationToken cancel = default) => OnUi<object>(cancel, async () =>
    {
        if (!NativeTrusted(out _) || Session.Xmake is not { } current || current.BeginOperation() is not { } gate)
        {
            return new { status = "Open a trusted, evaluated Xmake workspace and wait for active operations to finish." };
        }
        using (gate)
        using (CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(cancel, gate.Stopping))
        {
            try
            {
                if (gate.Snapshot.ProjectFiles.Any(path => Editors.Find(path)?.IsModified == true))
                {
                    return new { status = "Save the modified Xmake project scripts before restoring packages." };
                }
                XrepoService service = new();
                if (upgrade)
                {
                    await service.UpgradeAsync(gate.Snapshot, request.Token);
                }
                else
                {
                    await service.RestoreAsync(gate.Snapshot, request.Token);
                }
                return Session.Xmake == current && WorkspaceTrust.Trusts(gate.Snapshot.Root)
                    ? new { status = "completed" } : new { status = "The workspace changed during the operation." };
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                return new { status = "The workspace changed during the operation." };
            }
            catch (Exception error) when (error is XmakeException or IOException or UnauthorizedAccessException or TimeoutException)
            {
                return new { status = "Xmake could not complete package resolution for the active project." };
            }
            finally
            {
                current.Refresh();
            }
        }
    }, projects: false);
}
