using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Pitstop.App.Debugging;
using Pitstop.App.Telemetry;
using Pitstop.Dap;
using Pitstop.Editor;
using Pitstop.NativeDebug;

namespace Pitstop.App.ToolWindows;

/// <summary>The Debug tool window over its <see cref="DebugModel"/>, built as it is first shown: a toolbar down the left
/// (rerun, resume, pause, stop, detach, then View Breakpoints and Mute Breakpoints), the stepping actions (Smart Step Into
/// after Step Into) across the top beside the Debugger and Console tabs, and under Debugger the frames of the chosen
/// thread on the left with the variables of the chosen frame on the right, an expression to evaluate or watch above
/// them. Each program debugged has a tab in the window's header (<see cref="DebugModel.Sessions"/>), whose frames,
/// values, console and toolbar the window shows while it is chosen.</summary>
public sealed class DebugView : DockPanel, IOwnKeys
{
    private readonly DebugModel model;
    private readonly bool nativeDesktop;
    private readonly TextBlock sessionState = new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox threads;
    private readonly ListBox frames;
    private readonly VariablesList variables;
    private readonly TextBox evaluate;
    private readonly DockPanel debugger;
    /// <summary>The Debugger, Console and Telemetry tabs, by their words.</summary>
    private readonly ToolTabs.Strip<string> tabs = new();
    private readonly TelemetryPane telemetry = new() { IsVisible = false };
    private readonly Dictionary<string, Button> tools = [];
    private readonly ToggleButton mute;
    private readonly EmptyState placeholder;
    private readonly Banner offer = new();
    private readonly Button offerLink;
    private readonly DockPanel consolePane;
    private readonly NativeMemoryView memoryPane;
    private readonly NativeDebuggerListing instructions;
    private readonly NativeDebuggerListing images;
    private readonly TextBox consoleExpression;
    private bool showingFrames;
    private string? watchBeingEdited;

    public DebugView(DebugModel model) : this(model, nativeDesktop: false)
    {
    }

