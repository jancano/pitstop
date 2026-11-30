using System.Collections.Immutable;
using Pitstop.App.Editors;
using Pitstop.App.Settings;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Languages;
using Pitstop.Modules;
using Pitstop.Modules.Performance;
using Pitstop.Text;
using Pitstop.ProjectSystem;
using LanguageIds = Pitstop.Lsp.LanguageIds;

namespace Pitstop.App.Workspace;

/// <summary>One trusted workspace's findings, shared by the editor, explorer and MCP.</summary>
public sealed class PerformanceWorkspaceSession
{
    internal const int MostFiles = 80;
    private static readonly EqualityComparer<(string Path, string Target)> ContextKeys = EqualityComparer<(string Path, string Target)>.Create(
        (left, right) => PathNames.Comparer.Equals(left.Path, right.Path) && left.Target == right.Target,
        key => HashCode.Combine(PathNames.Comparer.GetHashCode(key.Path), key.Target));
    private readonly INativeWorkspaceSession native;
    private readonly CppLanguageService cpp;
    private readonly ModuleWorkspaceSession modules;
    private readonly EditorArea editors;
    private readonly string state;
    private readonly Debounce refresh;
    private readonly Dictionary<OpenDocument, EventHandler<DocumentChangedEventArgs>> open = [];
    private readonly Dictionary<(string Path, string Target), PerformanceSnapshot> snapshots = new(ContextKeys);
    private readonly Dictionary<(string Path, string Target), CancellationTokenSource> requests = new(ContextKeys);
    private readonly HashSet<Task<PerformanceSnapshot>> workers = [];
    private readonly ModuleSemanticAnalyzer analyzer = new();
    private PerformancePreferences preferences;
    private CancellationTokenSource generation = new();
    private INativeWorkspace? workspace;
    private ModuleWorkspace? graph;
    private ModuleSemantics? semantics;
    private OpenDocument? active;
    private OpenDocument? overlay;
    private string? activeTarget;
    private bool closed;

    internal PerformanceWorkspaceSession(INativeWorkspaceSession native, CppLanguageService cpp, ModuleWorkspaceSession modules,
        EditorArea editors, string state, PerformancePreferences preferences)
    {
        this.native = native;
        this.cpp = cpp;
        this.modules = modules;
        this.editors = editors;
        this.state = state;
        this.preferences = preferences;
        refresh = new(TimeSpan.FromMilliseconds(850), AnalyzeActiveAsync);
        native.Changed += OnXmakeChanged;
        cpp.Changed += OnContextChanged;
        modules.Changed += OnModulesChanged;
    }

    public bool IsReady => !closed && workspace is { } value && WorkspaceTrust.Trusts(value.Root);
    public string Status { get; private set; } = "Waiting for an evaluated C++ workspace";
    internal event EventHandler? Changed;
    internal Func<string?>? ConfiguredLlvmBin { get; init; }
    public IEnumerable<PerformanceSnapshot> Snapshots => IsReady ? snapshots.Values : [];
    internal IEnumerable<string> TargetNames => workspace?.Targets.Select(target => target.Name) ?? [];
    internal IEnumerable<string> ModuleNames => semantics?.Dependencies.Providers.Select(provider => provider.Name).Distinct(StringComparer.Ordinal) ?? [];

    internal void SetPreferences(PerformancePreferences next)
    {
        if (preferences == next)
        {
            return;
        }
        preferences = next;
        RefreshDecorations();
        QueueActive();
    }

    internal void Attach(OpenDocument document)
    {
        if (document.IsBinary || document.Language.Service != LanguageService.Clangd || open.ContainsKey(document))
        {
            return;
        }
        EventHandler<DocumentChangedEventArgs> changed = (_, _) => TextChanged(document);
        open.Add(document, changed);
        document.Text.Changed += changed;
    }

    internal void Detach(OpenDocument document)
    {
        if (open.Remove(document, out EventHandler<DocumentChangedEventArgs>? changed))
        {
            document.Text.Changed -= changed;
            TextChanged(document);
        }
        if (overlay == document)
        {
            overlay = null;
        }
        if (active == document)
        {
            Show(null);
        }
    }

