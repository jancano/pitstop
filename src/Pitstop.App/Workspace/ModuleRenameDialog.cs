using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Pitstop.App.CSharp;
using Pitstop.App.Editors;
using Pitstop.Core;
using Pitstop.Modules;
using Pitstop.Text;
using Pitstop.Xmake;

namespace Pitstop.App.Workspace;

internal sealed class ModuleRenameDialog : IdeWindow
{
    private readonly ModuleWorkspaceSession session;
    private readonly ModuleSemantics semantics;
    private readonly ModuleProvider subject;
    private readonly EditorArea editors;
    private readonly Func<bool> currentWindow;
    private readonly TextBox name = new() { Name = "ModuleRenameName" };
    private readonly TextBlock status = new() { Name = "ModuleRenameStatus", TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox files = new FormDropDown { Name = "ModuleRenameFiles", IsVisible = false };
    private readonly TextBox preview = new() { Name = "ModuleRenamePreview", IsReadOnly = true, AcceptsReturn = true,
        MinHeight = 160, IsVisible = false, Classes = { StyleClasses.Code } };
    private readonly Button submit = DialogFooter.Default("Preview Changes");
    private readonly CancellationTokenSource lifetime = new();
    private ModuleRenamePlan? plan;
    private Dictionary<string, (OpenDocument Document, int Version)> versions = new(PathNames.Comparer);
    private bool applying;

    internal ModuleRenameDialog(ModuleWorkspaceSession session, ModuleSemantics semantics, ModuleProvider subject, EditorArea editors, Func<bool> currentWindow)
    {
        this.session = session;
        this.semantics = semantics;
        this.subject = subject;
        this.editors = editors;
        this.currentWindow = currentWindow;
        Title = subject.Kind == ModuleUnitKind.PrimaryInterface ? "Rename Module" : "Rename Partition";
        Width = DialogWidths.Wide;
        Height = 470;
        FormRows.Scope(this);
        name.Text = subject.Kind == ModuleUnitKind.PrimaryInterface ? subject.Name : subject.Name[(subject.PrimaryName.Length + 1)..];
        status.Text = $"Rename {subject.Name} in the evaluated {semantics.Dependencies.Workspace.Configuration.Mode} configuration.";
        StackPanel page = new() { Margin = new Thickness(Gaps.Normal), Spacing = FormRows.Between,
            Children = { FormRows.Of("New name", name), status, files, preview } };
        Content = DialogFooter.Page(new ScrollViewer { Content = page }, DialogFooter.OkCancel(submit, Close));
        submit.Click += (_, _) => IdeErrors.Observe(SubmitAsync());
        files.SelectionChanged += (_, _) => ShowFile();
        name.TextChanged += (_, _) => ClearPlan();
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
            status.Text = "The module analysis changed. Reopen the rename to use the current workspace.";
            return;
        }
        submit.IsEnabled = false;
        name.IsEnabled = false;
        CancellationToken cancel = lifetime.Token;
        try
        {
            if (plan is null)
            {
                OpenTexts snapshots = editors.Texts();
                versions = editors.Documents.Where(file => file.HoldsText).ToDictionary(file => file.Path,
                    file => (file, file.Text.Version), PathNames.Comparer);
                string replacement = name.Text?.Trim() ?? "";
                ModuleRenamePlan prepared = await BackgroundWork.Run(() => ModuleRename.Prepare(semantics, subject, replacement,
                    snapshots.Text, MayEdit, cancel), cancel);
                if (!Current || cancel.IsCancellationRequested)
                {
                    return;
                }
                plan = prepared;
                files.ItemsSource = prepared.Files.Select(file => Path.GetRelativePath(semantics.Dependencies.Workspace.Root, file.Path)).ToArray();
                files.IsVisible = preview.IsVisible = true;
                files.SelectedIndex = 0;
                status.Text = $"{prepared.Files.Length} files · {prepared.Configuration} · {string.Join(", ", prepared.Targets)}. Review the edits for this configuration.";
                submit.Content = "Apply Rename";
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
            status.Text = error.Message;
        }
        finally
        {
            applying = false;
            submit.IsEnabled = true;
            name.IsEnabled = true;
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
        && (semantics.Dependencies.Workspace is not XmakeWorkspace xmake || !PathNames.Within(path, xmake.Configuration.BuildDirectory)
            && !PathNames.Within(path, Path.Combine(xmake.Root, ".xmake")));

    private static bool AsPreviewed(ModuleRenameFile file, string text) => ModuleSemanticAnalyzer.Digest(text) == file.SourceDigest
        && file.Edits.All(edit => edit.Range.End <= text.Length && text.AsSpan(edit.Range.Start, edit.Range.Length).SequenceEqual(edit.Before));

    private static IOException Changed(string path) => new($"{Path.GetFileName(path)} changed or became read-only after the preview.");

    private void ShowFile()
    {
        if (plan is { } prepared && files.SelectedIndex >= 0 && files.SelectedIndex < prepared.Files.Length)
        {
            ModuleRenameFile file = prepared.Files[files.SelectedIndex];
            string text = editors.TextOf(file.Path)?.ToString() ?? "";
            TextSnapshot source = TextSnapshot.From(text);
            preview.Text = AsPreviewed(file, text) ? string.Join("\n\n", file.Edits.Select(edit =>
            {
                int line = source.GetPosition(edit.Range.Start).Line;
                string before = source.GetLineText(line);
                int start = edit.Range.Start - source.GetLineStart(line);
                return $"Line {line + 1}\n− {before}\n+ {before[..start]}{edit.After}{before[(start + edit.Range.Length)..]}";
            })) : "The file changed after the preview.";
        }
    }

    private void ClearPlan()
    {
        plan = null;
        files.IsVisible = preview.IsVisible = false;
        submit.Content = "Preview Changes";
    }
}
