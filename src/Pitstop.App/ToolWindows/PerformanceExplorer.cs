using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Modules.Performance;

namespace Pitstop.App.ToolWindows;

internal sealed class PerformanceExplorer : DockPanel
{
    private const int MostRows = 2_000;
    private static readonly string[] Scopes = ["Active file", "Open files", "Target", "Module", "Workspace"];
    private static readonly string[] Groups = ["File", "Function", "Target", "Module or partition", "Package", "Category", "Evidence"];
    private readonly TextBox search = SearchBox.Finding("Filter static findings");
    private readonly ComboBox scope = Picker("Scope", Scopes);
    private readonly ComboBox subject = Picker("Target or module", []);
    private readonly ComboBox category = Picker("Category", ["All categories", .. Enum.GetNames<PerformanceCategory>()]);
    private readonly ComboBox evidence = Picker("Evidence or certainty", ["All evidence", .. Enum.GetNames<PerformanceEffect>(), .. Enum.GetNames<PerformanceEvidence>()]);
    private readonly ComboBox grouping = Picker("Group by", Groups);
    private readonly Button analyze = new() { Content = "Analyze" };
    private readonly Button cancel = new() { Content = "Cancel Analysis", IsEnabled = false };
    private readonly Button source = new() { Content = "Go to Source", IsEnabled = false };
    private readonly Button declaration = new() { Content = "Go to Declaration", IsEnabled = false };
    private readonly ListBox list = new() { Name = "PerformanceFindings", Classes = { StyleClasses.Tree } };
    private readonly EmptyState empty = new();
    private readonly PaneSplit findings;
    private readonly ScrollViewer inspector;
    private readonly TextBlock summary = new() { Classes = { StyleClasses.Muted }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock detailTitle = new() { Classes = { StyleClasses.PaneTitle }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock detailContext = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock detailSignature = new() { Classes = { StyleClasses.Code }, TextWrapping = TextWrapping.Wrap };
    private PerformanceWorkspaceSession? session;
    private CancellationTokenSource? running;
    private string? focusedTarget;
    private string? progress;
    private bool binding;
    private bool updatingRows;

    internal PerformanceExplorer()
    {
        scope.SelectedIndex = 0;
        category.SelectedIndex = 0;
        evidence.SelectedIndex = 0;
        grouping.SelectedIndex = 0;
        subject.IsVisible = false;
        analyze.Classes.Add(StyleClasses.Primary);
        ToolFlow inputs = new() { Spacing = Gaps.Small, Children = { scope, subject, ToolFlow.Spring(), analyze, cancel } };
        ToolFlow filters = new() { Spacing = Gaps.Small, Children = { search, category, evidence, grouping } };
        ToolFlow.SetFills(search, new ToolLayout.Fills(150));
        StackPanel header = new() { Margin = new Thickness(Gaps.Normal, Gaps.Small), Spacing = Gaps.Small, Children = { inputs, filters, summary } };
        Children.Add(ToolBars.Top(header));
        ToolFlow actions = new() { Spacing = Gaps.Small, Children = { source, declaration } };
        inspector = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(Gaps.Normal), Spacing = Gaps.Small, Children = { detailTitle, detailContext, detail, detailSignature, actions },
        } };
        ReusedRows.Use(list, BuildRow);
        AutomationProperties.SetName(list, "Static C++ performance findings");
        findings = new PaneSplit(new Panel { Children = { list, empty } }, null, "3*,1,2*");
        Children.Add(findings);
        search.TextChanged += (_, _) => Display();
        category.SelectionChanged += (_, _) => Display();
        evidence.SelectionChanged += (_, _) => Display();
        grouping.SelectionChanged += (_, _) => Display();
        scope.SelectionChanged += (_, _) =>
        {
            if (!binding)
            {
                focusedTarget = null;
                LoadSubjects();
                Display();
            }
        };
        subject.SelectionChanged += (_, _) => Display();
        analyze.Click += (_, _) => IdeErrors.Observe(AnalyzeAsync());
        cancel.Click += (_, _) => running?.Cancel();
        list.SelectionChanged += (_, _) => { if (!updatingRows) { ShowDetail(); } };
        ListKeys.Act(list, new ListActs { Open = Navigate, Source = Navigate });
        ListKeys.Search(search, list, Navigate);
        source.Click += (_, _) => Navigate();
        declaration.Click += (_, _) =>
        {
            if (list.SelectedItem is Entry entry && entry.Finding.Declaration is { } location && session?.IsCurrent(entry.Snapshot) == true)
            {
                GoToDeclaration?.Invoke(location);
            }
        };
        Display();
    }

