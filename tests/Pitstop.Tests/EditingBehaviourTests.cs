using System.Text;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.TextInput;
using Pitstop.Editor;
using Pitstop.Text;

namespace Pitstop.Tests;

/// <summary>The editing a person notices when it is wrong, each pressed through the real editor with
/// Rider's keys: typing help, Enter, several carets, the line commands, comments and the clipboard.</summary>
public sealed class EditingBehaviourTests
{
    /// <summary>A tab reaches the next stop from wherever it starts: the X after "a", "ab", "abc" and a lone tab stand in one
    /// column, the one after "abcd" at the next stop, and after Hebrew or Chinese at a stop right of the word; carets cloned
    /// down from before the first X stand before each; on a line too long to lay out whole, the fields after its tabs stand
    /// at their stops, a letter typed before its first tab or among the hundreds of letters before the next leaving them
    /// there; and soft wrap puts a field on the row where the same field after two spaces in place of its tab goes (#2690).</summary>
    [AvaloniaFact]
    public void A_tab_reaches_the_next_stop_wherever_it_starts_on_a_short_line_a_long_one_and_a_wrapped_one_and_carets_cloned_down_a_column_stay_in_it()
    {
        string fields = new string('y', 600) + string.Concat(Enumerable.Repeat("\tfield", 400));
        string tabbed = string.Concat(Enumerable.Repeat("ab\t", 60));
        string spaced = string.Concat(Enumerable.Repeat("ab  ", 60));
        EditorRig rig = new($"a\tX\nab\tX\nabc\tX\nabcd\tX\n\tX\nשלום\tX\n中\tX\na\tX{fields}\n{tabbed}\n{spaced}");
        TextSnapshot text = rig.Document.Snapshot;
        int Start(int line) => text.GetLineStart(line);
        int X(int line) => Start(line) + text.GetLineText(line).IndexOf('X', StringComparison.Ordinal);
        double At(int offset) => rig.Editor.PointOf(offset).X;
        double column = (At(Start(3) + 4) - At(Start(3))) / 4;
        double stop = column * rig.Editor.Indent.TabWidth;
        foreach (int line in new[] { 1, 2, 4, 7 })
        {
            Assert.True(Math.Abs(At(X(line)) - At(X(0))) < 0.5, $"The X on line {line + 1} stands at {At(X(line))}, the one after \"a\" and a tab at {At(X(0))}: a tab is drawn as wide wherever it starts, not to the next stop");
        }
        Assert.True(Math.Abs(At(X(0)) - At(Start(0)) - stop) < 0.5, $"The X after \"a\" and a tab stands {At(X(0)) - At(Start(0))} from the line's start, not at the first stop, {stop}");
        Assert.True(Math.Abs(At(X(3)) - At(Start(3)) - (2 * stop)) < 0.5, $"The X after \"abcd\" and a tab stands {At(X(3)) - At(Start(3))} from the line's start, not at the second stop, {2 * stop}");
        // A right-to-left word's first character is drawn at its right: the lines' left edge is the first line's start.
        foreach (int line in new[] { 5, 6 })
        {
            double from = At(X(line)) - At(Start(0));
            double letters = Enumerable.Range(Start(line), X(line) - Start(line)).Max(At) - At(Start(0));
            Assert.True(Math.Abs(from - (Math.Round(from / stop) * stop)) < 0.5 && from > letters, $"The X after \"{text.GetLineText(line)[..^2]}\" and a tab stands {from} from the line's start, its letters reaching {letters}: not at a stop past them");
        }

        rig.PlaceCaret(X(0));
        rig.Press("control shift DOWN");
        rig.Press("control shift DOWN");
        string carets = string.Join(", ", rig.Editor.Selections.Items.Select(s => s.Caret));
        Assert.True(carets == $"{X(0)}, {X(1)}, {X(2)}", $"Carets cloned down from before the X on line 1 stand at {carets}, not before the X on lines 1 to 3, {X(0)}, {X(1)} and {X(2)}");
        rig.Press("ESCAPE");

        // Field k of the long line starts at column 8k + 608, far past what is laid out on screen; every column of fifty of
        // them stands where it does, so a column read from a measure kept past an edit is held as well as one after a tab.
        int Field(int k) => Start(7) + 604 + (6 * k);
        void FieldsAtTheirStops(string after, int typed)
        {
            foreach (int k in new[] { 0, 1, 199, 399 })
            {
                double at = At(Field(k) + typed) - At(Start(7));
                Assert.True(Math.Abs(at - ((2 * k) + 152) * stop) < 0.5, $"{after}, field {k} of the long line stands at {at}, not at its stop, {((2 * k) + 152) * stop}");
            }
            for (int at = Field(100); at < Field(150); at++)
            {
                double now = At(at + typed) - At(Start(7));
                double cells = 608 + (8 * ((at - Field(0)) / 6)) + ((at - Field(0)) % 6);
                Assert.True(Math.Abs(now - (cells * column)) < 0.5, $"{after}, column {at + typed - Start(7)} of the long line stands at {now}, not at {cells * column}: a tab before it is not as wide as from where it starts");
            }
        }
        FieldsAtTheirStops("As the line is first measured", 0);
        foreach ((int at, string where) in new[] { (1, "before the long line's first tab"), (100, "among the hundreds of letters before its second") })
        {
            rig.PlaceCaret(Start(7) + at);
            rig.Type("b");
            text = rig.Document.Snapshot;
            Assert.True(Math.Abs(At(X(7)) - At(X(0))) < 0.5, $"After \"b\" typed {where} the long line's X stands at {At(X(7))}, not at the stop the first X stands at, {At(X(0))}");
            FieldsAtTheirStops($"After \"b\" typed {where}", text.GetLine(7).Length - 3003);
        }

        rig.Window.Width = 640;
        rig.Editor.SoftWrap = true;
        Ui.Settle();
        int RowOf(int offset) => (int)Math.Round((rig.Editor.PointOf(offset).Y + rig.Editor.ScrollOffset.Y) / rig.Editor.LineHeight);
        Assert.True(RowOf(text.GetLine(9).End) > RowOf(Start(9)), "The line of fields does not wrap in an editor 640 wide");
        for (int k = 0; k < 60; k++)
        {
            int tabRow = RowOf(Start(8) + (3 * k)) - RowOf(Start(8));
            int spaceRow = RowOf(Start(9) + (4 * k)) - RowOf(Start(9));
            Assert.True(tabRow == spaceRow, $"Field {k} after tabs is on row {tabRow + 1} of its line, after two spaces in place of each tab on row {spaceRow + 1}: soft wrap measures a tab otherwise than it is drawn");
        }
    }

