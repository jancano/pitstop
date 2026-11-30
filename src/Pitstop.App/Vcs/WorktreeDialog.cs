using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Pitstop.App.ToolWindows;
using Pitstop.Core;
using Pitstop.Vcs;

namespace Pitstop.App.Vcs;

internal sealed class WorktreeDialog : IdeWindow
{
    private readonly ListBox rows = new() { Name = "GitWorktrees", Classes = { StyleClasses.Tree } };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Muted } };
    private readonly CancellationTokenSource lifetime = new();
    private readonly Button open;
    private readonly Button reveal;
    private readonly Button lockTree;
    private readonly Button remove;
    private readonly Button create;
    private readonly Button repair;
    private readonly Button refresh;
    private readonly Git repository;
    private readonly string state;
    private readonly string? worktreeStorage;
    private readonly Action<string> openTree;
    private readonly Func<string, string?> removalRefusal;
    private GitWorktreeSet? current;
    private bool busy;
    private int selectedVersion;

    internal WorktreeDialog(Git repository, string state, string? worktreeStorage, Action<string> openTree, Func<string, string?> removalRefusal)
    {
        (this.repository, this.state, this.openTree, this.removalRefusal) = (repository, state, openTree, removalRefusal);
        this.worktreeStorage = worktreeStorage;
        Title = "Git Worktrees";
        Width = DialogWidths.Wide;
        Height = 510;
        MinWidth = 520;
        MinHeight = 340;
        create = ButtonFor("New Worktree…", CreateAsync);
        open = ButtonFor("Open", () => WithSelection(Open));
        reveal = ButtonFor("Show in Files", () => WithSelection(tree => FileManager.Show(this, tree.Path)));
        lockTree = ButtonFor("Lock", LockAsync);
        remove = ButtonFor("Remove…", RemoveAsync);
        repair = ButtonFor("Repair…", RepairAsync);
        refresh = ButtonFor("Refresh", RefreshAsync);
        DockPanel page = new() { Margin = new Thickness(Gaps.Normal) };
        ToolFlow toolbar = new() { Spacing = Gaps.Small, Margin = new Thickness(0, 0, 0, Gaps.Small),
            Children = { create, open, reveal, lockTree, remove, repair, refresh } };
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        page.Children.Add(toolbar);
        page.Children.Add(status);
        page.Children.Add(rows);
        Content = DialogFooter.Page(page, DialogFooter.Bar(DialogFooter.Listed(DialogFooter.Cancel(Close, "Close"))));
        ReusedRows.Use(rows, MakeRow);
        ListKeys.Act(rows, new ListActs { Open = () => IdeErrors.Observe(WithSelection(Open)) });
        rows.SelectionChanged += (_, _) =>
        {
            Buttons();
            IdeErrors.Observe(DescribeAsync(++selectedVersion));
        };
        Opened += (_, _) => IdeErrors.Observe(RefreshAsync());
        Closed += (_, _) => lifetime.Cancel();
        Buttons();
    }

    private static Button ButtonFor(string title, Func<Task> action)
    {
        Button button = new() { Content = title };
        button.Click += (_, _) => IdeErrors.Observe(action());
        return button;
    }

    private static Control MakeRow()
    {
        TextBlock name = new() { TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock path = new() { TextTrimming = TextTrimming.CharacterEllipsis, Classes = { StyleClasses.Muted, StyleClasses.Caption } };
        StackPanel row = new() { Margin = new Thickness(0, Gaps.Tight), Children = { name, path } };
        return row.Showing<GitWorktree>(tree =>
        {
            string label = tree.Branch ?? (tree.Detached ? "Detached HEAD" : tree.Bare ? "Bare repository" : "No branch");
            name.Text = string.Join(" · ", new[] { label, GitHashes.Short(tree.Head), tree.IsPrimary ? "Primary" : null,
                tree.Locked ? "Locked" : null, tree.Prunable || !tree.Exists ? "Missing" : null }.OfType<string>());
            path.Text = tree.Path;
            ToolTip.SetTip(row, tree.Path);
        });
    }

    private void Buttons()
    {
        GitWorktree? tree = rows.SelectedItem as GitWorktree;
        bool present = !busy && tree is { Exists: true, Bare: false };
        open.IsEnabled = reveal.IsEnabled = present;
        lockTree.IsEnabled = present && tree is { IsPrimary: false };
        lockTree.Content = tree?.Locked == true ? "Unlock" : "Lock";
        remove.IsEnabled = present && tree is { IsPrimary: false, Locked: false } && !PathNames.Same(repository.Root, tree.Path);
        create.IsEnabled = refresh.IsEnabled = repair.IsEnabled = !busy;
    }

    private async Task DescribeAsync(int version)
    {
        if (busy || rows.SelectedItem is not GitWorktree tree)
        {
            return;
        }
        string? details = tree.LockReason is { Length: > 0 } reason ? $"Locked · {reason}" : tree.PruneReason;
        if (!tree.Bare && tree.Exists && WorkspaceTrust.Trusts(tree.Path))
        {
            GitStatus? result = await BackgroundWork.Run(async () => (await Git.OpenAsync(tree.Path)).Tree is { } worktree
                ? await worktree.StatusAsync() : null);
            if (result is not null)
            {
                int staged = result.Changes.Count(change => change.Staged != StagedState.None);
                int unstaged = result.Changes.Count(change => change.Staged != StagedState.Whole && change.Kind != ChangeKind.Unversioned);
                int untracked = result.Changes.Count(change => change.Kind == ChangeKind.Unversioned);
                string changes = result.Changes.Count == 0 ? "Clean" : $"{staged} staged · {unstaged} unstaged · {untracked} untracked";
                details = details is null ? changes : $"{changes} · {details}";
            }
        }
        if (version == selectedVersion && !busy && !lifetime.IsCancellationRequested)
        {
            status.Text = details ?? (tree.Exists ? "Open and trust this worktree to inspect its status." : "Git still records this missing worktree.");
        }
    }

    private Task WithSelection(Action<GitWorktree> action)
    {
        if (!busy && rows.SelectedItem is GitWorktree { Exists: true, Bare: false } tree)
        {
            action(tree);
        }
        return Task.CompletedTask;
    }

    private void Open(GitWorktree tree)
    {
        Close();
        openTree(tree.Path);
    }

    private async Task RefreshAsync()
    {
        GitWorktreeSet? previous = current;
        await OperateAsync(ReadAsync);
        if (previous != current)
        {
            await DescribeAsync(++selectedVersion);
        }
    }

    private async Task ReadAsync()
    {
        string? selected = (rows.SelectedItem as GitWorktree)?.Path;
        GitWorktreeSet model = await BackgroundWork.Run(() => repository.WorktreesAsync(lifetime.Token), lifetime.Token);
        if (!lifetime.IsCancellationRequested)
        {
            current = model;
            rows.ItemsSource = model.Worktrees;
            rows.SelectedItem = model.Worktrees.FirstOrDefault(tree => PathNames.Same(tree.Path, selected ?? repository.Root));
            status.Text = $"{model.Worktrees.Count} worktrees";
        }
    }

    private async Task CreateAsync()
    {
        if (current is null)
        {
            await RefreshAsync();
        }
        if (current is not { } model)
        {
            return;
        }
        string suggested = SuggestPath(state, model.CommonDirectory, Guid.NewGuid(), worktreeStorage);
        WorktreeCreateDialog dialog = new(suggested);
        if (await dialog.ShowDialog<WorktreeCreation?>(this) is { } request)
        {
            await OperateAsync(async () =>
            {
                GitWorktree tree = await BackgroundWork.Run(() => repository.AddWorktreeAsync(request.Destination, request.Revision,
                    request.Branch, request.ExistingBranch, lifetime.Token), lifetime.Token);
                await ReadAsync();
                rows.SelectedItem = current?.Worktrees.FirstOrDefault(item => PathNames.Same(item.Path, tree.Path));
                status.Text = $"Created at {GitHashes.Short(tree.Head)}";
            });
        }
    }

    private Task LockAsync() => rows.SelectedItem is GitWorktree tree ? OperateAsync(async () =>
    {
        await BackgroundWork.Run(() => repository.SetWorktreeLockAsync(tree.Path, !tree.Locked, null, lifetime.Token), lifetime.Token);
        await ReadAsync();
    }) : Task.CompletedTask;

    private async Task RemoveAsync()
    {
        if (rows.SelectedItem is not GitWorktree tree)
        {
            return;
        }
        if (removalRefusal(tree.Path) is { } refusal)
        {
            status.Text = refusal;
            return;
        }
        ConfirmDialog dialog = new("Remove Git Worktree", $"Remove this clean worktree? Git keeps its branch.\n\n{tree.Path}", "Remove");
        if (await dialog.ShowDialog<bool>(this) && removalRefusal(tree.Path) is not { })
        {
            await OperateAsync(async () =>
            {
                await BackgroundWork.Run(() => repository.RemoveWorktreeAsync(tree.Path, path => UiThread.InvokeAsync(() => removalRefusal(path)),
                    lifetime.Token), lifetime.Token);
                await ReadAsync();
            });
        }

    }

    private async Task RepairAsync()
    {
        TextBox path = new() { PlaceholderText = "Absolute path to the moved linked worktree" };
        ConfirmDialog dialog = new("Repair Git Worktree", "Reconnect a moved worktree that belongs to this repository.", "Repair", detail: path);
        if (await dialog.ShowDialog<bool>(this) && path.Text is { Length: > 0 } destination)
        {
            await OperateAsync(async () =>
            {
                await BackgroundWork.Run(() => repository.RepairWorktreeAsync(destination, lifetime.Token), lifetime.Token);
                await ReadAsync();
            });
        }
    }

    private async Task OperateAsync(Func<Task> operation)
    {
        if (busy || lifetime.IsCancellationRequested)
        {
            return;
        }
        busy = true;
        status.Text = "Waiting for Git…";
        Buttons();
        try
        {
            await operation();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or UntrustedFolderException)
        {
            status.Text = error.Message;
        }
        finally
        {
            busy = false;
            Buttons();
        }
    }

    internal static string SuggestPath(string state, string commonDirectory, Guid id, string? storage = null)
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(commonDirectory)))[..16];
        return Path.Combine(storage ?? Path.Combine(state, "worktrees"), key, id.ToString("N")[..16]);
    }
}

