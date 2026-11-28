using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Modules;
using Pitstop.Xmake;

namespace Pitstop.App.Workspace;

public sealed class ModuleWorkspaceSession
{
    private readonly XmakeWorkspaceSession xmake;
    private readonly Debounce refresh;
    private readonly ModuleSemanticAnalyzer analyzer = new();
    private XmakeWorkspace? desired;
    private CancellationTokenSource? active;
    private Task<ModuleWorkspace>? worker;
    private Task<ModuleSemantics>? semanticWorker;
    private bool sourceOnly;
    private bool closed;

    internal ModuleWorkspaceSession(XmakeWorkspaceSession xmake)
    {
        this.xmake = xmake;
        refresh = new(TimeSpan.FromMilliseconds(350), ScanAsync);
        xmake.Changed += XmakeChanged;
    }

    public ModuleWorkspace? Snapshot { get; private set; }
    public ModuleSemantics? Semantics { get; private set; }
    internal ModuleSemantics? PreviousSemantics { get; private set; }
    internal Func<ModuleScanner> CreateScanner { get; init; } = () => new();
    public string Status { get; private set; } = "Waiting for Xmake configuration";
    public event EventHandler? Changed;

    private void XmakeChanged(object? sender, EventArgs args)
    {
        XmakeWorkspace? next = !xmake.IsEvaluating && xmake.Problem is null ? xmake.Snapshot : null;
        if (!ReferenceEquals(desired, next) || next is null)
        {
            desired = next;
            Refresh();
        }
    }

    internal void Refresh()
    {
        if (closed)
        {
            return;
        }
        active?.Cancel();
        refresh.Stop();
        sourceOnly = false;
        Snapshot = null;
        PreviousSemantics = desired is null ? null : Semantics ?? PreviousSemantics;
        Semantics = null;
        Status = desired is null ? xmake.Problem ?? "Waiting for Xmake configuration" : "Scanning C++ module dependencies…";
        Changed?.Invoke(this, EventArgs.Empty);
        if (desired is not null)
        {
            refresh.Restart();
        }
    }

    internal void RefreshSourceAnalysis()
    {
        if (closed || Snapshot is null)
        {
            return;
        }
        active?.Cancel();
        refresh.Stop();
        sourceOnly = true;
        PreviousSemantics = Semantics ?? PreviousSemantics;
        Semantics = null;
        Changed?.Invoke(this, EventArgs.Empty);
        refresh.Restart();
    }

    internal void FilesChanged(FolderChanges changes)
    {
        if (desired is not { } workspace)
        {
            return;
        }
        if (changes.Lost || changes.Paths.Any(path => PathNames.Within(path, workspace.Root)
            && !PathNames.Within(path, Path.Combine(workspace.Root, ".xmake"))
            && (!PathNames.Within(path, workspace.Configuration.BuildDirectory) || workspace.Targets.Any(target => target.SourceFiles.Contains(path, PathNames.Comparer)))
            && Path.GetExtension(path).ToLowerInvariant() is ".c" or ".h" or ".cpp" or ".cc" or ".cxx" or ".hpp" or ".hh" or ".hxx" or ".cppm" or ".ixx" or ".mpp" or ".cxxm" or ".ccm" or ".inc"))
        {
            Refresh();
        }
    }

    private async Task ScanAsync()
    {
        if (desired is not { } workspace || closed || !WorkspaceTrust.Trusts(workspace.Root))
        {
            return;
        }
        using CancellationTokenSource current = new();
        active = current;
        try
        {
            // A replacement waits for the canceled scanner to return its process and temporary files.
            await Task.WhenAll(worker ?? Task.CompletedTask, semanticWorker ?? Task.CompletedTask)
                .ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
            if (closed || active != current || current.IsCancellationRequested || !ReferenceEquals(desired, workspace))
            {
                return;
            }
            ModuleWorkspace snapshot;
            if (sourceOnly && Snapshot is { } retained && ReferenceEquals(retained.Workspace, workspace))
            {
                snapshot = retained;
            }
            else
            {
                ModuleScanner scanner = CreateScanner();
                worker = BackgroundWork.Run(() => scanner.ScanAsync(workspace, current.Token), current.Token);
                snapshot = await worker;
                if (!Current())
                {
                    return;
                }
                Snapshot = snapshot;
                Status = snapshot.Problem ?? (snapshot.IsComplete ? "Module scan complete" : "Module scan incomplete. Some dependencies or sources could not be resolved.");
                Changed?.Invoke(this, EventArgs.Empty);
            }
            semanticWorker = BackgroundWork.Run(() => analyzer.ScanAsync(snapshot, current.Token), current.Token);
            ModuleSemantics semantics = await semanticWorker;
            if (Current())
            {
                Semantics = semantics;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested)
        {
        }
        catch (UntrustedFolderException)
        {
        }
        finally
        {
            if (active == current)
            {
                active = null;
            }
        }

        bool Current() => !closed && active == current && !current.IsCancellationRequested && ReferenceEquals(desired, workspace) && WorkspaceTrust.Trusts(workspace.Root);
    }

    internal async Task CloseAsync()
    {
        closed = true;
        Snapshot = null;
        PreviousSemantics = null;
        Semantics = null;
        xmake.Changed -= XmakeChanged;
        refresh.Stop();
        active?.Cancel();
        await Task.WhenAll(worker ?? Task.CompletedTask, semanticWorker ?? Task.CompletedTask).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