    internal DebugView(DebugModel model, bool nativeDesktop)
    {
        this.model = model;
        this.nativeDesktop = nativeDesktop;
        consoleExpression = new TextBox
        {
            [DockProperty] = Dock.Bottom,
            [Avalonia.Automation.AutomationProperties.NameProperty] = "Native debugger console expression",
            PlaceholderText = "Evaluate a C++ expression in the selected frame",
            Margin = new Thickness(Gaps.Small),
        };
        consoleExpression.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && consoleExpression.Text?.Trim() is { Length: > 0 } expression)
            {
                model.EvaluateInNativeConsole?.Invoke(expression);
                consoleExpression.Text = string.Empty;
                e.Handled = true;
            }
        };
        consolePane = new DockPanel { IsVisible = false, Children = { consoleExpression, model.Console } };
        // The sessions' tabs are in the window's header, after its title.
        ItemsControl sessions = new()
        {
            ItemsSource = model.Sessions,
            VerticalAlignment = VerticalAlignment.Center,
            // In a narrow window the last tabs give way first, each name ending in an ellipsis.
            ItemsPanel = new FuncTemplate<Panel?>(() => new ShrinkingRow()),
        };
        ReusedRows.Use(sessions, SessionTab);
        HeaderTools = sessions;

        threads = new ToolDropDown("No paused threads")
        {
            [DockProperty] = Dock.Top,
            Margin = new Thickness(Gaps.Small, Gaps.Small, Gaps.Small, Gaps.Tight),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = model.Threads,
        };
        Avalonia.Automation.AutomationProperties.SetName(threads, "Threads");
        ReusedRows.Use(threads, () =>
        {
            TextBlock label = new();
            return label.Showing<DapThread>(thread =>
                label.Text = model.ThreadStateOf?.Invoke(thread) is { } state ? $"{ThreadLabel(thread)} · {state}" : ThreadLabel(thread));
        });
        threads.SelectionChanged += (_, _) =>
        {
            if (!showingFrames && threads.SelectedItem is DapThread thread)
            {
                model.ChooseThread(thread);
            }
        };
        frames = new ListBox
        {
            Classes = { StyleClasses.Tree },
            ItemsSource = model.Frames,
        };
        ReusedRows.Use(frames, FrameRow);
        frames.SelectionChanged += (_, _) =>
        {
            if (!showingFrames && frames.SelectedItem is DapStackFrame frame)
            {
                model.ChooseFrame(frame);
            }
        };
        // F4 goes to the chosen frame's line, as its menu's Go to Source does.
        ListKeys.Act(frames, new ListActs
        {
            Source = () =>
            {
                if (frames.SelectedItem is DapStackFrame { Source: not null } frame)
                {
                    model.GoToFrame(frame);
                }
            },
        });
        DockPanel framesPane = new();
        if (nativeDesktop)
        {
            framesPane.Children.Add(PaneTitle("Call Stack"));
        }
        framesPane.Children.AddRange([threads, frames]);

        evaluate = new TextBox
        {
            [DockProperty] = Dock.Top,
            [Avalonia.Automation.AutomationProperties.NameProperty] = "Evaluate expression",
            Margin = new Thickness(Gaps.Small, Gaps.Small, Gaps.Small, Gaps.Tight),
        };
        string enter = KeyWords.Of(Key.Enter);
        ActionTips.SetWords(evaluate, AppActions.AddToWatches, keys => keys is null ? $"Evaluate expression ({enter})" : $"Evaluate expression ({enter}) or add a watch ({keys})");
        evaluate.AddHandler(KeyDownEvent, OnEvaluateKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        evaluate.LostFocus += (_, _) => FinishWatchEdit();
        // The debugger the model has now asked, whichever folder's it is: each folder's sets it as it is made.
        variables = new VariablesList(model.Tree) { DataWatch = node => model.DataWatch!(node) };
        variables.EvaluateRequested += (_, request) => model.Evaluate(request.Expression, request.Watch);
        variables.WatchRemoved += (_, watch) => model.Unwatch(watch);
        variables.SetValueRequested += (_, request) => model.SetValue(request.Node, request.Value);
        variables.RunWithThreadsRequested += (_, node) => model.RunWithThreads(node);
        variables.DataBreakpointRequested += (_, node) => model.ToggleDataBreakpoint(node);
        variables.TextOpened += (_, node) => model.OpenText(node);
        ListMenus.Attach(frames, FramesMenu);
        ListMenus.Attach(threads, ThreadsMenu);
        // Over the values, once every thread ran in an evaluation: those read before it may have moved.
        Banner moved = new();
        moved.Link(ReadAgain, model.ReadAgain);
        moved.Say(model.Moved);
        model.MovedChanged += (_, _) => moved.Say(model.Moved);
        DockPanel variablesPane = new();
        if (nativeDesktop)
        {
            variablesPane.Children.Add(PaneTitle("Variables and Watches"));
        }
        variablesPane.Children.AddRange([evaluate, moved, variables]);

        // The frames a third of the window and the variables the rest, so a narrow window narrows both.
        PaneSplit split = new(framesPane, variablesPane, nativeDesktop ? "2*,1,5*" : "*,1,2*");
        placeholder = new EmptyState("Not debugging");
        placeholder.Offer(AppActions.Debug, "Debug");
        placeholder.ActionRequested += (_, action) => model.Request(action);
        // Over the frames and values, what the chosen program's console offers: a terminal, for one stopped needing it.
        offerLink = offer.Link(null, () => model.Console.TakeOffer());
        debugger = new DockPanel { Children = { offer, new Panel { Children = { split, placeholder } } } };

        tabs.Add(DebuggerTab, DebuggerTab);
        tabs.Add(ConsoleTab, ConsoleTab);
        tabs.Add(MemoryTab, MemoryTab).IsVisible = false;
        tabs.Add(DisassemblyTab, DisassemblyTab).IsVisible = false;
        tabs.Add(ImagesTab, ImagesTab).IsVisible = false;
        tabs.Add(RunWindows.TelemetryTab, RunWindows.TelemetryTab, name: "debugTelemetryTab").IsVisible = false;
        tabs.Choice = DebuggerTab;
        tabs.Chosen += (_, tab) =>
        {
            if (tab == RunWindows.TelemetryTab)
            {
                model.ShowTelemetry();
            }
            else if (tab == MemoryTab)
            {
                model.ShowMemory();
            }
            else if (tab is DisassemblyTab or ImagesTab)
            {
                model.ShowNativeListing(tab);
            }
            else
            {
                model.ShowTab(console: tab == ConsoleTab);
            }
        };
        // Under the program's own buttons: pressed while every breakpoint is muted.
        mute = ToolButtons.Toggle(IconKeys.MuteBreakpoints, "Mute Breakpoints");
        ActionTips.Set(mute, AppActions.MuteBreakpoints, "Mute Breakpoints");
        mute.Click += (_, _) =>
        {
            model.Request(AppActions.MuteBreakpoints);
            mute.IsChecked = model.ShowsMuted;
        };

        Control[] execution =
        [
            Tool(AppActions.Rerun, IconKeys.Rerun, "Rerun"),
            Tool(AppActions.Resume, IconKeys.Resume, "Resume Program"),
            Tool(AppActions.Pause, IconKeys.Pause, "Pause Program"),
            Tool(AppActions.Stop, IconKeys.Stop, "Stop"),
            Tool(AppActions.Detach, IconKeys.Detach, "Detach"),
        ];
        Control[] stepping =
        [
            Tool(AppActions.StepOver, IconKeys.StepOver, "Step Over"),
            Tool(AppActions.StepInto, IconKeys.StepInto, "Step Into"),
            .. (nativeDesktop ? [] : new[] { Tool(AppActions.SmartStepInto, IconKeys.SmartStepInto, "Smart Step Into") }),
            Tool(AppActions.StepOut, IconKeys.StepOut, "Step Out"),
            Tool(AppActions.RunToCursor, IconKeys.RunToCursor, "Run to Cursor"),
        ];
        Button breakpointList = Tool(AppActions.ViewBreakpoints, IconKeys.Breakpoints, "View Breakpoints");
        Button evaluator = Tool(AppActions.Evaluate, IconKeys.Evaluate, "Evaluate Expression");

        if (nativeDesktop)
        {
            Children.Add(ToolBars.Top(Bar([.. execution, ToolBars.Rule(), .. stepping, ToolBars.Rule(), evaluator, breakpointList, mute,
                ToolFlow.Spring(), sessionState])));
            Children.Add(ToolBars.Top(Bar(tabs)));
        }
        else
        {
            Children.Add(ToolBars.Side([.. execution, HotReloadTool(), ToolBars.Gap(), breakpointList, mute]));
            Children.Add(ToolBars.Top(Bar([tabs, ToolBars.Rule(), .. stepping, evaluator, model.Overlays, model.GameAudio])));
        }
        memoryPane = new NativeMemoryView(model) { IsVisible = false };
        variables.MemoryItem = node => model.NativeMemoryAvailable?.Invoke() == true &&
            (node.IsNativeRegister || node.Type?.TrimEnd().EndsWith('*') == true) &&
            node.Value.Split(' ', 2)[0] is { } reference && NativeMemoryPage.TryAddress(reference, out ulong address) && address != 0
                ? ListMenus.Item("View Pointed-to Memory", () =>
                {
                    if (model.Tree.Rows.Contains(node))
                    {
                        OpenMemory(reference);
                    }
                })
                : null;
        instructions = new NativeDebuggerListing(model, disassembly: true, OpenMemory) { IsVisible = false };
        images = new NativeDebuggerListing(model, disassembly: false, OpenMemory) { IsVisible = false };
        Children.Add(new Panel { Children = { debugger, consolePane, telemetry, memoryPane, instructions, images } });
        model.ToolsChanged += (_, _) => ShowTools();
        model.FramesShown += (_, _) => ShowChosen();
        model.TabShown += (_, _) => ShowTab();
        model.OfferChanged += (_, _) => ShowOffer();
        model.EvaluateFocused += (_, _) => FocusEvaluate();
        model.PlacesMoved += (_, _) => ShowPlacesAgain();
        ShowTools();
        ShowChosen();
        ShowTab();
        if (model.EvaluateText is { } text)
        {
            evaluate.Text = text;
        }
    }

    /// <summary>The link over Variables that reads the frame's values anew once every thread ran in an evaluation.</summary>
    public const string ReadAgain = "Read Again";

    private const string DebuggerTab = "Debugger";

    private const string ConsoleTab = "Console";
    private const string MemoryTab = "Memory";
    private const string DisassemblyTab = "Disassembly";
    private const string ImagesTab = "Loaded Images";

    /// <summary>The window header's own tools: the sessions' tabs.</summary>
    public Control HeaderTools { get; }

    /// <summary>Starts typing over the selected row's value, as F2 does (Set Value).</summary>
    public bool EditSelectedValue() => variables.EditSelectedValue();

    /// <summary>The Variables view's list, whose rows are <see cref="DebugModel.Tree"/>'s.</summary>
    public VariablesList VariablesList => variables;

    private static ToolFlow Bar(params Control[] controls)
    {
        ToolFlow bar = new() { Margin = new Thickness(Gaps.Small, Gaps.Hair) };
        bar.Children.AddRange(controls);
        return bar;
    }

    private static TextBlock PaneTitle(string title) => new()
    {
        Text = title,
        Classes = { StyleClasses.PaneTitle },
        Margin = new Thickness(Gaps.Normal, Gaps.Small, Gaps.Normal, 0),
        [DockProperty] = Dock.Top,
    };

    /// <summary>A session's tab for whichever session the strip hands it: its name, muted once the session has ended, and
    /// its ×, which closes the session it shows.</summary>
    private Control SessionTab()
    {
        TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center };
        ToggleButton button = null!;
        button = ToolTabs.Tab(name, () =>
        {
            if (button.DataContext is DebugTab shown)
            {
                model.Close(shown);
            }
        }, "Close Session");
        button.Click += (_, _) =>
        {
            if (button.DataContext is DebugTab shown)
            {
                model.Choose(shown);
            }
        };
        return button.Showing<DebugTab>(tab =>
        {
            name.Text = tab.Name;
            name.Classes.Set(StyleClasses.Muted, tab.HasEnded);
            button.IsChecked = tab.IsChosen;
        });
    }

    /// <summary>The thread and frame the model chose, without raising the choice back.</summary>
    private void ShowChosen()
    {
        showingFrames = true;
        try
        {
            threads.SelectedItem = model.SelectedThread;
            frames.SelectedItem = model.SelectedFrame;
        }
        finally
        {
            showingFrames = false;
        }
    }

    /// <summary>What can be pressed in the state the model shows.</summary>
    private void ShowTools()
    {
        DebugState state = model.State;
        bool paused = state == DebugState.Paused;
        variables.EditWatch = paused && model.Native ? EditNativeWatch : null;
        if (!paused || !model.Native)
        {
            FinishWatchEdit();
        }
        foreach (string action in new[] { AppActions.StepOver, AppActions.StepInto, AppActions.StepOut, AppActions.RunToCursor, AppActions.Resume })
        {
            tools[action].IsEnabled = paused;
        }
        if (tools.TryGetValue(AppActions.SmartStepInto, out Button? smartStep))
        {
            smartStep.IsVisible = !model.Native;
            smartStep.IsEnabled = paused;
        }
        tools[AppActions.Evaluate].IsEnabled = paused && (model.CanInspectFrame?.Invoke() ?? true);
        consoleExpression.IsVisible = paused && model.Native;
        consoleExpression.IsEnabled = tools[AppActions.Evaluate].IsEnabled;
        if (!consoleExpression.IsVisible)
        {
            consoleExpression.Text = string.Empty;
        }
        tools[AppActions.Pause].IsEnabled = state == DebugState.Running;
        tools[AppActions.Stop].IsEnabled = state is DebugState.Running or DebugState.Paused or DebugState.Starting;
        tools[AppActions.Detach].IsEnabled = model.Detachable;
        if (tools.TryGetValue(AppActions.ApplyHotReloadChanges, out Button? hotReload))
        {
            hotReload.IsVisible = model.HotReloadShown.On;
            hotReload.IsEnabled = model.HotReloadShown.CanApply;
        }
        if (nativeDesktop)
        {
            tools[AppActions.Detach].IsVisible = model.Detachable;
            string? reason = model.Sessions.FirstOrDefault(tab => tab.IsChosen)?.Session?.StopReason;
            sessionState.Text = state switch
            {
                DebugState.Paused => reason switch
                {
                    StopReasons.Breakpoint => "Paused at breakpoint",
                    StopReasons.DataBreakpoint => "Paused at data breakpoint",
                    StopReasons.Exception => "Paused on exception",
                    _ => "Paused",
                },
                DebugState.Running => "Running",
                DebugState.Starting => "Starting LLDB…",
                _ => model.Sessions.Count > 0 ? "Session ended" : string.Empty,
            };
        }
        mute.IsChecked = model.ShowsMuted;
        evaluate.IsEnabled = tools[AppActions.Evaluate].IsEnabled;
        placeholder.IsVisible = state == DebugState.Ended && model.Frames.Count == 0;
        tabs[MemoryTab].IsVisible = model.Native && state != DebugState.Ended;
        DapCapabilities? capabilities = model.NativeInspectionCapabilities?.Invoke();
        tabs[DisassemblyTab].IsVisible = model.Native && state != DebugState.Ended && capabilities?.SupportsDisassembleRequest == true;
        tabs[ImagesTab].IsVisible = model.Native && state != DebugState.Ended && capabilities?.SupportsModulesRequest == true;
        memoryPane.RefreshControls();
        instructions.RefreshControls();
        images.RefreshControls();
        if (model.IsMemoryShown || model.NativeListing is not null)
        {
            ShowTab();
        }
    }

    /// <summary>The Debugger or the Console tab, as the model shows it, the chosen session's console in the latter.</summary>
    private void ShowTab()
    {
        if (consolePane.Children[1] != model.Console)
        {
            consolePane.Children[1] = model.Console;
        }
        // The Telemetry tab is there while the chosen program's run has records; without them its place is the console's.
        telemetry.Source = model.ChosenDashboard?.Telemetry;
        tabs[RunWindows.TelemetryTab].IsVisible = telemetry.Source is not null;
        bool records = model.IsTelemetryShown && telemetry.Source is not null;
        bool console = model.IsConsoleShown || model.IsTelemetryShown && !records;
        bool memory = model.IsMemoryShown && tabs[MemoryTab].IsVisible;
        instructions.IsVisible = model.NativeListing == DisassemblyTab && tabs[DisassemblyTab].IsVisible;
        images.IsVisible = model.NativeListing == ImagesTab && tabs[ImagesTab].IsVisible;
        tabs.Choice = records ? RunWindows.TelemetryTab : console ? ConsoleTab : memory ? MemoryTab :
            instructions.IsVisible ? DisassemblyTab : images.IsVisible ? ImagesTab : DebuggerTab;
        debugger.IsVisible = !console && !records && !memory && !instructions.IsVisible && !images.IsVisible;
        memoryPane.IsVisible = memory;
        consolePane.IsVisible = console;
        telemetry.IsVisible = records;
        ShowOffer();
    }

    /// <summary>What the chosen program's console offers, over the Debugger tab too.</summary>
    private void ShowOffer()
    {
        offerLink.Content = model.Console.OfferLink;
        offer.Say(model.Console.Offered);
    }

    /// <summary>What the Debugger tab offers over its frames and values, null while it offers nothing.</summary>
    public string? Offered => offer.Said;

    /// <summary>The chosen program's Telemetry, the Telemetry tab's.</summary>
    public TelemetryPane Telemetry => telemetry;

    private void FocusEvaluate()
    {
        FinishWatchEdit();
        evaluate.Text = model.EvaluateText;
        evaluate.SelectAll();
        evaluate.Focus();
    }

    /// <summary>Add to Watches from the Evaluate field, by the keys the keymap in force gives it there
    /// (<see cref="AppActions.KeysIn"/>), ahead of what they run elsewhere.</summary>
    public bool TakesKey(KeyEventArgs e) => evaluate.IsKeyboardFocusWithin &&
        (AppActions.Presses(AppActions.AddToWatches, e) || watchBeingEdited is not null && e.Key == Key.Escape);

    private void OnEvaluateKey(object? sender, KeyEventArgs e)
    {
        if (watchBeingEdited is { } original)
        {
            if (e.Key == Key.Escape)
            {
                FinishWatchEdit();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                if (evaluate.Text?.Trim() is { Length: > 0 } replacement)
                {
                    model.ReplaceNativeWatch?.Invoke(original, replacement);
                    FinishWatchEdit();
                }
                e.Handled = true;
            }
            return;
        }
        bool watch = AppActions.Presses(AppActions.AddToWatches, e);
        if ((!watch && e.Key != Key.Enter) || string.IsNullOrWhiteSpace(evaluate.Text))
        {
            return;
        }
        model.Evaluate(evaluate.Text.Trim(), watch);
        if (watch)
        {
            evaluate.Text = string.Empty;
        }
        e.Handled = true;
    }

    private void EditNativeWatch(string expression)
    {
        watchBeingEdited = expression;
        evaluate.PlaceholderText = "Edit watch expression";
        evaluate.Text = expression;
        evaluate.SelectAll();
        evaluate.Focus();
    }

    private void FinishWatchEdit()
    {
        if (watchBeingEdited is null)
        {
            return;
        }
        watchBeingEdited = null;
        evaluate.Text = string.Empty;
        evaluate.PlaceholderText = null;
    }

    /// <summary>The Frames menu: Copy Stack, every frame a line, and Go to Source for the one chosen.</summary>
    private IReadOnlyList<Control> FramesMenu()
    {
        if (model.Frames.Count == 0)
        {
            return [];
        }
        DapStackFrame? chosen = frames.SelectedItem as DapStackFrame;
        return
        [
            ListMenus.Item("Copy Stack", () => IdeErrors.Observe(ListMenus.CopyAsync(this, string.Join('\n', model.Frames.Select(f => f.Source?.Path is { } path ? $"{f.Name} in {path}:{model.LineOf(f)}" : f.Name))))),
            ListMenus.Source(() => model.GoToFrame(chosen!), chosen is null ? Refusals.NoFrameChosen : chosen.Source is null ? Refusals.FrameUnplaced : null),
            .. model.NativeMemoryAvailable?.Invoke() == true && chosen == model.SelectedFrame &&
                chosen?.InstructionPointerReference is { Length: > 0 } address
                ? new[] { ListMenus.Item("View Instruction Memory", () =>
                {
                    if (chosen == model.SelectedFrame)
                    {
                        OpenMemory(address);
                    }
                }) } : [],
            .. model.NativeInspectionCapabilities?.Invoke()?.SupportsDisassembleRequest == true &&
                chosen == model.SelectedFrame && chosen?.InstructionPointerReference is { Length: > 0 }
                ? new[] { ListMenus.Item("View Disassembly", () =>
                {
                    if (chosen == model.SelectedFrame)
                    {
                        model.ShowNativeListing(DisassemblyTab);
                        instructions.ReadSelectedFrame();
                    }
                }) } : [],
            .. chosen is not null && model.ModuleOf?.Invoke(chosen) is not null
                ? new[] { ListMenus.Item("Reveal Module in Explorer", () => model.RevealModule(chosen)) } : [],
        ];
    }

    private IReadOnlyList<Control> ThreadsMenu() =>
        threads.SelectedItem is DapThread thread ? [ListMenus.Item("Copy Name", () => IdeErrors.Observe(ListMenus.CopyAsync(this, ThreadLabel(thread))))] : [];

    private void OpenMemory(string reference)
    {
        if (model.NativeMemoryAvailable?.Invoke() == true)
        {
            model.ShowMemory();
            memoryPane.Open(reference);
        }
    }

    /// <summary>Apply Hot Reload Changes, a flame: shown while the session has Hot Reload.</summary>
    private Button HotReloadTool()
    {
        Button button = Tool(AppActions.ApplyHotReloadChanges, IconKeys.HotReload, "Apply Hot Reload Changes");
        ((PathIcon)button.Content!).Bind(PathIcon.ForegroundProperty, button.GetResourceObservable(TokenKeys.HotReload));
        button.IsVisible = false;
        return button;
    }

    private Button Tool(string action, string icon, string tip) => tools[action] = ToolButtons.Of(action, icon, tip, model.Request);

    private static string ThreadLabel(DapThread thread) =>
        string.IsNullOrEmpty(thread.Name) || thread.Name == "<No Name>" ? $"Thread {thread.Id}" : $"{thread.Name} ({thread.Id})";

    /// <summary>Says again the place each frame's row names, whose code an edit made while paused may have moved.</summary>
    private void ShowPlacesAgain()
    {
        foreach (TextBlock where in frames.GetVisualDescendants().OfType<TextBlock>())
        {
            if (where.Tag is DapStackFrame { Source.Name: { } file } frame)
            {
                where.Text = FrameLocation(frame, file);
            }
        }
    }

    /// <summary>A frame's row: its method, then its place (its module where it has no source) muted, a frame the
    /// adapter calls subtle faded.</summary>
    private Control FrameRow()
    {
        TextBlock method = new() { VerticalAlignment = VerticalAlignment.Center };
        TextBlock where = new()
        {
            Classes = { StyleClasses.Caption },
            Margin = new Thickness(Gaps.Normal, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        where.Classes.Add(StyleClasses.Muted);
        // Its place gives way first, then its name, each ending in an ellipsis.
        ShrinkingRow row = new() { Height = ListRow.Height, Children = { method, where } };
        return row.Showing<DapStackFrame>(frame =>
        {
            // A frame shows as its method, its module after: the module tells user code from the framework's.
            string name = frame.Name;
            string module = string.Empty;
            if (!model.Native && name.IndexOf('!', StringComparison.Ordinal) is int bang and > 0)
            {
                module = name[..bang];
                name = name[(bang + 1)..];
            }
            method.Text = name;
            where.Tag = frame;
            where.Text = frame.Source?.Name is { } file ? FrameLocation(frame, file) : module;
            ListRow.Dim(row, frame.PresentationHint == FrameHints.Subtle);
        });
    }

    private string FrameLocation(DapStackFrame frame, string file) => model.ModuleOf?.Invoke(frame) is { } module
        ? $"{file}:{model.LineOf(frame)} · {module}"
        : $"{file}:{model.LineOf(frame)}";
}
