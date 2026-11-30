using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Pitstop.App.Run;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Text;
using Pitstop.Xmake;

namespace Pitstop.App.ToolWindows;

public sealed partial class OutputView
{
    private const int MaxDiagnosticLine = 4096;

    private BuildDiagnosticLog? buildLog;
    private BuildDiagnosticBar? diagnosticBar;
    private TextDocument? diagnosticDocument;
    private ConsoleColours? diagnosticColours;
    private readonly List<int> diagnosticOffsets = [];
    private readonly Dictionary<Problem, string> problemHeaders = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Problem?> headerProblems = new(StringComparer.Ordinal);
    private long? selectedDiagnostic;
    private string? diagnosticLinkWaiting;

    private bool HasBuildFilter => diagnosticBar is { Filtering: true };
    private bool ShowsBuildFailure => !HasBuildFilter || diagnosticBar!.Errors.IsChecked == true;

    internal event EventHandler<Problem>? DiagnosticChosen;

    internal Problem? SelectedProblem =>
        selectedDiagnostic is long offset && DiagnosticHeader(offset) is { } header && headerProblems.TryGetValue(header, out Problem? problem)
            ? problem : null;

    /// <summary>Pairs a reported problem with the compiler line that produced it in this build.</summary>
    internal void AssociateProblem(Problem problem, string line)
    {
        if (problem.Severity == ProblemSeverity.Message)
        {
            return;
        }
        string header = line.Trim();
        problemHeaders[problem] = header;
        if (!headerProblems.TryAdd(header, problem) && !ReferenceEquals(headerProblems[header], problem))
        {
            headerProblems[header] = null;
        }
    }

    /// <summary>Highlights a problem's console line while leaving keyboard focus with the caller.</summary>
    internal void RevealProblem(Problem problem)
    {
        if (!problemHeaders.TryGetValue(problem, out string? header) || !ReferenceEquals(headerProblems[header], problem)
            || ReferenceEquals(SelectedProblem, problem))
        {
            return;
        }
        foreach (BuildDiagnostic diagnostic in buildLog!.Entries)
        {
            if (diagnostic.Kind != problem.Severity || DiagnosticHeader(diagnostic.Start) != header)
            {
                continue;
            }
            selectedDiagnostic = diagnostic.Start;
            diagnosticLinkWaiting = null;
            BuildDiagnosticBar bar = diagnosticBar!;
            if (!bar.Shows(diagnostic.Kind))
            {
                (diagnostic.Kind == ProblemSeverity.Error ? bar.Errors : bar.Warnings).IsChecked = true;
                ChangeBuildFilter(focus: false);
            }
            else
            {
                RevealBuildDiagnostic();
                UpdateDiagnosticPosition();
            }
            return;
        }
    }

    private string? DiagnosticHeader(long offset)
    {
        TextSnapshot text = Document.Snapshot;
        int start = buildLog!.OffsetOf(offset);
        if ((uint)start >= (uint)text.Length)
        {
            return null;
        }
        LineSpan line = text.GetLine(text.GetLineFromOffset(start));
        return text.GetText(line.Start, line.Length).Trim();
    }

    private void MakeBuildDiagnosticsBar()
    {
        buildLog = new();
        BuildDiagnosticBar bar = diagnosticBar = new(this);
        Children.Add(ToolBars.Top(bar.Tools));
        body.Children.Add(bar.Empty);
        AddHandler(KeyDownEvent, OnBuildDiagnosticKey, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => diagnosticLinkWaiting = null, RoutingStrategies.Tunnel);
        Links.Changed += (_, _) => OpenWaitingDiagnostic();
    }

    private void UpdateBuildDiagnostics(int trimmed = 0, bool reset = false)
    {
        if (buildLog is not { } log || diagnosticBar is not { } bar)
        {
            return;
        }
        if (reset)
        {
            log.Reset();
            problemHeaders.Clear();
            headerProblems.Clear();
            selectedDiagnostic = null;
            diagnosticLinkWaiting = null;
        }
        if (log.Read(Document.Snapshot, trimmed, Links.NativeBuildRoot is not null, complete: !running) || reset)
        {
            bar.Counts(log.Errors, log.Warnings);
            if (HasBuildFilter)
            {
                ProjectBuildDiagnostics();
            }
            UpdateDiagnosticPosition();
        }
    }

