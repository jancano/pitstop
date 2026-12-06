using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace Pitstop.Editor;

/// <summary>Reads and writes text on the clipboard of the window that owns a control.</summary>
public static class ClipboardText
{
    public static Task CopyAsync(Visual from, string text) =>
        TopLevel.GetTopLevel(from)?.Clipboard is { } clipboard ? clipboard.SetTextAsync(text) : Task.CompletedTask;

    public static Task<string?> ReadAsync(Visual from) =>
        TopLevel.GetTopLevel(from)?.Clipboard is { } clipboard ? clipboard.TryGetTextAsync() : Task.FromResult<string?>(null);
}
