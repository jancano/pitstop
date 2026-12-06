using System.ComponentModel;
using System.Collections;
using Avalonia;
using Avalonia.Media.TextFormatting;
using Pitstop.App.Workspace;
using Pitstop.Editor;
using Pitstop.Vcs;

namespace Pitstop.App.Vcs;

/// <summary>The gutter's annotations column at its left edge (Git blame): each line's commit muted, on a ground of its own
/// with a rule after it, as wide as the longest; none while the file shows none. Read from the file shown as it changes
/// them. A click on a line is <see cref="Pressed"/>'s.</summary>
public sealed class BlameColumn : IGutterColumn
{
    private readonly FollowedDocument file;
    private IReadOnlyList<string?> measured = [];
    private int longest;

    public BlameColumn() => file = FollowedDocument.OfProperties(OnFileChanged);

    public event EventHandler? Changed;

    /// <summary>A click on a line's annotation (from zero).</summary>
    public event EventHandler<int>? Pressed;

    /// <summary>Text per line, null for a line with none; empty for no column.</summary>
    public IReadOnlyList<string?> Labels => file.Document?.GutterAnnotations ?? [];

    /// <summary>Shows a file's annotations, followed as it changes them; none for no file.</summary>
    public void Show(OpenDocument? document)
    {
        if (file.Show(document))
        {
            Measure();
        }
    }

    private void OnFileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OpenDocument.GutterAnnotations))
        {
            Measure();
        }
    }

    /// <summary>Finds the longest label once for each list, and has the editor draw them.</summary>
    private void Measure()
    {
        IReadOnlyList<string?> labels = Labels;
        if (!ReferenceEquals(labels, measured))
        {
            measured = labels;
            longest = labels is BlameLabels blame ? blame.Longest : labels.Count == 0 ? 0 : labels.Max(l => l?.Length ?? 0);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public double Width(GutterFont font) => longest == 0 ? 0 : (longest * font.CharWidth) + 18;

    public void Draw(GutterFrame frame)
    {
        if (frame.Width <= 0)
        {
            return;
        }
        frame.Context.FillRectangle(frame.Brush(TokenKeys.Editor_CurrentLine), new Rect(frame.Left, 0, frame.Width - 6, frame.Height));
        foreach (GutterLine shown in frame.Lines)
        {
            if (shown.Line >= Labels.Count || Labels[shown.Line] is not { Length: > 0 } label)
            {
                continue;
            }
            TextLine text = frame.Label(label, TokenKeys.Editor_LineNumber);
            text.Draw(frame.Context, new Point(frame.Left + 8, shown.Top + (frame.LineHeight - text.Height) / 2));
        }
    }

    public GutterAnswer Press(GutterPress press)
    {
        if (press.Click.Context || !press.OnStrip || Pressed is null)
        {
            return GutterAnswer.Passed;
        }
        Pressed(this, press.Click.Line);
        return GutterAnswer.Taken;
    }
}

/// <summary>Commit labels formatted once per Git result and applied to the lines visible in the gutter.</summary>
internal sealed class BlameLabels : IReadOnlyList<string?>
{
    private const string Uncommitted = "Not committed yet";
    private readonly Dictionary<string, string> committed;
    private readonly IReadOnlyList<BlameLine> lines;
    private readonly int maxLength;

    public BlameLabels(IReadOnlyList<BlameLine> lines)
    {
        this.lines = lines;
        committed = new(StringComparer.Ordinal);
        maxLength = Uncommitted.Length;
        foreach (BlameLine line in lines)
        {
            if (line.IsCommitted && !committed.ContainsKey(line.Hash))
            {
                string label = $"{line.Time.ToLocalTime():yyyy-MM-dd} {(line.Author.Length > 14 ? line.Author[..14] : line.Author)}";
                committed.Add(line.Hash, label);
                maxLength = Math.Max(maxLength, label.Length);
            }
        }
    }

    private BlameLabels(BlameLabels prior, IReadOnlyList<BlameLine> lines)
    {
        this.lines = lines;
        committed = prior.committed;
        maxLength = prior.maxLength;
    }

    public BlameLabels WithLines(IReadOnlyList<BlameLine> current) => ReferenceEquals(lines, current) ? this : new(this, current);
    public int Count => lines.Count;
    public int Longest => Count == 0 ? 0 : maxLength;

    public string? this[int index]
    {
        get
        {
            BlameLine line = lines[index];
            BlameLine? previous = index == 0 ? null : lines[index - 1];
            if (line.IsCommitted)
            {
                return previous?.Hash == line.Hash ? null : committed[line.Hash];
            }
            return previous is { IsCommitted: false } ? null : Uncommitted;
        }
    }

    public IEnumerator<string?> GetEnumerator()
    {
        for (int i = 0; i < Count; i++)
        {
            yield return this[i];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
