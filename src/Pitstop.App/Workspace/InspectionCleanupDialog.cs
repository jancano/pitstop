using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Pitstop.App.CSharp;
using Pitstop.App.Editors;
using Pitstop.App.ToolWindows;
using Pitstop.App.Vcs;
using Pitstop.Core;
using Pitstop.Modules;
using Pitstop.Modules.Inspections;
using Pitstop.Text;
using Pitstop.Vcs;

namespace Pitstop.App.Workspace;

internal sealed class InspectionCleanupDialog : IdeWindow
{
    private readonly InspectionWorkspaceSession session;
    private readonly EditorArea editors;
    private readonly DiffPanes diffs;
    private readonly Func<bool> isCurrentWorkspace;
    private readonly IReadOnlyList<InspectionSnapshot> snapshots;
    private readonly int eligible;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TextBlock status = MutedText.Wrapped("Preparing cleanup preview…");
    private readonly ComboBox profiles = new FormDropDown { Name = "CppCleanupProfile",
        ItemsSource = new[] { "Safe Cleanup", "Modern C++", "Modules Cleanup" }, SelectedIndex = 0 };
    private readonly ListBox files = new() { Name = "InspectionCleanupFiles", Classes = { StyleClasses.Tree } };
    private readonly ListBox corrections = new() { Name = "InspectionCleanupCorrections", Classes = { StyleClasses.Tree }, MaxHeight = 120 };
    private readonly ContentControl preview = new();
    private readonly Button apply = DialogFooter.Default("Apply Cleanup");
    private PreparedFile[] planned = [];
    private bool applying;
    private int preparing;

    internal InspectionCleanupDialog(InspectionWorkspaceSession session, IReadOnlyList<InspectionSnapshot> snapshots, int eligible, EditorArea editors,
        DiffPanes diffs, Func<bool> isCurrentWorkspace)
    {
        this.session = session;
        this.snapshots = snapshots;
        this.eligible = eligible;
        this.editors = editors;
        this.diffs = diffs;
        this.isCurrentWorkspace = isCurrentWorkspace;
        Title = "Review C++ Code Cleanup";
        Width = DialogWidths.Workspace;
        Height = 540;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AutomationProperties.SetName(profiles, "Cleanup profile");
        StackPanel top = new() { Margin = new Thickness(Gaps.Normal, Gaps.Small), Spacing = Gaps.Small,
            Children = { FormRows.Of("Profile", profiles), status } };
        FormRows.Scope(top);
        DockPanel.SetDock(top, Dock.Top);
        AutomationProperties.SetName(files, "Files included in cleanup");
        AutomationProperties.SetName(corrections, "Corrections for the selected file");
        DockPanel.SetDock(corrections, Dock.Top);
        DockPanel detail = new() { Children = { corrections, preview } };
        DockPanel content = new() { Children = { top, new PaneSplit(files, detail, "1*,1,4*") } };
        Content = DialogFooter.Page(content, DialogFooter.OkCancel(apply, Close));
        ReusedRows.Use(files, () =>
        {
            CheckBox include = new();
            include.IsCheckedChanged += (_, _) =>
            {
                if (include.DataContext is PreparedFile plan)
                {
                    plan.Included = include.IsChecked == true;
                    UpdateApply();
                }
            };
            return include.Showing<PreparedFile>(plan =>
            {
                include.Content = Path.GetRelativePath(session.Root!, plan.Path);
                include.IsChecked = plan.Included;
            });
        });
        ReusedRows.Use(corrections, () =>
        {
            CheckBox include = new();
            include.IsCheckedChanged += (_, _) =>
            {
                if (include.DataContext is PreparedCorrection correction)
                {
                    correction.Included = include.IsChecked == true;
                    Compare();
                    UpdateApply();
                }
            };
            return include.Showing<PreparedCorrection>(correction =>
            {
                include.Content = correction.Title;
                ToolTip.SetTip(include, correction.Rule);
                include.IsChecked = correction.Included;
            });
        });
        apply.IsEnabled = false;
        apply.Click += (_, _) => IdeErrors.Observe(ApplyAsync());
        files.SelectionChanged += (_, _) =>
        {
            corrections.ItemsSource = (files.SelectedItem as PreparedFile)?.Corrections;
            Compare();
        };
        profiles.SelectionChanged += (_, _) => IdeErrors.Observe(PrepareAsync());
        Opened += (_, _) => IdeErrors.Observe(PrepareAsync());
        Closing += (_, args) => args.Cancel = applying;
        Closed += (_, _) => lifetime.Cancel();
    }

