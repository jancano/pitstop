using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Pitstop.App.ToolWindows;
using Pitstop.App.Vcs;
using Pitstop.Cpp.Refactorings;
using Pitstop.Modules.Performance;
using Pitstop.Text;
using Pitstop.Vcs;

namespace Pitstop.App.Workspace;

internal sealed class CppRefactoringDialog : IdeWindow
{
    internal CppRefactoringDialog(CppRefactoringSession session, NativeRefactoringPlan plan, DiffPanes diffs,
        PerformanceSnapshot? performance = null)
    {
        Title = plan.Operation.Title;
        Width = DialogWidths.Workspace;
        Height = 530;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        string[] existing = performance?.Context.Target == plan.Target ? [.. performance.Findings
            .Where(item => plan.Files.Any(file => file.Path == performance.Context.File && file.Edits.Any(edit =>
                edit.Start <= item.Range.End && item.Range.Start <= edit.Start + edit.Length)))
            .Select(item => item.Title).Distinct().Take(3)] : [];
        string fileCount = plan.Files.Length == 1 ? "1 file" : $"{plan.Files.Length} files";
        TextBlock summary = MutedText.Wrapped($"{plan.Provider} · {plan.Target} · {fileCount} · "
            + (plan.Operation.Evidence == NativeRewriteEvidence.ClangdAction ? "clangd transformation" : "Clang AST evidence")
            + (plan.EquivalentTargets.IsEmpty ? "\nClang accepted the proposed source in the active context."
                : $"\nClang accepted the edit under the equivalent commands for {string.Join(", ", plan.EquivalentTargets)}.")
            + (plan.Operation.ChangesInterface ? "\nThis changes the type's interface. Review callers and compatibility before applying." : "")
            + (existing.Length > 0 ? $"\nExisting static Performance Insights · {string.Join(" · ", existing)}" : ""));
        summary.Margin = new Thickness(Gaps.Normal, Gaps.Small);
        DockPanel.SetDock(summary, Dock.Top);
        ListBox files = new() { Name = "CppRefactoringFiles", ItemsSource = plan.Files, Classes = { StyleClasses.Tree } };
        AutomationProperties.SetName(files, "Files to change");
        ReusedRows.Use(files, () =>
        {
            TextBlock label = new();
            return label.Showing<NativeRefactoringFile>(file => label.Text = Path.GetRelativePath(plan.Root, file.Path));
        });
        ContentControl preview = new() { Name = "CppRefactoringPreview" };
        files.SelectionChanged += (_, _) =>
        {
            if (files.SelectedItem is NativeRefactoringFile file)
            {
                string changed = file.Before.Apply(file.Edits).ToString();
                FileDiff compared = FileDiff.Compare(file.Before.ToString(), TextSnapshot.From(changed));
                DiffView diff = diffs.ForFile(Path.GetFileName(file.Path), compared, new TextDocument(changed),
                    null, ("Before", "After"), file.Path, file.Path);
                diff.HideSourceAction();
                preview.Content = diff;
                if (compared.Hunks.FirstOrDefault() is { } first)
                {
                    diff.Right.GoTo(new TextPosition(first.NewStart, 0));
                }
            }
        };
        DockPanel page = new() { Children = { summary, new PaneSplit(files, preview, "1*,1,4*") } };
        Button apply = DialogFooter.Default("Apply Refactoring");
        apply.Click += (_, _) =>
        {
            try
            {
                session.Apply(plan);
                Close();
            }
            catch (IOException failure)
            {
                summary.Text = failure.Message;
                apply.IsEnabled = false;
            }
        };
        Content = DialogFooter.Page(page, DialogFooter.OkCancel(apply, Close));
        files.SelectedIndex = 0;
    }
}
