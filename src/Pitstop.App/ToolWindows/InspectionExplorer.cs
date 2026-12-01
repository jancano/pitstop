using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Modules.Inspections;

namespace Pitstop.App.ToolWindows;

internal sealed class InspectionExplorer : DockPanel
{
    private const int DisplayLimit = 2000;
    private readonly ComboBox scope = Picker("Analysis scope", ["Current file", "Open files", "Directory", "Named module", "Target", "Workspace"]);
    private readonly ComboBox subject = Picker("Target or module", []);
    private readonly TextBox directory = new() { PlaceholderText = "Workspace-relative directory", MinWidth = 170 };
    private readonly TextBox search = SearchBox.Finding("Filter findings");
    private readonly ComboBox provider = Picker("Provider", ["All providers", .. Enum.GetNames<InspectionProvider>()]);
    private readonly ComboBox severity = Picker("Severity", ["All severities", .. Enum.GetNames<InspectionSeverity>().Skip(1)]);
    private readonly ComboBox group = Picker("Group by", ["File", "Target", "Module", "Rule", "Severity"]);
    private readonly ListBox list = new() { Name = "CodeAnalysisFindings", Classes = { StyleClasses.Tree } };
    private readonly TextBlock progress = MutedText.Caption("");
    private readonly TextBlock heading = new() { Classes = { StyleClasses.Strong }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock origin = MutedText.Caption("");
    private readonly Button analyze = new() { Name = "AnalyzeCppScope", Content = "Analyze" };
    private readonly Button cancel = new() { Content = "Cancel", IsVisible = false };
    private readonly Button review = new() { Name = "ReviewCppInspection", Content = "Review Fix", IsEnabled = false };
    private readonly Button cleanup = new() { Name = "ReviewCppCleanup", Content = "Review Cleanup" };
    private InspectionWorkspaceSession? session;
    private CancellationTokenSource? running;
    private string? coverage;

    internal InspectionExplorer()
    {
        analyze.Classes.Add(StyleClasses.Primary);
        Button settings = ToolButtons.Of(IconKeys.Settings, "Inspection Settings", () => Configure?.Invoke());
        ToolFlow inputs = new() { Spacing = Gaps.Small, Children = { scope, subject, directory, analyze, cancel, search, provider, severity, group, settings } };
        ToolFlow.SetFills(search, new ToolLayout.Fills(150));
        Children.Add(ToolBars.Top(new StackPanel
        {
            Margin = new Thickness(Gaps.Normal, Gaps.Small), Spacing = Gaps.Small, Children = { inputs, progress },
        }));
        AutomationProperties.SetName(list, "Code analysis findings");
        ReusedRows.Use(list, () =>
        {
            RowIcon icon = new();
            TextBlock title = new() { TextTrimming = TextTrimming.CharacterEllipsis };
            TextBlock file = MutedText.Caption("");
            StackPanel words = new() { Spacing = Gaps.Hair, Children = { title, file } };
            DockPanel.SetDock(icon, Dock.Left);
            icon.Margin = new Thickness(0, 0, Gaps.Normal, 0);
            return new DockPanel { Children = { icon, words } }.Showing<Row>(row =>
            {
                title.Text = InspectionPresentation.Title(row.Finding);
                file.Text = group.SelectedIndex <= 0 ? row.Location : $"{row.Group} · {row.Location}";
                icon.DataKey = row.Finding.Severity == InspectionSeverity.Error ? IconKeys.Error : row.Finding.Severity == InspectionSeverity.Warning ? IconKeys.Problems : IconKeys.Info;
                icon.ForegroundKey = row.Finding.Severity == InspectionSeverity.Error ? TokenKeys.Error : row.Finding.Severity == InspectionSeverity.Warning ? TokenKeys.Warning : TokenKeys.TextMuted;
            });
        });
        Children.Add(new PaneSplit(list, new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(Gaps.Normal), Spacing = Gaps.Small,
                Children = { heading, detail, origin, new ToolFlow { Spacing = Gaps.Small, Children = { review, cleanup } } },
            },
        }, "3*,1,2*"));
        scope.SelectionChanged += (_, _) => Subjects();
        search.TextChanged += (_, _) => Draw();
        provider.SelectionChanged += (_, _) => Draw();
        severity.SelectionChanged += (_, _) => Draw();
        group.SelectionChanged += (_, _) => Draw();
        list.SelectionChanged += (_, _) => Describe();
        analyze.Click += (_, _) => IdeErrors.Observe(AnalyzeAsync());
        cancel.Click += (_, _) => running?.Cancel();
        review.Click += (_, _) =>
        {
            if (list.SelectedItem is Row row)
            {
                Review?.Invoke(row.Snapshot, row.Finding);
            }
        };
        cleanup.Click += (_, _) =>
        {
            if (session is not { } current)
            {
                return;
            }
            HashSet<(string File, string? Target)> eligible = [.. Candidates(current).Select(item => (item.File, item.Target))];
            Cleanup?.Invoke([.. current.Snapshots.Where(snapshot => eligible.Contains((snapshot.Context.File, snapshot.Context.Target)))], eligible.Count);
        };
        ListKeys.Act(list, new ListActs { Open = Navigate, Source = Navigate });
        ListKeys.Search(search, list, Navigate);
        Subjects();
        Draw();
    }

    internal Action? Configure { get; init; }
    internal Action<InspectionSnapshot, InspectionFinding>? GoTo { get; init; }
    internal Action<InspectionSnapshot, InspectionFinding>? Review { get; init; }
    internal Action<IReadOnlyList<InspectionSnapshot>, int>? Cleanup { get; init; }

    internal void Bind(InspectionWorkspaceSession? value)
    {
        if (ReferenceEquals(session, value))
        {
            return;
        }
        if (session is not null)
        {
            session.Changed -= OnChanged;
        }
        running?.Cancel();
        session = value;
        coverage = null;
        if (session is not null)
        {
            session.Changed += OnChanged;
        }
        Subjects();
        Draw();
    }

    private InspectionScope Scope => (InspectionScope)Math.Max(0, scope.SelectedIndex);

    private void OnChanged(object? sender, EventArgs e)
    {
        if (running is null)
        {
            if (session?.Snapshots.Any() != true)
            {
                coverage = null;
            }
            Subjects();
        }
        Draw();
    }

    private void Subjects()
    {
        subject.IsVisible = Scope is InspectionScope.Module or InspectionScope.Target;
        directory.IsVisible = Scope == InspectionScope.Directory;
        if (subject.IsVisible)
        {
            string? previous = subject.SelectedItem as string;
            string[] items = [.. (Scope == InspectionScope.Module ? session?.Modules : session?.Targets) ?? []];
            subject.ItemsSource = items;
            subject.SelectedIndex = Math.Max(0, Array.IndexOf(items, previous));
        }
    }

    internal async Task AnalyzeAsync()
    {
        if (session is not { IsReady: true } current || running is not null)
        {
            return;
        }
        (string File, string? Target, string? Output)[] candidates = [.. Candidates(current)];
        if (candidates.Length == 0)
        {
            coverage = current.ConfigurationProblem ?? "No eligible C++ translation units in this scope.";
            Draw();
            return;
        }
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(current.GenerationStopping);
        running = stop;
        int ready = 0;
        int limited = 0;
        int failed = 0;
        int skipped = 0;
        int findings = 0;
        try
        {
            foreach ((string file, string? target, string? output) in candidates)
            {
                if (stop.IsCancellationRequested || !current.IsReady)
                {
                    break;
                }
                coverage = $"Analyzing {Path.GetFileName(file)} · {Counts()}";
                Draw();
                InspectionSnapshot? result = await current.AnalyzeAsync(file, target, output, stop.Token);
                if (result is null && stop.IsCancellationRequested)
                {
                    break;
                }
                switch (result?.Status)
                {
                    case InspectionStatus.Ready: ready++; break;
                    case InspectionStatus.Failed: failed++; break;
                    case InspectionStatus.Limited or InspectionStatus.Partial: limited++; break;
                    default: skipped++; break;
                }
                findings += result?.Findings.Length ?? 0;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            running = null;
            if (ReferenceEquals(current, session))
            {
                coverage = $"{(stop.IsCancellationRequested ? "Canceled · " : "")}{Counts()} · {Plural.Of(findings, "finding")}";
            }
            Draw();
        }

        string Counts()
        {
            List<string> counts = [$"{ready} of {candidates.Length} analyzed"];
            if (limited > 0)
            {
                counts.Add($"{limited} limited");
            }
            if (failed > 0)
            {
                counts.Add($"{failed} failed");
            }
            if (skipped > 0)
            {
                counts.Add($"{skipped} skipped or unavailable");
            }
            int pending = candidates.Length - ready - limited - failed - skipped;
            if (pending > 0 && stop.IsCancellationRequested)
            {
                counts.Add($"{pending} pending");
            }
            return string.Join(" · ", counts);
        }
    }

    private IEnumerable<(string File, string? Target, string? Output)> Candidates(InspectionWorkspaceSession current)
    {
        string? selected = subject.SelectedItem as string;
        if (Scope == InspectionScope.Directory && current.Root is { } root)
        {
            try
            {
                selected = Path.GetFullPath(directory.Text?.Trim() is { Length: > 0 } path ? path : ".", root);
            }
            catch (ArgumentException)
            {
                return [];
            }
            if (!PathNames.Same(selected, root) && !PathNames.Within(selected, root))
            {
                return [];
            }
        }
        return current.Scope(Scope, selected);
    }

    private void Draw()
    {
        analyze.IsEnabled = running is null && session is { IsReady: true, ConfigurationProblem: null };
        cancel.IsVisible = running is not null;
        progress.Text = coverage ?? session?.Status ?? "Open a trusted C++ workspace.";
        string query = search.Text?.Trim() ?? "";
        Row? previous = list.SelectedItem as Row;
        InspectionWorkspaceSession? current = session;
        Row[] rows = current is null ? [] : [.. current.Snapshots
            .SelectMany(snapshot => current.Findings(snapshot).Select(finding => new Row(snapshot, finding, Group(snapshot, finding),
                current.Root is { } root ? Path.GetRelativePath(root, snapshot.Context.File) : Path.GetFileName(snapshot.Context.File))))
            .Where(row => (provider.SelectedIndex <= 0 || row.Finding.Provider.ToString() == provider.SelectedItem as string)
                && (severity.SelectedIndex <= 0 || row.Finding.Severity.ToString() == severity.SelectedItem as string)
                && (query.Length == 0 || $"{row.Snapshot.Context.File} {InspectionPresentation.Title(row.Finding)} {row.Finding.RuleId} {row.Finding.Message}"
                    .Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(row => row.Group, StringComparer.Ordinal).ThenBy(row => row.Snapshot.Context.File, StringComparer.Ordinal)
            .ThenBy(row => row.Finding.Range.Start).Take(DisplayLimit + 1)];
        if (rows.Length > DisplayLimit)
        {
            progress.Text += $" · Showing the first {DisplayLimit} matching findings";
        }
        list.ItemsSource = rows.Take(DisplayLimit).ToArray();
        list.SelectedItem = rows.FirstOrDefault(row => row == previous);
        Describe();
    }

    private string Group(InspectionSnapshot snapshot, InspectionFinding finding) => group.SelectedIndex switch
    {
        1 => snapshot.Context.Target ?? "Unknown target",
        2 => snapshot.Context.Module ?? "Ordinary translation unit",
        3 => finding.RuleId,
        4 => finding.Severity.ToString(),
        _ => Path.GetFileName(snapshot.Context.File),
    };

    private void Describe()
    {
        Row? row = list.SelectedItem as Row;
        heading.Text = row is null ? "Select a finding" : InspectionPresentation.Title(row.Finding);
        detail.Text = row is null ? null : InspectionPresentation.Explanation(row.Finding);
        detail.IsVisible = !string.IsNullOrEmpty(detail.Text);
        origin.Text = row is null ? null : $"{InspectionPresentation.Provider(row.Finding.Provider)} · {row.Finding.RuleId}";
        origin.IsVisible = row is not null;
        review.IsEnabled = row is { Finding: { } finding } && (!finding.Fix.IsEmpty || !finding.WorkspaceFix.IsEmpty);
        cleanup.IsEnabled = running is null && session?.Snapshots.Any(snapshot => snapshot.Status == InspectionStatus.Ready) == true;
    }

    private void Navigate()
    {
        if (list.SelectedItem is Row row)
        {
            GoTo?.Invoke(row.Snapshot, row.Finding);
        }
    }

    private static ComboBox Picker(string label, string[] choices)
    {
        ComboBox input = new() { ItemsSource = choices, SelectedIndex = choices.Length == 0 ? -1 : 0 };
        AutomationProperties.SetName(input, label);
        return input;
    }

    private sealed record Row(InspectionSnapshot Snapshot, InspectionFinding Finding, string Group, string Location);
}
