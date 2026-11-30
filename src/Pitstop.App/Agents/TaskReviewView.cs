using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Pitstop.App.Run;
using Pitstop.App.ToolWindows;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Text;
using Pitstop.Vcs;

namespace Pitstop.App.Agents;

internal sealed class TaskReviewView : DockPanel
{
    private readonly MainWindow host;
    private readonly ProjectSession owner;
    private readonly AgentTasks store;
    private readonly Guid id;
    private readonly Git git;
    private readonly string workspace;
    private readonly string? start;
    private readonly Action<string> feedback;
    private readonly ListBox files = new() { Name = "AgentReviewFiles", Classes = { StyleClasses.Tree } };
    private readonly ListBox comments = new() { Name = "AgentReviewComments", Classes = { StyleClasses.Tree } };
    private readonly TextBlock status = FormRows.Note("");
    private readonly TextBlock evidence = FormRows.Note("");
    private readonly TextBlock changesTitle = new() { Text = "Preparing changes…", FontWeight = FontWeight.SemiBold };
    private readonly EmptyState noFiles = new("No changed files") { IsVisible = false };
    private readonly EmptyState noComments = new("No review comments");
    private readonly ComboBox comparison = new FormDropDown { ItemsSource = new[] { "Since task started", "Uncommitted changes", "Committed changes" }, SelectedIndex = 0 };
    private readonly CancellationTokenSource lifetime = new();
    private string? evidenceIdentity;
    private string? head;
    private int refresh;

