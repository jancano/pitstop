using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Pitstop.App.Agents;
using Pitstop.App.Docking;
using Pitstop.App.Editors;
using Pitstop.App.State;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Vcs;

namespace Pitstop.App.ToolWindows;

internal sealed partial class AgentWorkspaceView : DockPanel
{
    private readonly MainWindow window;
    private readonly AgentTasks store;
    private const double ReadingWidth = 752;
    private readonly ListBox conversation = new() { Name = "AgentConversation", MaxWidth = ReadingWidth, Background = Brushes.Transparent,
        BorderThickness = default, Margin = new Thickness(Gaps.Group, Gaps.Small), HorizontalAlignment = HorizontalAlignment.Stretch,
        Classes = { "agentTranscript" } };
    private readonly ObservableCollection<AgentEntry> entries = [];
    private readonly TextBlock detail = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        Classes = { StyleClasses.Muted, StyleClasses.Caption } };
    private readonly TextBlock status = new() { Name = "AgentWorkspaceStatus", TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Muted } };
    private readonly TextBox prompt = new() { Name = "AgentPrompt", AcceptsReturn = true, MinHeight = 64, MaxHeight = 172,
        TextWrapping = TextWrapping.Wrap, Classes = { "agentPrompt" } };
    private readonly TextBlock intro = new() { FontSize = 23, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock introHint = new() { Classes = { StyleClasses.Muted }, TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox newEnvironment = new() { ItemsSource = new[] { "This workspace", "New worktree" }, SelectedIndex = 0 };
    private readonly StackPanel approvals = new() { Name = "AgentApprovals", Spacing = Gaps.Small };
    private readonly ToolFlow attachments = new() { Spacing = Gaps.Small, Margin = new Thickness(Gaps.Wide, Gaps.Small, Gaps.Wide, 0), IsVisible = false };
    private readonly Grid page = new() { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
    private readonly ContentControl reviewPage = new() { IsVisible = false };
    private readonly StackPanel composer;
    private readonly StackPanel welcome;
    private readonly Border input;
    private readonly Button newest;
    private readonly Button create;
    private readonly Button configure;
    private readonly Button send;
    private readonly Button openWorktree;
    private readonly Button interrupt;
    private readonly Button attach;
    private readonly Button review;
    private readonly Button options;
    private AgentDraft newDraft = new();
    private ProjectSession bound;
    private string? repository;
    private Git? identityOf;
    private bool looking;
    private int rendering;
    private IReadOnlyList<AgentTask> availableTasks = [];
    private Guid? selectedId;
    private IAgentSession? observed;
    private bool closed;
    private bool busy;
    private bool composingNew;
    private bool atLatest = true;
    private bool turnRunning;
    private TaskReviewView? currentReview;

    internal AgentWorkspaceView(MainWindow window)
    {
        this.window = window;
        bound = window.Session;
        store = AgentTasks.At(window.StateFolder ?? StateStore.DefaultRoot);
        newProfile = AgentProfile.Find(window.Settings.Agents.DefaultProvider) ?? AgentProfile.Codex;
        newEnvironment.SelectedIndex = window.Settings.Agents.WorktreeByDefault ? 1 : 0;
        Classes.Add("agentWorkspace");
        create = new Button { Content = "New session", Classes = { "agentUtility" } };
        create.Click += (_, _) => NewSession();
        create.Name = "NewAgentSession";
        configure = ButtonFor("Configure…", () => CreateAsync(prompt.Text));
        configure.Classes.Add("agentUtility");
        send = ButtonFor("Send", SubmitAsync);
        send.Classes.Add(StyleClasses.Primary);
        ToolTip.SetTip(send, $"Send message ({new Keystroke(Key.Enter, Keystroke.Command).Notation()})");
        openWorktree = ButtonFor("Open Worktree", () => ForSelectedAsync(task =>
        {
            Open(task);
            return Task.CompletedTask;
        }));
        attach = ButtonFor("Attach Context…", () => AttachAsync(Selected));
        attach.Classes.Add("agentUtility");
        interrupt = ButtonFor("Interrupt", () => ForSelectedAsync(async task =>
        {
            if (store.Session(task.Id) is { } connection)
            {
                await connection.InterruptAsync(CancellationToken.None);
            }
        }));
        review = ButtonFor("Review Changes…", () => ForSelectedAsync(ReviewAsync));
        review.Classes.Add("agentUtility");
        options = ToolButtons.Small(IconKeys.More, "Session actions", ShowSessionActions);
        newest = new Button { Content = "Jump to latest", Classes = { "agentJump" }, IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(Gaps.Normal) };
        newest.Click += (_, _) => ScrollLatest();

        ReusedRows.Use(conversation, ConversationRow);
        conversation.ItemsSource = entries;
        AutomationProperties.SetName(prompt, "Message to Codex");
        AutomationProperties.SetName(newEnvironment, "New agent session location");
        Border header = BuildChatHeader();
        DockPanel promptTools = new() { Margin = new Thickness(Gaps.Normal, Gaps.Tight) };
        foreach (Button button in new[] { send, interrupt, openWorktree })
        {
            SetDock(button, Dock.Right);
            button.VerticalAlignment = VerticalAlignment.Bottom;
            promptTools.Children.Add(button);
        }
        ToolFlow promptChoices = new() { Spacing = Gaps.Tight, Children = { attach, newEnvironment } };
        promptChoices.Children.AddRange(BuildAgentPicker());
        promptChoices.Children.Add(composerAccess);
        promptTools.Children.Add(promptChoices);
        input = new Border { Name = "AgentComposer", Classes = { "agentComposer" }, Child = new StackPanel
        {
            Children = { attachments, prompt, new Border { Classes = { "agentComposerTools" }, Child = promptTools } },
        } };
        welcome = new StackPanel { MaxWidth = ReadingWidth, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, Gaps.Normal), Spacing = Gaps.Small, Children = { intro, introHint } };
        composer = new StackPanel { MaxWidth = ReadingWidth, Margin = new Thickness(Gaps.Group, 0, Gaps.Group, Gaps.Group),
            Spacing = Gaps.Small, Children = { welcome, approvals, status, input } };
        Panel transcript = new() { Children = { conversation, newest } };
        Grid.SetRow(transcript, 1);
        page.Children.Add(header);
        page.Children.Add(transcript);
        page.Children.Add(composer);
        Children.Add(new Panel { Children = { page, reviewPage } });
        prompt.TextChanged += (_, _) =>
        {
            Draft.Text = prompt.Text;
            RenderButtons();
        };
        AttachedToVisualTree += (_, _) =>
        {
            prompt.Text = Draft.Text;
            ShowAttachments();
        };
        status.IsVisible = false;
        status.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBlock.TextProperty)
            {
                status.IsVisible = !string.IsNullOrEmpty(status.Text);
            }
        };
        prompt.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == Keystroke.Command && send is { IsVisible: true, IsEnabled: true })
            {
                e.Handled = true;
                IdeErrors.Observe(RunAsync(SubmitAsync));
            }
        }, RoutingStrategies.Tunnel);
        conversation.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) =>
        {
            if (TranscriptScroll is { } scroll)
            {
                atLatest = scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y <= Gaps.Group;
                newest.IsVisible = !atLatest;
            }
        });
        store.Changed += StoreChanged;
        bound.Vcs.Refreshed += RepositoryChanged;
        window.Closed += (_, _) =>
        {
            closed = true;
            bound.Vcs.Refreshed -= RepositoryChanged;
            store.Changed -= StoreChanged;
            pickerLifetime.Cancel();
            CloseReview();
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
        CloseReview();
        identityOf = null;
        repository = null;
        sessionsFilter.Text = null;
        composingNew = false;
        newDraft = new();
        newEnvironment.SelectedIndex = window.Settings.Agents.WorktreeByDefault ? 1 : 0;
        RefreshTasks();
        IdeErrors.Observe(IdentifyAsync());
    }

    internal void PrepareAttachment(string instructions, string attachment)
    {
        CloseReview();
        if (bound.Folder is { } workspace && Selected is { } task && (task.Archived || !PathNames.Same(task.Workspace, workspace)))
        {
            NewSession();
        }
        newEnvironment.SelectedIndex = 0;
        AppendToDraft(instructions);
        AddAttachment("Editor selection", $"Context from the editor, supplied by the user\n{attachment}");
    }

    private async Task AttachAsync(AgentTask? task)
    {
        MainWindow host = task is null ? window : Host(task) ?? throw new IOException("Open the task's worktree to attach its context.");
        ProjectSession owner = host.Session;
        if (!owner.Trusted || owner.Folder is not { } workspace)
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
        ConfirmDialog dialog = new("Attach Task Context", $"Context from {Path.GetFileName(workspace)}. Review it before adding it to the draft.", "Add to Draft", detail: detail);
        if (await dialog.ShowDialog<bool>(window) && Selected?.Id == task?.Id && ReferenceEquals(host.Session, owner)
            && owner.Trusted && WorkspaceTrust.Trusts(workspace))
        {
            if (value is not null && kind.SelectedItem is string source)
            {
                AddAttachment(source, $"{source} from the task worktree\n{value}");
            }
            else
            {
                status.Text = "That context is unavailable in this worktree.";
            }
        }
    }

    internal AgentTask? Selected => selectedId is { } id ? store.Get(id) : null;

    private void AppendToDraft(string text)
    {
        prompt.Text = string.IsNullOrWhiteSpace(prompt.Text) ? text : $"{prompt.Text.TrimEnd()}\n\n{text}";
        prompt.Focus();
        prompt.CaretIndex = prompt.Text.Length;
    }

    private AgentDraft Draft => selectedId is { } id ? store.Draft(id) : newDraft;

    private void AddAttachment(string label, string text)
    {
        List<AgentDraftAttachment> items = Draft.Attachments;
        if (items.Count >= 5)
        {
            status.Text = "Remove an attachment before adding another.";
            return;
        }
        items.Add(new(label, text));
        ShowAttachments();
        prompt.Focus();
    }

    private void ShowAttachments()
    {
        List<AgentDraftAttachment> items = Draft.Attachments;
        attachments.IsVisible = items.Count > 0;
        attachments.Children.Clear();
        foreach (AgentDraftAttachment item in items)
        {
            Button remove = ToolButtons.Small(IconKeys.Close, $"Remove {item.Label}", () =>
            {
                items.Remove(item);
                ShowAttachments();
                prompt.Focus();
            });
            Border chip = new() { Classes = { "agentAttachment" }, Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = Gaps.Small, Children =
                    { new TextBlock { Text = item.Label, VerticalAlignment = VerticalAlignment.Center }, remove },
            } };
            attachments.Children.Add(chip);
        }
    }

    private static Control TaskRow()
    {
        TextBlock title = new() { TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock label = new() { TextTrimming = TextTrimming.CharacterEllipsis, Classes = { StyleClasses.Muted, StyleClasses.Caption } };
        return new StackPanel { Margin = new Thickness(0, Gaps.Tight), Children = { title, label } }.Showing<AgentTask>(task =>
        {
            title.Text = task.Title;
            string provider = AgentProfile.Find(task.Provider)?.Name ?? task.Provider;
            label.Text = task.Archived ? $"{provider} · Archived" : !Directory.Exists(task.Workspace) ? "Worktree unavailable"
                : task.Branch is { } branch ? $"{provider} · {branch}" : provider;
        });
    }

    private Control ConversationRow()
    {
        TextBlock role = new() { Classes = { StyleClasses.Caption, "agentAuthor" }, VerticalAlignment = VerticalAlignment.Center };
        Button copy = ToolButtons.Small(IconKeys.Copy, "Copy message");
        copy.Classes.Add("agentCopy");
        DockPanel label = new() { Children = { copy, role } };
        SetDock(copy, Dock.Right);
        StackPanel body = new() { Spacing = Gaps.Small };
        Expander activity = new() { Classes = { "agentActivity" }, Content = body };
        StackPanel content = new() { Spacing = Gaps.Tight };
        Border row = new() { Classes = { "agentMessage" }, Child = new Panel { Children = { content, activity } } };
        copy.Click += (_, _) => IdeErrors.Observe(CopyAsync());
        async Task CopyAsync()
        {
            if (row.DataContext is AgentEntry visible && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(visible.Text);
            }
        }
        return row.Showing<AgentEntry>(entry =>
        {
            bool message = entry.Kind is "You" or "Codex" or "Claude Code" or "Plan" or "Error";
            content.IsVisible = message;
            activity.IsVisible = !message;
            bool fromUser = entry.Kind == "You";
            row.Classes.Set("userMessage", fromUser);
            row.HorizontalAlignment = fromUser ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
            row.MaxWidth = fromUser ? 564 : double.PositiveInfinity;
            content.Children.Clear();
            activity.Content = null;
            activity.IsExpanded = false;
            if (message)
            {
                content.Children.Add(label);
                content.Children.Add(body);
            }
            else
            {
                activity.Header = entry.Kind;
                activity.Content = body;
            }
            role.Text = entry.Kind;
            body.Children.Clear();
            if (entry.Kind is "Codex" or "Claude Code" or "Plan")
            {
                Markdown.Render(Markdown.Parse(entry.Text).Take(120).ToArray(), body, new MarkdownPage(FollowSource) { LocalLinks = true });
            }
            else
            {
                body.Children.Add(new TextBlock { Text = entry.Text, TextWrapping = TextWrapping.Wrap });
            }
        });
    }

    private IReadOnlyList<MenuItem> SessionActions()
    {
        if (Selected is not { } task)
        {
            return [];
        }
        bool connected = store.Connected(task.Id);
        List<MenuItem> items = [];
        if (!task.Archived && Directory.Exists(task.Workspace))
        {
            items.Add(ListMenus.Item("Open Worktree", () => IdeErrors.Observe(RunAsync(() =>
            {
                Open(task);
                return Task.CompletedTask;
            }))));
            items.Add(connected
                ? ListMenus.Item("Disconnect", () => IdeErrors.Observe(RunAsync(() => store.StopAsync(task.Id, "Stopped"))))
                : ListMenus.Item(task.Thread is null ? "Connect" : "Resume Session", () => IdeErrors.Observe(RunAsync(() => ConnectAsync(task)))));
        }
        items.Add(ListMenus.Item(task.Archived ? "Restore Task" : "Archive", () => IdeErrors.Observe(RunAsync(async () =>
        {
            if (!task.Archived)
            {
                await store.StopAsync(task.Id, "Archived");
            }
            store.Save((store.Get(task.Id) ?? task) with { Archived = !task.Archived, State = task.Archived ? "Ready to resume" : "Archived" });
        }))));
        if (task.Archived)
        {
            items.Add(ListMenus.Item("Remove Task…", () => IdeErrors.Observe(RunAsync(() => ForgetAsync(task)))));
        }
        return items;
    }

    internal MenuFlyout? OpenSessionActions { get; private set; }

    private void ShowSessionActions()
    {
        MenuFlyout menu = new() { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (MenuItem item in SessionActions())
        {
            menu.Items.Add(item);
        }
        OpenSessionActions = menu;
        menu.Closed += (_, _) =>
        {
            if (OpenSessionActions == menu)
            {
                OpenSessionActions = null;
            }
        };
        menu.ShowAt(options);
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
        availableTasks = store.For(repository);
        AgentTask? selected = composingNew ? null : availableTasks.FirstOrDefault(task => task.Id == selectedId)
            ?? availableTasks.FirstOrDefault(task => bound.Folder is { } folder && PathNames.Same(task.Workspace, folder)) ?? availableTasks.FirstOrDefault();
        Choose(selected?.Id);
        RefreshSessionList();
    }

    private void Choose(Guid? id)
    {
        if (selectedId != id)
        {
            CloseReview();
            selectedId = id;
            prompt.Text = Draft.Text;
            status.Text = null;
            atLatest = true;
            entries.Clear();
            ShowAttachments();
            RefreshSessionList();
        }
        RenderSelection();
    }

    private void RenderSelection()
    {
        AgentTask? task = Selected;
        IAgentSession? session = task is null ? null : store.Session(task.Id);
        Observe(session);
        AgentView? view = session?.View();
        turnRunning = view?.Running == true;
        string? workspace = task?.Workspace ?? bound.Folder;
        string? location = workspace is null ? null : Path.GetFileName(workspace);
        string? state = task is null ? null : task.Archived ? "Archived" : !Directory.Exists(task.Workspace)
            ? "Worktree unavailable" : view?.State ?? task.State;
        sessionTitle.Text = task?.Title ?? location ?? "Agent Workspace";
        detail.Text = task is null || location is null ? null : task.Branch is { } branch ? $"{location}  /  {branch}" : location;
        detail.IsVisible = detail.Text is not null;
        ToolTip.SetTip(detail, workspace);
        sessionState.Text = turnRunning ? view?.Approvals.Count > 0 ? "Awaiting approval" : "Working"
            : state is "Archived" or "Worktree unavailable" or "Turn failed" or "Interrupted" ? state
            : task?.Thread is not null && session is null ? "Disconnected" : null;
        sessionState.IsVisible = sessionState.Text is not null;
        sessionState.Classes.Set("agentStateWorking", turnRunning);
        AgentEntry[] shown = view?.Entries.TakeLast(120).ToArray() ?? [];
        UpdateTranscript(shown);
        bool landing = shown.Length == 0;
        conversation.IsVisible = !landing;
        welcome.IsVisible = landing;
        newest.IsVisible = !landing && !atLatest;
        intro.Text = task?.Title ?? "New agent session";
        introHint.Text = task is null
            ? workspace is null ? "Open a workspace to start a conversation." : !bound.Trusted
                ? "Trust this workspace to start a conversation." : null
            : state is "Created" ? Host(task)?.Session.Trusted switch
            {
                null => "Open this task’s worktree to continue.",
                false => "Trust this worktree to start a conversation.",
                true => "Send a message to start.",
            }
                : !Directory.Exists(task.Workspace) ? "Worktree unavailable." : state;
        introHint.IsVisible = introHint.Text is not null;
        composerAccess.Text = CurrentProfile.WorkspaceTools ? Policy(task?.Permission ?? DefaultPermission) : "Attached context";
        ToolTip.SetTip(composerAccess, CurrentProfile.WorkspaceTools
            ? "Workspace permission for this session" : "Claude Code uses the context you attach");
        Grid.SetRow(composer, landing ? 1 : 2);
        composer.VerticalAlignment = landing ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        prompt.PlaceholderText = landing ? $"Describe the task for {CurrentProfile.Name}" : "Write a follow-up";
        AutomationProperties.SetName(prompt, $"Message to {CurrentProfile.Name}");
        UpdateAgentPicker();
        approvals.Children.Clear();
        if (task is not null && session is not null && view is not null)
        {
            foreach (AgentApproval request in view.Approvals.Take(4))
            {
                Button allow = ButtonFor("Allow Once", () => session.DecideAsync(request.Id, true, CancellationToken.None));
                Button deny = ButtonFor("Deny", () => session.DecideAsync(request.Id, false, CancellationToken.None));
                approvals.Children.Add(new Border { Classes = { "agentApproval" }, Child = new StackPanel { Spacing = Gaps.Small, Children =
                {
                    new TextBlock { Text = request.Kind, Classes = { StyleClasses.Strong }, TextWrapping = TextWrapping.Wrap },
                    FormRows.Note($"{request.Folder ?? task.Workspace}\n{request.Description}\n{request.Reason}"),
                    new ToolFlow { Spacing = Gaps.Small, Children = { allow, deny } },
                } } });
            }
        }
        RenderButtons();
    }

    private void RenderButtons()
    {
        AgentTask? task = Selected;
        bool present = task is not null && Directory.Exists(task.Workspace);
        bool canCreate = bound.Folder is not null && bound.Trusted;
        bool active = task is null ? canCreate : task is { Archived: false } && present;
        MainWindow? host = task is null ? window : Host(task);
        bool needsWorktree = task is { Archived: false } && present && host is null;
        create.IsEnabled = !busy && canCreate;
        create.IsVisible = availableTasks.Count > 0;
        newFromPanel.IsEnabled = create.IsEnabled;
        sessionRows.IsEnabled = !busy;
        configure.IsVisible = task is null && canCreate;
        configure.IsEnabled = !busy;
        newEnvironment.IsVisible = task is null && canCreate && bound.Vcs.Repository is not null;
        newEnvironment.IsEnabled = !busy;
        send.IsVisible = active && !turnRunning && !needsWorktree;
        openWorktree.IsVisible = needsWorktree;
        openWorktree.IsEnabled = !busy;
        send.IsEnabled = !busy && active && host?.Session.Trusted == true && !string.IsNullOrWhiteSpace(prompt.Text);
        attach.IsVisible = active;
        attach.IsEnabled = !busy && active && host?.Session.Trusted == true;
        interrupt.IsVisible = turnRunning;
        interrupt.IsEnabled = !busy && turnRunning;
        review.IsVisible = task is not null && (host?.Vcs.Repository is not null || task.BaseCommit is not null);
        review.IsEnabled = !busy && present;
        options.IsVisible = task is not null;
        options.IsEnabled = !busy;
        prompt.IsEnabled = active;
        input.IsVisible = active;
        UpdatePickerAvailability(active);
    }

    private ScrollViewer? TranscriptScroll => conversation.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    private void UpdateTranscript(AgentEntry[] shown)
    {
        bool follow = atLatest;
        bool changed = false;
        for (int index = 0; index < shown.Length; index++)
        {
            if (index >= entries.Count)
            {
                entries.Add(shown[index]);
                changed = true;
            }
            else if (entries[index] != shown[index])
            {
                entries[index] = shown[index];
                changed = true;
            }
        }
        while (entries.Count > shown.Length)
        {
            entries.RemoveAt(entries.Count - 1);
            changed = true;
        }
        if (follow && changed)
        {
            Dispatcher.UIThread.Post(ScrollLatest, DispatcherPriority.Loaded);
        }
    }

    private void ScrollLatest()
    {
        if (conversation.IsEffectivelyVisible && entries.Count > 0)
        {
            conversation.ScrollIntoView(entries.Count - 1);
            TranscriptScroll?.ScrollToEnd();
        }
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

    private AgentPermission DefaultPermission => !CurrentProfile.WorkspaceTools || window.Settings.Agents.ReadOnlyByDefault
        ? AgentPermission.ReadOnly : AgentPermission.WorkspaceWrite;

    private static string Policy(AgentPermission permission) => permission == AgentPermission.ReadOnly ? "Read-only" : "Workspace editing";

    private void NewSession()
    {
        composingNew = true;
        Choose(null);
        prompt.Focus();
    }

    private async Task SubmitAsync()
    {
        if (Selected is { } task)
        {
            await SendAsync(task);
            return;
        }
        ProjectSession owner = bound;
        if (owner.Folder is not { } workspace || !owner.Trusted || prompt.Text?.Trim() is not { Length: > 0 } text)
        {
            return;
        }
        Git? git = owner.Vcs.Repository;
        if (git is not null && newEnvironment.SelectedIndex == 1)
        {
            await CreateAsync(text);
            return;
        }
        GitWorktreeSet? worktrees = git is null ? null : await BackgroundWork.Run(() => git.WorktreesAsync());
        if (owner != bound || !owner.Trusted || closed)
        {
            return;
        }
        Guid id = Guid.NewGuid();
        GitWorktree? tree = worktrees?.Worktrees.FirstOrDefault(candidate => PathNames.Same(candidate.Path, workspace));
        AgentProfile profile = CurrentProfile;
        AgentTurnOptions turn = CurrentOptions;
        AgentTask created = Record(new AgentTaskRequest(id, DraftTitle(text), text, AgentEnvironment.Current, turn.Model,
            "HEAD", workspace, null, DefaultPermission, profile.WorkspaceTools) { Provider = profile, Effort = turn.Effort },
            worktrees?.CommonDirectory ?? workspace, tree);
        await SendAsync(created);
    }

    internal static string DraftTitle(string text)
    {
        string title = text.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) ?? "New agent session";
        return title.Length <= 72 ? title : title[..72].TrimEnd() + "…";
    }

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
        NewAgentTaskDialog dialog = new(workspace, worktrees, state, window.Settings.Agents with { WorktreeByDefault = newEnvironment.SelectedIndex == 1 },
            draft, CurrentProfile, CurrentOptions);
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
        if (request.Environment != AgentEnvironment.Current && tree is not { Exists: true })
        {
            throw new IOException("The selected linked worktree is no longer available.");
        }
        if (closed || owner != bound || !owner.Trusted)
        {
            return;
        }
        Record(request, worktrees?.CommonDirectory ?? workspace, tree);
        prompt.Focus();
    }

    private AgentTask Record(AgentTaskRequest request, string identity, GitWorktree? tree)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        AgentTask newTask = new(request.Id, request.Title, identity, PathNames.Canonical(request.WorktreePath!), tree?.Branch, tree?.Head,
            request.Provider.Id, request.Model, request.Permission, request.UseMcp, now, now) { Effort = request.Effort };
        repository = newTask.Repository;
        composingNew = true;
        store.Add(newTask);
        AgentDraft draft = store.Draft(newTask.Id);
        draft.Text = request.Instructions;
        draft.Attachments.AddRange(newDraft.Attachments);
        newDraft = new();
        SelectTask(newTask);
        return newTask;
    }

    private async Task<IAgentSession> ConnectAsync(AgentTask task)
    {
        MainWindow? host = Host(task);
        if (host is null)
        {
            Open(task);
            throw new IOException("The task's worktree is opening. Trust it in its window, then start the session.");
        }
        status.Text = $"Connecting to {AgentProfile.Find(task.Provider)?.Name ?? task.Provider}…";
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
        AgentDraft draft = store.Draft(task.Id);
        List<AgentDraftAttachment> items = draft.Attachments;
        AgentDraftAttachment[] submitted = [.. items];
        string payload = string.Join("\n\n", items.Select(item => item.Text).Prepend(text));
        if (payload.Length > 60_000)
        {
            status.Text = "Shorten the message or remove attachments to stay within 60,000 characters.";
            return;
        }
        AgentTurnOptions turn = draft.Options ?? new(task.Model, task.Effort);
        bool resetModel = task.Provider == AgentProfile.Codex.Id && task.Model is not null && turn.Model is null;
        bool resetEffort = task.Provider == AgentProfile.Codex.Id && task.Effort is not null && turn.Effort is null;
        if (resetModel || resetEffort)
        {
            await LoadModelsAsync();
        }
        AgentTurnOptions requested = ResolveTurn(task, turn);
        if (resetModel && requested.Model is null || resetEffort && requested.Effort is null)
        {
            status.Text = "Codex did not report a default for this selection. Choose an explicit model and effort.";
            return;
        }
        IAgentSession session = await ConnectAsync(task);
        await session.SendAsync(payload, CancellationToken.None, requested);
        if (store.Get(task.Id) is { } saved && (saved.Model != turn.Model || saved.Effort != turn.Effort))
        {
            store.Save(saved with { Model = turn.Model, Effort = turn.Effort });
        }
        if (draft.Text?.Trim() == text && items.SequenceEqual(submitted))
        {
            draft.Text = null;
            items.Clear();
            if (selectedId == task.Id && prompt.Text?.Trim() == text)
            {
                prompt.Text = null;
                ShowAttachments();
            }
        }
        if (selectedId == task.Id)
        {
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
            ShowTaskIn(host);
        }
        else
        {
            PitstopApp.OpenProject(task.Workspace, OpenTarget.NewWindow, window, ShowTaskIn);
        }

        void ShowTaskIn(MainWindow target)
        {
            target.ShowToolWindow(ToolWindowIds.AgentWorkspace);
            if (target.DockHost[ToolWindowIds.AgentWorkspace].Content is AgentWorkspaceView view)
            {
                view.SelectTask(task);
            }
        }
    }

    private void SelectTask(AgentTask task)
    {
        composingNew = false;
        Choose(task.Id);
        prompt.Text = Draft.Text;
        ShowAttachments();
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
        ToolWindow place = host.DockHost[ToolWindowIds.AgentWorkspace];
        host.ShowToolWindow(ToolWindowIds.AgentWorkspace);
        if (place.Content is AgentWorkspaceView target)
        {
            await target.ShowReviewAsync(task);
        }
    }

    private async Task ShowReviewAsync(AgentTask task)
    {
        CloseReview();
        TaskReviewView view = new(window, store, task, () =>
        {
            CloseReview();
            prompt.Focus();
        }, feedback =>
        {
            CloseReview();
            SelectTask(task);
            AppendToDraft(feedback);
        });
        currentReview = view;
        reviewPage.Content = view;
        reviewPage.IsVisible = true;
        page.IsVisible = false;
        await view.LoadAsync();
    }

    private void CloseReview()
    {
        currentReview?.Cancel();
        currentReview = null;
        reviewPage.Content = null;
        reviewPage.IsVisible = false;
        page.IsVisible = true;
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