    private void ChangeBuildFilter(bool focus = true)
    {
        BuildDiagnosticBar bar = diagnosticBar!;
        bar.All.IsChecked = !bar.Filtering;
        diagnosticLinkWaiting = null;
        if (buildFailure is not null)
        {
            buildFailure.IsVisible = ShowsBuildFailure;
        }
        if (bar.Filtering)
        {
            ProjectBuildDiagnostics();
        }
        else
        {
            bar.Empty.IsVisible = false;
            diagnosticOffsets.Clear();
            ShowBuildDocument(Document, colours);
            diagnosticDocument?.Clear();
        }
        ShowEmpty();
        UpdateDiagnosticPosition();
        RevealBuildDiagnostic();
        if (focus)
        {
            Editor.Focus();
        }
    }

    private void ProjectBuildDiagnostics()
    {
        BuildDiagnosticBar bar = diagnosticBar!;
        TextDocument target = diagnosticDocument ??= new TextDocument();
        BuildDiagnosticLog log = buildLog!;
        TextSnapshot snapshot = Document.Snapshot;
        StringBuilder projection = new();
        diagnosticOffsets.Clear();
        foreach (BuildDiagnostic entry in log.Entries)
        {
            if (!bar.Shows(entry.Kind))
            {
                continue;
            }
            diagnosticOffsets.Add(projection.Length);
            projection.Append(snapshot.GetText(log.OffsetOf(entry.Start), (int)(entry.End - entry.Start)));
            if (projection[^1] != '\n')
            {
                projection.Append('\n');
            }
        }
        target.Rewrite(0, target.Snapshot.Length, projection.ToString());
        diagnosticColours ??= new ConsoleColours { Links = Links };
        ShowBuildDocument(target, diagnosticColours);
        bar.Empty.Text = bar.Errors.IsChecked != true ? "No warnings in this build"
            : bar.Warnings.IsChecked != true ? "No errors in this build" : "No errors or warnings in this build";
        bar.Empty.IsVisible = diagnosticOffsets.Count == 0;
        RevealBuildDiagnostic();
    }

    private void ShowBuildDocument(TextDocument document, ConsoleColours highlighter)
    {
        if (Editor.Document == document)
        {
            return;
        }
        Editor.Document = document;
        Editor.Highlighter = highlighter;
        find?.Attach(Editor);
    }

    private int BuildDiagnosticStep(KeyEventArgs e) => diagnosticBar is null || !IsKeyboardFocusWithin ? 0
        : AppActions.Presses(AppActions.NextError, e) ? 1 : AppActions.Presses(AppActions.PreviousError, e) ? -1 : 0;

    private void OnBuildDiagnosticKey(object? sender, KeyEventArgs e)
    {
        int step = BuildDiagnosticStep(e);
        if (step != 0)
        {
            StepBuildDiagnostic(step);
            e.Handled = true;
        }
    }

    private void StepBuildDiagnostic(int step)
    {
        BuildDiagnosticLog log = buildLog!;
        BuildDiagnosticBar bar = diagnosticBar!;
        IEnumerable<BuildDiagnostic> entries = step > 0 ? log.Entries : Enumerable.Reverse(log.Entries);
        BuildDiagnostic? first = null;
        foreach (BuildDiagnostic entry in entries)
        {
            if (!bar.Shows(entry.Kind))
            {
                continue;
            }
            first ??= entry;
            if (selectedDiagnostic is not long selected || (step > 0 ? entry.Start > selected : entry.Start < selected))
            {
                first = entry;
                break;
            }
        }
        if (first is not { } chosen)
        {
            return;
        }
        selectedDiagnostic = chosen.Start;
        RevealBuildDiagnostic();
        UpdateDiagnosticPosition();
        if (SelectedProblem is { } problem)
        {
            DiagnosticChosen?.Invoke(this, problem);
        }
        TextSnapshot raw = Document.Snapshot;
        LineSpan header = raw.GetLine(raw.GetLineFromOffset(log.OffsetOf(chosen.Start)));
        diagnosticLinkWaiting = raw.GetText(header.Start, header.Length);
        Editor.Focus();
        OpenWaitingDiagnostic();
    }

