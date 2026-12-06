using Pitstop.Text;
using Pitstop.Vcs;

namespace Pitstop.UnitTests.Vcs;

public sealed class CarriedBlameTests
{
    [Theory]
    [InlineData("line", 4, 0, "\n", 1, true)]
    [InlineData("line", 4, 0, "\r\n", 1, true)]
    [InlineData("line\r\n", 6, 0, "x", 2, true)]
    [InlineData("line\n", 0, 5, "", 0, false)]
    [InlineData("", 0, 0, "x\n", 1, false)]
    public void The_trailing_editor_row_is_not_a_git_blame_line(string initial, int start, int removed, string inserted,
        int expectedCount, bool keepsFirst)
    {
        TextDocument document = new(initial);
        BlameLine committed = new(new string('a', 40), "Ada", default, "First");
        CarriedBlame blame = new(initial.Length == 0 ? [] : [committed], document.Snapshot);
        document.Changed += (_, change) => blame.Follow(change);
        document.Edit([new TextEdit(start, removed, inserted)], SelectionSet.Single(0), SelectionSet.Single(0));
        IReadOnlyList<BlameLine> current = Assert.IsAssignableFrom<IReadOnlyList<BlameLine>>(blame.Now(document.Snapshot));
        Assert.Equal(expectedCount, current.Count);
        Assert.Equal(keepsFirst, current.Count > 0 && ReferenceEquals(committed, current[0]));
    }

