using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Pitstop.App.CSharp;

/// <summary>A snapshot of a documentation card. Later hovers and edits can be viewed independently.</summary>
internal sealed class PinnedDocumentation : DockPanel
{
    private readonly InfoCard body;
    private readonly TextBlock source;

    public PinnedDocumentation(Action<Uri> browse, Action close)
    {
        Name = "PinnedDocumentation";
        body = new InfoCard("Pinned documentation", browse);
        ScrollViewer scroll = new() { Content = body };
        source = new TextBlock { Classes = { StyleClasses.Caption }, TextTrimming = TextTrimming.CharacterEllipsis };
        source.Bind(TextBlock.ForegroundProperty, source.GetResourceObservable(TokenKeys.TextMuted));
        StackPanel heading = new()
        {
            Children = { new TextBlock { Text = "Documentation", FontWeight = FontWeight.SemiBold }, source },
        };
        Button dismiss = ToolButtons.Small(IconKeys.Close, "Close pinned documentation", close);
        dismiss.VerticalAlignment = VerticalAlignment.Top;
        DockPanel title = new() { Margin = PopupFrame.CardInset };
        SetDock(dismiss, Dock.Right);
        title.Children.Add(dismiss);
        title.Children.Add(heading);
        SetDock(title, Dock.Top);
        Children.Add(title);
        Children.Add(scroll);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            {
                close();
                e.Handled = true;
            }
        };
    }

    public void Show(InfoCard from, string file)
    {
        source.Text = Path.GetFileName(file);
        from.TransferDocumentationTo(body);
    }

    public void Clear() => body.Clear();
}
