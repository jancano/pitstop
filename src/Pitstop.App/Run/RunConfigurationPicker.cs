using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Pitstop.App.ToolWindows;
using Pitstop.Xmake;

namespace Pitstop.App.Run;

internal sealed class RunConfigurationPicker : StackPanel
{
    internal RunConfigurationPicker(IReadOnlyList<RunConfiguration> configurations, RunConfiguration? current, XmakeConfiguration? build,
        Func<RunConfiguration, string> shown, Func<RunConfiguration, string, string?> whyNot, Action<RunConfiguration, string?> select,
        Action edit, Action close)
    {
        Width = PopupFrame.Medium;
        Spacing = Gaps.Small;
        TextBox search = SearchBox.Of("Filter run configurations");
        ListBox choices = new() { Name = "RunConfigurationChoices", Classes = { StyleClasses.Tree }, MaxHeight = 270 };
        AutomationProperties.SetName(choices, "Run configurations");
        Button run = new() { Name = "RunConfigurationLaunch", Content = "Run", Classes = { StyleClasses.Primary } };
        Button debug = new() { Name = "RunConfigurationDebug", Content = "Debug" };
        Button choose = new() { Content = "Select" };
        Button editButton = new() { Content = "Edit Configurations…" };
        EmptyState empty = new(configurations.Count == 0 ? "No run configurations" : "No matching configurations");
        ReusedRows.Use(choices, () =>
        {
            TextBlock name = new() { TextTrimming = TextTrimming.CharacterEllipsis };
            TextBlock kind = new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(kind, Dock.Right);
            DockPanel row = new() { LastChildFill = true, HorizontalSpacing = Gaps.Wide, Children = { kind, name } };
            return row.Showing<RunConfiguration>(configuration =>
            {
                name.Text = shown(configuration);
                kind.Text = configuration.Kind switch
                {
                    RunKind.Xmake => "Executable target",
                    RunKind.CMake => "Executable target",
                    RunKind.Compose => "Docker Compose",
                    RunKind.Script => "Package script",
                    _ => "Godot",
                };
            });
        });
        Children.Add(new TextBlock
        {
            Text = build is null ? "Run/Debug" : $"Run/Debug  ·  Xmake {build.Mode}  ·  {build.Architecture}",
            Classes = { StyleClasses.PaneTitle },
        });
        Children.Add(search);
        Children.Add(new Panel { Children = { choices, empty } });
        Children.Add(new ToolFlow { Spacing = Gaps.Small, Children = { editButton, ToolFlow.Spring(), choose, debug, run } });

        search.TextChanged += (_, _) => Filter();
        choices.SelectionChanged += (_, _) => RefreshActions();
        choices.DoubleTapped += (_, _) => Commit(null);
        run.Click += (_, _) => Commit(AppActions.RunProgram);
        debug.Click += (_, _) => Commit(AppActions.Debug);
        choose.Click += (_, _) => Commit(null);
        editButton.Click += (_, _) => edit();
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => search.Focus(), DispatcherPriority.Loaded);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Escape:
                    close();
                    break;
                case Key.Enter when search.IsFocused || choices.IsKeyboardFocusWithin:
                    Commit(null);
                    break;
                case Key.Down or Key.Up when search.IsFocused && choices.ItemCount > 0:
                    choices.SelectedIndex = Math.Clamp(choices.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, choices.ItemCount - 1);
                    choices.ScrollIntoView(choices.SelectedIndex);
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Filter();

        void Filter()
        {
            RunConfiguration? before = choices.SelectedItem as RunConfiguration ?? current;
            string query = search.Text?.Trim() ?? string.Empty;
            RunConfiguration[] found = [.. configurations.Where(configuration => configuration.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(configuration => !configuration.IsXmake)];
            choices.ItemsSource = found;
            choices.SelectedItem = before is not null && found.Contains(before) ? before : found.FirstOrDefault();
            empty.IsVisible = found.Length == 0;
            RefreshActions();
        }

        void RefreshActions()
        {
            choose.IsEnabled = choices.SelectedItem is RunConfiguration;
            Refresh(run, AppActions.RunProgram);
            Refresh(debug, AppActions.Debug);
        }

        void Refresh(Button button, string action)
        {
            string? refusal = choices.SelectedItem is RunConfiguration configuration ? whyNot(configuration, action) : "Choose a configuration";
            button.IsEnabled = refusal is null;
            ToolTip.SetShowOnDisabled(button, true);
            ToolTip.SetTip(button, refusal);
        }

        void Commit(string? action)
        {
            if (choices.SelectedItem is RunConfiguration configuration && (action is null || whyNot(configuration, action) is null))
            {
                select(configuration, action);
            }
        }
    }
}