    /// <summary>Random changes (typing, line breaks, lines put in at a line's start or after its end, deletions within a line
    /// and across lines, edits at several carets) to a blamed file, taken in a few at a time: after each read, the blame
    /// carried reads line by line, by index and in order, as a plain list copied line by line through each change does; and
    /// a change among twenty thousand lines allocates what one among two thousand does.</summary>
    [Fact]
    public void A_blame_carried_through_random_changes_reads_as_one_copied_line_by_line_and_a_change_costs_the_lines_it_reached()
    {
        Random random = new(2654);
        BlameLine[] commits = [.. Enumerable.Range(0, 5).Select(i => new BlameLine(new string((char)('a' + i), 40), $"Author {i}", DateTimeOffset.FromUnixTimeSeconds(100 * (i + 1)), $"Commit {i}"))];
        TextDocument document = new(string.Concat(Enumerable.Range(0, 400).Select(i => $"line {i}\n")));
        List<BlameLine> model = [.. Enumerable.Range(0, 400).Select(i => commits[i / 7 % commits.Length])];
        CarriedBlame carried = new([.. model], document.Snapshot);
        document.Changed += (_, change) =>
        {
            carried.Follow(change);
            model = Copied(model, change);
            int count = change.After.LineCount - (change.After.GetLine(change.After.LineCount - 1).Length == 0 ? 1 : 0);
            if (model.Count > count)
            {
                model.RemoveRange(count, model.Count - count);
            }
        };
        string[] typed = ["x", "\n", "int y;\n", "\nint z;", "", "a\nb\nc\n"];
        for (int step = 0; step < 400; step++)
        {
            TextSnapshot text = document.Snapshot;
            List<TextEdit> edits = [];
            int from = 0;
            for (int caret = random.Next(1, 4); caret > 0 && from <= text.Length; caret--)
            {
                // Now and then a line's own start or end, where lines put in leave it as it was.
                int line = text.GetLineFromOffset(random.Next(from, text.Length + 1));
                int at = random.Next(3) switch
                {
                    0 => Math.Max(from, text.GetLineStart(line)),
                    1 => Math.Max(from, text.GetLine(line).End),
                    _ => random.Next(from, text.Length + 1),
                };
                int length = random.Next(4) switch
                {
                    0 or 1 => 0,
                    2 => Math.Min(text.Length - at, random.Next(1, 6)),
                    _ => Math.Min(text.Length - at, random.Next(10, 120)),
                };
                edits.Add(new TextEdit(at, length, typed[random.Next(typed.Length)]));
                from = at + length + 1;
            }
            document.Edit(edits, SelectionSet.Single(0), SelectionSet.Single(0));
            if (random.Next(3) != 0)
            {
                continue;
            }
            IReadOnlyList<BlameLine> now = carried.Now(document.Snapshot) ?? throw new InvalidOperationException($"Step {step} (seed 2654): the blame carried no further than the text blamed");
            Assert.True(now.Count == model.Count, $"Step {step} (seed 2654): the blame carried holds {now.Count} lines, where one copied line by line holds {model.Count}");
            int i = 0;
            foreach (BlameLine read in now)
            {
                Assert.True(read == model[i] && now[i] == model[i],
                    $"Step {step} (seed 2654): line {i + 1} of the blame carried reads {read.Author} in order and {now[i].Author} by index, where one copied line by line reads {model[i].Author}");
                i++;
            }
        }
        long few = Carried(2_000);
        long many = Carried(20_000);
        Assert.True(many < few + 1024, $"A change among 20,000 blamed lines allocated {many:N0} bytes carrying the blame, against {few:N0} among 2,000: the lines it did not reach were copied");
        TestContext.Current.SendDiagnosticMessage($"Blame carry allocated {few} bytes at 2,000 lines and {many} at 20,000 lines.");

        // The least a key typed in the middle of a blamed file allocates as its blame is next read, of three, after
        // changes at fifty places have cut it into stretches.
        static long Carried(int lines)
        {
            TextDocument document = new(string.Concat(Enumerable.Repeat("line\n", lines)));
            CarriedBlame carried = new([.. Enumerable.Range(0, lines).Select(i => new BlameLine(new string('a', 40), "Ada", default, "First"))], document.Snapshot);
            document.Changed += (_, change) => carried.Follow(change);
            for (int place = 0; place < 50; place++)
            {
                int at = document.Snapshot.GetLineStart(place * (lines / 50));
                document.Edit([new TextEdit(at, 0, "x")], SelectionSet.Single(at), SelectionSet.Single(at + 1));
            }
            Assert.NotNull(carried.Now(document.Snapshot));
            long least = long.MaxValue;
            for (int key = 0; key < 3; key++)
            {
                int middle = document.Snapshot.GetLineStart((lines / 2) + 3) + 2;
                document.Edit([new TextEdit(middle, 0, "x")], SelectionSet.Single(middle), SelectionSet.Single(middle + 1));
                long before = GC.GetAllocatedBytesForCurrentThread();
                Assert.NotNull(carried.Now(document.Snapshot));
                least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
            }
            return least;
        }

        // A blame copied line by line through a change: the lines each run of edits touched not committed yet, as they
        // stand after it, the rest as they were, a line that lines were put in above or below (a paste at its start, Enter
        // at its end) among them.
        static List<BlameLine> Copied(List<BlameLine> lines, DocumentChangedEventArgs change)
        {
            BlameLine uncommitted = new(new string('0', 40), "Not Committed Yet", default, string.Empty);
            TextSnapshot before = change.Before;
            IReadOnlyList<TextEdit> edits = change.Edits;
            List<BlameLine> made = [];
            int copied = 0;
            int i = 0;
            while (i < edits.Count)
            {
                int first = before.GetLineFromOffset(edits[i].Start);
                int last = before.GetLineFromOffset(edits[i].End);
                int added = edits[i].Text.Count(c => c == '\n') - (last - first);
                int j = i + 1;
                while (j < edits.Count && before.GetLineFromOffset(edits[j].Start) <= last)
                {
                    int end = before.GetLineFromOffset(edits[j].End);
                    added += edits[j].Text.Count(c => c == '\n') - (end - before.GetLineFromOffset(edits[j].Start));
                    last = Math.Max(last, end);
                    j++;
                }
                LineSpan at = before.GetLine(first);
                bool lone = j == i + 1 && edits[i].Length == 0 && added > 0;
                int kept = lone && edits[i].Start == at.Start && edits[i].Text.EndsWith('\n') ? 0
                    : lone && edits[i].Start == at.End && edits[i].Text.StartsWith('\n') ? 1
                    : -1;
                for (int line = copied; line < (kept == 1 ? first + 1 : first) && line < lines.Count; line++)
                {
                    made.Add(lines[line]);
                }
                for (int line = first; line <= last + added - (kept >= 0 ? 1 : 0); line++)
                {
                    made.Add(uncommitted);
                }
                copied = kept == 0 ? first : last + 1;
                i = j;
            }
            for (int line = copied; line < lines.Count; line++)
            {
                made.Add(lines[line]);
            }
            return made;
        }
    }

}
