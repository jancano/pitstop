using Avalonia;
using Avalonia.Media;
using Pitstop.Text;

namespace Pitstop.Editor;

/// <summary>A live template being filled in: each variable in turn has all its places selected, so what is typed fills
/// every one, Tab goes on to the next and Shift+Tab back, and after the last the caret goes to the
/// template's end. Escape, a caret that leaves the variable or another document shown ends it. Each place is boxed
/// while it lasts, and the document carries it through edits by its anchors, which its end takes away.</summary>
public sealed partial class CodeEditor
{
    private Session? snippet;
    private bool steppingField;

    /// <summary>Whether a template is being filled in.</summary>
    public bool IsInSnippet => snippet is not null;

    /// <summary>Puts a template's text over a range, its line breaks the document's, and selects its first variable's
    /// places.</summary>
    public void InsertSnippet(TextRange replace, Snippet inserted)
    {
        EndSnippet();
        string eol = document.LineEnding;
        ApplyEdits([new TextEdit(replace.Start, replace.Length, LineEndings.In(inserted.Text, eol))]);
        SelectSnippet(replace, inserted, eol);
    }

    /// <summary>Inserts a template as part of the key that triggered it, while that key and its snapshot are still current.</summary>
    public void FormatSnippetAt(TextSnapshot asked, TextRange replace, Snippet inserted)
    {
        if (formattedKey is null || !ReferenceEquals(document.Snapshot, asked) || IsReadOnly || selections.HasMultiple)
        {
            return;
        }
        EndSnippet();
        string eol = document.LineEnding;
        TextRange first = inserted.Fields.FirstOrDefault() is [{ } stop, ..] ? stop : inserted.End;
        SelectionSet after = SelectionSet.Single(new Selection(Placed(first.Start), Placed(first.End)));
        JoinFormatting(asked, [new TextEdit(replace.Start, replace.Length, LineEndings.In(inserted.Text, eol))], after);
        SelectSnippet(replace, inserted, eol);

        int Placed(int offset) => replace.Start + LineEndings.In(inserted.Text[..offset], eol).Length;
    }

    private void SelectSnippet(TextRange replace, Snippet inserted, string eol)
    {
        int at = replace.Start;
        TextRange end = TextRange.FromBounds(Placed(inserted.End.Start) + at, Placed(inserted.End.End) + at);
        // A place grows with what is typed at either end of it; the end, once empty, goes along with what is typed at it.
        snippet = new Session(
            [.. inserted.Fields.Select(f => f.Select(r => document.RangeAt(TextRange.FromBounds(Placed(r.Start) + at, Placed(r.End) + at), AnchorGravity.Before, AnchorGravity.After)).ToList())],
            document.RangeAt(end, AnchorGravity.Before, AnchorGravity.After, empty: AnchorGravity.After))
        {
            Insertion = document.NextUndo,
            ContinuationPrefix = inserted.ContinuationPrefix,
        };
        StepField(1);

        // Every place after a break in a template written with '\n' moves as the break grows in a CRLF file.
        int Placed(int offset)
        {
            int grown = 0;
            for (int i = 0; i < offset && eol != "\n"; i++)
            {
                if (inserted.Text[i] == '\n' && (i == 0 || inserted.Text[i - 1] != '\r'))
                {
                    grown += eol.Length - 1;
                }
            }
            return offset + grown;
        }
    }

    /// <summary>Ends the template being filled in, if one is, its places no longer carried.</summary>
    private void EndSnippet()
    {
        if (snippet is { } session)
        {
            snippet = null;
            session.Remove();
        }
    }

    /// <summary>Tab, Shift+Tab, Enter and Escape while a template is filled in; false for any other action.</summary>
    private bool RunSnippetKey(string action)
    {
        if (snippet is not { Current: >= 0 } session)
        {
            return false;
        }
        switch (action)
        {
            case EditorActions.NewLine when session.ContinuationPrefix is { } prefix:
                List<AnchoredRange> field = session.Fields[session.Current];
                // Tab selects a whole field. Enter there appends a line after its existing text.
                SelectionSet at = selections.With(selection => field.Any(range => range.Start == selection.Start && range.End == selection.End)
                    ? Selection.At(selection.End) : selection);
                Apply(TextEditing.Insert(document.Snapshot, at, document.LineEnding + prefix, EditKind.Other));
                return true;
            case EditorActions.Indent or EditorActions.NewLine:
                StepField(1);
                return true;
            case EditorActions.Outdent:
                StepField(-1);
                return true;
            case EditorActions.Escape:
                EndSnippet();
                SetSelections(SelectionSet.Single(selections.Primary.Caret), reveal: false);
                return true;
        }
        return false;
    }

