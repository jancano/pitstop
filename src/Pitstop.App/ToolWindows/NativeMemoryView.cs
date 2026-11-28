using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Pitstop.App.Debugging;
using Pitstop.Core;
using Pitstop.Dap;
using Pitstop.NativeDebug;

namespace Pitstop.App.ToolWindows;

internal sealed class NativeMemoryView : DockPanel
{
    private readonly DebugModel model;
    private readonly TextBox reference = new()
    {
        PlaceholderText = "Frame instruction pointer",
        [AutomationProperties.NameProperty] = "Memory reference",
    };
    private readonly TextBox offset = new()
    {
        Text = "0", Width = 100, [AutomationProperties.NameProperty] = "Memory offset in bytes",
    };
    private readonly TextBox index = new()
    {
        Text = "0", Width = 64, [AutomationProperties.NameProperty] = "Byte index within memory page",
    };
    private readonly TextBox bytes = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        Classes = { StyleClasses.Code },
        [AutomationProperties.NameProperty] = "Memory bytes",
    };
    private readonly TextBlock status = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock decoded = new() { Classes = { StyleClasses.Caption }, TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox bigEndian = new() { Content = "Big endian" };
    private readonly Button read;
    private readonly Button previous;
    private readonly Button next;
    private readonly Button save;
    private readonly Button follow;
    private readonly Button back;
    private CancellationTokenSource? loading;
    private NativeMemoryPage? page;
    private NativeMemoryPage? snapshot;
    private string? session;
    private (string? Reference, long Offset)? location;
    private (string? Reference, long Offset)? previousLocation;
    private ulong? pointer;

    public NativeMemoryView(DebugModel model)
    {
        this.model = model;
        read = Command("Read Memory", () => Load(0));
        previous = ToolButtons.Glyph(IconKeys.ArrowUp, "Previous Page", () => Load(-NativeMemoryPage.Size));
        next = ToolButtons.Glyph(IconKeys.ArrowDown, "Next Page", () => Load(NativeMemoryPage.Size));
        previous.Focusable = next.Focusable = true;
        follow = Command("Follow Pointer", () =>
        {
            if (pointer is > 0)
            {
                Open($"0x{pointer:X}");
            }
        });
        back = Command("Back", () =>
        {
            if ((page is null ? location : previousLocation) is { } previous)
            {
                Navigate(previous.Reference, previous.Offset);
            }
        });
        save = Command("Save Snapshot", () =>
        {
            if (page is { } current && session is not null)
            {
                snapshot = current;
                bytes.Text = Rows(current, snapshot);
                Describe();
            }
        });
        ToolFlow.SetFills(reference, new ToolLayout.Fills(180));
        ToolFlow navigation = new()
        {
            Spacing = Gaps.Small,
            Children = { reference, new TextBlock { Text = "Offset", VerticalAlignment = VerticalAlignment.Center }, offset, read, previous, next, back, save },
        };
        StackPanel header = new() { Margin = new Thickness(Gaps.Normal, Gaps.Small), Spacing = Gaps.Small, Children = { navigation, status } };
        Children.Add(ToolBars.Top(header));
        ToolFlow controls = new()
        {
            Spacing = Gaps.Small, Children = { new TextBlock { Text = "Byte index", VerticalAlignment = VerticalAlignment.Center }, index, bigEndian, follow },
        };
        Children.Add(new StackPanel
        {
            [DockProperty] = Dock.Bottom, Margin = new Thickness(Gaps.Normal, Gaps.Small), Spacing = Gaps.Small, Children = { controls, decoded },
        });
        bytes.Margin = new Thickness(Gaps.Normal, Gaps.Small);
        Children.Add(bytes);
        index.TextChanged += (_, _) => InspectByte();
        bigEndian.IsCheckedChanged += (_, _) => InspectByte();
        reference.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && read.IsEnabled)
            {
                Load(0);
                e.Handled = true;
            }
        };
        model.NativeMemoryCleared += (_, _) => Clear();
        Clear();
    }

    public void RefreshControls()
    {
        bool available = model.NativeMemoryAvailable?.Invoke() == true && loading is null;
        read.IsEnabled = previous.IsEnabled = next.IsEnabled = available;
        save.IsEnabled = available && page?.Bytes.Length > 0;
        string? current = model.NativeMemorySession?.Invoke();
        if (session != current)
        {
            session = current;
            snapshot = null;
            location = previousLocation = null;
            reference.Text = string.Empty;
            offset.Text = "0";
            index.Text = "0";
        }
        back.IsEnabled = available && (page is null ? location : previousLocation) is not null;
        follow.IsEnabled = available && pointer is > 0;
    }

    public void Open(string reference) => Navigate(reference, 0);

    private void Navigate(string? target, long at)
    {
        if (!read.IsEnabled)
        {
            return;
        }
        reference.Text = target ?? string.Empty;
        offset.Text = at.ToString(CultureInfo.InvariantCulture);
        Load(0);
    }

    private static Button Command(string caption, Action act)
    {
        Button button = new() { Content = caption };
        button.Click += (_, _) => act();
        return button;
    }

    private void Clear()
    {
        loading?.Cancel();
        loading = null;
        page = null;
        pointer = null;
        bytes.Text = string.Empty;
        decoded.Text = string.Empty;
        status.Text = model.State == DebugState.Paused
            ? "Read memory for the current stopped context." : "Pause the program to read memory.";
        RefreshControls();
    }

    private void Load(int shift)
    {
        if (!read.IsEnabled)
        {
            return;
        }
        if (!long.TryParse(offset.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long at) ||
            at is < -NativeMemoryPage.MaximumOffset or > NativeMemoryPage.MaximumOffset ||
            (at += shift) is < -NativeMemoryPage.MaximumOffset or > NativeMemoryPage.MaximumOffset)
        {
            status.Text = "Enter a valid signed byte offset.";
            return;
        }
        offset.Text = at.ToString(CultureInfo.InvariantCulture);
        string? entered = reference.Text?.Trim();
        Clear();
        IdeErrors.Observe(LoadAsync(string.IsNullOrEmpty(entered) ? null : entered, at));
    }

    private async Task LoadAsync(string? entered, long at)
    {
        if (model.ReadNativeMemory is not { } reader)
        {
            return;
        }
        using CancellationTokenSource request = new();
        loading = request;
        status.Text = "Reading memory…";
        RefreshControls();
        try
        {
            NativeMemoryPage result = await reader(entered, at, request.Token);
            if (loading == request && !request.IsCancellationRequested)
            {
                page = result;
                (string Reference, long Offset) readAt = entered is null ? ($"0x{result.Address:X}", 0) : (entered, at);
                if (location != readAt)
                {
                    previousLocation = location;
                    location = readAt;
                }
                bytes.Text = Rows(result, snapshot);
                Describe();
                InspectByte();
            }
        }
        catch (OperationCanceledException)
        {
            if (loading == request)
            {
                status.Text = "The stopped context changed. Read memory again.";
            }
        }
        catch (Exception error) when (error is DapException or NativeDebugException or FormatException or InvalidOperationException or JsonException)
        {
            if (loading == request)
            {
                status.Text = error is DapException or JsonException ? "LLDB could not read this reference and offset." : error.Message;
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

    private void Describe()
    {
        if (page is not { } current)
        {
            return;
        }
        status.Text = $"0x{current.Address:X16} · {current.Bytes.Length} of {current.Length} bytes read";
        if (snapshot is { } saved)
        {
            NativeMemoryComparison comparison = current.Compare(saved);
            status.Text += $" · Snapshot 0x{saved.Address:X16} · {comparison.Unchanged} unchanged, {comparison.Changed} changed, "
                + $"{comparison.NewlyReadable} newly readable, {comparison.NewlyUnreadable} newly unreadable";
        }
    }

    private void InspectByte()
    {
        pointer = null;
        follow.IsEnabled = false;
        if (page is not { } current ||
            !int.TryParse(index.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int position) ||
            position < 0 || position >= current.Bytes.Length)
        {
            decoded.Text = page is null ? string.Empty : "Byte unavailable";
            return;
        }
        ReadOnlySpan<byte> data = current.Bytes.AsSpan()[position..];
        bool big = bigEndian.IsChecked == true;
        StringBuilder detail = new();
        detail.Append(CultureInfo.InvariantCulture,
            $"0x{data[0]:X2} · {Convert.ToString(data[0], 2).PadLeft(8, '0')} · u8 {data[0]} · i8 {unchecked((sbyte)data[0])}");
        if (data[0] is >= 32 and <= 126)
        {
            detail.Append(CultureInfo.InvariantCulture, $" · ASCII {(char)data[0]}");
        }
        if (Rune.DecodeFromUtf8(data, out Rune rune, out _) == System.Buffers.OperationStatus.Done && !Rune.IsControl(rune))
        {
            detail.Append(CultureInfo.InvariantCulture, $" · UTF-8 {rune}");
        }
        if (data.Length >= 2)
        {
            ushort value = big ? BinaryPrimitives.ReadUInt16BigEndian(data) : BinaryPrimitives.ReadUInt16LittleEndian(data);
            detail.Append(CultureInfo.InvariantCulture, $" · u16 {value} · i16 {unchecked((short)value)}");
        }
        if (data.Length >= 4)
        {
            uint value = big ? BinaryPrimitives.ReadUInt32BigEndian(data) : BinaryPrimitives.ReadUInt32LittleEndian(data);
            detail.Append(CultureInfo.InvariantCulture, $" · u32 {value} · i32 {unchecked((int)value)} · f32 {BitConverter.UInt32BitsToSingle(value):G}");
        }
        if (data.Length >= 8)
        {
            ulong value = big ? BinaryPrimitives.ReadUInt64BigEndian(data) : BinaryPrimitives.ReadUInt64LittleEndian(data);
            detail.Append(CultureInfo.InvariantCulture, $" · u64 {value} · i64 {unchecked((long)value)} · f64 {BitConverter.UInt64BitsToDouble(value):G}");
            if (model.NativeX64Pointers?.Invoke() == true)
            {
                pointer = BinaryPrimitives.ReadUInt64LittleEndian(data);
                detail.Append(CultureInfo.InvariantCulture, $" · pointer 0x{pointer:X16}");
                follow.IsEnabled = read.IsEnabled && pointer > 0;
            }
        }
        decoded.Text = detail.ToString();
    }

    private static string Rows(NativeMemoryPage page, NativeMemoryPage? historical)
    {
        const int width = 16;
        StringBuilder text = new();
        if (historical is not null)
        {
            text.AppendLine("Snapshot comparison   = unchanged   * modified   + newly readable   - newly unreadable");
        }
        for (int row = 0; row < page.Length; row += width)
        {
            text.Append(CultureInfo.InvariantCulture, $"0x{page.Address + (ulong)row:X16}  ");
            for (int column = 0; column < width; column++)
            {
                int at = row + column;
                if (at < page.Bytes.Length)
                {
                    text.Append(CultureInfo.InvariantCulture, $"{page.Bytes[at]:X2} ");
                }
                else
                {
                    text.Append("?? ");
                }
            }
            text.Append("  ");
            for (int column = 0; column < width; column++)
            {
                int at = row + column;
                text.Append(at >= page.Bytes.Length ? '?' : page.Bytes[at] is >= 32 and <= 126 ? (char)page.Bytes[at] : '.');
            }
            if (historical is not null)
            {
                text.Append("  ");
                for (int column = 0; column < width; column++)
                {
                    text.Append(page.ChangeAt(row + column, historical) switch
                    {
                        NativeMemoryChange.Unchanged => '=',
                        NativeMemoryChange.Changed => '*',
                        NativeMemoryChange.NewlyReadable => '+',
                        NativeMemoryChange.NewlyUnreadable => '-',
                        _ => ' ',
                    });
                }
            }
            text.AppendLine();
        }
        return text.ToString();
    }
}