    internal void Show(OpenDocument? document)
    {
        if (active == document)
        {
            return;
        }
        if (active is { } former)
        {
            former.Decorations.SetPerformance([], []);
            Cancel(former.Path);
        }
        active = document;
        overlay = null;
        activeTarget = document is null ? null : TargetFor(document.Path);
        QueueActive();
        Signal();
    }

    internal void ToggleOverlay(OpenDocument document)
    {
        Show(document);
        overlay = overlay == document ? null : document;
        RefreshDecorations();
        QueueActive();
        Signal();
    }

    internal bool OverlayFor(OpenDocument document) => overlay == document;

    internal void FilesChanged(FolderChanges changes)
    {
        if (workspace is not { } current)
        {
            return;
        }
        if (changes.Lost || changes.Paths.Any(path => PathNames.Within(path, current.Root)
            && !PathNames.Within(path, Path.Combine(current.Root, ".xmake"))
            && (current.BuildDirectory is null || !PathNames.Within(path, current.BuildDirectory)
                || current.Targets.Any(target => target.SourceFiles.Contains(path, PathNames.Comparer)))
            && (Path.GetFileName(path) == "performance-models.json" || Path.GetExtension(path).ToLowerInvariant() is ".c" or ".h" or ".cpp" or ".cc" or ".cxx"
                or ".hpp" or ".hh" or ".hxx" or ".cppm" or ".ixx" or ".mpp" or ".cxxm" or ".ccm" or ".inc" or ".inl")))
        {
            Invalidate("Source inputs changed");
        }
    }

    internal PerformanceRequest[] Requests(PerformanceScope scope, string? name = null, string? target = null, string? file = null)
    {
        if (!IsReady || workspace is not { } current)
        {
            return [];
        }
        IEnumerable<PerformanceRequest> files = scope switch
        {
            PerformanceScope.File => (file ?? active?.Path) is { } path ? [new(path, target ?? TargetFor(path))] : [],
            PerformanceScope.OpenFiles => open.Keys.Where(document => document.Language.Id == LanguageIds.Cpp).Select(document => new PerformanceRequest(document.Path, TargetFor(document.Path))),
            PerformanceScope.Module => ModuleRequests(name, target),
            _ => current.Targets.Where(candidate => scope != PerformanceScope.Target || candidate.Name == target)
                .SelectMany(candidate => candidate.SourceFiles.Where(IsCppSource).Select(path => new PerformanceRequest(path,
                    scope == PerformanceScope.Target ? candidate.Name : TargetFor(path)))),
        };
        return [.. files.DistinctBy(item => item.Source, PathNames.Comparer).Take(MostFiles + 1)];
    }

