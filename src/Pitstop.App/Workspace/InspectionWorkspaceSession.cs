using System.Collections.Immutable;
using System.Text.Json;
using Pitstop.App.Editors;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Modules;
using Pitstop.Modules.Inspections;
using Pitstop.Modules.Performance;
using Pitstop.Text;
using Pitstop.ProjectSystem;

namespace Pitstop.App.Workspace;

public enum InspectionScope { File, OpenFiles, Directory, Module, Target, Workspace }

/// <summary>The editor, analysis tool window and MCP use the same generation of inspections in a trusted workspace.</summary>
public sealed class InspectionWorkspaceSession
{
    public const int SourceLimit = 512 * 1024;
    private const int StoredUnits = 512;
    private readonly INativeWorkspaceSession native;
    private readonly CppLanguageService cpp;
    private readonly ModuleWorkspaceSession modules;
    private readonly PerformanceWorkspaceSession performance;
    private readonly EditorArea editors;
    private readonly string state;
    private readonly ModuleSemanticAnalyzer analyzer = new();
    private readonly Dictionary<(string File, string? Target), InspectionSnapshot> snapshots = [];
    private readonly Dictionary<(string File, string? Target), Task<InspectionSnapshot?>> activeWork = [];
    private readonly Dictionary<OpenDocument, EventHandler<DocumentChangedEventArgs>> open = [];
    private readonly HashSet<Task<InspectionSnapshot?>> workers = [];
    private readonly Debounce automatic;
    private CancellationTokenSource generation = new();
    private INativeWorkspace? workspace;
    private ModuleSemantics? semantics;
    private InspectionPreferences preferences = new();
    private InspectionPreferences? project;
    private OpenDocument? active;
    private string? activeTarget;
    private bool auto;
    private bool closed;

    internal InspectionWorkspaceSession(INativeWorkspaceSession native, CppLanguageService cpp, ModuleWorkspaceSession modules,
        PerformanceWorkspaceSession performance, EditorArea editors, string state)
    {
        this.native = native;
        this.cpp = cpp;
        this.modules = modules;
        this.performance = performance;
        this.editors = editors;
        this.state = state;
        automatic = new(TimeSpan.FromMilliseconds(1150), InspectActiveAsync);
        native.Changed += OnWorkspaceChanged;
        cpp.Changed += OnContextChanged;
        modules.Changed += OnModulesChanged;
        performance.Changed += OnPerformanceChanged;
    }

    internal Func<string?>? ConfiguredLlvm { get; init; }
    public bool IsReady => !closed && workspace is { } current && WorkspaceTrust.Trusts(current.Root);
    public IEnumerable<InspectionSnapshot> Snapshots => IsReady ? snapshots.Values : [];
    public ImmutableArray<EffectiveInspection> Effective => InspectionCatalog.Resolve(preferences, project);
    internal InspectionPreferences? ProjectPreferences => project;
    public string? ConfigurationProblem { get; private set; }
    public string Status { get; private set; } = "Waiting for a trusted, evaluated C++ workspace";
    public event EventHandler? Changed;
    internal CancellationToken GenerationStopping => generation.Token;
    internal string? Root => workspace?.Root;
    internal IEnumerable<string> Targets => workspace?.Targets.Select(target => target.Name) ?? [];
    internal IEnumerable<string> Modules => semantics?.Units.Select(unit => unit.ModuleName).OfType<string>().Distinct(StringComparer.Ordinal) ?? [];

    internal void SetPreferences(InspectionPreferences value, bool onEdit)
    {
        if (preferences == value && auto == onEdit)
        {
            return;
        }
        preferences = value;
        auto = onEdit;
        Invalidate("Inspection settings changed");
    }

    internal void Attach(OpenDocument document)
    {
        if (!document.HoldsText || !IsCppInput(document.Path) || !open.TryAdd(document, (_, _) => Invalidate("An open source changed")))
        {
            return;
        }
        document.Text.Changed += open[document];
        document.PropertyChanged += OnDocumentChanged;
    }

    internal void Detach(OpenDocument document)
    {
        if (open.Remove(document, out EventHandler<DocumentChangedEventArgs>? changed))
        {
            document.Text.Changed -= changed;
            document.PropertyChanged -= OnDocumentChanged;
            document.Decorations.SetInspections([]);
            Invalidate("An open source closed");
        }
        if (active == document)
        {
            Show(null);
        }
    }

    internal void Show(OpenDocument? document)
    {
        active = document;
        activeTarget = document is null ? null : TargetFor(document.Path);
        Queue();
    }

