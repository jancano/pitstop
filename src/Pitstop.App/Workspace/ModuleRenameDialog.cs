using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Pitstop.App.CSharp;
using Pitstop.App.Editors;
using Pitstop.App.ToolWindows;
using Pitstop.App.Vcs;
using Pitstop.Core;
using Pitstop.Modules;
using Pitstop.Text;
using Pitstop.Vcs;

namespace Pitstop.App.Workspace;

internal sealed class ModuleRenameDialog : IdeWindow
{
    private readonly ModuleWorkspaceSession session;
    private readonly ModuleSemantics semantics;
    private readonly ModuleProvider subject;
    private readonly EditorArea editors;
    private readonly Func<bool> currentWindow;
    private readonly TextBox name = new() { Name = "ModuleRenameName", ClearSelectionOnLostFocus = false };
    private readonly TextBlock status = new() { Name = "ModuleRenameStatus", TextWrapping = TextWrapping.Wrap };
    private readonly ListBox files = new() { Name = "ModuleRenameFiles", Classes = { StyleClasses.Tree } };
    private readonly ContentControl preview = new() { Name = "ModuleRenamePreview" };
    private readonly StackPanel form;
    private readonly TextBlock subjectLine = new() { TextWrapping = TextWrapping.Wrap };
    private readonly PaneSplit review;
    private readonly Button submit = DialogFooter.Default("Next");
    private readonly Button back = new() { Content = "Back", IsVisible = false };
    private readonly CancellationTokenSource lifetime = new();
    private ModuleRenamePlan? plan;
    private Dictionary<string, (OpenDocument Document, int Version)> versions = new(PathNames.Comparer);
    private int previewGeneration;
    private bool applying;

    internal required DiffPanes Diffs { get; init; }