    private void StepField(int step)
    {
        Session session = snippet!;
        int next = Math.Max(0, session.Current + step);
        steppingField = true;
        try
        {
            if (next >= session.Fields.Count)
            {
                EndSnippet();
                int length = document.Snapshot.Length;
                SetSelections(SelectionSet.Single(new Selection(Math.Min(session.End.Start, length), Math.Min(session.End.End, length))), reveal: true);
                return;
            }
            session.Current = next;
            SetSelections(SelectionSet.Create([.. session.Fields[next].Select(r => new Selection(r.Start, r.End))], 0), reveal: true);
        }
        finally
        {
            steppingField = false;
        }
    }

    /// <summary>Ends the template when a caret goes outside the variable being filled in.</summary>
    private void CheckSnippet()
    {
        if (snippet is not { Current: >= 0 } session || steppingField)
        {
            return;
        }
        List<AnchoredRange> places = session.Fields[session.Current];
        if (!selections.Items.All(s => places.Any(r => r.Start <= s.Start && s.End <= r.End)))
        {
            EndSnippet();
            Redraw();
        }
    }

    /// <summary>A box around each place of the template, the variable being filled in in the caret's colour.</summary>
    private void DrawSnippet(DrawingContext context, TextSnapshot text, double left)
    {
        if (snippet is not { } session)
        {
            return;
        }
        for (int f = 0; f < session.Fields.Count; f++)
        {
            Pen pen = new(f == session.Current ? palette.Caret : palette.LineNumber, 1);
            foreach (AnchoredRange field in session.Fields[f])
            {
                TextRange place = field.Range;
                if (place.End > text.Length || place.End < frameStart || place.Start > frameEnd)
                {
                    continue;
                }
                int firstLine = text.GetLineFromOffset(place.Start);
                for (int index = 0; index < rowsShown.Count; index++)
                {
                    RowSpan row = rowsShown[index];
                    if (row.End < place.Start)
                    {
                        continue;
                    }
                    if (row.Start > place.End)
                    {
                        break;
                    }
                    int start = Math.Max(row.Start, place.Start);
                    int end = Math.Min(row.End, place.End);
                    if (row.Line > firstLine && session.ContinuationPrefix is { } prefix)
                    {
                        LineSpan line = text.GetLine(row.Line);
                        if (line.Length >= prefix.Length && text.GetText(line.Start, prefix.Length) == prefix)
                        {
                            start = Math.Max(start, line.Start + prefix.Length);
                        }
                    }
                    if (start > end || (start == end && (end != place.End || (!row.IsLast && end == row.End)
                        || (row.Row != 0 && end == row.Start && place.Length != 0))))
                    {
                        continue;
                    }
                    LineView view = ViewOf(text, row);
                    Gap[] gaps = GapsOn(row);
                    double from = left + row.Indent;
                    double x1 = from + XWith(view, gaps, start - row.Start, StandsAfterHints(start));
                    double x2 = Math.Max(x1 + 2, from + XWith(view, gaps, end - row.Start, StandsAfterHints(end)));
                    double y = ((frameRow + index) * metrics.LineHeight) - scroll.Y;
                    context.DrawRectangle(null, pen, new Rect(x1 - 1, y + 1, x2 - x1 + 2, metrics.LineHeight - 2), 2, 2);
                }
            }
        }
    }

    /// <summary>A template's places by variable, in Tab's order, and its end: where the caret goes, or what is selected.</summary>
    private sealed class Session(List<List<AnchoredRange>> fields, AnchoredRange end)
    {
        public List<List<AnchoredRange>> Fields { get; } = fields;
        public AnchoredRange End { get; } = end;
        public object? Insertion { get; init; }
        public string? ContinuationPrefix { get; init; }
        public int Current { get; set; } = -1;

        public void Remove()
        {
            foreach (AnchoredRange place in Fields.SelectMany(f => f))
            {
                place.Remove();
            }
            End.Remove();
        }
    }
}