    internal void FilesChanged(FolderChanges changes)
    {
        if (workspace is { } current && (changes.Lost || changes.Paths.Any(path =>
            PathNames.Same(path, ProjectFile(current.Root)) || IsCppInput(path) || Path.GetExtension(path).ToLowerInvariant() is ".pcm" or ".ifc")))
        {
            ReadProject(current.Root);
            Invalidate("Source or dependency inputs changed");
        }
    }

    internal IEnumerable<(string File, string? Target, string? Output)> Scope(InspectionScope scope, string? subject = null)
    {
        if (!IsReady || workspace is not { } current)
        {
            return [];
        }
        IEnumerable<(string File, string? Target, string? Output)> candidates = scope switch
        {
            InspectionScope.File => (subject ?? active?.Path) is { } file ? [(file, TargetFor(file), null)] : [],
            InspectionScope.OpenFiles => open.Keys.Select(file => (file.Path, TargetFor(file.Path), (string?)null)),
            InspectionScope.Module => semantics?.Units.Where(unit => unit.ModuleName == subject || subject is not null
                && unit.ModuleName?.StartsWith(subject + ":", StringComparison.Ordinal) == true)
                .Select(unit => (unit.Unit.Source, (string?)unit.Unit.Context.Target, (string?)unit.Unit.Output)) ?? [],
            _ => current.Targets.Where(target => scope != InspectionScope.Target || target.Name == subject)
                .SelectMany(target => target.SourceFiles.Where(file => scope != InspectionScope.Directory
                    || subject is not null && PathNames.Within(file, subject)).Select(file => (file, (string?)target.Name, (string?)null))),
        };
        return candidates.Where(item => IsCpp(item.File) && MayEdit(item.File))
            .DistinctBy(item => (item.File, item.Target)).OrderBy(item => !PathNames.Same(item.File, active?.Path ?? ""))
            .ThenBy(item => !open.Keys.Any(file => PathNames.Same(file.Path, item.File)));
    }

    internal string? TargetFor(string file) => cpp.TargetFor(file) ?? (workspace?.Targets
        .Where(target => target.SourceFiles.Contains(file, PathNames.Comparer)).Select(target => target.Name).Distinct().Take(2).ToArray()
        is [string only] ? only : null);

    internal bool MayEdit(string file) => workspace is { } current && PathNames.Within(file, current.Root)
        && PathNames.Same(PathNames.Canonical(file), file)
        && (current.BuildDirectory is null || !PathNames.Within(file, current.BuildDirectory))
        && !PathNames.Within(file, Path.Combine(current.Root, ".xmake"))
        && !ReadOnlyFiles.Holds(file)
        && !current.Targets.Any(target => target.IsGeneratedSource(file))
        && current.Targets.Any(target => target.SourceFiles.Contains(file, PathNames.Comparer));

    internal bool MayEditFixDestination(string file, string? target) => MayEdit(file) || (workspace is { } current
        && current.Targets is [var owner] && owner.Name == target && owner.HeaderFiles.Contains(file, PathNames.Comparer)
        && !owner.IsGeneratedSource(file) && PathNames.Within(file, current.Root) && PathNames.Same(PathNames.Canonical(file), file)
        && (current.BuildDirectory is null || !PathNames.Within(file, current.BuildDirectory))
        && !PathNames.Within(file, Path.Combine(current.Root, ".xmake")) && !ReadOnlyFiles.Holds(file));

    internal InspectionSnapshot? For(OpenDocument document) => IsReady
        && snapshots.GetValueOrDefault((document.Path, TargetFor(document.Path))) is { } snapshot
        && snapshot.DocumentVersion == document.Text.Version ? snapshot : null;

    internal bool IsCurrent(InspectionSnapshot snapshot) => IsReady
        && ReferenceEquals(snapshots.GetValueOrDefault((snapshot.Context.File, snapshot.Context.Target)), snapshot);