    /// <summary>Editing, the gate's checks as one flow: carets cloned down the lines type together and undo as one, a
    /// typed word undoes and redoes in one change, thousands of keys keep an Undo history within its bound, Select Next
    /// Occurrence takes the word and each copy, three lines joined around a blank one give one line, the comment chords
    /// add and take away comments, Copy with nothing selected takes the line, and an Option drag chooses a column that
    /// typing fills.</summary>
    [Gate]
    [AvaloniaFact]
    public void Carets_undo_selections_and_line_commands_edit_as_a_person_expects()
    {
        Flow.StepApart<EditingBehaviourTests>("caret's cloned down the lines type together and undo as one", t => t.Carets_cloned_down_the_lines_type_together_and_undo_as_one());
        Flow.StepApart<EditingBehaviourTests>("undoing a typed word takes it back in one change and redoing makes it again in one", t => t.Undoing_a_typed_word_takes_it_back_in_one_change_and_redoing_makes_it_again_in_one());
        Flow.StepApart<EditingBehaviourTests>("thousands of keys keep an undo history within its bound that still undoes their newest thousands of steps", t => t.Thousands_of_keys_keep_an_undo_history_within_its_bound_that_still_undoes_their_newest_thousands_of_steps());
        Flow.StepApart<EditingBehaviourTests>("select next occurrence picks the word then each copy and typing replaces them all", t => t.Select_next_occurrence_picks_the_word_then_each_copy_and_typing_replaces_them_all());
        Flow.StepApart<EditingBehaviourTests>("joining three selected lines whose middle one is only spaces gives one line and leaves the next alone", t => t.Joining_three_selected_lines_whose_middle_one_is_only_spaces_gives_one_line_and_leaves_the_next_alone());
        Flow.StepApart<EditingBehaviourTests>("the comment chords add and remove comments and the toggle undoes itself", t => t.The_comment_chords_add_and_remove_comments_and_the_toggle_undoes_itself());
        Flow.StepApart<EditingBehaviourTests>("copy with nothing selected takes the line and paste puts it back above", t => t.Copy_with_nothing_selected_takes_the_line_and_paste_puts_it_back_above());
        Flow.StepApart<EditingBehaviourTests>("option drag selects a column and typing fills every row", t => t.Option_drag_selects_a_column_and_typing_fills_every_row());
    }

