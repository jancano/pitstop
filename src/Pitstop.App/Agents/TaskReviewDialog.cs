using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Pitstop.App.Run;
using Pitstop.App.ToolWindows;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Text;
using Pitstop.Vcs;

namespace Pitstop.App.Agents;

internal sealed class TaskReviewDialog : IdeWindow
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
    private readonly ComboBox comparison = new FormDropDown { ItemsSource = new[] { "Since task started", "Uncommitted changes", "Committed changes" }, SelectedIndex = 0 };
    private readonly CancellationTokenSource lifetime = new();
    private string? evidenceIdentity;
    private string? head;
    private int refresh;

    internal TaskReviewDialog(MainWindow host, AgentTasks store, AgentTask task, Action<string> feedback)
    {
        (this.host, this.store, id, workspace, start, this.feedback) = (host, store, task.Id, task.Workspace, task.BaseCommit, feedback);
        owner = host.Session;
        git = owner.Vcs.Repository ?? throw new IOException("Git review requires a repository in the task's worktree.");
        Check();
        Title = "Review Agent Changes";
        Width = DialogWidths.Wide;
        Height = 580;
        MinWidth = 580;
        MinHeight = 390;
        Button open = ButtonFor("Show Diff", OpenDiffAsync);
        Button add = ButtonFor("Comment on Line…", AddCommentAsync);
        Button select = ButtonFor("Use Comment as Feedback", SendCommentAsync);
        Button resolve = ButtonFor("Resolve Comment", ResolveCommentAsync);
        Button verify = ButtonFor("Build for Verification", VerifyAsync);
        Button commit = ButtonFor("Open Commit", () => { Check(); Close(); host.ShowToolWindow(ToolWindowIds.Commit); return Task.CompletedTask; });
        Button log = ButtonFor("Open Git Log", () => { Check(); Close(); host.ShowToolWindow(ToolWindowIds.Git); return Task.CompletedTask; });
        Button again = ButtonFor("Refresh", ReadAsync);
        StackPanel top = new() { Spacing = Gaps.Small, Children =
        {
            FormRows.Note(workspace),
            new ToolFlow { Spacing = Gaps.Small, Children = { comparison, open, add, again, verify, commit, log } },
            evidence, status,
        } };
        DockPanel page = new() { Margin = new Thickness(Gaps.Normal) };
        DockPanel.SetDock(top, Dock.Top);
        page.Children.Add(top);
        DockPanel thread = new();
        ToolFlow commentTools = new() { Spacing = Gaps.Small, Children = { select, resolve } };
        DockPanel.SetDock(commentTools, Dock.Bottom);
        thread.Children.Add(commentTools);
        thread.Children.Add(comments);
        page.Children.Add(new PaneSplit(files, thread, "1*,1,1*"));
        Content = DialogFooter.Page(page, DialogFooter.Bar(DialogFooter.Listed(DialogFooter.Cancel(Close, "Close"))));
        ReusedRows.Use(files, () =>
        {
            TextBlock row = new() { TextTrimming = TextTrimming.CharacterEllipsis };
            return row.Showing<FileChange>(file => row.Text = $"{file.Kind} · {Path.GetRelativePath(workspace, file.Path)}"
                + (file.Staged == StagedState.None ? "" : $" · {file.Staged} staged"));
        });
        ReusedRows.Use(comments, () =>
        {
            TextBlock row = new() { TextWrapping = TextWrapping.Wrap };
            return row.Showing<ShownComment>(item => row.Text = item.Comment.Location
                + (item.Comment.Resolved ? " · Resolved" : item.Outdated ? " · Outdated" : "") + $"\n{item.Comment.Text}");
        });
        ListKeys.Act(files, new ListActs { Open = () => IdeErrors.Observe(OpenDiffAsync()) });
        comparison.SelectionChanged += (_, _) => IdeErrors.Observe(GuardAsync(ReadAsync));
        Opened += (_, _) => IdeErrors.Observe(GuardAsync(ReadAsync));
        Closed += (_, _) => lifetime.Cancel();
    }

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
        files.ItemsSource = changes;
        comments.ItemsSource = shown;
        status.Text = $"{changes.Length} changed files · {gitStatus.Changes.Count} uncommitted · HEAD {GitHashes.Short(head)}";
        evidence.Text = task.Verification is { } result
            ? $"Observed in Pitstop · {result.Label} · {result.When.ToLocalTime():g}{(result.Identity == evidenceIdentity ? "" : " · Stale")}" : "No build verification recorded for this task.";
    }

    private async Task OpenDiffAsync()
    {
        Check();
        if (files.SelectedItem is not FileChange file || !Allowed(file.Path) || file.From is { } from && !Allowed(from))
        {
            return;
        }
        int mode = comparison.SelectedIndex;
        Close();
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
        if (!await dialog.ShowDialog<bool>(this))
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
            Close();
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
        status.Text = "Building the task's worktree…";
        await ReadAsync();
        string? before = evidenceIdentity;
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
