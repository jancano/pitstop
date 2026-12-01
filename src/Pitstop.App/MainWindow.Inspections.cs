using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Pitstop.App.CSharp;
using Pitstop.App.Settings;
using Pitstop.App.ToolWindows;
using Pitstop.App.Vcs;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Modules;
using Pitstop.Modules.Inspections;
using Pitstop.Text;
using Pitstop.Vcs;

namespace Pitstop.App;

public partial class MainWindow
{
    private InspectionExplorer? inspectionExplorer;

    private void AddCppInspections()
    {
        Dock.Add(new Docking.ToolWindow(ToolWindowIds.CodeAnalysis, "Code Analysis", IconKeys.Search, () =>
        {
            InspectionExplorer view = new()
            {
                Configure = () => ShowSettings().Page = SettingsDialog.CppInspectionsPage,
                GoTo = NavigateInspection,
                Review = (snapshot, finding) => IdeErrors.Observe(ReviewInspectionAsync(snapshot, finding)),
                Cleanup = (snapshots, eligible) =>
                {
                    if (session.Inspections is { } current)
                    {
                        InspectionCleanupDialog dialog = new(current, snapshots, eligible, Editors, Diffs, () => session.Inspections == current);
                        IdeErrors.Observe(dialog.ShowDialog(this));
                    }
                },
            };
            view.Bind(session.Inspections);
            inspectionExplorer = view;
            return view;
        }, Docking.ToolAnchor.BottomLeft)
        {
            Serves = ToolWindowServes.XmakeProjects,
            Action = AppActions.AnalyzeCppCode,
            Activate = () => Dock.Show(ToolWindowIds.CodeAnalysis),
            ActionRefusal = NeedsModuleWorkspace,
            Menus = [new MenuPlace("Code", 4, 8)],
        });
    }

    private void NavigateInspection(InspectionSnapshot snapshot, InspectionFinding finding)
    {
        if (session.Inspections?.IsCurrent(snapshot) == true && ReadPerformanceSource(snapshot.Context.File) is { } source
            && ModuleSemanticAnalyzer.Digest(source.ToString()) == snapshot.SourceDigest && finding.Range.Start <= source.Length)
        {
            NavigateTo(snapshot.Context.File, source.GetPosition(finding.Range.Start));
        }
    }

    private IEnumerable<EditorFix> InspectionFixes(OpenDocument file, int offset)
    {
        if (file.IsReadOnly || session.Inspections is not { } current || current.For(file) is not { } snapshot)
        {
            yield break;
        }
        TextSnapshot text = file.Text.Snapshot;
        int version = file.Text.Version;
        LineSpan line = text.GetLine(text.GetLineFromOffset(offset));
        InspectionFinding[] nearby = [.. current.Findings(snapshot)
            .Where(item => item.Range.Start <= line.End && (item.Range.End > line.Start || item.Range.Start == line.Start))
            .OrderBy(item => Math.Max(item.Range.Start - offset, Math.Max(0, offset - item.Range.End))).Take(5)];
        foreach (InspectionFinding finding in nearby)
        {
            TextRange range = new(finding.Range.Start, finding.Range.Length);
            string heading = InspectionPresentation.Title(finding);
            if (!finding.Fix.IsEmpty)
            {
                string action = finding.RuleId switch
                {
                    "modernize-use-nullptr" => "Replace with nullptr",
                    "performance-move-const-arg" => "Remove ineffective std::move",
                    _ => heading,
                };
                yield return Offer(action, heading, finding.Fix);
            }
            if (finding.Provider == InspectionProvider.ClangTidy && ModuleEditor.IsCode(file, finding.Range.Start + 1)
                && TrySuppress(finding, text, file.Text.LineEnding) is { } suppression)
            {
                string suppressionTitle = $"Suppress ‘{heading}’ on this line";
                yield return Offer(nearby.Length > 1 ? suppressionTitle : "Suppress on this line", suppressionTitle, [suppression]);
            }

            EditorFix Offer(string title, string previewHeading, ImmutableArray<InspectionEdit> edits)
            {
                TextEdit[]? changes = InspectionEdits.Combine(edits, text.Length) is { IsEmpty: false } valid ? ToTextEdits(valid) : null;
                EditorFixPreview? preview = changes is not null
                    ? EditorFixPreview.Create(previewHeading, text, changes, () =>
                    {
                        if (StillApplies())
                        {
                            WorkspaceEdits.ApplyTo(Editors, file, changes);
                            Say(title);
                        }
                        else
                        {
                            Say("The source or context changed. Analyze the file again.");
                        }
                    }) : null;
                EditorFix fix = new(preview is null ? $"{title}…" : title, finding.RuleId, range, text.GetText(range))
                {
                    Preview = preview,
                    Elsewhere = (_, _) =>
                    {
                        IdeErrors.Observe(ReviewInspectionAsync(snapshot, finding, edits, $"Review {title}"));
                        return Task.FromResult(new RefactorOutcome("Review the proposed C++ change", null, [], []));
                    },
                };
                return fix with { Again = source => ReferenceEquals(source, text) && StillApplies() ? fix : null };
            }
        }

        bool StillApplies() => InspectionIsCurrent(current, snapshot, file, version, text);
    }