    internal Action<PerformanceSnapshot, PerformanceFinding>? GoToSource { get; set; }
    internal Action<PerformanceLocation>? GoToDeclaration { get; set; }

    internal void Bind(PerformanceWorkspaceSession? current)
    {
        if (!ReferenceEquals(session, current))
        {
            if (session is not null)
            {
                session.Changed -= OnSessionChanged;
            }
            running?.Cancel();
            session = current;
            if (session is not null)
            {
                session.Changed += OnSessionChanged;
            }
            progress = null;
            focusedTarget = null;
            scope.SelectedIndex = 0;
            LoadSubjects();
        }
        Display();
    }

    internal void SelectModule(string name, string? target)
    {
        binding = true;
        scope.SelectedIndex = (int)PerformanceScope.Module;
        focusedTarget = target;
        LoadSubjects(name);
        binding = false;
        Display();
    }

    private PerformanceScope Scope => (PerformanceScope)Math.Max(0, scope.SelectedIndex);

    private PerformanceRequest[] Requests() => session?.Requests(Scope, subject.SelectedItem as string,
        Scope == PerformanceScope.Target ? subject.SelectedItem as string : focusedTarget) ?? [];

    private async Task AnalyzeAsync()
    {
        if (session is not { IsReady: true } current || running is not null)
        {
            return;
        }
        PerformanceRequest[] requested = Requests();
        if (requested.Length == 0)
        {
            return;
        }
        using CancellationTokenSource stop = new();
        running = stop;
        int count = Math.Min(requested.Length, PerformanceWorkspaceSession.MostFiles);
        int finished = 0;
        foreach (PerformanceRequest request in requested.Take(count))
        {
            if (stop.IsCancellationRequested || current != session || !current.IsReady)
            {
                break;
            }
            progress = $"Analyzing {finished + 1} of {count} · {Path.GetFileName(request.Source)}";
            Display();
            PerformanceSnapshot? result = await current.AnalyzeAsync(request, force: true, stop.Token);
            if (result is not null)
            {
                finished++;
            }
        }
        running = null;
        progress = current != session ? null : stop.IsCancellationRequested ? $"Canceled after {finished} of {count} files"
            : requested.Length > count ? $"Analyzed up to {count} files. Choose a narrower scope to inspect more."
            : finished == 0 ? null : $"Analyzed {finished} of {count} files";
        Display();
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        LoadSubjects(subject.SelectedItem as string);
        Display();
    }

    private void LoadSubjects(string? choice = null)
    {
        subject.IsVisible = Scope is PerformanceScope.Target or PerformanceScope.Module;
        if (!subject.IsVisible)
        {
            return;
        }
        IEnumerable<string> values = (Scope == PerformanceScope.Target ? session?.TargetNames : session?.ModuleNames) ?? [];
        string[] choices = [.. values.Order(StringComparer.Ordinal)];
        if (subject.ItemsSource is not string[] previous || !choices.SequenceEqual(previous, StringComparer.Ordinal))
        {
            subject.ItemsSource = choices;
        }
        subject.SelectedItem = choice is not null && choices.Contains(choice, StringComparer.Ordinal) ? choice : choices.FirstOrDefault();
    }