    internal async Task<InspectionSnapshot?> AnalyzeAsync(string file, string? target, string? output, CancellationToken cancel)
    {
        if (!IsReady || workspace is not { } current || !MayEdit(file) || ConfigurationProblem is not null)
        {
            return null;
        }
        (string File, string? Target) key = (file, target);
        if (activeWork.TryGetValue(key, out Task<InspectionSnapshot?>? existing))
        {
            return await existing.WaitAsync(cancel);
        }
        Task<InspectionSnapshot?> work = InspectOneAsync();
        activeWork[key] = work;
        workers.Add(work);
        try
        {
            return await work;
        }
        finally
        {
            workers.Remove(work);
            if (activeWork.GetValueOrDefault(key) == work)
            {
                activeWork.Remove(key);
            }
        }

        async Task<InspectionSnapshot?> InspectOneAsync()
        {
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancel, generation.Token);
            OpenDocument? document = editors.Find(file);
            TextSnapshot? text = document is { HoldsText: true } ? document.Text.Snapshot : null;
            int? version = document?.Text.Version;
            if (text?.Length > SourceLimit)
            {
                return null;
            }
            InspectionRequest request = new(file, target, output, text?.ToString(), version, ConfiguredLlvm?.Invoke());
            if (document is not null && current.Targets is [var owner] && owner.Name == target)
            {
                request = request with { HeaderBuffers = [.. owner.HeaderFiles.Distinct(PathNames.Comparer)
                    .Where(header => !PathNames.Same(file, header) && MayEditFixDestination(header, target))
                    .Select(editors.Find).OfType<OpenDocument>()
                    .Where(header => header.HoldsText && !header.IsReadOnly && header.Text.Snapshot.Length <= SourceLimit)
                    .Take(5).Select(header => new InspectionBuffer(header.Path, header.Text.Snapshot.ToString(), header.Text.Version))] };
            }
            ImmutableArray<EffectiveInspection> rules = Effective;
            try
            {
                InspectionSnapshot result = await BackgroundWork.Run(() => analyzer.InspectAsync(current, request, state, rules, stop.Token), stop.Token);
                if (stop.IsCancellationRequested || !IsReady || !ReferenceEquals(workspace, current)
                    || document is not null && (editors.Find(file) != document || document.Text.Version != version))
                {
                    return null;
                }
                result = WithModuleEvidence(result with { Findings = [.. result.Findings.Where(finding =>
                    finding.WorkspaceFix.All(item => editors.Find(item.Path) is { IsReadOnly: false, HoldsText: true } affected
                        && affected.Text.Version == item.Version && ModuleSemanticAnalyzer.Digest(affected.Text.Snapshot.ToString()) == item.Digest))] });
                if (snapshots.Count == StoredUnits && !snapshots.ContainsKey(key))
                {
                    snapshots.Remove(snapshots.Keys.First());
                }
                snapshots[key] = result;
                if (document is not null)
                {
                    Decorate(document);
                }
                Say(result.Detail ?? "C++ analysis is ready");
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
        }
    }

    public IEnumerable<InspectionFinding> Findings(InspectionSnapshot snapshot)
    {
        Dictionary<string, EffectiveInspection> rules = Effective.ToDictionary(item => item.Rule.Id, StringComparer.Ordinal);
        IEnumerable<InspectionFinding> existing = performance.Snapshots
            .Where(item => PathNames.Same(item.Context.File, snapshot.Context.File) && item.Context.Target == (snapshot.Context.Target ?? "")
                && item.SourceDigest == snapshot.SourceDigest && item.Context.Configuration == snapshot.Context.Configuration)
            .SelectMany(item => item.Findings).Select(item => new InspectionFinding(InspectionCatalog.PerformanceId(item.Category),
                InspectionProvider.PerformanceInsights, $"{item.Evidence} · {item.Effect}", InspectionSeverity.Hint, item.Title, item.Explanation, item.Range, []));
        return snapshot.Findings.Concat(existing).Where(item => rules.TryGetValue(item.RuleId, out EffectiveInspection? rule)
            && rule is { Enabled: true, Severity: not InspectionSeverity.Off })
            .Select(item => item with { Severity = rules[item.RuleId].Severity })
            .DistinctBy(item => (item.RuleId, item.Range.Start, item.Range.Length));
    }

    private InspectionSnapshot WithModuleEvidence(InspectionSnapshot result)
    {
        ModuleUnitSemantics? unit = semantics?.Units.FirstOrDefault(entry => PathNames.Same(entry.Unit.Source, result.Context.File)
            && entry.Unit.Context.Target == result.Context.Target && entry.SourceDigest == result.SourceDigest);
        if (unit is null)
        {
            return result;
        }
        result = result with { Context = result.Context with { Module = unit.ModuleName } };
        string? text = editors.Find(result.Context.File)?.Text.Snapshot.ToString();
        if (text is null || result.Status != InspectionStatus.Ready)
        {
            return result;
        }
        InspectionRule rule = InspectionCatalog.Find("pitstop.modules.duplicate-import")!;
        return result with { Findings = [.. result.Findings, .. ModuleImportOrganization.DuplicateImports(semantics!, unit.Unit, text)
            .Select(range => new InspectionFinding(rule.Id, rule.Provider, "Preprocessed import and compiler provider binding", rule.Severity,
                rule.Title, "An earlier import in this block resolves to the same named module.", range, [new(range, "")]))] };
    }