    internal async Task<PerformanceSnapshot?> AnalyzeAsync(PerformanceRequest request, bool force, CancellationToken cancel)
    {
        if (!IsReady || workspace is not { } current)
        {
            return null;
        }
        string path = request.Source;
        (string Path, string Target) key = (path, request.Target ?? "");
        OpenDocument? document = editors.Find(path) is { } found && open.ContainsKey(found) ? found : null;
        int? version = document?.Text.Version;
        TextSnapshot? openText = document?.Text.Snapshot;
        bool tooLarge = openText is { Length: > 512 * 1024 };
        if (!force && snapshots.GetValueOrDefault(key) is { } existing && existing.DocumentVersion == version && existing.Status == PerformanceStatus.Ready)
        {
            return existing;
        }
        if (requests.Remove(key, out CancellationTokenSource? previous))
        {
            previous.Cancel();
        }
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(generation.Token, cancel);
        requests[key] = stop;
        ModuleSemantics? known = ReferenceEquals(semantics?.Dependencies.Workspace, current) ? semantics : null;
        PerformanceRequest input = request with
        {
            Buffer = tooLarge ? null : openText?.ToString(), BufferExceedsLimit = tooLarge, DocumentVersion = version,
            ConfiguredLlvmBin = ConfiguredLlvmBin?.Invoke(),
        };
        Task<PerformanceSnapshot> worker = BackgroundWork.Run(() => analyzer.InspectPerformanceAsync(current, input, state, known, stop.Token), stop.Token);
        workers.Add(worker);
        Say("Analyzing C++ performance…");
        try
        {
            PerformanceSnapshot result = await worker;
            if (!IsReady || !ReferenceEquals(workspace, current) || requests.GetValueOrDefault(key) != stop || stop.IsCancellationRequested
                || (document is not null && (!open.ContainsKey(document) || document.Text.Version != version)))
            {
                return null;
            }
            if (snapshots.Count == MostFiles && !snapshots.ContainsKey(key))
            {
                snapshots.Remove(snapshots.MinBy(entry => entry.Value.CreatedAt).Key);
            }
            snapshots[key] = result;
            RefreshDecorations();
            Say(result.Detail ?? $"{Numbers.Said(result.Findings.Length)} static findings · {result.Context.Target}");
            return result;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return null;
        }
        catch (UntrustedFolderException)
        {
            return null;
        }
        finally
        {
            workers.Remove(worker);
            if (requests.GetValueOrDefault(key) == stop)
            {
                requests.Remove(key);
            }
        }
    }

    public bool IsCurrent(PerformanceSnapshot snapshot) => IsReady && snapshots.GetValueOrDefault((snapshot.Context.File, snapshot.Context.Target)) == snapshot;

    internal PerformanceSnapshot? For(OpenDocument document) => IsReady
        && snapshots.GetValueOrDefault((document.Path, TargetFor(document.Path) ?? "")) is { } snapshot
        && snapshot.DocumentVersion == document.Text.Version ? snapshot : null;

    internal async Task<bool> VerifyRewriteAsync(OpenDocument document, PerformanceSnapshot snapshot, PerformanceRewrite rewrite)
    {
        if (!IsCurrent(snapshot) || workspace is not { } current || snapshot.DocumentVersion != document.Text.Version
            || snapshot.Context.Target != TargetFor(document.Path) || document.IsReadOnly)
        {
            return false;
        }
        string text = document.Text.Snapshot.ToString();
        string revised = text[..rewrite.Range.Start] + rewrite.Replacement + text[rewrite.Range.End..];
        CancellationToken cancel = generation.Token;
        ModuleSemantics? known = semantics;
        PerformanceRequest input = new(document.Path, snapshot.Context.Target, Buffer: revised, DocumentVersion: snapshot.DocumentVersion)
        {
            ConfiguredLlvmBin = ConfiguredLlvmBin?.Invoke(),
        };
        Task<PerformanceSnapshot> worker = BackgroundWork.Run(() => analyzer.InspectPerformanceAsync(current, input, state, known, cancel), cancel);
        workers.Add(worker);
        try
        {
            PerformanceSnapshot alternatives = await worker;
            return IsCurrent(snapshot) && snapshot.DocumentVersion == document.Text.Version && alternatives.Status == PerformanceStatus.Ready
                && alternatives.Findings.Any(finding => finding.Id == "clang.copy.construct" && finding.Range.Start == rewrite.CopyStart
                    && finding.Signature == rewrite.CopySignature && finding.Declaration == rewrite.CopyDeclaration);
        }
        catch (Exception error) when (error is OperationCanceledException or UntrustedFolderException)
        {
            return false;
        }
        finally
        {
            workers.Remove(worker);
        }
    }

