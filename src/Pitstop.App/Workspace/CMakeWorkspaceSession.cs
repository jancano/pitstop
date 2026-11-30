using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pitstop.CMake;
using Pitstop.Core;
using Pitstop.ProjectSystem;

namespace Pitstop.App.Workspace;

internal sealed class CMakeWorkspaceSession
{
    private readonly string root;
    private readonly string state;
    private readonly Func<CMakeService> tools;
    private readonly CMakeWorkspaceChoice kept;
    private readonly string analysis;
    private CancellationTokenSource? cancellation;
    private Task configure = Task.CompletedTask;
    private Task building = Task.CompletedTask;
    private string? currentSemanticFolder;
    private (string Path, FileStamp Stamp)? reviewedInput;
    private bool closed;
    private int generation;

    public CMakeWorkspaceSession(string root, string state, Func<CMakeService> tools)
    {
        this.root = root;
        this.tools = tools;
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root)));
        this.state = Path.Combine(state, "cmake", key);
        analysis = Path.Combine(this.state, "analysis", Guid.NewGuid().ToString("N"));
        kept = ReadChoice();
        Profile = kept.Profile ?? new(Path.Combine(this.state, "build"));
        Recognized = CMakeService.IsWorkspace(root);
    }

    public bool Recognized { get; private set; }
    public string? PreferredProvider => kept.Provider;
    public CMakeProfile Profile { get; private set; }
    public CMakeWorkspace? Snapshot { get; private set; }
    public bool IsConfiguring => !configure.IsCompleted || cancellation is not null && !IsBuilding;
    public bool IsBuilding { get; private set; }
    public string? Problem { get; private set; }
    public event EventHandler? Changed;

    public void Keep(string provider)
    {
        Directory.CreateDirectory(state);
        AtomicFile.Write(Path.Combine(state, "profile.json"), JsonSerializer.SerializeToUtf8Bytes(new CMakeWorkspaceChoice(provider, Profile)));
    }

    public async Task<(IReadOnlyList<CMakePreset> Configure, IReadOnlyList<CMakePreset> Build)> PresetsAsync(CancellationToken stop)
    {
        WorkspaceTrust.Check(root);
        Directory.CreateDirectory(state);
        CMakeService service = tools();
        CMakeInstallation installation = await service.DiscoverAsync(state, stop);
        Task<System.Collections.Immutable.ImmutableArray<CMakePreset>> configure = service.ListPresetsAsync(root, installation, build: false, stop);
        Task<System.Collections.Immutable.ImmutableArray<CMakePreset>> build = service.ListPresetsAsync(root, installation, build: true, stop);
        return (await configure, await build);
    }

    public Task ConfigureAsync(CMakeProfile profile, Action<string> output)
    {
        if (closed || cancellation is not null || !WorkspaceTrust.Trusts(root))
        {
            return Task.CompletedTask;
        }
        Profile = profile;
        return configure = ConfigureCoreAsync(profile, output);
    }

    public Task ConfigureAfterEditAsync(CMakeProfile profile, CMakeProjectChange edit, Action<string> output)
    {
        if (edit.Proposed is not { } expected || !PathNames.Same(edit.Script, PathNames.Canonical(edit.Script))
            || FileStamp.Of(edit.Script) is not { } stamp || File.ReadAllText(edit.Script) != expected || FileStamp.Of(edit.Script) != stamp)
        {
            throw new IOException("The CMake script changed before reevaluation. Configure it explicitly to use the new contents.");
        }
        // The watcher may deliver the notification for our reviewed write while CMake is already reading it.
        reviewedInput = (edit.Script, stamp);
        return ConfigureAsync(profile, output);
    }

    private async Task ConfigureCoreAsync(CMakeProfile profile, Action<string> output)
    {
        using CancellationTokenSource stop = new();
        cancellation = stop;
        int revision = ++generation;
        Problem = null;
        Notify();
        try
        {
            Keep(CMakeWorkspace.Id);
            CMakeService service = tools();
            CMakeWorkspace evaluated = await BackgroundWork.Run(() => service.ConfigureAsync(root, profile, analysis, stop.Token, output), stop.Token);
            if (!closed && revision == generation && WorkspaceTrust.Trusts(root))
            {
                Snapshot = evaluated;
                Profile = evaluated.Profile;
                currentSemanticFolder = SemanticFolder(evaluated);
                CMakeGeneratedFiles.Follow(this, evaluated);
            }
        }
        catch (OperationCanceledException)
        {
            if (!closed && revision == generation)
            {
                Problem = "CMake configuration was canceled.";
            }
        }
        catch (Exception error) when (error is CMakeException or IOException or UnauthorizedAccessException or ArgumentException or UntrustedFolderException or JsonException)
        {
            if (!closed && revision == generation)
            {
                Problem = error.Message;
            }
        }
        finally
        {
            cancellation = null;
            configure = Task.CompletedTask;
            Notify();
        }
    }

    public string? WhyNotBuild => closed ? "The CMake workspace is closed."
        : !WorkspaceTrust.Trusts(root) ? "Trust this folder before configuring or building it."
        : cancellation is not null ? "Wait for the active CMake operation."
        : Problem ?? (Snapshot is null ? "Configure the CMake project first." : null);

    public Task<T?> BuildAsync<T>(Func<CMakeWorkspace, CancellationToken, Task<T>> run, CancellationToken cancel) where T : class
    {
        Task<T?> operation = BuildCoreAsync(run, cancel);
        building = operation;
        return operation;
    }

    private async Task<T?> BuildCoreAsync<T>(Func<CMakeWorkspace, CancellationToken, Task<T>> run, CancellationToken cancel) where T : class
    {
        if (WhyNotBuild is not null || Snapshot is not { } current)
        {
            return null;
        }
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        cancellation = stop;
        int revision = generation;
        IsBuilding = true;
        Notify();
        try
        {
            using IDisposable gate = await CMakeBuildTrees.EnterAsync(current.BuildDirectory, stop.Token);
            if (revision != generation || !WorkspaceTrust.Trusts(root))
            {
                return null;
            }
            T result = await run(current, stop.Token);
            if (!closed && revision == generation && !stop.IsCancellationRequested && WorkspaceTrust.Trusts(root))
            {
                try
                {
                    CMakeWorkspace refreshed = await BackgroundWork.Run(
                        () => CMakeCompilationRefresh(current, stop.Token), stop.Token);
                    if (!closed && revision == generation)
                    {
                        Snapshot = refreshed;
                    }
                }
                catch (Exception error) when (error is OperationCanceledException or CMakeException or IOException or UnauthorizedAccessException or JsonException)
                {
                    IdeErrors.Write($"Could not refresh CMake analysis after the build. {error.Message}");
                }
            }
            return result;
        }
        finally
        {
            cancellation = null;
            IsBuilding = false;
            Notify();
        }
    }

    private CMakeWorkspace CMakeCompilationRefresh(CMakeWorkspace current, CancellationToken stop)
    {
        string operation = currentSemanticFolder is { } folder ? Path.GetFileName(folder) : Guid.NewGuid().ToString("N");
        return CMakeService.RefreshCompilation(current, analysis, operation, stop);
    }

    private static string? SemanticFolder(CMakeWorkspace workspace) =>
        workspace.CompilationDatabases is { } result ? Path.GetDirectoryName(result.Semantic) : null;

    public void Invalidate()
    {
        generation++;
        cancellation?.Cancel();
        reviewedInput = null;
        Snapshot = null;
        CMakeGeneratedFiles.Follow(this, null);
        Problem = null;
        Notify();
    }

    public void Cancel() => cancellation?.Cancel();

    public void FilesChanged(FolderChanges changes)
    {
        Recognized = CMakeService.IsWorkspace(root);
        if (Snapshot is not { } model)
        {
            return;
        }
        HashSet<string> inputs = new(model.Inputs, PathNames.Comparer)
        {
            Path.Combine(root, CMakeService.ProjectFile),
            Path.Combine(root, "CMakePresets.json"),
            Path.Combine(root, "CMakeUserPresets.json"),
        };
        if (changes.Lost || changes.Paths.Any(path => inputs.Contains(path) && !IsReviewedWrite(path)))
        {
            generation++;
            cancellation?.Cancel();
            Problem = "CMake inputs changed. Configure the project again.";
            Notify();
        }

        bool IsReviewedWrite(string path) => reviewedInput is { } reviewed && PathNames.Same(path, reviewed.Path)
            && FileStamp.Of(path) == reviewed.Stamp;
    }

    private async Task CloseAsync()
    {
        closed = true;
        Invalidate();
        await Task.WhenAll(configure, building).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    public async Task RemoveAnalysisAfterAsync(Task readers)
    {
        await Task.WhenAll(CloseAsync(), readers).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            if (Directory.Exists(analysis) && PathNames.Same(analysis, PathNames.Canonical(analysis))
                && PathNames.Within(analysis, PathNames.Canonical(state)))
            {
                Directory.Delete(analysis, recursive: true);
            }
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            IdeErrors.Write($"Could not remove private CMake analysis files. {problem.Message}");
        }
    }

    private void Notify() => Changed?.Invoke(this, EventArgs.Empty);

    private CMakeWorkspaceChoice ReadChoice()
    {
        try
        {
            string file = Path.Combine(state, "profile.json");
            if (File.Exists(file) && new FileInfo(file).Length <= 64_000)
            {
                return JsonSerializer.Deserialize<CMakeWorkspaceChoice>(File.ReadAllText(file)) ?? new();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            IdeErrors.Write($"Could not read the CMake profile. {error.Message}");
        }
        return new();
    }

    private sealed record CMakeWorkspaceChoice(string? Provider = null, CMakeProfile? Profile = null);
}