    private static bool IsCpp(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".cpp" or ".cc" or ".cxx" or ".c++" or ".cppm" or ".ixx" or ".mpp" or ".cxxm" or ".ccm";

    private static bool IsCppInput(string path) => IsCpp(path)
        || Path.GetExtension(path).ToLowerInvariant() is ".c" or ".h" or ".hpp" or ".hh" or ".hxx" or ".inc" or ".inl";

    private static string ProjectFile(string root) => Path.Combine(root, ".pitstop", "inspections.json");

    private void ReadProject(string root)
    {
        string path = ProjectFile(root);
        project = null;
        ConfigurationProblem = null;
        if (!File.Exists(path))
        {
            return;
        }
        try
        {
            if (!PathNames.Within(PathNames.Canonical(path), root) || new FileInfo(path).Length > 32 * 1024)
            {
                throw new IOException("Expected a bounded workspace profile.");
            }
            project = InspectionCatalog.Parse(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ConfigurationProblem = "Check the schema, rules and size of .pitstop/inspections.json.";
        }
    }

    private void OnWorkspaceChanged(object? sender, EventArgs e)
    {
        INativeWorkspace? next = !native.IsEvaluating && native.Problem is null && native.Snapshot is { } candidate
            && WorkspaceTrust.Trusts(candidate.Root) ? candidate : null;
        if (ReferenceEquals(workspace, next))
        {
            return;
        }
        workspace = next;
        project = null;
        ConfigurationProblem = null;
        if (next is not null)
        {
            ReadProject(next.Root);
        }
        Invalidate(next is null ? "Waiting for a trusted, evaluated C++ workspace" : "Ready to analyze C++ code");
    }

    private void OnContextChanged(object? sender, EventArgs e)
    {
        string? target = active is null ? null : TargetFor(active.Path);
        if (target != activeTarget)
        {
            activeTarget = target;
            Invalidate("The editor analysis context changed");
        }
    }

    private void OnModulesChanged(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(semantics, modules.Semantics))
        {
            bool hadEvidence = semantics is not null;
            semantics = modules.Semantics;
            if (hadEvidence)
            {
                Invalidate("Module evidence changed");
            }
            else
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void OnPerformanceChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    private void Invalidate(string words)
    {
        generation.Cancel();
        generation.Dispose();
        generation = new();
        activeWork.Clear();
        snapshots.Clear();
        foreach (OpenDocument file in open.Keys)
        {
            file.Decorations.SetInspections([]);
        }
        Say(words);
        Queue();
    }

    private void Say(string words)
    {
        Status = ConfigurationProblem ?? words;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Queue()
    {
        automatic.Stop();
        if (auto && IsReady && active is { HoldsText: true } document && IsCpp(document.Path))
        {
            automatic.Restart();
        }
    }

    private async Task InspectActiveAsync()
    {
        if (active is { } file)
        {
            await AnalyzeAsync(file.Path, TargetFor(file.Path), null, CancellationToken.None);
        }
    }

    private void Decorate(OpenDocument document)
    {
        InspectionSnapshot? snapshot = For(document);
        document.Decorations.SetInspections(snapshot is null ? [] : [.. Findings(snapshot)
            .Where(item => item.Provider != InspectionProvider.PerformanceInsights && item.Range.End <= document.Text.Snapshot.Length
                && !document.Markers.Any(marker => marker.Code == item.RuleId && marker.Range.Start <= item.Range.Start && marker.Range.End >= item.Range.Start))
            .Select(item => new Marker(new(item.Range.Start, item.Range.Length), item.Severity switch
            {
                InspectionSeverity.Error => MarkerKind.Error,
                InspectionSeverity.Warning => MarkerKind.Warning,
                _ => MarkerKind.Info,
            }, InspectionPresentation.HoverText(item))
            { Code = item.RuleId })]);
    }

    private void OnDocumentChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OpenDocument.Markers) && sender is OpenDocument document)
        {
            Decorate(document);
        }
    }

    internal async Task CloseAsync()
    {
        closed = true;
        automatic.Stop();
        native.Changed -= OnWorkspaceChanged;
        cpp.Changed -= OnContextChanged;
        modules.Changed -= OnModulesChanged;
        performance.Changed -= OnPerformanceChanged;
        generation.Cancel();
        generation.Dispose();
        foreach ((OpenDocument document, EventHandler<DocumentChangedEventArgs> changed) in open)
        {
            document.Text.Changed -= changed;
            document.PropertyChanged -= OnDocumentChanged;
            document.Decorations.SetInspections([]);
        }
        open.Clear();
        await ((Task)Task.WhenAll(workers.ToArray())).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