    internal async Task CloseAsync()
    {
        closed = true;
        refresh.Stop();
        generation.Cancel();
        generation.Dispose();
        native.Changed -= OnXmakeChanged;
        cpp.Changed -= OnContextChanged;
        modules.Changed -= OnModulesChanged;
        foreach ((OpenDocument document, EventHandler<DocumentChangedEventArgs> changed) in open)
        {
            document.Text.Changed -= changed;
            document.Decorations.SetPerformance([], []);
        }
        open.Clear();
        snapshots.Clear();
        await ((Task)Task.WhenAll(workers.ToArray())).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private IEnumerable<PerformanceRequest> ModuleRequests(string? name, string? target)
    {
        if (semantics is not { } evidence)
        {
            return [];
        }
        return evidence.Units.Where(unit => unit.ModuleName is { } owner && (owner == name || name is not null && owner.StartsWith(name + ":", StringComparison.Ordinal))
            && (target is null || unit.Unit.Context.Target == target)).Select(unit => new PerformanceRequest(unit.Unit.Source, unit.Unit.Context.Target, unit.Unit.Output));
    }

    private static bool IsCppSource(string path) => Path.GetExtension(path).ToLowerInvariant() is ".cpp" or ".cc" or ".cxx" or ".c++" or ".cppm" or ".ixx" or ".mpp" or ".cxxm" or ".ccm";

    private string? TargetFor(string source) => cpp.TargetFor(source) ?? workspace?.Targets.Where(target => target.SourceFiles.Contains(source, PathNames.Comparer))
        .Select(target => target.Name).Order(StringComparer.Ordinal).FirstOrDefault();

    private void OnXmakeChanged(object? sender, EventArgs args)
    {
        INativeWorkspace? next = !native.IsEvaluating && native.Problem is null && native.Snapshot is { } candidate && WorkspaceTrust.Trusts(candidate.Root) ? candidate : null;
        if (!ReferenceEquals(workspace, next))
        {
            workspace = next;
            activeTarget = active is { } document ? TargetFor(document.Path) : null;
            Invalidate(next is null ? "Waiting for a trusted, evaluated C++ workspace" : "Ready to analyze C++ source");
        }
    }

    private void OnContextChanged(object? sender, EventArgs args)
    {
        string? next = active is { } document ? TargetFor(document.Path) : null;
        if (activeTarget != next && active is { } changed)
        {
            activeTarget = next;
            TextChanged(changed);
        }
    }

    private void OnModulesChanged(object? sender, EventArgs args)
    {
        if (!ReferenceEquals(semantics, modules.Semantics) || !ReferenceEquals(graph, modules.Snapshot))
        {
            ModuleWorkspace? previous = graph;
            graph = modules.Snapshot;
            semantics = modules.Semantics;
            if (graph is not null && ReferenceEquals(graph.Workspace, workspace) && (graph != previous || semantics is not null))
            {
                Invalidate("Module evidence changed");
            }
        }
    }

    private void TextChanged(OpenDocument document)
    {
        Cancel(document.Path);
        foreach ((string Path, string Target) key in snapshots.Keys.Where(key => PathNames.Same(key.Path, document.Path)).ToArray())
        {
            snapshots.Remove(key);
        }
        document.Decorations.SetPerformance([], []);
        if (active == document)
        {
            Status = "Results pending for the current source";
            QueueActive();
        }
        Signal();
    }

    private void Invalidate(string words)
    {
        generation.Cancel();
        generation.Dispose();
        generation = new();
        snapshots.Clear();
        RefreshDecorations();
        Say(words);
        QueueActive();
    }

    private void Cancel(string path)
    {
        foreach ((string Path, string Target) key in requests.Keys.Where(key => PathNames.Same(key.Path, path)).ToArray())
        {
            if (requests.Remove(key, out CancellationTokenSource? source))
            {
                source.Cancel();
            }
        }
    }

    private void QueueActive()
    {
        refresh.Stop();
        if (IsReady && active is { Language.Id: LanguageIds.Cpp } document && (preferences.Enabled || overlay == document))
        {
            refresh.Restart();
        }
    }

    private async Task AnalyzeActiveAsync()
    {
        if (active is { Language.Id: LanguageIds.Cpp } document && (preferences.Enabled || overlay == document))
        {
            await AnalyzeAsync(new(document.Path, TargetFor(document.Path)), force: false, CancellationToken.None);
        }
    }

    private void RefreshDecorations()
    {
        if (active is not { } document)
        {
            return;
        }
        bool reveal = overlay == document;
        if ((!preferences.Enabled && !reveal) || !IsReady || snapshots.GetValueOrDefault((document.Path, TargetFor(document.Path) ?? "")) is not { } snapshot
            || snapshot.DocumentVersion != document.Text.Version)
        {
            document.Decorations.SetPerformance([], []);
            return;
        }
        PerformancePresentation mode = reveal ? PerformancePresentation.Underlines : preferences.Presentation;
        IGrouping<int, PerformanceFinding>[] lines = [.. snapshot.Findings.Where(finding => preferences.Includes(finding, reveal))
            .GroupBy(finding => document.Text.Snapshot.GetLineFromOffset(finding.Range.Start))];
        List<Marker> marks = [];
        List<InlayHint> hints = [];
        foreach (IGrouping<int, PerformanceFinding> line in lines)
        {
            PerformanceFinding[] selected = [.. line.OrderBy(finding => Priority(finding.Category)).ThenBy(finding => finding.Range.Length).Take(3)];
            if (mode is PerformancePresentation.Underlines or PerformancePresentation.Both)
            {
                foreach (IGrouping<ModuleSourceRange, PerformanceFinding> site in selected.GroupBy(finding => finding.Range))
                {
                    marks.Add(new(new(site.Key.Start, site.Key.Length), MarkerKind.Info, string.Join('\n', site.Select(PerformanceWords.Explain))));
                }
            }
            if (mode is PerformancePresentation.InlineHints or PerformancePresentation.Both)
            {
                PerformanceFinding primary = selected[0];
                LineSpan lineText = document.Text.Snapshot.GetLine(line.Key);
                hints.Add(new(lineText.End, PerformanceWords.Short(primary),
                    PadLeft: true, Kind: InlayHintKind.Performance, Data: new PerformanceHint(string.Join('\n', selected.Select(PerformanceWords.Explain)))));
            }
        }
        document.Decorations.SetPerformance(marks, hints);
    }

    private static int Priority(PerformanceCategory category) => category switch
    {
        PerformanceCategory.Allocation or PerformanceCategory.Reallocation or PerformanceCategory.IneffectiveMove => 0,
        PerformanceCategory.Copy or PerformanceCategory.Move or PerformanceCategory.Ownership or PerformanceCategory.Elision => 1,
        _ => 2,
    };

    private void Say(string words)
    {
        Status = words;
        Signal();
    }

    private void Signal() => Changed?.Invoke(this, EventArgs.Empty);
}

internal enum PerformanceScope { File, OpenFiles, Target, Module, Workspace }

internal sealed record PerformanceHint(string Details);

internal static class PerformanceWords
{
    internal static string Explain(PerformanceFinding finding) => $"{finding.Title} · {Certainty(finding)}\n{finding.Explanation}";

