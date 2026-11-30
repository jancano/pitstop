using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Pitstop.App.Workspace;
using Pitstop.Editor;
using Pitstop.Text;

namespace Pitstop.App.CSharp;

internal sealed record FixPreviewLine(int Number, string Text, char Change);

internal sealed record EditorFixPreview(string Heading, IReadOnlyList<FixPreviewLine> Lines, Action Apply)
{
    internal static EditorFixPreview? Create(string heading, TextSnapshot text, IReadOnlyList<TextEdit> edits, Action apply)
    {
        int first = Math.Max(0, text.GetLineFromOffset(edits[0].Start) - 1);
        int last = Math.Min(text.LineCount - 1, text.GetLineFromOffset(edits[^1].Start + edits[^1].Length) + 1);
        int from = text.GetLineStart(first);
        int length = text.GetLine(last).EndIncludingBreak - from;
        if (last - first >= 6 || length > 768 || edits.Sum(edit => edit.Text.Length) > 768)
        {
            return null;
        }
        TextSnapshot excerpt = new TextDocument(text.GetText(from, length)).Snapshot;
        string[] before = LineDiff.Lines(excerpt.ToString());
        string[] after = LineDiff.Lines(excerpt.Apply([.. edits.Select(edit => edit with { Start = edit.Start - from })]).ToString());
        IReadOnlyList<DiffHunk> hunks = LineDiff.Hunks(before, after);
        if (hunks.Count == 0 || before.Concat(after).Any(line => line.Length > 140)
            || before.Length + hunks.Sum(hunk => hunk.NewCount) > 8)
        {
            return null;
        }
        List<FixPreviewLine> lines = [];
        int old = 0;
        foreach (DiffHunk hunk in hunks)
        {
            for (; old < hunk.OldStart; old++)
            {
                lines.Add(new(first + old + 1, before[old], ' '));
            }
            for (; old < hunk.OldStart + hunk.OldCount; old++)
            {
                lines.Add(new(first + old + 1, before[old], '−'));
            }
            for (int added = hunk.NewStart; added < hunk.NewStart + hunk.NewCount; added++)
            {
                lines.Add(new(first + added + 1, after[added], '+'));
            }
        }
        for (; old < before.Length; old++)
        {
            lines.Add(new(first + old + 1, before[old], ' '));
        }
        return new(heading, lines, apply);
    }
}

internal sealed partial class CodeActions
{
    private Func<EditorFix?> FollowFixPreview(ChoicePopup choices, OpenDocument document)
    {
        InfoCard card = new("Proposed source change", context.Browse)
        {
            Name = "ContextActionPreview", IsHitTestVisible = false,
        };
        EditorFix? showing = null;
        bool enabled = true;
        CodeEditor editor = Editor;
        choices.Moved += (_, _) => Refresh();
        choices.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Q && e.KeyModifiers == KeyModifiers.Control)
            {
                enabled = !enabled;
                Refresh();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        void Resize(object? sender, SizeChangedEventArgs args) => Refresh();
        editor.SizeChanged += Resize;
        popups.WhenClosed(() =>
        {
            editor.SizeChanged -= Resize;
            (card.Parent as Panel)?.Children.Remove(card);
        });
        Refresh();
        // The selected preview is read immediately before closing the menu and applying its fix.
        return () => showing;

        void Refresh()
        {
            if (popups.Modal != choices)
            {
                return;
            }
            showing = null;
            card.IsVisible = false;
            if (!enabled || context.Editors.Active != document
                || choices.Selected?.Value is not EditorFix { Preview: { } preview } fix
                || fix.On(document.Text.Snapshot) is null)
            {
                return;
            }
            card.Clear();
            card.AddFixPreview(preview, Languages.Language.ForPath(document.Path));
            popups.OnLayer(card);
            card.IsVisible = true;
            card.IsVisible = popups.PlaceFixPreview(card, choices);
            showing = card.IsVisible ? fix : null;
        }
    }
}