    private static TextEdit[] ToTextEdits(ImmutableArray<InspectionEdit> edits) =>
        [.. edits.Select(edit => new TextEdit(edit.Range.Start, edit.Range.Length, edit.Replacement))];

    private bool InspectionIsCurrent(InspectionWorkspaceSession current, InspectionSnapshot snapshot, OpenDocument file, int version, TextSnapshot text) =>
        session.Inspections == current && current.IsCurrent(snapshot) && current.MayEdit(file.Path)
        && !file.IsReadOnly && !Pitstop.Text.FileText.IsReadOnly(file.Path) && ReferenceEquals(Editors.Find(file.Path), file)
        && file.Text.Version == version && ReferenceEquals(file.Text.Snapshot, text);

    private static InspectionEdit? TrySuppress(InspectionFinding finding, TextSnapshot text, string ending)
    {
        int line = text.GetLineFromOffset(finding.Range.Start);
        LineSpan source = text.GetLine(line);
        string content = text.GetText(source.Start, source.Length);
        // Inserting before a continued macro or a preprocessor directive can change the program.
        if (content.TrimStart().StartsWith('#') || content.AsSpan().IndexOfAny('"', '\'') >= 0 || content.Contains("NOLINT", StringComparison.Ordinal)
            || line > 0 && text.GetText(text.GetLine(line - 1).Start, text.GetLine(line - 1).Length).TrimEnd().EndsWith('\\'))
        {
            return null;
        }
        string indent = content[..(content.Length - content.TrimStart().Length)];
        return new(new(source.Start, 0), $"{indent}// NOLINTNEXTLINE({finding.RuleId}){ending}");
    }

    private async Task ReviewInspectionAsync(InspectionSnapshot snapshot, InspectionFinding finding,
        ImmutableArray<InspectionEdit>? proposed = null, string? title = null)
    {
        if (proposed is null && !finding.WorkspaceFix.IsEmpty && session.Inspections is { } active)
        {
            InspectionCleanupDialog linked = new(active, snapshot, finding, Editors, Diffs, () => session.Inspections == active);
            await linked.ShowDialog(this);
            return;
        }
        if (session.Inspections is not { } current || !current.IsCurrent(snapshot) || !current.MayEdit(snapshot.Context.File)
            || Pitstop.Text.FileText.IsReadOnly(snapshot.Context.File) || OpenFile(snapshot.Context.File) is not null
            || Editors.Find(snapshot.Context.File) is not { HoldsText: true, IsReadOnly: false } file)
        {
            Say("The source or inspection context changed. Analyze the file again.");
            return;
        }
        TextSnapshot text = file.Text.Snapshot;
        int version = file.Text.Version;
        if (ModuleSemanticAnalyzer.Digest(text.ToString()) != snapshot.SourceDigest)
        {
            Say("The source changed after analysis. Analyze it again before applying a fix.");
            return;
        }
        if (InspectionEdits.Combine(proposed ?? finding.Fix, text.Length) is not { } edits)
        {
            Say("The proposed edits overlap. Review the individual fixes separately.");
            return;
        }
        if (edits.IsEmpty)
        {
            Say("There are no eligible corrections in this file.");
            return;
        }
        TextEdit[] changes = ToTextEdits(edits);
        FileDiff compared = FileDiff.Compare(text.ToString(), text.Apply(changes));
        DiffView preview = Diffs.ForFile(file.Name, compared, new TextDocument(compared.Text.ToString()),
            null, ("Before", "After"), file.Path, file.Path);
        preview.HideSourceAction();
        if (compared.Hunks.FirstOrDefault() is { } first)
        {
            preview.Right.GoTo(new TextPosition(first.NewStart, 0));
        }
        Button apply = DialogFooter.Default("Apply");
        InspectionReviewWindow review = new()
        {
            Title = title ?? $"Review {finding.Title}",
            Width = DialogWidths.Workspace, Height = 520, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        DockPanel content = new();
        TextBlock summary = MutedText.Of($"{file.Name} · {finding.RuleId} · {changes.Length} edits");
        summary.Margin = new Thickness(Gaps.Normal, Gaps.Small);
        DockPanel.SetDock(summary, Avalonia.Controls.Dock.Top);
        content.Children.Add(summary);
        content.Children.Add(preview);
        review.Content = DialogFooter.Page(content, DialogFooter.OkCancel(apply, review.Close));
        apply.Click += (_, _) =>
        {
            if (!InspectionIsCurrent(current, snapshot, file, version, text))
            {
                summary.Text = "The source or context changed. Analyze again to prepare a new preview.";
                apply.IsEnabled = false;
                return;
            }
            WorkspaceEdits.ApplyTo(Editors, file, changes);
            review.Close();
            Say("Applied the reviewed C++ edits");
        };
        await review.ShowDialog(this);
    }

    private sealed class InspectionReviewWindow : IdeWindow;
}