    private void OpenWaitingDiagnostic()
    {
        if (diagnosticLinkWaiting is not { } line)
        {
            return;
        }
        if (editor is not { IsFocused: true } shown)
        {
            diagnosticLinkWaiting = null;
            return;
        }
        FileLink? file = Links.In(line).Select(link => link.Target).OfType<FileLink>().FirstOrDefault();
        if (file is not null)
        {
            diagnosticLinkWaiting = null;
            LinkClicked?.Invoke(this, file);
            shown.Focus();
        }
        else if (!Links.IsResolving(line))
        {
            diagnosticLinkWaiting = null;
        }
    }

    private void RevealBuildDiagnostic()
    {
        if (selectedDiagnostic is not long chosen || buildLog is not { } log)
        {
            return;
        }
        int index = 0;
        foreach (BuildDiagnostic entry in log.Entries)
        {
            if (!diagnosticBar!.Shows(entry.Kind))
            {
                continue;
            }
            if (entry.Start == chosen)
            {
                TextSnapshot text = Editor.Document.Snapshot;
                int offset = HasBuildFilter ? diagnosticOffsets[index] : log.OffsetOf(chosen);
                TextPosition position = text.GetPosition(offset);
                Editor.GoTo(position);
                Editor.Selections = SelectionSet.Single(new Selection(offset + text.GetLine(position.Line).Length, offset));
                return;
            }
            index++;
        }
    }

    private void UpdateDiagnosticPosition()
    {
        BuildDiagnosticBar bar = diagnosticBar!;
        BuildDiagnosticLog log = buildLog!;
        int count = (bar.Shows(ProblemSeverity.Error) ? log.Errors : 0) + (bar.Shows(ProblemSeverity.Warning) ? log.Warnings : 0);
        bar.Previous.IsEnabled = bar.Next.IsEnabled = count > 0;
        if (selectedDiagnostic is not long selected)
        {
            bar.Position.Text = string.Empty;
            return;
        }
        int index = 0;
        foreach (BuildDiagnostic entry in log.Entries)
        {
            index += bar.Shows(entry.Kind) ? 1 : 0;
            if (entry.Start == selected && bar.Shows(entry.Kind))
            {
                bar.Position.Text = $"{Numbers.Said(index)} / {Numbers.Said(count)}";
                return;
            }
        }
        selectedDiagnostic = null;
        diagnosticLinkWaiting = null;
        bar.Position.Text = string.Empty;
    }

    private sealed class BuildDiagnosticBar
    {
        public ToolFlow Tools { get; } = new() { Margin = new Thickness(Gaps.Normal, Gaps.Hair) };
        public EmptyState Empty { get; } = new() { IsVisible = false };
        public ToggleButton All { get; }
        public ToggleButton Errors { get; }
        public ToggleButton Warnings { get; }
        public Button Previous { get; }
        public Button Next { get; }
        public TextBlock Position { get; } = MutedText.Of(string.Empty);
        private readonly TextBlock errors;
        private readonly TextBlock warnings;

        public BuildDiagnosticBar(OutputView view)
        {
            Errors = SeverityFilter("BuildFilterErrors", "Errors", IconKeys.Error, TokenKeys.Error, out errors);
            Warnings = SeverityFilter("BuildFilterWarnings", "Warnings", IconKeys.Problems, TokenKeys.Warning, out warnings);
            All = ToolTabs.Tab("All output");
            All.Name = "BuildAllOutput";
            All.IsChecked = true;
            All.Click += (_, _) =>
            {
                Errors.IsChecked = Warnings.IsChecked = false;
                view.ChangeBuildFilter();
            };
            Previous = ToolButtons.Of(IconKeys.ArrowUp, "Previous Build Diagnostic", () => view.StepBuildDiagnostic(-1));
            Previous.Name = "BuildPreviousDiagnostic";
            Next = ToolButtons.Of(IconKeys.ArrowDown, "Next Build Diagnostic", () => view.StepBuildDiagnostic(1));
            Next.Name = "BuildNextDiagnostic";
            Previous.IsEnabled = Next.IsEnabled = false;
            ActionTips.Set(Previous, AppActions.PreviousError, "Previous Build Diagnostic");
            ActionTips.Set(Next, AppActions.NextError, "Next Build Diagnostic");
            Tools.Children.AddRange([All, Errors, Warnings, ToolBars.Rule(), Previous, Next, Position]);
            Counts(0, 0);

            ToggleButton SeverityFilter(string name, string label, string icon, string brush, out TextBlock count)
            {
                ToggleButton button = ToolButtons.Counted(icon, brush, $"Filter to {label.ToLowerInvariant()}", out count);
                button.Name = name;
                ((StackPanel)button.Content!).Children.Insert(1, new TextBlock { Text = label });
                button.Click += (_, _) => view.ChangeBuildFilter();
                return button;
            }
        }