    /// <summary>What is typed is drawn, the gate's checks as one flow: a word being typed keeps its colour before and
    /// after the reparse, a key draws the editor once, brackets take turns in three colours by depth, a selection from
    /// a line's start leaves the line above unpainted, and an input method's window opens on the caret's line and
    /// follows it, press and hold puts the accent chosen at every caret, and a composition moves the text after it
    /// aside.</summary>
    [Gate]
    [AvaloniaFact]
    public void What_is_typed_is_drawn_once_in_its_colours_and_an_input_method_writes_where_the_caret_is()
    {
        Flow.StepApart<EditingBehaviourTests>("a word being typed keeps its colour before the reparse lands and after", t => t.A_word_being_typed_keeps_its_colour_before_the_reparse_lands_and_after());
        Flow.StepApart<EditingBehaviourTests>("a key draws the editor once and a parse that changes a colour on screen draws it", t => t.A_key_draws_the_editor_once_and_a_parse_that_changes_a_colour_on_screen_draws_it());
        Flow.StepApart<EditingBehaviourTests>("brackets take turns in three colours by how deeply they nest and a comparison is not one", t => t.Brackets_take_turns_in_three_colours_by_how_deeply_they_nest_and_a_comparison_is_not_one());
        Flow.StepApart<EditingBehaviourTests>("a selection from the start of a line leaves the line above it unpainted", t => t.A_selection_from_the_start_of_a_line_leaves_the_line_above_it_unpainted());
        Flow.StepApart<EditingBehaviourTests>("the input method's window opens on the caret's line below a fold and far along a long line and follows the caret", t => t.The_input_methods_window_opens_on_the_carets_line_below_a_fold_and_far_along_a_long_line_and_follows_the_caret());
        Flow.StepApart<EditingBehaviourTests>("press and hold replaces the letter held with the accent chosen at every caret", t => t.Press_and_hold_replaces_the_letter_held_with_the_accent_chosen_at_every_caret());
        Flow.StepApart<EditingBehaviourTests>("a composition moves the text after it aside rather than covering it and goes in as typed", t => t.A_composition_moves_the_text_after_it_aside_rather_than_covering_it_and_goes_in_as_typed());
    }

    /// <summary>Occurrences taken from a caret leave longer names holding the word alone, and a brace typed above the
    /// one Enter wrote types over it unless a block around lacks its own.</summary>
    [AvaloniaFact]
    public void Words_and_braces_typed_go_where_a_person_means()
    {
        Flow.StepApart<EditingBehaviourTests>("occurrences of a word taken from a caret leave longer names holding it alone", t => t.Occurrences_of_a_word_taken_from_a_caret_leave_longer_names_holding_it_alone());
        Flow.StepApart<EditingBehaviourTests>("a brace typed above the one enter wrote types over it unless a block around lacks its own", t => t.A_brace_typed_above_the_one_enter_wrote_types_over_it_unless_a_block_around_lacks_its_own());
    }

    private void Carets_cloned_down_the_lines_type_together_and_undo_as_one()
    {
        EditorRig rig = new("one\ntwo\nthree");
        rig.Press("control shift DOWN");
        rig.Press("control shift DOWN");
        Assert.Equal(3, rig.Editor.Selections.Count);
        rig.Type("//");
        Assert.Equal("//one\n//two\n//three", rig.Text);
        rig.Press("meta Z");
        Assert.Equal("one\ntwo\nthree", rig.Text);
    }

    /// <summary>A word typed undoes and redoes as one change, so whatever follows the text (the anchors, folds, colours,
    /// the language server) hears of it once rather than once a key; the typing help's closer and the step over it go
    /// with the word.</summary>
    private void Undoing_a_typed_word_takes_it_back_in_one_change_and_redoing_makes_it_again_in_one()
    {
        EditorRig rig = new("first\n");
        rig.PlaceCaret(5);
        rig.Type(" Call(x)");
        Assert.Equal("first Call(x)\n", rig.Text);
        int changes = 0;
        rig.Document.Changed += (_, _) => changes++;

        rig.Press("meta Z");
        Assert.True(changes == 1, $"Undoing the word typed raised {changes} changes, one a key, so every handler of a change ran that often");
        Assert.Equal("first\n", rig.Text);
        Assert.Equal(5, rig.Caret);
        Assert.False(rig.Document.IsModified, "Undoing the only word typed left the text marked as changed from what was loaded");

        changes = 0;
        rig.Press("meta shift Z");
        Assert.True(changes == 1, $"Redoing the word typed raised {changes} changes, one a key");
        Assert.Equal("first Call(x)\n", rig.Text);
        Assert.Equal(13, rig.Caret);
    }