    internal ModuleRenameDialog(ModuleWorkspaceSession session, ModuleSemantics semantics, ModuleProvider subject, EditorArea editors, Func<bool> currentWindow)
    {
        this.session = session;
        this.semantics = semantics;
        this.subject = subject;
        this.editors = editors;
        this.currentWindow = currentWindow;
        bool partition = subject.Kind != ModuleUnitKind.PrimaryInterface;
        Title = partition ? "Rename Partition" : "Rename Module";
        Width = DialogWidths.Form;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormRows.Scope(this);
        name.Text = partition ? subject.Name[(subject.PrimaryName.Length + 1)..] : subject.Name;
        TextBlock prompt = new() { TextWrapping = TextWrapping.Wrap };
        prompt.Inlines!.Add(new Avalonia.Controls.Documents.Run(partition ? "Enter a new name for partition " : "Enter a new name for module "));
        prompt.Inlines.Add(new Avalonia.Controls.Documents.Run(subject.Name) { FontWeight = FontWeight.SemiBold });
        form = new StackPanel { Spacing = FormRows.Between, Children = { prompt, FormRows.Of("Name", name) } };
        status.IsVisible = false;
        status.Classes.Add(StyleClasses.Muted);
        subjectLine.IsVisible = false;
        AutomationProperties.SetName(files, "Files to change");
        ReusedRows.Use(files, () =>
        {
            TextBlock path = new() { TextTrimming = TextTrimming.CharacterEllipsis };
            TextBlock edits = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption } };
            StackPanel row = new() { Spacing = Gaps.Hair, Children = { path, edits } };
            return row.Showing<ModuleRenameFile>(file =>
            {
                path.Text = Path.GetRelativePath(semantics.Dependencies.Workspace.Root, file.Path);
                ToolTip.SetTip(row, path.Text);
                edits.Text = file.Edits.Length == 1 ? "1 reference" : $"{file.Edits.Length} references";
            });
        });
        StackPanel header = new() { [DialogFooter.InsetProperty] = true, Spacing = Gaps.Small,
            Children = { form, subjectLine, status } };
        DockPanel.SetDock(header, Dock.Top);
        review = new PaneSplit(files, preview, "1*,1,4*", "1*,1,3*") { IsVisible = false };
        Content = DialogFooter.Page(new DockPanel { Children = { header, review } }, DialogFooter.OkCancel(submit, Close, back));
        submit.Click += (_, _) => IdeErrors.Observe(SubmitAsync());
        back.Click += (_, _) =>
        {
            ClearPlan();
            FocusName();
        };
        files.SelectionChanged += (_, _) => ShowFile();
        name.TextChanged += (_, _) => ShowStatus(null);
        Opened += (_, _) => Dispatcher.UIThread.Post(FocusName, DispatcherPriority.Loaded);
        Closing += (_, e) => e.Cancel = applying;
        Closed += (_, _) => lifetime.Cancel();
    }

    private bool Current => currentWindow() && ReferenceEquals(session.Semantics, semantics)
        && WorkspaceTrust.Trusts(semantics.Dependencies.Workspace.Root);

    private async Task SubmitAsync()
    {
        if (!Current)
        {
            ClearPlan();
            ShowStatus("The module analysis changed. Reopen the rename to use the current workspace.");
            return;
        }
        submit.IsEnabled = false;
        name.IsEnabled = false;
        back.IsEnabled = false;
        CancellationToken cancel = lifetime.Token;
        try
        {
            if (plan is null)
            {
                OpenTexts snapshots = editors.Texts();
                versions = editors.Documents.Where(file => file.HoldsText).ToDictionary(file => file.Path,
                    file => (file, file.Text.Version), PathNames.Comparer);
                string replacement = name.Text?.Trim() ?? "";
                ShowStatus("Preparing preview…");
                ModuleRenamePlan prepared = await BackgroundWork.Run(() => ModuleRename.Prepare(semantics, subject, replacement,
                    snapshots.Text, MayEdit, cancel), cancel);
                if (!Current || cancel.IsCancellationRequested)
                {
                    return;
                }
                plan = prepared;
                SizeToContent = SizeToContent.Manual;
                CanResize = true;
                Width = DialogWidths.Workspace;
                Height = 560;
                FitToScreen(keepPlace: true);
                form.IsVisible = false;
                string qualified = subject.Kind == ModuleUnitKind.PrimaryInterface ? replacement : $"{subject.PrimaryName}:{replacement}";
                subjectLine.Text = $"{subject.Name} → {qualified}";
                subjectLine.IsVisible = true;
                review.IsVisible = true;
                back.IsVisible = true;
                string count = prepared.Files.Length == 1 ? "1 file" : $"{prepared.Files.Length} files";
                ShowStatus($"{count} · {prepared.Configuration} · {string.Join(", ", prepared.Targets)}");
                submit.Content = "Apply Rename";
                files.ItemsSource = prepared.Files;
                files.SelectedIndex = 0;
            }
            else
            {
                applying = true;
                await ApplyAsync(plan, cancel);
                session.Refresh();
                applying = false;
                Close();
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or UntrustedFolderException or WorkspaceEditFailed)
        {
            ClearPlan();
            ShowStatus(error.Message);
        }
        finally
        {
            applying = false;
            submit.IsEnabled = plan is null || preview.Content is DiffView;
            name.IsEnabled = true;
            back.IsEnabled = true;
        }
    }

    private async Task ApplyAsync(ModuleRenamePlan prepared, CancellationToken cancel)
    {
        await BackgroundWork.Run(() =>
        {
            foreach (ModuleRenameFile file in prepared.Files)
            {
                cancel.ThrowIfCancellationRequested();
                if (!MayEdit(file.Path) || EditorArea.ReadText(file.Path) is not { } text || !AsPreviewed(file, text))
                {
                    throw Changed(file.Path);
                }
            }
        }, cancel);
        if (!Current || prepared.Generation != semantics.Generation)
        {
            throw new IOException("Module evidence changed after the preview.");
        }
        foreach (ModuleRenameFile file in prepared.Files)
        {
            OpenDocument? current = editors.Find(file.Path);
            (OpenDocument? before, int version) = versions.GetValueOrDefault(file.Path);
            if (!ReferenceEquals(current, before) || current is not null && (current.IsReadOnly || current.Text.Version != version
                || !AsPreviewed(file, current.Text.Snapshot.ToString())))
            {
                throw Changed(file.Path);
            }
        }
        using CommandHistory.Recording recording = editors.Commands.RecordWrites(Title!);
        foreach (ModuleRenameFile file in prepared.Files)
        {
            TextEdit[] edits = [.. file.Edits.Select(item => new TextEdit(item.Range.Start, item.Range.Length, item.After))];
            if (editors.Find(file.Path) is { } open)
            {
                recording.Watch(file.Path);
                WorkspaceEdits.ApplyTo(editors, open, edits);
            }
            else
            {
                recording.Change(file.Path, text =>
                {
                    if (!WorkspaceTrust.Trusts(semantics.Dependencies.Workspace.Root) || !MayEdit(file.Path) || !AsPreviewed(file, text))
                    {
                        throw Changed(file.Path);
                    }
                    return TextSnapshot.From(text).Apply(edits).ToString();
                });
            }
        }
        await WorkspaceEdits.WrittenAsync(recording, await recording.WriteAsync());
    }

    private bool MayEdit(string path) => Editable(semantics, path);

    internal static bool Editable(ModuleSemantics semantics, string path) => PathNames.Same(path, PathNames.Canonical(path))
        && !ReadOnlyFiles.Holds(path) && !FileText.IsReadOnly(path)
        && (semantics.Dependencies.Workspace.BuildDirectory is not { } build || !PathNames.Within(path, build))
        && (semantics.Dependencies.Workspace.ProviderId != "xmake" || !PathNames.Within(path, Path.Combine(semantics.Dependencies.Workspace.Root, ".xmake")));

    private static bool AsPreviewed(ModuleRenameFile file, string text) => ModuleSemanticAnalyzer.Digest(text) == file.SourceDigest
        && file.Edits.All(edit => edit.Range.End <= text.Length && text.AsSpan(edit.Range.Start, edit.Range.Length).SequenceEqual(edit.Before));

    private static IOException Changed(string path) => new($"{Path.GetFileName(path)} changed or became read-only after the preview.");

    private void ShowFile()
    {
        if (plan is { } prepared && files.SelectedItem is ModuleRenameFile file)
        {
            submit.IsEnabled = false;
            preview.Content = new EmptyState("Preparing file comparison…");
            IdeErrors.Observe(CompareAsync(prepared, file, ++previewGeneration));
        }
    }

    private async Task CompareAsync(ModuleRenamePlan prepared, ModuleRenameFile file, int request)
    {
        TextSnapshot? open = editors.Find(file.Path) is { HoldsText: true } document ? document.Text.Snapshot : null;
        CancellationToken cancel = lifetime.Token;
        FileDiff? compared = await BackgroundWork.Run(() =>
        {
            string? source = open?.ToString() ?? EditorArea.ReadText(file.Path);
            return source is not null && AsPreviewed(file, source)
                ? FileDiff.Compare(source, TextSnapshot.From(source).Apply([.. file.Edits.Select(edit =>
                    new TextEdit(edit.Range.Start, edit.Range.Length, edit.After))])) : null;
        }, cancel);
        if (cancel.IsCancellationRequested || previewGeneration != request || !ReferenceEquals(plan, prepared))
        {
            return;
        }
        if (compared is null || !Current)
        {
            ClearPlan();
            ShowStatus(compared is null ? Changed(file.Path).Message : "The module analysis changed. Reopen the rename to use current results.");
            return;
        }
        DiffView view = Diffs.ForFile(Path.GetFileName(file.Path), compared, new TextDocument(compared.Text.ToString()),
            null, ("Before", "After"), file.Path, file.Path);
        view.HideSourceAction();
        preview.Content = view;
        if (compared.Hunks.FirstOrDefault() is { } first)
        {
            view.Right.GoTo(new TextPosition(first.NewStart, 0));
        }
        submit.IsEnabled = true;
    }

    private void ClearPlan()
    {
        plan = null;
        previewGeneration++;
        review.IsVisible = false;
        subjectLine.IsVisible = false;
        form.IsVisible = true;
        back.IsVisible = false;
        files.ItemsSource = null;
        preview.Content = null;
        ShowStatus(null);
        Width = DialogWidths.Form;
        SizeToContent = SizeToContent.Height;
        Height = double.NaN;
        CanResize = false;
        submit.Content = "Next";
        submit.IsEnabled = true;
    }

    private void FocusName()
    {
        name.Focus();
        name.SelectAll();
    }

    private void ShowStatus(string? message)
    {
        status.Text = message;
        status.IsVisible = message is not null;
    }
}
