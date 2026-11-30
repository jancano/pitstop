using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Pitstop.App.Agents;

namespace Pitstop.App.ToolWindows;

internal sealed partial class AgentWorkspaceView
{
    private readonly TextBlock sessionTitle = new() { Classes = { "agentSessionTitle" }, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock sessionState = new() { Classes = { "agentSessionState" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock composerAccess = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption },
        Margin = new Thickness(Gaps.Small, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox sessionsFilter = SearchBox.Of("Filter sessions");
    private readonly ListBox sessionRows = new() { Name = "AgentSessionRows", Classes = { StyleClasses.Tree, "agentSessionRows" } };
    private readonly EmptyState noSessions = new("No sessions yet");
    private readonly Button newFromPanel = new() { Content = "New session" };
    private readonly RowIcon compactCreate = RowIcon.Glyph(IconKeys.Add);

    private Border BuildChatHeader()
    {
        newEnvironment.Classes.Add("agentPicker");
        ToolTip.SetTip(create, "New session");
        AutomationProperties.SetName(create, "New session");
        StackPanel identity = new() { VerticalAlignment = VerticalAlignment.Center, Children = { sessionTitle, detail } };
        ToolFlow actions = new() { Spacing = Gaps.Small, Children = { sessionState, configure, review, options } };
        Grid strip = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = Gaps.Normal,
            Children = { create, identity, actions } };
        Grid.SetColumn(identity, 1);
        Grid.SetColumn(actions, 2);
        SizeChanged += (_, _) => create.Content = Bounds.Width < 620 ? compactCreate : "New session";
        return new Border { Classes = { "agentHeader", "agentChatHeader" }, Child = strip };
    }

    internal Control BuildSessionsPanel()
    {
        sessionsFilter.Name = "AgentSessionFilter";
        AutomationProperties.SetName(sessionRows, "Sessions in this repository");
        ReusedRows.Use(sessionRows, TaskRow);
        sessionsFilter.TextChanged += (_, _) => RefreshSessionList();
        sessionsFilter.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(sessionsFilter.Text))
            {
                sessionsFilter.Text = null;
                e.Handled = true;
            }
            else if (e.Key == Key.Down && sessionRows.ItemCount > 0)
            {
                ListKeys.Hold(sessionRows, chooseFirst: true);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        ListKeys.Act(sessionRows, new ListActs { Open = () => OpenConversation(sessionRows.SelectedItem as AgentTask) });
        sessionRows.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left
                && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is AgentTask task)
            {
                OpenConversation(task);
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        newFromPanel.Click += (_, _) =>
        {
            window.ShowToolWindow(ToolWindowIds.AgentWorkspace);
            NewSession();
        };
        StackPanel sessionControls = new() { Margin = new Thickness(Gaps.Normal), Spacing = Gaps.Small, Children =
        {
            newFromPanel, sessionsFilter,
        } };
        SetDock(sessionControls, Dock.Top);
        RefreshSessionList();
        return new DockPanel { Name = "AgentSessionsPanel", Children = { sessionControls, new Panel { Children = { sessionRows, noSessions } } } };
    }

    private void OpenConversation(AgentTask? task)
    {
        if (busy || closed || task is null)
        {
            return;
        }
        CloseReview();
        if (selectedId != task.Id)
        {
            SelectTask(task);
        }
        window.ShowToolWindow(ToolWindowIds.AgentWorkspace);
    }

    private void RefreshSessionList()
    {
        if (closed)
        {
            return;
        }
        string query = sessionsFilter.Text?.Trim() ?? "";
        AgentTask[] shown = [.. availableTasks.Where(task => query.Length == 0
            || task.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (task.Branch?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
            || (AgentProfile.Find(task.Provider)?.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))];
        if (sessionRows.ItemsSource is not AgentTask[] previous || !previous.SequenceEqual(shown))
        {
            sessionRows.ItemsSource = shown;
        }
        sessionRows.SelectedItem = shown.FirstOrDefault(task => task.Id == selectedId);
        noSessions.Text = availableTasks.Count == 0 ? "No sessions yet" : "No sessions match";
        noSessions.IsVisible = shown.Length == 0;
    }
}