    /// <summary>Thousands of keys keep an undo history no larger than its bound, however many more are typed: no version
    /// of the text a key made stays held for its undo, and the newest steps, thousands of them, still undo one at a time
    /// back to the text the oldest kept began from and redo to the last.</summary>
    private void Thousands_of_keys_keep_an_undo_history_within_its_bound_that_still_undoes_their_newest_thousands_of_steps()
    {
        StringBuilder lines = new();
        for (int i = 0; i < 1500; i++)
        {
            lines.Append("    int value").Append(i).Append(" = Compute(").Append(i).Append(");\n");
        }
        string initial = lines.ToString();
        EditorRig rig = new(initial);
        rig.Window.Width = 300;
        rig.Window.Height = 120;
        int caret = initial.Length / 2;
        rig.PlaceCaret(caret);
        Ui.Settle();
        // Each version of the text a key leaves behind, held weakly: one the history keeps for its undo stays alive.
        List<WeakReference<TextSnapshot>> versions = [];
        rig.Document.Changed += (_, change) => versions.Add(new WeakReference<TextSnapshot>(change.Before));

        // A word and a space a step: a step for each two keys, the most steps a run of typing makes.
        const int Keys = 8000;
        string typed = string.Concat(Enumerable.Repeat("x ", Keys / 2));
        long[] kept = new long[Keys / 1000];
        for (int chunk = 0; chunk < kept.Length; chunk++)
        {
            rig.Type(typed.Substring(chunk * 1000, 1000));
            kept[chunk] = rig.Document.HistoryBytes;
        }
        Assert.True(rig.Text == initial[..caret] + typed + initial[caret..], "The keys did not type what they were");

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int alive = versions.Count(v => v.TryGetTarget(out _));
        Assert.True(alive <= 10, $"{alive} of the {versions.Count} versions of the text the keys left behind are still held, each with the pieces of text it was made of");
        string grew = string.Join(", ", kept.Select((bytes, i) => $"{(i + 1) * 1000} keys: {bytes / 1024} KB"));
        Assert.True(kept.All(bytes => bytes <= TextDocument.KeptBytes),
            $"The undo history kept more than its bound of {TextDocument.KeptBytes / 1024} KB as the keys went on ({grew})");
        Assert.True(kept[^1] > TextDocument.KeptBytes * 3 / 4 && kept[^2] > TextDocument.KeptBytes * 3 / 4,
            $"The keys never brought the undo history near its bound, so it was never held to it ({grew})");

        int steps = 0;
        while (rig.Document.CanUndo)
        {
            rig.Editor.TryExecute(EditorActions.Undo);
            steps++;
        }
        string start = rig.Text;
        Assert.True(steps >= 3000, $"Only the newest {steps} of the keys' {Keys / 2} steps undo, where the bound holds thousands");
        int dropped = start.Length - initial.Length;
        Assert.True(dropped > 0 && start == initial[..caret] + typed[..dropped] + initial[caret..],
            $"Undoing every step kept did not give back the text as the oldest step kept began from it ({dropped} characters typed before it)");
        Assert.Equal(caret + dropped, rig.Caret);
        while (rig.Document.CanRedo)
        {
            rig.Editor.TryExecute(EditorActions.Redo);
        }
        Assert.True(rig.Text == initial[..caret] + typed + initial[caret..], "Redoing every step did not give back the text the keys left");
    }

    private void Select_next_occurrence_picks_the_word_then_each_copy_and_typing_replaces_them_all()
    {
        EditorRig rig = new("total = total + total");
        rig.PlaceCaret(2);
        rig.Press("alt shift PERIOD");
        rig.Press("alt shift PERIOD");
        rig.Press("alt shift PERIOD");
        Assert.Equal(3, rig.Editor.Selections.Count);
        rig.Type("sum");
        Assert.Equal("sum = sum + sum", rig.Text);
    }

    private void Occurrences_of_a_word_taken_from_a_caret_leave_longer_names_holding_it_alone()
    {
        EditorRig rig = new("_value value values value");
        rig.PlaceCaret(9);
        rig.Press("alt shift PERIOD");
        rig.Press("alt shift PERIOD");
        rig.Press("alt shift PERIOD");
        rig.Type("amount");
        Assert.True(rig.Text == "_value amount values amount", $"Select Next Occurrence from a caret in value, typing amount, left {rig.Text}");
        rig.PlaceCaret(9);
        rig.Press("alt shift SEMICOLON");
        rig.Type("sum");
        Assert.True(rig.Text == "_value sum values sum", $"Select All Occurrences from a caret in amount, typing sum, left {rig.Text}");
    }