    private bool Current => isCurrentWorkspace() && session.IsReady;

    private async Task PrepareAsync()
    {
        int generation = ++preparing;
        int profile = profiles.SelectedIndex;
        apply.IsEnabled = false;
        preview.Content = null;
        planned = [];
        files.ItemsSource = planned;
        status.Text = "Preparing cleanup preview…";
        try
        {
            List<PreparedFile> result = [];
            foreach (IGrouping<string, InspectionSnapshot> group in snapshots.Where(snapshot => snapshot.Status == InspectionStatus.Ready)
                .GroupBy(snapshot => snapshot.Context.File, PathNames.Comparer))
            {
                lifetime.Token.ThrowIfCancellationRequested();
                string path = group.Key;
                InspectionSnapshot[] contexts = [.. group];
                if (!Current || !session.MayEdit(path) || contexts.Any(snapshot => !session.IsCurrent(snapshot)))
                {
                    throw new IOException("The source or analysis context changed. Analyze the scope again.");
                }
                if (session.Scope(InspectionScope.Workspace).Where(item => PathNames.Same(item.File, path))
                    .Any(item => contexts.All(snapshot => snapshot.Context.Target != item.Target)))
                {
                    throw new IOException($"Analyze all target contexts for {Path.GetFileName(path)} before applying cleanup.");
                }
                OpenDocument? document = editors.Find(path);
                string? text = document?.HoldsText == true ? document.Text.Snapshot.ToString()
                    : await BackgroundWork.Run(() => new FileInfo(path).Length <= InspectionWorkspaceSession.SourceLimit ? EditorArea.ReadText(path) : null, lifetime.Token);
                if (text is null || document?.IsReadOnly == true || FileText.IsReadOnly(path)
                    || contexts.Any(snapshot => ModuleSemanticAnalyzer.Digest(text) != snapshot.SourceDigest))
                {
                    throw new IOException($"{Path.GetFileName(path)} changed or is read-only.");
                }
                ImmutableArray<InspectionEdit>? agreed = null;
                PreparedCorrection[] candidates = [];
                foreach (InspectionSnapshot context in contexts)
                {
                    InspectionFinding[] findings = [.. session.Findings(context)
                        .Where(finding => InProfile(finding.RuleId, profile) && !finding.Fix.IsEmpty)];
                    ImmutableArray<InspectionEdit>? edits = InspectionEdits.Combine(findings.SelectMany(finding => finding.Fix), text.Length);
                    if (edits is null || agreed is { } previous && (!previous.SequenceEqual(edits.Value)
                        || candidates.Length != findings.Length || candidates.Any(candidate => !findings.Any(finding =>
                            candidate.Rule == finding.RuleId && candidate.Edits.SequenceEqual(finding.Fix)))))
                    {
                        throw new IOException($"Cleanup replacements conflict in {Path.GetFileName(path)}. Review individual fixes.");
                    }
                    if (agreed is null)
                    {
                        candidates = [.. findings.Select(finding => new PreparedCorrection(finding.Title, finding.RuleId, finding.Fix))];
                    }
                    agreed = edits;
                }
                if (agreed is { IsEmpty: false })
                {
                    result.Add(new(path, text, document, document?.Text.Version, candidates));
                }
            }
            if (generation != preparing)
            {
                return;
            }
            if (!Current || snapshots.Any(snapshot => !session.IsCurrent(snapshot)))
            {
                throw new IOException("The scope changed during preview. Analyze it again.");
            }
            planned = [.. result];
            files.ItemsSource = planned;
            files.SelectedIndex = planned.Length > 0 ? 0 : -1;
            int ready = snapshots.Count(snapshot => snapshot.Status == InspectionStatus.Ready);
            status.Text = planned.Length == 0 ? $"No eligible corrections · {ready} of {eligible} contexts analyzed"
                : $"{planned.Length} files · {planned.Sum(file => file.Edits.Length)} replacements · {ready} of {eligible} contexts analyzed";
            UpdateApply();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (generation == preparing)
            {
                status.Text = error.Message;
            }
        }
    }

