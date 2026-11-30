using System.ComponentModel;
using ModelContextProtocol.Server;
using Pitstop.App.Workspace;
using Pitstop.CMake;
using Pitstop.Core;
using Pitstop.ProjectSystem;

namespace Pitstop.App.Mcp;

public sealed partial class PitstopTools
{
    [McpServerTool(Name = McpTools.NativeProject, Title = "Inspect native project", ReadOnly = true), Description(
        "Read the selected native provider, configuration status, evaluated targets, dependency edges, and optional target source membership. Does not run the project system. Limit returned lists to 1–100 entries.")]
    public Task<object> NativeProject(string? target = null, int limit = 40, CancellationToken cancel = default) => OnUi<object>(cancel, () =>
    {
        cancel.ThrowIfCancellationRequested();
        int count = Math.Clamp(limit, 1, 100);
        if (Session.Native is not { IsNative: true } native || Session.Folder is not { } root)
        {
            return Task.FromResult<object>(new { status = "Open a native workspace." });
        }
        if (!Session.Trusted || !WorkspaceTrust.Trusts(root))
        {
            return Task.FromResult<object>(new { provider = native.Provider, status = Refusals.Untrusted });
        }
        INativeWorkspace? model = native.Snapshot;
        if (model is null)
        {
            return Task.FromResult<object>(new { provider = native.Provider, status = native.Problem ?? (native.IsEvaluating ? "configuring" : "configuration required") });
        }
        INativeTarget[] targets = [.. model.Targets.Where(item => target is null || item.Name == target).Take(count)];
        return Task.FromResult<object>(new
        {
            provider = model.ProviderId,
            status = native.Problem is not null ? "configuration stale" : native.IsEvaluating ? "configuring" : "configured",
            configuration = model.Configuration,
            generator = (model as CMakeWorkspace)?.Generator,
            configurePreset = (model as CMakeWorkspace)?.Profile.ConfigurePreset,
            buildPreset = (model as CMakeWorkspace)?.Profile.BuildPreset,
            compilationDatabase = model.CompilationDatabases is not null,
            targets = targets.Select(item => new
            {
                item.Name, item.Kind,
                artifact = item.Output is { } artifact ? Path.GetFileName(artifact) : null,
                dependencies = model.DependenciesOf(item.Name).Take(count).ToArray(),
                sources = target is not null ? item.SourceFiles.Where(path => PathNames.Within(path, root))
                    .Take(count).Select(path => Path.GetRelativePath(root, path)).ToArray() : null,
            }).ToArray(),
        });
    }, projects: false);

    [McpServerTool(Name = McpTools.NativeProjectConfigure, Title = "Configure CMake", Destructive = true), Description(
        "Run CMake for the active trusted workspace with the current Pitstop profile. This can execute project scripts and fetch dependencies. Set the profile in the desktop configuration dialog.")]
    public Task<object> ConfigureNativeProject(CancellationToken cancel = default) => OnUi<object>(cancel, async () =>
    {
        ProjectSession current = Session;
        if (!current.Trusted || current.Folder is not { } root || !WorkspaceTrust.Trusts(root)
            || current.Native is not { IsCMake: true } || current.CMake is not { IsConfiguring: false, IsBuilding: false } cmake)
        {
            return new { status = "Select a trusted CMake workspace with no active CMake operation." };
        }
        await cmake.ConfigureAsync(cmake.Profile, _ => { }).WaitAsync(cancel);
        if (Session != current || current.IsEnded || !WorkspaceTrust.Trusts(root))
        {
            return new { status = "Workspace changed." };
        }
        return new { status = cmake.Problem is null && cmake.Snapshot is not null ? "configured" : "configuration failed", provider = CMakeWorkspace.Id };
    }, projects: false);
}