    internal static string Certainty(PerformanceFinding finding) => finding.Effect switch
    {
        PerformanceEffect.Conditional => "Conditional effect",
        PerformanceEffect.Potential => finding.Evidence == PerformanceEvidence.DeclaredLibraryModel ? "User-declared effect" : "Potential effect",
        PerformanceEffect.OptimizationOpportunity => "Optimization opportunity",
        PerformanceEffect.Unknown => "Storage behavior unknown",
        _ => finding.Evidence == PerformanceEvidence.LibraryContract ? "Library contract" : "Clang semantic evidence",
    };

    internal static string Short(PerformanceFinding finding) => finding.Category switch
    {
        PerformanceCategory.Allocation => finding.Effect == PerformanceEffect.ConfirmedOperation ? "allocation request" : "possible allocation",
        PerformanceCategory.Reallocation => finding.Id == "c.reallocate" ? "reallocation request" : "possible growth",
        PerformanceCategory.IneffectiveMove => "review move",
        PerformanceCategory.Move => "move",
        PerformanceCategory.Copy => "copy",
        PerformanceCategory.Elision => finding.Effect == PerformanceEffect.OptimizationOpportunity ? "NRVO candidate" : "direct construction",
        _ => finding.Title.ToLowerInvariant(),
    };
}