internal sealed record WorktreeCreation(string Destination, string Revision, string? Branch, bool ExistingBranch);

internal sealed class WorktreeCreateDialog : IdeWindow
{
    internal WorktreeCreateDialog(string path)
    {
        Title = "New Git Worktree";
        Width = DialogWidths.Form;
        SizeToContent = SizeToContent.Height;
        FormRows.Scope(this);
        TextBox revision = new() { Name = "WorktreeRevision", Text = "HEAD" };
        TextBox destination = new() { Name = "WorktreeDestination", Text = path };
        TextBox branch = new() { Name = "WorktreeBranch", PlaceholderText = "Optional for detached checkout" };
        CheckBox existing = new() { Content = "Check out an existing local branch" };
        existing.IsCheckedChanged += (_, _) => branch.IsEnabled = existing.IsChecked != true;
        TextBlock explanation = new() { Text = "The new worktree starts from committed content. Your current files, index and unsaved edits stay in the current workspace.",
            TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Muted } };
        StackPanel fields = new() { Margin = new Thickness(Gaps.Normal), Spacing = FormRows.Between, Children =
            { FormRows.Of("Starting revision", revision), FormRows.Of("Destination", destination), FormRows.Of("New branch", branch), existing, explanation } };
        Button create = DialogFooter.Default("Create Worktree");
        create.Click += (_, _) => Close(new WorktreeCreation(destination.Text ?? "", revision.Text?.Trim() ?? "",
            existing.IsChecked == true || string.IsNullOrWhiteSpace(branch.Text) ? null : branch.Text.Trim(), existing.IsChecked == true));
        Content = DialogFooter.Page(fields, DialogFooter.OkCancel(create, Close));
    }
}
