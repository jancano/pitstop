using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Pitstop.App.Agents;
using Pitstop.App.Editors;
using Pitstop.App.State;
using Pitstop.Core;
using Pitstop.Vcs;

namespace Pitstop.App.ToolWindows;

internal sealed class AgentWorkspaceView : DockPanel
{
    private readonly MainWindow window;
    private readonly AgentTasks store;
    private readonly ListBox tasks = new() { Name = "AgentTasks", MaxHeight = 120, Margin = new Thickness(0, 0, 0, Gaps.Small), Classes = { StyleClasses.Tree } };
    private readonly ListBox conversation = new() { Name = "AgentConversation", Classes = { StyleClasses.Tree } };
    private readonly TextBlock heading = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Muted, StyleClasses.Caption } };
    private readonly TextBlock status = new() { Name = "AgentWorkspaceStatus", TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Muted } };
    private readonly TextBox prompt = new() { Name = "AgentPrompt", AcceptsReturn = true, MinHeight = 62, MaxHeight = 132,
        TextWrapping = TextWrapping.Wrap, PlaceholderText = "Write instructions or follow-up feedback" };
    private readonly StackPanel approvals = new() { Name = "AgentApprovals", Spacing = Gaps.Small };
    private readonly Button create;
    private readonly Button open;
    private readonly Button connect;
    private readonly Button send;
    private readonly Button interrupt;
    private readonly Button attach;
    private readonly Button stop;
    private readonly Button review;
    private readonly Button archive;
    private readonly Button forget;
    private readonly Button copy;
    private readonly Dictionary<Guid, string> drafts = [];
    private ProjectSession bound;
    private string? repository;
    private Git? identityOf;
    private bool looking;
    private int rendering;
    private bool selecting;
    private Guid? selectedId;
    private IAgentSession? observed;
    private bool closed;
    private bool busy;

    internal AgentWorkspaceView(MainWindow window)
    {
        this.window = window;
        bound = window.Session;
        store = AgentTasks.At(window.StateFolder ?? StateStore.DefaultRoot);
        Margin = new Thickness(Gaps.Small);
        create = ButtonFor("New Task…", () => CreateAsync());
        open = ButtonFor("Open Worktree", () => ForSelectedAsync(task => { Open(task); return Task.CompletedTask; }));
        connect = ButtonFor("Start Session", () => ForSelectedAsync(async task => { await ConnectAsync(task); }));
        send = ButtonFor("Send", () => ForSelectedAsync(SendAsync));
        send.Classes.Add(StyleClasses.Primary);
        attach = ButtonFor("Attach Context…", () => ForSelectedAsync(AttachAsync));
        interrupt = ButtonFor("Interrupt", () => ForSelectedAsync(async task =>
        {
            if (store.Session(task.Id) is { } connection)
            {
                await connection.InterruptAsync(CancellationToken.None);
            }
        }));
        stop = ButtonFor("Stop Session", () => ForSelectedAsync(task => store.StopAsync(task.Id, "Stopped")));
        review = ButtonFor("Review Changes…", () => ForSelectedAsync(ReviewAsync));
        archive = ButtonFor("Archive", () => ForSelectedAsync(async task =>
        {
            if (!task.Archived)
            {
                await store.StopAsync(task.Id, "Archived");
            }
            store.Save((store.Get(task.Id) ?? task) with { Archived = !task.Archived, State = task.Archived ? "Ready to resume" : "Archived" });
        }));
        forget = ButtonFor("Remove Task…", () => ForSelectedAsync(ForgetAsync));
        copy = ButtonFor("Copy", async () =>
        {
            if (conversation.SelectedItem is AgentEntry entry && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(entry.Text);
            }
        });

        ReusedRows.Use(tasks, TaskRow);
        ReusedRows.Use(conversation, ConversationRow);
        ToolFlow toolbar = new() { Spacing = Gaps.Small, Children = { create, open, connect, stop, review, archive, forget } };
        StackPanel top = new() { Spacing = Gaps.Small, Children = { toolbar, heading, detail } };
        StackPanel foot = new() { Spacing = Gaps.Small, Children =
            { approvals, status, prompt, new ToolFlow { Spacing = Gaps.Small, Children = { send, attach, interrupt, copy } } } };
        SetDock(top, Dock.Top);
        SetDock(foot, Dock.Bottom);
        Children.Add(top);
        Children.Add(foot);
        DockPanel.SetDock(tasks, Dock.Top);
        Children.Add(new DockPanel { Children = { tasks, conversation } });
        tasks.SelectionChanged += (_, _) =>
        {
            if (!selecting)
            {
                Choose((tasks.SelectedItem as AgentTask)?.Id);
            }
        };
        conversation.SelectionChanged += (_, _) => copy.IsEnabled = conversation.SelectedItem is AgentEntry;
        store.Changed += StoreChanged;
        bound.Vcs.Refreshed += RepositoryChanged;
        window.Closed += (_, _) =>
        {
            closed = true;
            bound.Vcs.Refreshed -= RepositoryChanged;
            store.Changed -= StoreChanged;
            Observe(null);
        };
        IdeErrors.Observe(IdentifyAsync());
        RenderSelection();
    }

    internal void Bind(ProjectSession next)
    {
        bound.Vcs.Refreshed -= RepositoryChanged;
        bound = next;
        bound.Vcs.Refreshed += RepositoryChanged;
        identityOf = null;
        repository = null;
        RefreshTasks();
        IdeErrors.Observe(IdentifyAsync());
    }

    internal void PrepareAttachment(string instructions, string attachment)
    {
        string text = $"{instructions}\n\nContext from the editor, supplied by the user\n{attachment}";
        if (bound.Folder is { } workspace && Selected is { } task && !task.Archived && PathNames.Same(task.Workspace, workspace))
        {
            prompt.Text = string.IsNullOrWhiteSpace(prompt.Text) ? text : $"{prompt.Text.TrimEnd()}\n\n{text}";
            prompt.Focus();
        }
        else
        {
            IdeErrors.Observe(RunAsync(() => CreateAsync(text)));
        }
    }

    private async Task AttachAsync(AgentTask task)
    {
        MainWindow host = Host(task) ?? throw new IOException("Open the task's worktree to attach its context.");
        ProjectSession owner = host.Session;
        if (!owner.Trusted)
        {
            throw new IOException("Trust the task's worktree before attaching its context.");
        }
        ComboBox kind = new FormDropDown { ItemsSource = new[] { "Editor Selection", "Native Context", "Current File Problems" }, SelectedIndex = 0 };
        TextBox preview = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 190 };
        string? value = null;
        void Preview()
        {
            value = kind.SelectedItem is string source ? host.AgentAttachment(source) : null;
            preview.Text = value ?? "That context is unavailable in this worktree.";
        }
        Preview();
        kind.SelectionChanged += (_, _) => Preview();
        StackPanel detail = new() { Spacing = Gaps.Small, Children = { kind, preview } };
        ConfirmDialog dialog = new("Attach Task Context", $"Context from {Path.GetFileName(task.Workspace)}. Review it before adding it to the draft.", "Add to Draft", detail: detail);
        if (await dialog.ShowDialog<bool>(window) && value is not null && Selected?.Id == task.Id && ReferenceEquals(host.Session, owner)
            && owner.Trusted && WorkspaceTrust.Trusts(task.Workspace))
        {
            string text = $"{kind.SelectedItem} from the task worktree\n{value}";
            prompt.Text = string.IsNullOrWhiteSpace(prompt.Text) ? text : $"{prompt.Text.TrimEnd()}\n\n{text}";
            prompt.Focus();
        }
    }

    private AgentTask? Selected => selectedId is { } id ? store.Get(id) : null;

    private static Control TaskRow()
    {
        TextBlock title = new() { TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock label = new() { TextTrimming = TextTrimming.CharacterEllipsis, Classes = { StyleClasses.Muted, StyleClasses.Caption } };
        return new StackPanel { Margin = new Thickness(0, Gaps.Tight), Children = { title, label } }.Showing<AgentTask>(task =>
        {
            title.Text = task.Title;
            label.Text = task.Archived ? "Archived" : !Directory.Exists(task.Workspace) ? "Worktree unavailable" : task.Branch ?? task.State;
        });
    }

    private Control ConversationRow()
    {
        TextBlock role = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption } };
        StackPanel body = new() { Spacing = Gaps.Tight };
        return new StackPanel { Margin = new Thickness(Gaps.Small, Gaps.Small), Spacing = Gaps.Tight, Children = { role, body } }.Showing<AgentEntry>(entry =>
        {
            role.Text = entry.Kind;
            body.Children.Clear();
            if (entry.Kind == "Codex" && entry.Text.Length <= 8000)
            {
                Markdown.Render(Markdown.Parse(entry.Text).Take(120).ToArray(), body, new MarkdownPage(FollowSource) { LocalLinks = true });
            }
            else
            {
                body.Children.Add(new TextBlock { Text = entry.Text, TextWrapping = TextWrapping.Wrap });
            }
        });
    }

    private void FollowSource(Uri link)
    {
        if (link.IsAbsoluteUri || Selected is not { } task)
        {
            return;
        }
        try
        {
            string value = Uri.UnescapeDataString(link.OriginalString);
            string[] parts = value.Split('#', 2);
            string path = PathNames.Canonical(Path.GetFullPath(parts[0], task.Workspace));
            if (PathNames.IsUnder(path, task.Workspace) && File.Exists(path) && Host(task) is { } host && host.Session.Trusted)
            {
                int line = parts.Length == 2 && parts[1].StartsWith('L') && int.TryParse(parts[1].AsSpan(1), out int number) ? Math.Max(0, number - 1) : 0;
                host.NavigateTo(path, new Pitstop.Text.TextPosition(line, 0));
            }
        }
        catch (Exception issue) when (issue is IOException or ArgumentException or UriFormatException) { }
    }

    private Button ButtonFor(string title, Func<Task> command)
    {
        Button button = new() { Content = title };
        button.Click += (_, _) => IdeErrors.Observe(RunAsync(command));
        return button;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy || closed)
        {
            return;
        }
        busy = true;
        status.Text = null;
        RenderButtons();
        try
        {
            await action();
        }
        catch (Exception issue) when (issue is IOException or ArgumentException or UnauthorizedAccessException or Win32Exception
            or UntrustedFolderException or OperationCanceledException or System.Net.Sockets.SocketException)
        {
            status.Text = issue is OperationCanceledException ? "The task operation ended." : issue.Message;
        }
        finally
        {
            busy = false;
            RenderSelection();
        }
    }

    private void StoreChanged(object? sender, EventArgs args) => RefreshTasks();
    private void RepositoryChanged(object? sender, EventArgs args) => IdeErrors.Observe(IdentifyAsync());

    private async Task IdentifyAsync()
    {
        if (closed || looking || bound.Folder is not { } folder)
        {
            return;
        }
        Git? git = bound.Vcs.Repository;
        if (repository is not null && ReferenceEquals(identityOf, git))
        {
            return;
        }
        ProjectSession owner = bound;
        looking = true;
        try
        {
            string identity = folder;
            if (git is not null && owner.Trusted)
            {
                identity = await BackgroundWork.Run(async () => (await git.WorktreesAsync()).CommonDirectory);
            }
            if (ReferenceEquals(owner, bound) && !closed)
            {
                repository = identity;
                identityOf = git;
                RefreshTasks();
            }
        }
        catch (Exception issue) when (issue is IOException or UntrustedFolderException or UnauthorizedAccessException)
        {
            status.Text = issue.Message;
        }
        finally
        {
            looking = false;
            if (owner != bound)
            {
                IdeErrors.Observe(IdentifyAsync());
            }
        }
    }

    private void RefreshTasks()
    {
        if (closed)
        {
            return;
        }
        selecting = true;
        IReadOnlyList<AgentTask> list = store.For(repository);
        tasks.ItemsSource = list;
        AgentTask? selected = list.FirstOrDefault(task => task.Id == selectedId) ?? list.FirstOrDefault();
        tasks.SelectedItem = selected;
        selecting = false;
        Choose(selected?.Id);
    }

    private void Choose(Guid? id)
    {
        if (selectedId != id)
        {
            if (selectedId is { } before)
            {
                drafts[before] = prompt.Text ?? "";
            }
            selectedId = id;
            prompt.Text = id is { } next ? drafts.GetValueOrDefault(next) : null;
            status.Text = null;
        }
        RenderSelection();
    }

    private void RenderSelection()
    {
        AgentTask? task = Selected;
        IAgentSession? session = task is null ? null : store.Session(task.Id);
        Observe(session);
        AgentView? view = session?.View();
        heading.Text = task?.Title ?? "Agent Workspace";
        detail.Text = task is null ? "Create a task to work with Codex in this workspace or an independent Git worktree."
            : $"{task.Branch ?? Path.GetFileName(task.Workspace)} · {(task.Permission == AgentPermission.ReadOnly ? "Read-only" : "Workspace editing")} · "
                + (task.Archived ? "Archived" : !Directory.Exists(task.Workspace) ? "Worktree unavailable" : view?.State ?? task.State);
        ToolTip.SetTip(detail, task?.Workspace);
        AgentEntry[] shown = view?.Entries.TakeLast(120).ToArray() ?? [];
        AgentEntry? was = conversation.SelectedItem as AgentEntry;
        conversation.ItemsSource = shown;
        if (was is not null && shown.Contains(was))
        {
            conversation.SelectedItem = was;
        }
        else if (shown.LastOrDefault() is { } newest)
        {
            conversation.ScrollIntoView(newest);
        }
        approvals.Children.Clear();
        if (task is not null && session is not null && view is not null)
        {
            foreach (AgentApproval request in view.Approvals.Take(4))
            {
                Button allow = ButtonFor("Allow Once", () => session.DecideAsync(request.Id, true, CancellationToken.None));
                Button deny = ButtonFor("Deny", () => session.DecideAsync(request.Id, false, CancellationToken.None));
                approvals.Children.Add(new StackPanel { Spacing = Gaps.Tight, Children =
                {
                    FormRows.Note($"Codex approval · {task.Title}\n{request.Kind} · {request.Folder ?? task.Workspace}\n{request.Description}\n{request.Reason}"),
                    new ToolFlow { Spacing = Gaps.Small, Children = { allow, deny } },
                } });
            }
        }
        RenderButtons();
    }

    private void RenderButtons()
    {
        AgentTask? task = Selected;
        bool present = task is not null && Directory.Exists(task.Workspace);
        bool active = task is { Archived: false } && present;
        bool connected = task is not null && store.Connected(task.Id);
        bool running = observed?.View().Running == true;
        create.IsEnabled = !busy && bound.Folder is not null && bound.Trusted;
        open.IsEnabled = !busy && present;
        connect.IsEnabled = !busy && active && !connected;
        connect.IsVisible = !connected;
        connect.Content = task?.Thread is null ? "Start Session" : "Resume Session";
        send.IsEnabled = !busy && active && !running;
        attach.IsEnabled = !busy && active;
        interrupt.IsEnabled = !busy && running;
        stop.IsEnabled = !busy && connected;
        stop.IsVisible = connected;
        review.IsEnabled = !busy && present;
        archive.IsEnabled = !busy && task is not null;
        archive.Content = task?.Archived == true ? "Restore Task" : "Archive";
        forget.IsEnabled = !busy && task?.Archived == true;
        forget.IsVisible = task?.Archived == true;
        copy.IsEnabled = conversation.SelectedItem is AgentEntry;
        prompt.IsEnabled = active;
    }

    private void Observe(IAgentSession? session)
    {
        if (ReferenceEquals(session, observed))
        {
            return;
        }
        if (observed is not null)
        {
            observed.Changed -= SessionChanged;
        }
        observed = session;
        if (observed is not null)
        {
            observed.Changed += SessionChanged;
        }
    }

    private void SessionChanged(object? sender, EventArgs args)
    {
        if (Interlocked.Exchange(ref rendering, 1) != 0)
        {
            return;
        }
        // A streaming turn outlives keyboard or layout waits. Coalesce tokens into one update.
        _ = BackgroundWork.Unheld(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(90)).ConfigureAwait(false);
            UiThread.Post(() =>
            {
                Interlocked.Exchange(ref rendering, 0);
                if (!closed)
                {
                    RenderSelection();
                }
            });
        });
    }

    private Task ForSelectedAsync(Func<AgentTask, Task> action) => Selected is { } task ? action(task) : Task.CompletedTask;

    private async Task CreateAsync(string? draft = null)
    {
        ProjectSession owner = bound;
        if (owner.Folder is not { } workspace || !owner.Trusted)
        {
            return;
        }
        Git? git = owner.Vcs.Repository;
        GitWorktreeSet? worktrees = git is null ? null : await BackgroundWork.Run(() => git.WorktreesAsync());
        if (owner != bound)
        {
            return;
        }
        string state = window.StateFolder ?? StateStore.DefaultRoot;
        NewAgentTaskDialog dialog = new(workspace, worktrees, state, window.Settings.Agents, draft, restrictToCurrent: draft is not null);
        if (await dialog.ShowDialog<AgentTaskRequest?>(window) is not { } request || owner != bound || !owner.Trusted)
        {
            return;
        }
        GitWorktree? tree = request.Environment switch
        {
            AgentEnvironment.NewWorktree when git is not null => await BackgroundWork.Run(() => git.AddWorktreeAsync(request.WorktreePath!, request.Revision,
                request.Branch, checkoutExistingBranch: false)),
            _ => worktrees?.Worktrees.FirstOrDefault(candidate => request.WorktreePath is { } path && PathNames.Same(candidate.Path, path)),
        };
        string chosen = PathNames.Canonical(request.WorktreePath!);
        if (request.Environment != AgentEnvironment.Current && tree is not { Exists: true })
        {
            throw new IOException("The selected linked worktree is no longer available.");
        }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        AgentTask newTask = new(request.Id, request.Title, worktrees?.CommonDirectory ?? workspace, chosen, tree?.Branch, tree?.Head, "codex", request.Model,
            request.Permission, request.UseMcp, now, now);
        repository = newTask.Repository;
        store.Add(newTask);
        drafts[newTask.Id] = request.Instructions;
        tasks.SelectedItem = store.For(repository).FirstOrDefault(task => task.Id == newTask.Id);
        Choose(newTask.Id);
        prompt.Text = request.Instructions;
        prompt.Focus();
    }

    private async Task<IAgentSession> ConnectAsync(AgentTask task)
    {
        MainWindow? host = Host(task);
        if (host is null)
        {
            Open(task);
            throw new IOException("The task's worktree is opening. Trust it in its window, then start the session.");
        }
        status.Text = "Connecting to Codex…";
        IAgentSession connection = await store.ConnectAsync(task, host, window.Settings.Agents, CancellationToken.None);
        if (selectedId == task.Id)
        {
            status.Text = null;
        }
        return connection;
    }

    private async Task SendAsync(AgentTask task)
    {
        if (prompt.Text?.Trim() is not { Length: > 0 } text)
        {
            status.Text = "Enter a prompt to send to this task.";
            return;
        }
        IAgentSession session = await ConnectAsync(task);
        await session.SendAsync(text, CancellationToken.None);
        if (selectedId == task.Id)
        {
            if (prompt.Text?.Trim() == text)
            {
                prompt.Text = null;
                drafts.Remove(task.Id);
            }
            status.Text = null;
        }
    }

    private MainWindow? Host(AgentTask task) => new[] { window }.Concat(PitstopApp.Windows).FirstOrDefault(candidate => candidate.Session.Folder is { } root
        && PathNames.Same(root, task.Workspace) && !candidate.Session.IsEnded);

    private void Open(AgentTask task)
    {
        if (!Directory.Exists(task.Workspace))
        {
            throw new IOException("The task's worktree is unavailable. Use Git Worktrees to inspect its registration.");
        }
        if (Host(task) is { } host)
        {
            PitstopApp.BringForward(host);
        }
        else
        {
            PitstopApp.OpenProject(task.Workspace, OpenTarget.NewWindow, window);
        }
    }

    private async Task ReviewAsync(AgentTask task)
    {
        MainWindow? host = Host(task);
        if (host is null)
        {
            Open(task);
            status.Text = "Open and trust the worktree before reviewing its changes.";
            return;
        }
        TaskReviewDialog dialog = new(host, store, task, feedback =>
        {
            if (selectedId == task.Id)
            {
                prompt.Text = feedback;
                prompt.Focus();
            }
        });
        await dialog.ShowDialog(host);
    }

    private async Task ForgetAsync(AgentTask task)
    {
        ConfirmDialog confirm = new("Remove Agent Task", "Remove this task's local metadata? The worktree, branch and provider conversation are kept.", "Remove Task");
        if (await confirm.ShowDialog<bool>(window))
        {
            store.RemoveArchived(task.Id);
        }
    }
}