    private void Joining_three_selected_lines_whose_middle_one_is_only_spaces_gives_one_line_and_leaves_the_next_alone()
    {
        EditorRig rig = new("        Start();\n        \n        Stop();\n    }");
        rig.PlaceCaret(0);
        rig.Press("shift DOWN");
        rig.Press("shift DOWN");
        rig.Press("shift meta RIGHT");
        rig.Press("control shift J");
        Assert.Equal("        Start(); Stop();\n    }", rig.Text);
        Assert.Equal(new TextRange(0, "        Start(); Stop();".Length), rig.Editor.Selections.Primary.Range);
        rig.Press("meta Z");
        Assert.Equal("        Start();\n        \n        Stop();\n    }", rig.Text);
    }

    private void The_comment_chords_add_and_remove_comments_and_the_toggle_undoes_itself()
    {
        EditorRig rig = new("    Run();\n    Stop();");
        rig.Press("meta A");
        rig.Press("meta K");
        rig.Press("meta C");
        Assert.Equal("    // Run();\n    // Stop();", rig.Text);
        rig.Press("meta K");
        rig.Press("meta U");
        Assert.Equal("    Run();\n    Stop();", rig.Text);
        rig.Press("meta SLASH");
        rig.Press("meta SLASH");
        Assert.Equal("    Run();\n    Stop();", rig.Text);
    }

    private void Copy_with_nothing_selected_takes_the_line_and_paste_puts_it_back_above()
    {
        EditorRig rig = new("first\nsecond");
        rig.PlaceCaret(8);
        rig.Press("meta C");
        rig.Press("meta V");
        Ui.Settle();
        Assert.Equal("first\nsecond\nsecond", rig.Text);
        Assert.Equal(new TextPosition(2, 2), rig.Editor.CaretPosition);
    }

    private void Option_drag_selects_a_column_and_typing_fills_every_row()
    {
        EditorRig rig = new("abc\ndef\nghi");
        Point from = rig.Editor.PointOf(1) + new Point(1, 4);
        Point to = rig.Editor.PointOf(rig.Document.Snapshot.GetOffset(new TextPosition(2, 2))) + new Point(1, 4);
        rig.Window.MouseDown(Within(rig, from), MouseButton.Left, RawInputModifiers.Alt);
        rig.Window.MouseMove(Within(rig, to), RawInputModifiers.Alt | RawInputModifiers.LeftMouseButton);
        rig.Window.MouseUp(Within(rig, to), MouseButton.Left, RawInputModifiers.Alt);
        Ui.Settle();
        Assert.Equal(3, rig.Editor.Selections.Count);
        rig.Type("X");
        Assert.Equal("aXc\ndXf\ngXi", rig.Text);
    }

    private void A_word_being_typed_keeps_its_colour_before_the_reparse_lands_and_after()
    {
        string source = "class Numbers\n{\n    int Twice(int value) => value * 2;\n}\n";
        (Pitstop.App.MainWindow window, Pitstop.Editor.CodeEditor editor) = OpenCSharp(source);
        int method = source.IndexOf("Twice", StringComparison.Ordinal);
        Assert.Equal(Pitstop.Editor.TokenKind.Method, KindAt(editor, method));

        editor.Selections = SelectionSet.Single(method + "Twice".Length);
        window.KeyTextInput("r");
        Assert.Equal(Pitstop.Editor.TokenKind.Method, KindAt(editor, method + 5));
        Ui.Settle();
        Assert.Equal(Pitstop.Editor.TokenKind.Method, KindAt(editor, method + 5));
        window.Close();
    }

    /// <summary>A key draws the editor once: the parse it makes lands with the colours the key carried its words to,
    /// and a parse that changes nothing on screen draws nothing. A parse that does change a colour on screen draws it:
    /// a word typed becomes a keyword. The caret's blink draws the editor too, whenever a key's wait for its work
    /// outlasts 530 ms (a loaded machine's): its frames are not the key's.</summary>
    private void A_key_draws_the_editor_once_and_a_parse_that_changes_a_colour_on_screen_draws_it()
    {
        StringBuilder text = new("class Numbers\n{\n");
        for (int i = 0; i < 40; i++)
        {
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"    int Twice{i}(int value) => value * 2;\n");
        }
        string source = text.Append("    int Last()\n    {\n        int last = 1;\n    }\n}\n").ToString();
        (Pitstop.App.MainWindow window, Pitstop.Editor.CodeEditor editor) = OpenCSharp(source);
        int literal = source.IndexOf("value * 2;", StringComparison.Ordinal) + "value * 2".Length;
        editor.Selections = SelectionSet.Single(literal);
        Ui.Settle();
        for (int i = 0; i < 10; i++)
        {
            long drawn = Drawn(editor, () => window.KeyTextInput("2"));
            Assert.True(drawn == 1, $"Key {i + 1}, a digit in a number, drew the editor {drawn} times, the caret's blinks aside");
            Assert.Equal(Pitstop.Editor.TokenKind.Number, KindAt(editor, literal + i));
        }

