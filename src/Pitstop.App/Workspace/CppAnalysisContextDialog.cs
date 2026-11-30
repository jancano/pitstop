using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Pitstop.App.ToolWindows;
using Pitstop.Cpp;
using Pitstop.ProjectSystem;

namespace Pitstop.App.Workspace;

internal sealed class CppAnalysisContextDialog : IdeWindow
{
    private readonly ListBox targets = new() { Name = "CppAnalysisTargets", Classes = { StyleClasses.Tree } };
    private readonly TextBlock name = new() { Classes = { StyleClasses.PaneTitle } };
    private readonly TextBlock configuration = new() { Classes = { StyleClasses.Muted }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock provider = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock launch = new() { TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Muted } };
    private readonly TextBox command = new() { Name = "CppAnalysisCommand", Classes = { StyleClasses.Code }, IsReadOnly = true,
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 145 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button use = DialogFooter.Default("Use Context");

    internal string? LaunchTarget
    {
        set => launch.Text = value is null ? "No Run/Debug target selected" : $"Run/Debug · {value}";
    }

    internal CppAnalysisContextDialog(string file, IReadOnlyList<Entry> entries, string? active, Func<CppAnalysisContext, bool> select)
    {
        Title = "C++ Analysis Context";
        Width = DialogWidths.Wide;
        Height = 370;
        MinWidth = 430;
        MinHeight = 295;
        AutomationProperties.SetName(targets, "Analysis targets");
        AutomationProperties.SetName(command, "Compile command");
        ReusedRows.Use(targets, () =>
        {
            TextBlock target = new() { TextTrimming = TextTrimming.CharacterEllipsis };
            TextBlock detail = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, TextTrimming = TextTrimming.CharacterEllipsis };
            StackPanel row = new() { Spacing = Gaps.Hair, Children = { target, detail } };
            return row.Showing<Entry>(entry =>
            {
                target.Text = entry.Context.Target;
                detail.Text = entry.Context.Target == active ? "Active context" : $"{entry.Context.Configuration.Mode} · {entry.Context.Standard}";
            });
        });
        StackPanel about = new() { Spacing = Gaps.Hair, Children =
        {
            new TextBlock { Text = file, Classes = { StyleClasses.Strong }, TextTrimming = TextTrimming.CharacterEllipsis },
            new TextBlock { Text = "Choose which target supplies editor analysis for this file.", TextWrapping = TextWrapping.Wrap }, launch,
        } };
        FormFold detailsFold = new() { Title = "Compile Command" };
        detailsFold.Opener.Name = "CppAnalysisCommandDetails";
        detailsFold.Rows.Children.Add(command);
        StackPanel details = new() { Spacing = Gaps.Small, Children = { name, configuration, provider,
            detailsFold.Opener, detailsFold.Rows } };
        ScrollViewer inspector = new() { Margin = new Thickness(Gaps.Normal, 0, 0, 0), Content = details };
        Content = DialogFooter.Headed(Title, about, new PaneSplit(targets, inspector, "2*,1,3*", "1*,1,2*"),
            DialogFooter.OkCancel(use, Close, status));

        targets.SelectionChanged += (_, _) => ShowSelection();
        ListKeys.Act(targets, new ListActs { Open = Choose });
        use.Click += (_, _) => Choose();
        targets.ItemsSource = entries;
        targets.SelectedItem = entries.FirstOrDefault(entry => entry.Context.Target == active) ?? entries[0];
        Opened += (_, _) => Dispatcher.UIThread.Post(() => ListKeys.Hold(targets), DispatcherPriority.Loaded);

        void ShowSelection()
        {
            if (targets.SelectedItem is not Entry entry)
            {
                use.IsEnabled = false;
                return;
            }
            CppAnalysisContext context = entry.Context;
            NativeConfiguration settings = context.Configuration;
            name.Text = context.Target;
            configuration.Text = string.Join(" · ", settings.Mode, settings.Platform, settings.Architecture,
                settings.Toolchain ?? "Default toolchain", context.Standard);
            provider.Text = entry.Providers;
            provider.IsVisible = entry.Providers.Length != 0;
            command.Text = string.Join(' ', context.Arguments);
            status.Text = null;
            use.IsEnabled = context.Target != active;
        }

        void Choose()
        {
            if (use.IsEnabled && targets.SelectedItem is Entry entry)
            {
                if (select(entry.Context))
                {
                    Close();
                }
                else
                {
                    status.Text = "The analysis contexts changed. Reopen the selector to see the available targets.";
                    use.IsEnabled = false;
                }
            }
        }
    }

    internal sealed record Entry(CppAnalysisContext Context, string Providers);
}
