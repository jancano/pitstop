using System.Collections.Immutable;
using Avalonia;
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
    private readonly ListBox files = new() { Name = "InspectionCleanupFiles", Classes = { StyleClasses.Tree } };
    private readonly ContentControl preview = new();
    private readonly Button apply = DialogFooter.Default("Apply Cleanup");
    private PreparedFile[] planned = [];
    private bool applying;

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
        status.Margin = new Thickness(Gaps.Normal, Gaps.Small);
        DockPanel.SetDock(status, Dock.Top);
        DockPanel content = new() { Children = { status, new PaneSplit(files, preview, "1*,1,4*") } };
        Content = DialogFooter.Page(content, DialogFooter.OkCancel(apply, Close));
        ReusedRows.Use(files, () =>
        {
            TextBlock name = new();
            return name.Showing<PreparedFile>(plan => name.Text = Path.GetRelativePath(session.Root!, plan.Path));
        });
        apply.IsEnabled = false;
        apply.Click += (_, _) => IdeErrors.Observe(ApplyAsync());
        files.SelectionChanged += (_, _) => Compare();
        Opened += (_, _) => IdeErrors.Observe(PrepareAsync());
        Closing += (_, args) => args.Cancel = applying;
        Closed += (_, _) => lifetime.Cancel();
    }

    private bool Current => isCurrentWorkspace() && session.IsReady;

    private async Task PrepareAsync()
    {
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
                OpenDocument? document = editors.Find(path);
                string? text = document?.HoldsText == true ? document.Text.Snapshot.ToString()
                    : await BackgroundWork.Run(() => new FileInfo(path).Length <= InspectionWorkspaceSession.SourceLimit ? EditorArea.ReadText(path) : null, lifetime.Token);
                if (text is null || document?.IsReadOnly == true || FileText.IsReadOnly(path)
                    || contexts.Any(snapshot => ModuleSemanticAnalyzer.Digest(text) != snapshot.SourceDigest))
                {
                    throw new IOException($"{Path.GetFileName(path)} changed or is read-only.");
                }
                ImmutableArray<InspectionEdit>? agreed = null;
                foreach (InspectionSnapshot context in contexts)
                {
                    ImmutableArray<InspectionEdit>? edits = InspectionEdits.Combine(session.Findings(context)
                        .Where(finding => InspectionCatalog.Find(finding.RuleId)?.Cleanup == true).SelectMany(finding => finding.Fix), text.Length);
                    if (edits is null || agreed is { } previous && !previous.SequenceEqual(edits.Value))
                    {
                        throw new IOException($"Cleanup replacements conflict in {Path.GetFileName(path)}. Review individual fixes.");
                    }
                    agreed = edits;
                }
                if (agreed is { IsEmpty: false } changes)
                {
                    result.Add(new(path, text, document, document?.Text.Version,
                        [.. changes.Select(change => new TextEdit(change.Range.Start, change.Range.Length, change.Replacement))]));
                }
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
            apply.IsEnabled = planned.Length > 0;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = error.Message;
        }
    }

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
        bool completed = false;
        try
        {
            if (!Current || snapshots.Any(snapshot => !session.IsCurrent(snapshot)))
            {
                throw new IOException("The source or analysis context changed. Analyze the scope again.");
            }
            foreach (PreparedFile file in planned)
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
            foreach (PreparedFile file in planned)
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
        }
    }

    private sealed record PreparedFile(string Path, string Before, OpenDocument? Document, int? Version, TextEdit[] Edits);
}