    private static bool InProfile(string ruleId, int profile) => profile switch
    {
        1 => InspectionCatalog.Find(ruleId) is { Cleanup: true, Category: InspectionCategory.ModernCpp },
        2 => ruleId == "pitstop.modules.duplicate-import",
        _ => InspectionCatalog.Find(ruleId)?.Cleanup == true,
    };

    private void UpdateApply() => apply.IsEnabled = !applying && planned.Any(file => file.Included && file.Edits.Length > 0);

    private void Compare()
    {
        if (files.SelectedItem is PreparedFile file)
        {
            FileDiff diff = FileDiff.Compare(file.Before, TextSnapshot.From(file.Before).Apply(file.Edits));
            DiffView view = diffs.ForFile(Path.GetFileName(file.Path), diff, new TextDocument(diff.Text.ToString()),
                null, ("Before", "After"), file.Path, file.Path);
            view.HideSourceAction();
            preview.Content = view;
            if (diff.Hunks.FirstOrDefault() is { } change)
            {
                view.Right.GoTo(new TextPosition(change.NewStart, 0));
            }
        }
    }

    private async Task ApplyAsync()
    {
        applying = true;
        apply.IsEnabled = false;
        profiles.IsEnabled = false;
        files.IsEnabled = false;
        corrections.IsEnabled = false;
        bool completed = false;
        try
        {
            if (!Current || snapshots.Any(snapshot => !session.IsCurrent(snapshot)))
            {
                throw new IOException("The source or analysis context changed. Analyze the scope again.");
            }
            PreparedFile[] selected = [.. planned.Where(file => file.Included && file.Edits.Length > 0)];
            foreach (PreparedFile file in selected)
            {
                OpenDocument? open = editors.Find(file.Path);
                if (!session.MayEdit(file.Path) || FileText.IsReadOnly(file.Path) || !ReferenceEquals(open, file.Document)
                    || (open is null ? EditorArea.ReadText(file.Path) != file.Before
                        : open.IsReadOnly || open.Text.Version != file.Version || open.Text.Snapshot.ToString() != file.Before))
                {
                    throw new IOException($"{Path.GetFileName(file.Path)} changed or became read-only.");
                }
            }
            using CommandHistory.Recording recording = editors.Commands.RecordWrites("C++ Code Cleanup");
            foreach (PreparedFile file in selected)
            {
                if (file.Document is { } document)
                {
                    recording.Watch(file.Path);
                    WorkspaceEdits.ApplyTo(editors, document, file.Edits);
                }
                else
                {
                    recording.Change(file.Path, text =>
                    {
                        if (!Current || text != file.Before || !session.MayEdit(file.Path) || FileText.IsReadOnly(file.Path))
                        {
                            throw new IOException($"{Path.GetFileName(file.Path)} changed during cleanup.");
                        }
                        return TextSnapshot.From(text).Apply(file.Edits).ToString();
                    });
                }
            }
            await WorkspaceEdits.WrittenAsync(recording, await recording.WriteAsync());
            completed = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = error.Message;
        }
        finally
        {
            applying = false;
            if (completed)
            {
                Close();
            }
            else
            {
                profiles.IsEnabled = true;
                files.IsEnabled = true;
                corrections.IsEnabled = true;
                UpdateApply();
            }
        }
    }

    private sealed record PreparedFile(string Path, string Before, OpenDocument? Document, int? Version, PreparedCorrection[] Corrections)
    {
        internal bool Included { get; set; } = true;

        internal TextEdit[] Edits => [.. LineEndings.Fit(TextSnapshot.From(Before),
            (InspectionEdits.Combine(Corrections.Where(item => item.Included).SelectMany(item => item.Edits), Before.Length) ?? [])
                .Select(edit => new TextEdit(edit.Range.Start, edit.Range.Length, edit.Replacement)), TextDocument.DetectLineEnding(Before))];
    }

    private sealed record PreparedCorrection(string Title, string Rule, ImmutableArray<InspectionEdit> Edits)
    {
        internal bool Included { get; set; } = true;
    }
}
