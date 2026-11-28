using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Pitstop.App.Debugging;
using Pitstop.Core;
using Pitstop.Dap;
using Pitstop.NativeDebug;

namespace Pitstop.App.ToolWindows;

internal sealed class NativeDebuggerListing : DockPanel
{
    private const int PageSize = 64;
    private readonly DebugModel model;
    private readonly bool disassembly;
    private readonly Action<string> openMemory;
    private readonly TextBox reference = new()
    {
        PlaceholderText = "Selected frame instruction pointer",
        [AutomationProperties.NameProperty] = "Instruction reference",
    };
    private readonly TextBlock status = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, TextWrapping = TextWrapping.Wrap };
    private readonly ListBox rows = new() { Classes = { StyleClasses.Tree } };
    private readonly Button refresh;
    private readonly Button previous;
    private readonly Button next;
    private readonly Button? stepOver;
    private CancellationTokenSource? loading;
    private int offset;
    private int count;
    private int? total;
    private string? session;

    public NativeDebuggerListing(DebugModel model, bool disassembly, Action<string> openMemory)
    {
        this.model = model;
        this.disassembly = disassembly;
        this.openMemory = openMemory;
        AutomationProperties.SetName(rows, disassembly ? "Instructions" : "Loaded binary images");
        ReusedRows.Use(rows, () =>
        {
            TextBlock text = new() { Classes = { StyleClasses.Code } };
            return text.Showing<Row>(row => text.Text = row.Text);
        });
        ListMenus.Attach(rows, Menu);
        refresh = Command(disassembly ? "Read Instructions" : "Read Loaded Images", () => Read(0));
        previous = ToolButtons.Glyph(IconKeys.ArrowUp, "Previous Page", () => Read(offset - PageSize));
        next = ToolButtons.Glyph(IconKeys.ArrowDown, "Next Page", () => Read(offset + PageSize));
        previous.Focusable = next.Focusable = true;
        ToolFlow tools = new() { Spacing = Gaps.Small };
        if (disassembly)
        {
            stepOver = Command("Instruction Step Over", () =>
            {
                if (model.StepInstruction is { } step)
                {
                    IdeErrors.Observe(WorkAsync(_ => step(false)));
                }
            });
            ToolFlow.SetFills(reference, new ToolLayout.Fills(180));
            tools.Children.Add(reference);
        }
        tools.Children.AddRange([refresh, previous, next]);
        if (stepOver is not null)
        {
            tools.Children.Add(stepOver);
        }
        StackPanel header = new() { Margin = new Thickness(Gaps.Normal, Gaps.Small), Spacing = Gaps.Small, Children = { tools, status } };
        Children.Add(ToolBars.Top(header));
        Children.Add(rows);
        model.NativeMemoryCleared += (_, _) =>
        {
            loading?.Cancel();
            loading = null;
            offset = count = 0;
            total = null;
            rows.ItemsSource = null;
            status.Text = "Pause the program and read the current context.";
            RefreshControls();
        };
    }

    public void RefreshControls()
    {
        string? current = model.NativeMemorySession?.Invoke();
        if (session != current)
        {
            session = current;
            reference.Text = string.Empty;
        }
        DapCapabilities? capabilities = model.NativeInspectionCapabilities?.Invoke();
        bool paused = model.State == DebugState.Paused && loading is null;
        refresh.IsEnabled = paused;
        previous.IsEnabled = paused && (disassembly ? count != 0 : offset > 0);
        next.IsEnabled = paused && count == PageSize && (total is null || offset + count < total);
        if (stepOver is not null)
        {
            stepOver.IsEnabled = paused && capabilities?.SupportsSteppingGranularity == true && model.SelectedThread is not null;
        }
    }

    private void Read(int start)
    {
        if (refresh.IsEnabled)
        {
            IdeErrors.Observe(WorkAsync(token => ReadAsync(start, token)));
        }
    }

    public void ReadSelectedFrame()
    {
        reference.Text = string.Empty;
        Read(0);
    }

    private async Task ReadAsync(int start, CancellationToken token)
    {
        if (disassembly && model.InspectInstructions is { } instructions)
        {
            string? entered = reference.Text?.Trim();
            DisassembleResponse response = await instructions(string.IsNullOrEmpty(entered) ? null : entered, start, PageSize, token);
            token.ThrowIfCancellationRequested();
            count = Math.Min(PageSize, response.Instructions.Count);
            rows.ItemsSource = response.Instructions.Take(count).Select(instruction =>
            {
                string marker = SameAddress(instruction.Address, model.SelectedFrame?.InstructionPointerReference) ? "▶" : " ";
                string point = model.InstructionBreakpoint?.Invoke(instruction.Address) switch { { Status: BreakpointStatus.Bound } => "●", { } => "○", _ => " " };
                string? source = instruction.Location?.Name ?? Path.GetFileName(instruction.Location?.Path);
                string location = source is null || instruction.Line is null ? "" : $"  {source}:{instruction.Line}";
                string text = $"{marker}{point}  {instruction.Address}  {instruction.InstructionBytes}  {instruction.Instruction}  {instruction.Symbol}{location}";
                return new Row(text, instruction);
            }).ToArray();
            status.Text = count == 0 ? "LLDB returned no instructions." : $"{count} instructions";
        }
        else if (!disassembly && model.InspectImages is { } images)
        {
            ModulesResponse response = await images(start, PageSize, token);
            token.ThrowIfCancellationRequested();
            count = Math.Min(PageSize, response.Modules.Count);
            total = response.TotalModules;
            rows.ItemsSource = response.Modules.Take(count).Select(image =>
                new Row(string.Join("  ", new[] { image.Name, image.AddressRange, image.SymbolStatus, image.Version, image.Path }
                    .Where(value => !string.IsNullOrWhiteSpace(value))), null)).ToArray();
            status.Text = count == 0 ? "LLDB returned no loaded images on this page." : $"Images {start + 1}–{start + count}";
        }
        offset = start;
    }

    private IReadOnlyList<Control> Menu()
    {
        if (rows.SelectedItem is not Row row)
        {
            return [];
        }
        List<Control> items = [ListMenus.Item("Copy", () => IdeErrors.Observe(ListMenus.CopyAsync(this, row.Text)))];
        if (row.Instruction is { } instruction)
        {
            if (model.NativeMemoryAvailable?.Invoke() == true)
            {
                items.Add(ListMenus.Item("View Instruction Memory", () => openMemory(instruction.Address)));
            }
            if (instruction.Location?.Path is { } path && instruction.Line is > 0)
            {
                items.Add(ListMenus.Source(() => model.NavigateNativeInstruction?.Invoke(path, instruction.Line.Value, instruction.Column ?? 1), null));
            }
            if (model.NativeInspectionCapabilities?.Invoke()?.SupportsInstructionBreakpoints == true &&
                model.SetInstructionBreakpoint is { } set)
            {
                NativeInstructionBreakpoint? breakpoint = model.InstructionBreakpoint?.Invoke(instruction.Address);
                items.Add(ListMenus.Item(breakpoint is null ? "Set Instruction Breakpoint" : "Remove Instruction Breakpoint", () =>
                    IdeErrors.Observe(WorkAsync(async token =>
                    {
                        DapBreakpoint? result = await set(instruction.Address, breakpoint is null, token);
                        await ReadAsync(offset, token);
                        if (result is { Verified: false })
                        {
                            status.Text = result.Message ?? "LLDB did not verify the instruction breakpoint.";
                        }
                    }))));
            }
        }
        return items;
    }

    private async Task WorkAsync(Func<CancellationToken, Task> work)
    {
        if (loading is not null)
        {
            return;
        }
        using CancellationTokenSource request = new();
        loading = request;
        RefreshControls();
        try
        {
            await work(request.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is DapException or NativeDebugException or InvalidOperationException or JsonException)
        {
            if (loading == request)
            {
                status.Text = error is DapException or JsonException ? "LLDB could not complete this request in the current context." : error.Message;
            }
        }
        finally
        {
            if (loading == request)
            {
                loading = null;
                RefreshControls();
            }
        }
    }

    private static Button Command(string caption, Action action)
    {
        Button button = new() { Content = caption };
        button.Click += (_, _) => action();
        return button;
    }

    private static bool SameAddress(string first, string? second) => first == second ||
        NativeMemoryPage.TryAddress(first, out ulong left) && NativeMemoryPage.TryAddress(second, out ulong right) && left == right;

    private sealed record Row(string Text, DapInstruction? Instruction);
}