    private void Display()
    {
        PerformanceRequest[] files = Requests();
        Dictionary<string, PerformanceRequest> wanted = files.ToDictionary(item => item.Source, PathNames.Comparer);
        string query = (search.Text ?? "").Trim();
        string? selectedCategory = category.SelectedIndex > 0 ? category.SelectedItem as string : null;
        string? selectedEvidence = evidence.SelectedIndex > 0 ? evidence.SelectedItem as string : null;
        PerformanceSnapshot[] snapshots = [.. (session?.Snapshots ?? []).Where(item => wanted.TryGetValue(item.Context.File, out PerformanceRequest? requested)
            && (requested.Target is null || requested.Target == item.Context.Target))];
        Entry[] entries = [.. snapshots.SelectMany(snapshot => snapshot.Findings
            .Where(finding => (selectedCategory is null || selectedCategory == finding.Category.ToString())
                && (selectedEvidence is null || selectedEvidence == finding.Evidence.ToString() || selectedEvidence == finding.Effect.ToString()))
            .Select(finding => new Entry(snapshot, finding, Group(snapshot, finding)))
            .Where(entry => query.Length == 0 || entry.Words.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(MostRows + 1)).Take(MostRows + 1).OrderBy(entry => entry.Group, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Finding.Range.Start)];
        Entry[] visible = entries.Take(MostRows).ToArray();
        if (list.ItemsSource is not Entry[] previous || !visible.SequenceEqual(previous))
        {
            Entry? selected = list.SelectedItem as Entry;
            updatingRows = true;
            list.ItemsSource = visible;
            list.SelectedItem = selected is null ? null : visible.FirstOrDefault(entry => entry == selected);
            updatingRows = false;
        }
        analyze.IsEnabled = running is null && files.Length != 0;
        cancel.IsEnabled = running is not null;
        cancel.IsVisible = running is not null;
        int unavailable = snapshots.Count(snapshot => snapshot.Status != PerformanceStatus.Ready);
        string result = entries.Length > MostRows ? $"First {Numbers.Said(MostRows)} matching static findings" : $"{Numbers.Said(entries.Length)} static findings";
        if (unavailable > 0)
        {
            result += $" · {Numbers.Said(unavailable)} incomplete or unavailable";
        }
        summary.Text = progress ?? (snapshots.Length == 0 ? session?.Status ?? "Open an evaluated C++ workspace"
            : snapshots is [var only] && only.Detail is { } reason ? $"{result} · {reason}" : result);
        empty.IsVisible = entries.Length == 0 && running is null;
        empty.Text = snapshots.Length > 0 ? "No findings match this view." : files.Length > 0 ? "Analyze to inspect this scope." : null;
        ShowDetail();
    }

    private string Group(PerformanceSnapshot snapshot, PerformanceFinding finding) => grouping.SelectedIndex switch
    {
        1 => finding.Function ?? "Outside a named function",
        2 => snapshot.Context.Target,
        3 => snapshot.Context.Module ?? "Module ownership unavailable",
        4 => snapshot.Context.Package ?? "Workspace sources",
        5 => finding.Category.ToString(),
        6 => PerformanceWords.Certainty(finding),
        _ => Path.GetFileName(snapshot.Context.File),
    };

    private void ShowDetail()
    {
        Entry? selected = list.SelectedItem as Entry;
        source.IsEnabled = selected is not null;
        declaration.IsEnabled = selected?.Finding.Declaration is not null;
        detailTitle.Text = selected?.Finding.Title;
        detail.Text = selected?.Finding.Explanation;
        detailSignature.Text = selected?.Finding.Signature;
        detailSignature.IsVisible = !string.IsNullOrEmpty(detailSignature.Text);
        detailContext.Text = selected is null ? null : $"{PerformanceWords.Certainty(selected.Finding)} · {selected.Context}";
        findings.Second = selected is null ? null : inspector;
    }

    private void Navigate()
    {
        if (list.SelectedItem is Entry entry && session?.IsCurrent(entry.Snapshot) == true)
        {
            GoToSource?.Invoke(entry.Snapshot, entry.Finding);
        }
    }

    private static Control BuildRow()
    {
        TextBlock title = new() { TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock context = new() { TextTrimming = TextTrimming.CharacterEllipsis, Classes = { StyleClasses.Muted, StyleClasses.Caption } };
        StackPanel row = new() { Spacing = Gaps.Hair, Children = { title, context } };
        return row.Showing<Entry>(entry =>
        {
            title.Text = entry.Finding.Title;
            context.Text = $"{entry.Place} · {PerformanceWords.Certainty(entry.Finding)}";
        });
    }

    private static ComboBox Picker(string name, string[] items)
    {
        ComboBox picker = new FormDropDown { ItemsSource = items };
        AutomationProperties.SetName(picker, name);
        return picker;
    }

    private sealed record Entry(PerformanceSnapshot Snapshot, PerformanceFinding Finding, string Group)
    {
        internal string Place => Path.GetFileName(Snapshot.Context.File) is { } file && file == Group ? Group : $"{Group} · {Path.GetFileName(Snapshot.Context.File)}";
        internal string Context => $"{Snapshot.Context.Target} · {Snapshot.Context.Configuration.Mode} · {Snapshot.Context.Configuration.Architecture} · {Snapshot.Context.Standard}"
            + (Snapshot.Context.Module is { } module ? $" · {module}" : "") + (Snapshot.Context.Package is { } package ? $" · {package} {Snapshot.Context.PackageVersion}" : "");
        internal string Words => $"{Finding.Title} {Finding.Explanation} {Finding.Type} {Finding.Function} {Group} {Context} {Path.GetFileName(Snapshot.Context.File)}";
    }
}