        public bool Filtering => Errors.IsChecked == true || Warnings.IsChecked == true;

        public bool Shows(ProblemSeverity kind) => !Filtering ||
            (kind == ProblemSeverity.Error ? Errors.IsChecked == true : Warnings.IsChecked == true);

        public void Counts(int errorCount, int warningCount)
        {
            errors.Text = Numbers.Said(errorCount);
            warnings.Text = Numbers.Said(warningCount);
        }
    }

    private static (ProblemSeverity? Kind, bool Note) SeverityOf(ReadOnlySpan<char> line, bool native) =>
        (native ? XmakeBuildOutput.ReadHeader(line)?.Severity : null) switch
        {
            XmakeDiagnosticSeverity.Error => (ProblemSeverity.Error, false),
            XmakeDiagnosticSeverity.Warning => (ProblemSeverity.Warning, false),
            XmakeDiagnosticSeverity.Note => (null, true),
            _ => (BuildOutput.SeverityOf(line), false),
        };

    /// <summary>An index over the retained console text. Absolute offsets survive appends and prefix trimming.</summary>
    private sealed class BuildDiagnosticLog
    {
        public List<BuildDiagnostic> Entries { get; } = [];
        public int Errors { get; private set; }
        public int Warnings => Entries.Count - Errors;
        private long dropped;
        private long read;
        private bool adjacent;

        public int OffsetOf(long offset) => (int)(offset - dropped);

        public void Reset()
        {
            Entries.Clear();
            Errors = 0;
            dropped = read = 0;
            adjacent = false;
        }

        public bool Read(TextSnapshot text, int trimmed, bool native, bool complete)
        {
            dropped += trimmed;
            int gone = 0;
            while (gone < Entries.Count && Entries[gone].Start < dropped)
            {
                Errors -= Entries[gone++].Kind == ProblemSeverity.Error ? 1 : 0;
            }
            Entries.RemoveRange(0, gone);
            adjacent &= Entries.Count > 0;
            bool changed = gone > 0;
            int start = Math.Max(0, OffsetOf(read));
            if (start >= text.Length)
            {
                return changed;
            }
            Span<char> chars = stackalloc char[MaxDiagnosticLine];
            for (int index = text.GetLineFromOffset(start); index < text.LineCount; index++)
            {
                LineSpan line = text.GetLine(index);
                if (line.Start < start)
                {
                    continue;
                }
                if (line.BreakLength == 0 && !complete)
                {
                    break;
                }
                read = dropped + line.EndIncludingBreak;
                if (line.Length == 0 || line.Length > MaxDiagnosticLine)
                {
                    adjacent = false;
                    continue;
                }
                Span<char> content = chars[..line.Length];
                text.CopyTo(line.Start, content);
                (ProblemSeverity? kind, bool note) = SeverityOf(content, native);
                if (kind is { } severity)
                {
                    Entries.Add(new(severity, dropped + line.Start, read));
                    Errors += severity == ProblemSeverity.Error ? 1 : 0;
                    changed = adjacent = true;
                }
                else if (adjacent && native && (note || XmakeBuildOutput.IsDetail(content)))
                {
                    Entries[^1] = Entries[^1] with { End = read };
                    changed = true;
                }
                else
                {
                    adjacent = false;
                }
            }
            return changed;
        }
    }

    private readonly record struct BuildDiagnostic(ProblemSeverity Kind, long Start, long End);
}