    internal TaskReviewView(MainWindow host, AgentTasks store, AgentTask task, Action back, Action<string> feedback)
    {
        (this.host, this.store, id, workspace, start, this.feedback) = (host, store, task.Id, task.Workspace, task.BaseCommit, feedback);
        owner = host.Session;
        git = owner.Vcs.Repository ?? throw new IOException("Git review requires a repository in the task's worktree.");
        Check();
        Name = "AgentReview";
        Classes.Add("agentWorkspace");
        AutomationProperties.SetName(comparison, "Changes to review");
        Button returnToChat = new() { Content = "‹  Back to session", Classes = { StyleClasses.Crumb } };
        returnToChat.Click += (_, _) => back();
        Button open = ButtonFor("Show Diff", OpenDiffAsync);
        open.Classes.Add(StyleClasses.Primary);
        Button add = ButtonFor("Comment on Line…", AddCommentAsync);
        Button select = ButtonFor("Use Comment as Feedback", SendCommentAsync);
        Button resolve = ButtonFor("Resolve Comment", ResolveCommentAsync);
        Button verify = ButtonFor("Build for Verification", VerifyAsync);
        Button commit = ButtonFor("Open Commit", () => { host.ShowToolWindow(ToolWindowIds.Commit); return Task.CompletedTask; });
        Button log = ButtonFor("Open Git Log", () => { host.ShowToolWindow(ToolWindowIds.Git); return Task.CompletedTask; });
        Button again = ButtonFor("Refresh", ReadAsync);
        ToolFlow tools = new() { Spacing = Gaps.Small, Children = { verify, commit, log } };
        TextBlock title = new() { Text = task.Title, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Classes = { StyleClasses.Muted } };
        Grid navigation = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = Gaps.Wide, Children =
        {
            returnToChat, title, tools,
        } };
        Grid.SetColumn(title, 1);
        Grid.SetColumn(tools, 2);
        Border top = new() { Classes = { "agentHeader" }, Child = navigation };
        SetDock(top, Dock.Top);
        Children.Add(top);
        StackPanel fileHeader = new() { Spacing = Gaps.Small, Children = { changesTitle, new ToolFlow { Spacing = Gaps.Small, Children = { comparison, again } } } };
        DockPanel changed = new() { Margin = new Thickness(Gaps.Wide), Children =
        {
            fileHeader,
            new ToolFlow { Spacing = Gaps.Small, Margin = new Thickness(0, Gaps.Small, 0, 0), Children = { open, add } },
            new Panel { Children = { files, noFiles } },
        } };
        SetDock(fileHeader, Dock.Top);
        SetDock(changed.Children[1], Dock.Bottom);
        DockPanel thread = new() { Margin = new Thickness(Gaps.Wide) };
        TextBlock commentsTitle = new() { Text = "Review comments", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, Gaps.Small) };
        SetDock(commentsTitle, Dock.Top);
        thread.Children.Add(commentsTitle);
        ToolFlow commentTools = new() { Spacing = Gaps.Small, Children = { select, resolve } };
        SetDock(commentTools, Dock.Bottom);
        thread.Children.Add(commentTools);
        thread.Children.Add(new Panel { Children = { comments, noComments } });
        StackPanel footer = new() { Spacing = Gaps.Hair, Margin = new Thickness(Gaps.Wide, Gaps.Small), Children = { evidence, status } };
        SetDock(footer, Dock.Bottom);
        Children.Add(footer);
        Children.Add(new PaneSplit(changed, thread, "3*,1,2*"));
        ReusedRows.Use(files, () =>
        {
            TextBlock filename = new() { TextTrimming = TextTrimming.CharacterEllipsis };
            TextBlock path = new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, TextTrimming = TextTrimming.CharacterEllipsis };
            return new StackPanel { Margin = new Thickness(0, Gaps.Tight), Children = { filename, path } }.Showing<FileChange>(file =>
            {
                filename.Text = Path.GetFileName(file.Path);
                string folder = Path.GetDirectoryName(Path.GetRelativePath(workspace, file.Path)) ?? "";
                path.Text = (folder.Length == 0 ? "" : $"{folder}  ·  ") + file.Kind
                    + (file.Staged == StagedState.None ? "" : $" · {file.Staged} staged");
                ToolTip.SetTip(filename, Path.GetRelativePath(workspace, file.Path));
            });
        });
        ReusedRows.Use(comments, () =>
        {
            TextBlock row = new() { TextWrapping = TextWrapping.Wrap };
            return row.Showing<ShownComment>(item => row.Text = item.Comment.Location
                + (item.Comment.Resolved ? " · Resolved" : item.Outdated ? " · Outdated" : "") + $"\n{item.Comment.Text}");
        });
        void Actions()
        {
            open.IsEnabled = add.IsEnabled = files.SelectedItem is FileChange;
            resolve.IsEnabled = comments.SelectedItem is ShownComment { Comment.Resolved: false };
            select.IsEnabled = comments.SelectedItem is ShownComment { Comment.Resolved: false, Outdated: false };
        }
        files.SelectionChanged += (_, _) => Actions();
        comments.SelectionChanged += (_, _) => Actions();
        Actions();
        ListKeys.Act(files, new ListActs { Open = () => IdeErrors.Observe(GuardAsync(OpenDiffAsync)) });
        comparison.SelectionChanged += (_, _) => IdeErrors.Observe(GuardAsync(ReadAsync));
    }

    internal async Task LoadAsync()
    {
        await GuardAsync(ReadAsync);
        if (!lifetime.IsCancellationRequested)
        {
            ListKeys.Hold(files, chooseFirst: true);
        }
    }

    internal void Cancel() => lifetime.Cancel();

    private Button ButtonFor(string title, Func<Task> command)
    {
        Button button = new() { Content = title };
        button.Click += (_, _) => IdeErrors.Observe(GuardAsync(command));
        return button;
    }

    private void Check()
    {
        if (!ReferenceEquals(host.Session, owner) || owner.IsEnded || !owner.Trusted || !WorkspaceTrust.Trusts(workspace)
            || owner.Folder is not { } opened || !PathNames.Same(opened, workspace))
        {
            throw new IOException("The task's trusted worktree is no longer open.");
        }
    }

    private async Task GuardAsync(Func<Task> action)
    {
        try
        {
            Check();
            await action();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception issue) when (issue is IOException or ArgumentException or UnauthorizedAccessException or UntrustedFolderException)
        {
            status.Text = issue.Message;
        }
    }

    private async Task ReadAsync()
    {
        int generation = ++refresh;
        int mode = comparison.SelectedIndex;
        CancellationToken cancel = lifetime.Token;
        AgentTask task = store.Get(id) ?? throw new IOException("The task was removed.");
        (GitStatus gitStatus, FileChange[] changes, string identity, ShownComment[] shown) = await BackgroundWork.Run(async () =>
        {
            GitStatus working = await git.StatusAsync();
            IReadOnlyList<FileChange> selected = start is null || mode == 1 ? working.Changes
                : mode == 2 ? await git.CommittedWorktreeChangesAsync(start, cancel) : await git.ChangesSinceAsync(start);
            FileChange[] visible = [.. selected.Where(change => Allowed(change.Path)).Take(500)];
            string digest = await IdentityAsync(working);
            ShownComment[] notes = [.. task.Comments.Select(comment => new ShownComment(comment, !Matches(comment)))];
            return (working, visible, digest, notes);
        }, cancel);
        Check();
        if (generation != refresh || cancel.IsCancellationRequested)
        {
            return;
        }
        head = gitStatus.Head;
        evidenceIdentity = identity;
        string? selectedFile = (files.SelectedItem as FileChange)?.Path;
        Guid? selectedComment = (comments.SelectedItem as ShownComment)?.Comment.Id;
        files.ItemsSource = changes;
        files.SelectedItem = changes.FirstOrDefault(file => PathNames.Same(file.Path, selectedFile ?? "")) ?? changes.FirstOrDefault();
        comments.ItemsSource = shown;
        comments.SelectedItem = shown.FirstOrDefault(note => note.Comment.Id == selectedComment);
        noFiles.IsVisible = changes.Length == 0;
        noComments.IsVisible = shown.Length == 0;
        changesTitle.Text = changes.Length == 1 ? "1 changed file" : $"{changes.Length} changed files";
        status.Text = $"{gitStatus.Changes.Count} uncommitted · HEAD {GitHashes.Short(head)}";
        evidence.Text = task.Verification is { } result
            ? $"{result.Label} · {result.When.ToLocalTime():g}{(result.Identity == evidenceIdentity ? "" : " · Stale")}" : null;
        evidence.IsVisible = evidence.Text is not null;
    }

    private async Task OpenDiffAsync()
    {
        Check();
        if (files.SelectedItem is not FileChange file || !Allowed(file.Path) || file.From is { } from && !Allowed(from))
        {
            return;
        }
        int mode = comparison.SelectedIndex;
        if (mode == 2 && start is { } baseCommit && head is { } revision)
        {
            await host.ShowCommittedTaskDiffAsync(file, baseCommit, revision);
        }
        else if (mode == 0 && start is { } starting)
        {
            await host.CompareWithAsync(file.Path, starting, GitHashes.Short(starting)!, file.From ?? file.Path, added: file.Kind == ChangeKind.Added);
        }
        else
        {
            await host.ShowDiffAsync(file.Path);
        }
    }

    private async Task AddCommentAsync()
    {
        if (files.SelectedItem is not FileChange file || !Allowed(file.Path) || FileDigest(file.Path) is not { } digest)
        {
            status.Text = "Select a changed text file in the task's worktree.";
            return;
        }
        TextBox line = new() { Name = "ReviewStartLine", Text = "1" };
        TextBox end = new() { Name = "ReviewEndLine", PlaceholderText = "Optional" };
        TextBox comment = new() { Name = "ReviewComment", AcceptsReturn = true, MinHeight = 85, TextWrapping = TextWrapping.Wrap };
        StackPanel detail = new() { Spacing = Gaps.Small, Children = { FormRows.Of("Start line", line), FormRows.Of("End line", end), FormRows.Of("Comment", comment) } };
        FormRows.Scope(detail);
        ConfirmDialog dialog = new("New Review Comment", Path.GetRelativePath(workspace, file.Path), "Add Comment", detail: detail);
        if (!await dialog.ShowDialog<bool>(host) || lifetime.IsCancellationRequested)
        {
            return;
        }
        Check();
        bool hasEnd = !string.IsNullOrWhiteSpace(end.Text);
        int last = 0;
        if (comment.Text?.Trim() is not { Length: > 0 and <= 2000 } text || !int.TryParse(line.Text, out int number) || number < 1
            || hasEnd && (!int.TryParse(end.Text, out last) || last < number)
            || FileDigest(file.Path) != digest || Math.Max(last, number) > File.ReadLines(file.Path).Take(Math.Max(last, number)).Count())
        {
            status.Text = "Use a valid line or range and a short comment on the current file.";
            return;
        }
        if (store.Get(id) is { } task && task.Comments.Count < 60)
        {
            AgentReviewComment note = new(Guid.NewGuid(), Path.GetRelativePath(workspace, file.Path), number, digest, text) { EndLine = hasEnd ? last : null };
            store.Save(task with { Comments = [.. task.Comments, note] });
            await ReadAsync();
        }
    }

    private Task SendCommentAsync()
    {
        if (comments.SelectedItem is ShownComment { Comment: { Resolved: false } comment } && Matches(comment))
        {
            feedback($"Address this review feedback on {comment.Location}\n\n{comment.Text}");
        }
        else
        {
            status.Text = "Select an unresolved comment on the current version of a file.";
        }
        return Task.CompletedTask;
    }

    private async Task ResolveCommentAsync()
    {
        if (comments.SelectedItem is ShownComment chosen && store.Get(id) is { } task)
        {
            store.Save(task with { Comments = [.. task.Comments.Select(note => note.Id == chosen.Comment.Id ? note with { Resolved = true } : note)] });
            await ReadAsync();
        }
    }

    private async Task VerifyAsync()
    {
        Check();
        await ReadAsync();
        string? before = evidenceIdentity;
        status.Text = "Building the task's worktree…";
        BuildOutcome result = await host.BuildAsync(lifetime.Token);
        Check();
        await ReadAsync();
        if (store.Get(id) is { } task && before is not null)
        {
            store.Save(task with { Verification = new(DateTimeOffset.UtcNow, result.Succeeded, before,
                result.Succeeded ? "Build succeeded" : "Build did not succeed") });
            await ReadAsync();
        }
    }

    private bool Allowed(string path) => PathNames.IsUnder(PathNames.Canonical(path), workspace)
        && !CommitMessages.Excludes(Path.GetRelativePath(workspace, path), host.Settings.CommitMessages);

    private bool Matches(AgentReviewComment note)
    {
        string path = Path.GetFullPath(note.File, workspace);
        return Allowed(path) && FileDigest(path) == note.Digest;
    }

    private async Task<string> IdentityAsync(GitStatus statusAtRead)
    {
        CommitMessagePreferences preferences = host.Settings.CommitMessages;
        FileChange[] changes = [.. statusAtRead.Changes.Where(file => Allowed(file.Path))];
        CommitProjection disk = await git.ProjectCommitAsync(changes, staged: false, new Dictionary<string, PartialCommit>(),
            path => CommitMessages.Excludes(path, preferences), 2000, lifetime.Token);
        CommitProjection index = await git.ProjectCommitAsync(changes.Where(file => file.HoldsStaged).ToArray(), staged: true,
            new Dictionary<string, PartialCommit>(), path => CommitMessages.Excludes(path, preferences), 2000, lifetime.Token);
        string identity = $"{disk.Head}/{disk.Digest}/{index.Digest}/{changes.Length}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static string? FileDigest(string path)
    {
        FileInfo info = new(path);
        if (!info.Exists || info.Length > 256 * 1024)
        {
            return null;
        }
        using Stream input = FileText.OpenRead(path);
        byte[] bytes = new byte[(int)info.Length + 1];
        int length = input.ReadAtLeast(bytes, bytes.Length, false);
        ReadOnlySpan<byte> contents = bytes.AsSpan(0, length);
        return length != bytes.Length - 1 || FileText.LooksBinary(contents) ? null : Convert.ToHexString(SHA256.HashData(contents));
    }

    private sealed record ShownComment(AgentReviewComment Comment, bool Outdated);
}