        int end = editor.Document.Snapshot.ToString().IndexOf("int last = 1;", StringComparison.Ordinal) + "int last = 1;".Length;
        editor.Selections = SelectionSet.Single(end);
        window.KeyTextInput(" retur");
        Ui.Settle();
        Assert.NotEqual(Pitstop.Editor.TokenKind.ControlKeyword, KindAt(editor, end + 1));
        long keyword = Drawn(editor, () => window.KeyTextInput("n"));
        Assert.Equal(Pitstop.Editor.TokenKind.ControlKeyword, KindAt(editor, end + 1));
        Assert.True(keyword == 2, $"The key that made a keyword drew the editor {keyword} times, the caret's blinks aside, not once for the key and once for the keyword's colour");
        window.Close();
    }

    private void Brackets_take_turns_in_three_colours_by_how_deeply_they_nest_and_a_comparison_is_not_one()
    {
        const string source = "class C\n{\n    bool M(List<int> xs)\n    {\n        return Call(xs[0], 1 < 2);\n    }\n}\n";
        (Pitstop.App.MainWindow window, Pitstop.Editor.CodeEditor editor) = OpenCSharp(source);
        Pitstop.Editor.TokenKind? At(string before) => KindAt(editor, source.IndexOf(before, StringComparison.Ordinal) + before.Length - 1);

        Assert.Equal(Pitstop.Editor.TokenKind.Brace1, At("C\n{"));
        Assert.Equal(Pitstop.Editor.TokenKind.Brace2, At("M("));
        Assert.Equal(Pitstop.Editor.TokenKind.Brace3, At("List<"));
        Assert.Equal(Pitstop.Editor.TokenKind.Brace3, At("int>"));
        Assert.Equal(Pitstop.Editor.TokenKind.Brace3, At("Call("));
        // The fourth level comes round to the first colour.
        Assert.Equal(Pitstop.Editor.TokenKind.Brace1, At("xs["));
        Assert.Equal(Pitstop.Editor.TokenKind.Brace1, At("0]"));
        Assert.NotEqual(Pitstop.Editor.TokenKind.Brace1, At("1 <"));
        Assert.Equal(Pitstop.Editor.TokenKind.Brace1, KindAt(editor, source.LastIndexOf('}')));
        window.Close();
    }

    private void A_selection_from_the_start_of_a_line_leaves_the_line_above_it_unpainted()
    {
        EditorRig rig = new("first\nsecond\nthird\nfourth\nfifth\n");
        rig.PlaceCaret(rig.Text.IndexOf("second", StringComparison.Ordinal));
        rig.Press("shift DOWN");
        Assert.Equal("second\n", rig.Text[rig.Editor.Selections.Primary.Start..rig.Editor.Selections.Primary.End]);
        Ui.Settle();

        // Past the lines' ends, where a selection running on through a line break fills to the edge.
        Avalonia.Media.Color above = Ui.Pixel(rig.Window, PastTheEnd(rig, 0));
        Avalonia.Media.Color selected = Ui.Pixel(rig.Window, PastTheEnd(rig, 1));
        Avalonia.Media.Color plain = Ui.Pixel(rig.Window, PastTheEnd(rig, 4));
        Assert.True(selected != plain, $"The selected line is {selected} past its end, as a line with no selection is");
        Assert.True(above == plain,
            $"The line above the selection is {above} past its end, the selection's {selected}, not the editor's {plain}: the selection reaches back over the line break before it");
    }

    private void The_input_methods_window_opens_on_the_carets_line_below_a_fold_and_far_along_a_long_line_and_follows_the_caret()
    {
        StringBuilder text = new();
        for (int i = 0; i < 40; i++)
        {
            text.Append("    int value").Append(i).Append(" = ").Append(i).Append(";\n");
        }
        text.Append(string.Concat(Enumerable.Range(0, 20_000).Select(i => $"w{i % 10} "))).Append('\n');
        EditorRig rig = new(text.ToString());
        TextSnapshot snapshot = rig.Document.Snapshot;
        TextInputMethodClient client = InputMethodOf(rig.Editor);
        // Lines 3 to 22 folded away behind line 2: the caret on line 30 is drawn on the eleventh row.
        rig.Editor.SetFoldRegions([new FoldRegion(snapshot.GetLine(2).End, snapshot.GetLine(22).End, "...", Folded: true)]);
        rig.PlaceCaret(snapshot.GetLineStart(30) + 6);
        Ui.Settle();
        Rect cursor = client.CursorRectangle;
        double row = (10 * rig.Editor.LineHeight) - rig.Editor.ScrollOffset.Y;
        Assert.True(Math.Abs(cursor.Y - row) < 0.5, $"The input method's window would open at y {cursor.Y}, a fold's height from the caret's row at {row}");
        Assert.Equal(rig.Editor.PointOf(rig.Caret), cursor.TopLeft);

        string seen = string.Empty;
        client.CursorRectangleChanged += (_, _) => seen += "cursor ";
        client.SelectionChanged += (_, _) => seen += "selection ";
        client.SurroundingTextChanged += (_, _) => seen += "text ";
        rig.Press("RIGHT");
        Assert.True(seen.Contains("cursor", StringComparison.Ordinal) && seen.Contains("selection", StringComparison.Ordinal),
            $"The caret moved and the input method heard only [{seen}], so its window stays where the caret was");
        Assert.Equal(rig.Editor.PointOf(rig.Caret), client.CursorRectangle.TopLeft);
        seen = string.Empty;
        rig.Press("DOWN");
        Assert.True(seen.Contains("text", StringComparison.Ordinal), $"The caret went to another line and the input method heard only [{seen}]");
        Assert.Equal(rig.Text.Split('\n')[31], client.SurroundingText);
        seen = string.Empty;
        rig.Type("z");
        Assert.True(seen.Contains("text", StringComparison.Ordinal) && seen.Contains("cursor", StringComparison.Ordinal),
            $"A letter typed and the input method heard only [{seen}]");
        seen = string.Empty;
        double folded = client.CursorRectangle.Y;
        rig.Editor.SetFoldRegions([]);
        Assert.True(seen.Contains("cursor", StringComparison.Ordinal), $"The lines above the caret unfolded and the input method heard only [{seen}]");
        Assert.Equal(folded + (20 * rig.Editor.LineHeight), client.CursorRectangle.Y, 3);

        int far = rig.Document.Snapshot.GetLineStart(40) + 50_000;
        rig.PlaceCaret(far);
        Ui.Settle();
        cursor = client.CursorRectangle;
        Assert.Equal(rig.Editor.PointOf(far), cursor.TopLeft);
        Assert.True(cursor.X > 0 && cursor.X < rig.Editor.Bounds.Width, $"The input method's window would open at x {cursor.X}, outside the editor's {rig.Editor.Bounds.Width}");
    }

    private void Press_and_hold_replaces_the_letter_held_with_the_accent_chosen_at_every_caret()
    {
        EditorRig rig = new("caf\ncaf\n");
        rig.PlaceCaret(3);
        rig.AddCaret(7);
        rig.Type("e");
        Assert.Equal("cafe\ncafe\n", rig.Text);
        TextInputMethodClient client = InputMethodOf(rig.Editor);
        // macOS's accent menu selects the letter it was held for through the client, then types the accent over it.
        TextSelection held = client.Selection;
        client.Selection = new TextSelection(held.End - 1, held.End);
        rig.Window.KeyTextInput("é");
        Ui.Settle();
        Assert.Equal("café\ncafé\n", rig.Text);
        Assert.All(rig.Editor.Selections.Items, s => Assert.True(s.IsEmpty && rig.Text[s.Caret - 1] == 'é', $"A caret was left at {s.Caret}, not after an accent"));
    }

    private void A_composition_moves_the_text_after_it_aside_rather_than_covering_it_and_goes_in_as_typed()
    {
        EditorRig rig = new("let = 1;\n");
        rig.PlaceCaret(3);
        TextInputMethodClient client = InputMethodOf(rig.Editor);
        double after = rig.Editor.PointOf(4).X;
        double caret = client.CursorRectangle.X;
        double letter = rig.Editor.PointOf(1).X - rig.Editor.PointOf(0).X;
        client.SetPreeditText("にほん");
        Ui.Settle();
        double moved = rig.Editor.PointOf(4).X - after;
        Assert.True(moved > 2 * letter, $"The text after the composition moved {moved:0.#} to the right, less than its three characters: it is drawn under it");
        Assert.Equal(caret + moved, client.CursorRectangle.X, 3);

        rig.Window.KeyTextInput("日本");
        Ui.Settle();
        Assert.Equal("let日本 = 1;\n", rig.Text);
        Assert.Equal(5, rig.Caret);
        Assert.Equal(rig.Editor.PointOf(5).X, client.CursorRectangle.X, 3);
    }

    /// <summary>The editor's input method client, as the platform asks the focused element for it.</summary>
    private static TextInputMethodClient InputMethodOf(CodeEditor editor)
    {
        TextInputMethodClientRequestedEventArgs request = new() { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
        editor.RaiseEvent(request);
        return request.Client ?? throw new InvalidOperationException("The editor gave the input method no client");
    }

    /// <summary>The colour the editor gives a character, as the window's highlighting has it now.</summary>
    private static Pitstop.Editor.TokenKind? KindAt(Pitstop.Editor.CodeEditor editor, int offset) =>
        editor.Highlighter!.GetSpans(editor.Document.Snapshot, offset, 1)
            .Where(s => s.Start <= offset && offset < s.End)
            .Cast<Pitstop.Editor.SyntaxSpan?>()
            .FirstOrDefault()?.Kind;

    /// <summary>The frames the editor drew for a key and the work it set off, once that has landed, less those its
    /// caret's blink asked for meanwhile.</summary>
    private static long Drawn(Pitstop.Editor.CodeEditor editor, Action key)
    {
        long frames = editor.Frames;
        long blinks = editor.Blinks;
        key();
        Ui.Settle();
        return editor.Frames - frames - (editor.Blinks - blinks);
    }

    /// <summary>A C# file opened in the window, with no project: its colours are the window's own, read from its
    /// syntax.</summary>
    private static (Pitstop.App.MainWindow Window, Pitstop.Editor.CodeEditor Editor) OpenCSharp(string source)
    {
        string folder = TestFolders.Create("colours-");
        File.WriteAllText(Path.Combine(folder, "Numbers.cs"), source);
        Pitstop.App.MainWindow window = Ui.OpenFolder(folder);
        window.OpenFile("Numbers.cs");
        Ui.Settle();
        window.EditorArea.CodeEditor.Focus();
        return (window, window.EditorArea.CodeEditor);
    }

    private static Point Within(EditorRig rig, Point point) =>
        rig.Editor.TranslatePoint(point, rig.Window) ?? throw new InvalidOperationException("The editor is not in the window.");

    /// <summary>A point halfway down a line, well right of its text.</summary>
    private static Point PastTheEnd(EditorRig rig, int line)
    {
        Point top = rig.Editor.PointOf(rig.Document.Snapshot.GetLineStart(line));
        double bottom = rig.Editor.GutterPoint(line).Y;
        return Within(rig, new Point(top.X + 300, (top.Y + bottom) / 2));
    }

    /// <summary>In C#, a '}' typed on a line of its own above the '}' that '{' and Enter wrote types over it, the line it was
    /// typed on taken away, so the block keeps one brace; where a block around it lacks its own '}', the parse pairs the
    /// written one with the block typed in, and the '}' typed is the one the code lacks, put in.</summary>
    private void A_brace_typed_above_the_one_enter_wrote_types_over_it_unless_a_block_around_lacks_its_own()
    {
        EditorRig rig = new("class C\n{\n    void M()\n    \n}\n");
        rig.Editor.Highlighter = new Pitstop.Languages.CSharp.CSharpHighlighter(rig.Document);
        Ui.Settle();
        rig.PlaceCaret("class C\n{\n    void M()\n    ".Length);
        rig.Type("{");
        rig.Press("ENTER");
        rig.Type("x();");
        rig.Press("ENTER");
        rig.Type("}");
        const string Closed = "class C\n{\n    void M()\n    {\n        x();\n    }";
        Assert.Equal(Closed + "\n}\n", rig.Text);
        Assert.Equal(Closed.Length, rig.Caret);

        const string Lacking = "class C\n{\n    void M()\n    {\n        if (b)\n        {\n            x();\n            ";
        EditorRig open = new(Lacking + "\n    }\n}\n");
        open.Editor.Highlighter = new Pitstop.Languages.CSharp.CSharpHighlighter(open.Document);
        Ui.Settle();
        open.PlaceCaret(Lacking.Length);
        open.Type("}");
        Assert.Equal(Lacking + "}\n    }\n}\n", open.Text);
    }
}
