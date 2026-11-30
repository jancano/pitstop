using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Pitstop.App;
using Pitstop.App.Editors;
using Pitstop.App.ToolWindows;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Lsp;
using Pitstop.Tests.Debugging.Helpers;
using Pitstop.Text;
using Pitstop.Cpp;
using Pitstop.Xmake;

namespace Pitstop.Tests;

public sealed class CppNativeLanguageTests
{
    [AvaloniaFact]
    public void Cxx23_modules_complete_navigate_and_refresh() => CheckModules("cxx23", capture: true);

    [AvaloniaFact]
    public void Cxx26_modules_complete_navigate_and_refresh() => CheckModules("cxx26", capture: false);

    [AvaloniaFact]
    public void Standard_library_modules_resolve_in_both_language_modes()
    {
        foreach (string standard in new[] { "cxx23", "cxx26" })
        {
            (string folder, _) = Configure("standard-library", standard);
            MainWindow window = Ui.OpenFolder(folder, languageServer: false, autosaves: false);
            try
            {
                OpenDocument consumer = Open(window, "main.cpp");
                LspDocument lsp = Ready(window, consumer);
                Assert.DoesNotContain(window.Session.Cpp!.For(consumer)!.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
                IReadOnlyList<LspLocation> definitions = Ui.Await(lsp.DefinitionAsync(At(consumer, "vector")), "the libc++ vector definition");
                Assert.Contains(definitions, place => place.Uri.Contains("vector", StringComparison.Ordinal));
            }
            finally
            {
                window.Close();
            }
        }
    }

    [AvaloniaFact]
    public void Clangd_answers_editor_protocol_features_in_a_header_based_target()
    {
        (string folder, _) = Configure("headers", "cxx23");
        TestFolders.Write(folder, "include/answer.hpp", """
            #pragma once
            /// Returns the example value.
            inline int fixture_answer(int value) { return value; }
            """);
        TestFolders.Write(folder, "main.cpp", "#include \"answer.hpp\"\nint main(){return fixture_answer(42);}\n");
        MainWindow window = Ui.OpenFolder(folder, languageServer: false, autosaves: false);
        try
        {
            OpenDocument consumer = Open(window, "main.cpp");
            LspDocument lsp = Ready(window, consumer);
            int call = At(consumer, "fixture_answer");
            Assert.DoesNotContain(window.Session.Cpp!.For(consumer)!.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            (CompletionList? completion, _) = Ui.Await(lsp.CompletionAsync(call + 7, null), "completion and its documentation");
            CompletionItem item = Assert.Single(completion!.Items, i => i.Label.Contains("fixture_answer", StringComparison.Ordinal));
            Assert.NotNull(item.Documentation);
            Assert.NotNull(Ui.Await(lsp.SignatureHelpAsync(At(consumer, "42")), "the function signature"));
            Assert.Contains(Ui.Await(lsp.DeclarationAsync(call), "the function declaration"), place => place.Uri.EndsWith("answer.hpp", StringComparison.Ordinal));
            Assert.Contains(Ui.Await(lsp.OutlineAsync(), "document symbols"), symbol => symbol.Name == "main");
            Assert.NotEmpty(Ui.Await(lsp.SemanticTokensAsync(), "semantic highlighting").Tokens!.Data);
            Assert.Contains(Ui.Await(lsp.InlayHintsAsync(), "parameter hints").Hints, hint => hint.Label.Contains("value", StringComparison.Ordinal));
            Assert.NotEmpty(Ui.Await(lsp.FormatAsync(consumer.Language.Indent, consumer.Conventions), "formatting edits"));
            LanguageServer server = window.Session.Cpp.Server!;
            Assert.Contains(Ui.Await(server.RequestAsync<List<SymbolInformation>>(LspMethods.WorkspaceSymbol,
                new { query = "fixture_answer" }), "workspace symbols")!, symbol => symbol.Name == "fixture_answer");
            JsonElement? rename = Ui.Await(lsp.RenameAsync(call, "new_fixture_answer"), "symbol rename edits");
            Assert.NotNull(rename);
            Assert.NotEmpty(Shapes.WorkspaceEdit(rename.Value));

            int semicolon = At(consumer, ";");
            window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(semicolon, 1, "")]);
            _ = Ready(window, consumer);
            IReadOnlyList<Diagnostic> diagnostics = window.Session.Cpp.For(consumer)!.Diagnostics;
            Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.NotEmpty(Ui.Await(lsp.CodeActionsAsync(new TextRange(0, consumer.Text.Snapshot.Length), diagnostics), "the missing semicolon's code action"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Template_hover_parameter_info_and_pinned_documentation_use_real_clangd()
    {
        (string folder, _) = Configure("headers", "cxx23");
        TestFolders.Write(folder, "include/templates.hpp", """
            #pragma once
            template<class T, int N = 4> struct Buffer { T items[N]; };
            template<class T> concept Addable = requires(T value) { value + value; };
            template<Addable T> T twice(T value) { return value + value; }
            """);
        TestFolders.Write(folder, "main.cpp", """
            #include "templates.hpp"
            #include <memory>

            int main() {
                Buffer<int> buffer{};
                auto owned = std::make_unique<int>(3);
                auto sum = twice(5UL);
                if (sum < 10) return 1;
                Buffer<int, 8> larger{};
                return buffer.items[0] + larger.items[0] + *owned;
            }
            """);
        MainWindow window = Ui.OpenFolder(folder, width: 1240, height: 760, languageServer: false, autosaves: false);
        try
        {
            OpenDocument document = Open(window, "main.cpp");
            _ = Ready(window, document);
            ShowHover("twice", "T = unsigned long  // deduced");
            ShowHover("make_unique", "_Args... = [int]");
            ShowHover("Buffer<int>", "N = 4  // default");
            Capture(window, "template-hover");

            Button fold = Assert.Single(window.Assist.HoverCard!.GetVisualDescendants().OfType<Button>(),
                button => button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "View template"));
            Ui.Click(fold);
            Assert.Contains("template<class T, int N = 4>", window.Assist.HoverText, StringComparison.Ordinal);
            Ui.Click(Assert.Single(window.Assist.HoverCard!.GetVisualDescendants().OfType<Button>(),
                button => button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Original signature")));
            Ui.ClickButton(window.Assist.HoverCard!, "Copy original signature");
            Assert.Contains("Buffer<int, 4>", Ui.Clipboard(window), StringComparison.Ordinal);

            Button pin = Assert.Single(window.Assist.HoverCard!.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "Pin documentation");
            Ui.Click(pin);
            Control pinned = Assert.Single(window.GetVisualDescendants().OfType<Control>(), control => control.Name == "PinnedDocumentation");
            Assert.Null(window.Assist.HoverText);
            Assert.Contains(pinned.GetVisualDescendants().OfType<ColouredCode>(), code => code.Code.Contains("N = 4  // default", StringComparison.Ordinal));
            Capture(window, "template-pinned");

            int open = At(document, "Buffer<int, 8>") + "Buffer".Length;
            window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(open, 1, "")]);
            window.EditorArea.CodeEditor.GoTo(document.Text.Snapshot.GetPosition(open));
            window.KeyTextInput("<");
            Ui.WaitFor(() => window.Assist.SignatureText?.Contains("Buffer<class T, int N = 4>", StringComparison.Ordinal) == true,
                () => "automatic help after the opening template angle bracket");
            window.EditorArea.CodeEditor.GoTo(document.Text.Snapshot.GetPosition(open + "<int,".Length));
            Ui.WaitFor(() => window.Assist.SignatureCard?.GetVisualDescendants().OfType<ColouredCode>()
                .Any(code => code.Marked is { } span && code.Code.Substring(span.Start, span.Length) == "int N = 4") == true,
                () => "the active template parameter highlighted after the comma");
            Assert.True(pinned.IsEffectivelyVisible);
            Capture(window, "template-parameter");

            Ui.Press(window, "Escape");
            int comparison = At(document, "< 10");
            window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(comparison, 1, "")]);
            window.EditorArea.CodeEditor.GoTo(document.Text.Snapshot.GetPosition(comparison));
            window.KeyTextInput("<");
            Ui.Settle();
            Assert.Null(window.Assist.SignatureText);
            Ui.ClickButton(pinned, "Go to template");
            Ui.WaitFor(() => window.EditorArea.Active?.Name == "templates.hpp", () => "navigation to the resolved template from the pinned card");
            Ui.Click(Assert.Single(pinned.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "Close pinned documentation"));
            Assert.Null(pinned.Parent);

            ShowHover("Buffer", "struct Buffer", window.EditorArea.Active!);
            Ui.Run(window, AppActions.QuickDocumentation);
            Assert.Contains(window.GetVisualDescendants().OfType<Control>(), control => control.Name == "PinnedDocumentation");

            void ShowHover(string word, string expected, OpenDocument? shown = null)
            {
                Place(window, shown ?? document, word, 2);
                Ui.Run(window, AppActions.QuickDocumentation);
                Ui.WaitFor(() => window.Assist.HoverText?.Contains(expected, StringComparison.Ordinal) == true,
                    () => $"{expected} in the documentation for {word}. Hover was: {window.Assist.HoverText}", TimeSpan.FromSeconds(15));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Typing_three_slashes_generates_doxygen_from_the_next_cpp_declaration()
    {
        (string folder, _) = Configure("headers", "cxx23");
        string source = """
            using NoResult = void;

            struct Writer {
                TRIGGER
                int write(int amount, const char* label);
                TRIGGER
                void write(const char* message);
                TRIGGER
                NoResult clear(int count);
                TRIGGER
                Writer(int capacity);
                TRIGGER
                void ignored(int);
            };

            TRIGGER
            template<class T, int N>
            T pick(const T (&values)[N], int index) { return values[index]; }

            TRIGGER
            auto apply(int (*callback)(int), int value) -> int;

            TRIGGER
            [[nodiscard]]
            int read(int code);

            TRIGGER
            auto reset(bool active) { if (active) return; }

            TRIGGER
            auto pending(int later);

            TRIGGER
            int member = 0;

            /// Existing documentation.
            TRIGGER
            int documented(int already);

            TRIGGER
            int rapid(int late);
            """.Replace("TRIGGER", "", StringComparison.Ordinal).ReplaceLineEndings("\r\n");
        TestFolders.Write(folder, "main.cpp", source);
        MainWindow window = Ui.OpenFolder(folder, languageServer: false, autosaves: false);
        try
        {
            OpenDocument document = Open(window, "main.cpp");
            _ = Ready(window, document);
            CodeEditor editor = window.EditorArea.CodeEditor;
            TypeAbove("int write(int", "    ", @"\param amount", @"\param label", @"\return");
            Ui.Run(window, EditorActions.Undo);
            Assert.Equal(source.Replace("    \r\n    int write(int", "    //\r\n    int write(int", StringComparison.Ordinal), document.Text.Snapshot.ToString());
            Assert.False(editor.IsInSnippet);
            Ui.Run(window, EditorActions.Redo);
            Assert.Contains("    /// \\return \r\n    int write(int", document.Text.Snapshot.ToString(), StringComparison.Ordinal);

            TypeAbove("void write(const", "    ", @"\param message");
            window.KeyTextInput("Writes a message.");
            ContinueField("    ");
            window.KeyTextInput("Uses the report's formatter.");
            TabTo(@"    /// \param message ");
            ContinueField("    ");
            window.KeyTextInput("Text to write.");
            Ui.Press(window, "shift TAB");
            Selection continuedSummary = editor.Selections.Primary;
            const string Summary = "Writes a message.\r\n    /// Uses the report's formatter.";
            Assert.Equal(Summary, document.Text.Snapshot.GetText(continuedSummary.Start, continuedSummary.End - continuedSummary.Start));
            ContinueField("    ");
            Assert.Contains(Summary + "\r\n    /// \r\n    /// \\param message", document.Text.Snapshot.ToString(), StringComparison.Ordinal);
            Ui.Run(window, EditorActions.Undo);
            Assert.True(editor.IsInSnippet);
            Ui.Press(window, "TAB");
            Selection continuedParameter = editor.Selections.Primary;
            Assert.Equal("\r\n    /// Text to write.", document.Text.Snapshot.GetText(continuedParameter.Start, continuedParameter.End - continuedParameter.Start));
            Ui.Press(window, "TAB");
            Assert.False(editor.IsInSnippet);
            Assert.Contains("    /// \\param message \r\n    /// Text to write.\r\n    void write", document.Text.Snapshot.ToString(), StringComparison.Ordinal);

            TypeAbove("NoResult clear(", "    ", @"\param count");
            TypeAbove("Writer(int capacity)", "    ", @"\param capacity");
            TypeAbove("void ignored(", "    ");
            TypeAbove("template<class", "", @"\tparam T", @"\tparam N", @"\param values", @"\param index", @"\return");
            window.KeyTextInput("Selects an element.");
            TabTo(@"/// \tparam T ");
            window.KeyTextInput("Element type.");
            Ui.Press(window, "shift TAB");
            Selection summarySelection = editor.Selections.Primary;
            Assert.Equal("Selects an element.", document.Text.Snapshot.GetText(summarySelection.Start, summarySelection.End - summarySelection.Start));
            window.KeyTextInput("Returns an element by index.");
            Ui.Press(window, "TAB");
            Selection typeSelection = editor.Selections.Primary;
            Assert.Equal("Element type.", document.Text.Snapshot.GetText(typeSelection.Start, typeSelection.End - typeSelection.Start));
            TabTo(@"/// \tparam N ");
            window.KeyTextInput("Array length.");
            TabTo(@"/// \param values ");
            window.KeyTextInput("Source array.");
            TabTo(@"/// \param index ");
            window.KeyTextInput("Zero-based index.");
            TabTo(@"/// \return ");
            window.KeyTextInput("The element at index.");
            ContinueField("");
            window.KeyTextInput("The caller supplies a valid index.");
            Ui.Press(window, "TAB");
            Assert.False(editor.IsInSnippet);
            Assert.Contains("/// Returns an element by index.\r\n/// \\tparam T Element type.\r\n/// \\tparam N Array length.\r\n"
                + "/// \\param values Source array.\r\n/// \\param index Zero-based index.\r\n/// \\return The element at index.\r\n"
                + "/// The caller supplies a valid index.\r\n"
                + "template<class T, int N>", document.Text.Snapshot.ToString(), StringComparison.Ordinal);

            TypeAbove("auto apply(", "", @"\param callback", @"\param value", @"\return");
            TypeAbove("[[nodiscard]]", "", @"\param code", @"\return");
            TypeAbove("auto reset(", "", @"\param active");
            TypeAbove("auto pending(", "", @"\param later");

            TypeAboveLiteral("int member = 0;", "///");
            TypeAboveLiteral("int documented(", "///");
            TypeAboveLiteral("int rapid(", "///manual", typeAfter: "manual");

            void GoAbove(string declaration)
            {
                TextSnapshot text = document.Text.Snapshot;
                int line = text.GetLineFromOffset(At(document, declaration));
                Assert.True(line > 0, declaration);
                editor.GoTo(text.GetPosition(text.GetLine(line - 1).End));
                editor.Focus();
            }

            void TypeAbove(string declaration, string indent, params string[] tags)
            {
                GoAbove(declaration);
                int summary = editor.CaretPosition.Line;
                window.KeyTextInput("/");
                window.KeyTextInput("/");
                window.KeyTextInput("/");
                string expected = indent + "/// \r\n" + string.Concat(tags.Select(tag => indent + "/// " + tag + " \r\n")) + indent + declaration;
                Ui.WaitFor(() => document.Text.Snapshot.ToString().Contains(expected, StringComparison.Ordinal),
                    () => $"Doxygen above {declaration}. Source:\n{document.Text.Snapshot}", TimeSpan.FromSeconds(10));
                Assert.Equal(new TextPosition(summary, indent.Length + 4), editor.CaretPosition);
                Assert.True(editor.IsInSnippet);
            }

            void TabTo(string expected)
            {
                Ui.Press(window, "TAB");
                Assert.True(editor.IsInSnippet);
                TextPosition caret = editor.CaretPosition;
                Assert.Equal(expected, document.Text.Snapshot.GetLineText(caret.Line));
                Assert.Equal(expected.Length, caret.Column);
            }

            void ContinueField(string indent)
            {
                TextSnapshot before = document.Text.Snapshot;
                int line = before.GetLineFromOffset(editor.Selections.Primary.End);
                Ui.Press(window, "ENTER");
                Assert.True(editor.IsInSnippet);
                Assert.Equal(new TextPosition(line + 1, indent.Length + 4), editor.CaretPosition);
                Assert.Equal(indent + "/// ", document.Text.Snapshot.GetLineText(line + 1));
            }

            void TypeAboveLiteral(string declaration, string expected, string? typeAfter = null)
            {
                GoAbove(declaration);
                window.KeyTextInput("///");
                if (typeAfter is not null)
                {
                    window.KeyTextInput(typeAfter);
                }
                Ui.Settle();
                Assert.Contains(expected + "\r\n" + declaration, document.Text.Snapshot.ToString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Cpp_completion_groups_overloads_and_uses_offline_documentation()
    {
        (string folder, _) = Configure("headers", "cxx23");
        TestFolders.Write(folder, "main.cpp", """
            #include <vector>

            namespace project {
                struct vector {
                    /// Adds an item to the project queue.
                    void push_back(int) {}
                };
            }

            int main() {
                std::vector<int> items;
                items.push_back(10);
                items.reserve(32);
                int value = 10;
                items.push_back(value);
                project::vector local;
                local.push_back(10);
            }
            """);
        MainWindow window = Ui.OpenFolder(folder, width: 1420, height: 820, languageServer: false, autosaves: false);
        try
        {
            OpenDocument document = Open(window, "main.cpp");
            LspDocument lsp = Ready(window, document);
            int push = At(document, "items.push_back") + "items.".Length;
            CodeEditor editor = window.EditorArea.CodeEditor;
            editor.ApplyEdits([new TextEdit(push, "push_back(10)".Length, "pu")]);
            editor.GoTo(document.Text.Snapshot.GetPosition(push + 2));
            Ui.Run(window, AppActions.Complete);
            Ui.WaitFor(() => window.Assist.ItemDocumentation?.Contains("cppreference", StringComparison.Ordinal) == true,
                () => $"bundled push_back documentation. Actual card: {window.Assist.ItemDocumentation}", TimeSpan.FromSeconds(20));
            Assert.Single(window.Assist.CompletionLabels, label => label.Trim() == "push_back");
            Assert.Contains("2 overloads", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Assert.Contains("const_reference x", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Assert.Contains("value_type &&x", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Capture(window, "completion-overloads");

            ChooseVariant(window.Assist.ItemCard!, "value_type &&x");
            Assert.Contains("Selected overload", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Assert.Contains("moved into the new element", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Assert.DoesNotContain("copy of value", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Capture(window, "push-back-move");
            ChooseVariant(window.Assist.ItemCard!, "const_reference x");
            Assert.Contains("copy of value", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Assert.DoesNotContain("moved into the new element", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Capture(window, "push-back-copy");

            Button more = Assert.Single(window.Assist.ItemCard!.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "More documentation");
            Ui.Click(more);
            Assert.Contains(window.Assist.ItemCard!.GetVisualDescendants().OfType<MarkdownText>(),
                text => text.IsEffectivelyVisible && text.Shown.Contains("reallocation", StringComparison.Ordinal));
            Ui.Click(more);

            Button documentation = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.Name == "CompletionDocumentation" && button.IsEffectivelyVisible);
            Ui.Click(documentation);
            Assert.Null(window.Assist.ItemDocumentation);
            Ui.Run(window, AppActions.QuickDocumentation);
            Ui.WaitFor(() => window.Assist.ItemDocumentation?.Contains("cppreference", StringComparison.Ordinal) == true, "reopen completion documentation");

            Button copy = Assert.Single(window.Assist.ItemCard!.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button)?.Contains("const_reference x", StringComparison.Ordinal) == true);
            Ui.Click(copy);
            Assert.Contains(window.Assist.ItemCard!.GetVisualDescendants().OfType<Button>(), button =>
                AutomationProperties.GetName(button)?.Contains("const_reference x", StringComparison.Ordinal) == true
                && button.Content is Border choice && choice.Classes.Contains(StyleClasses.Chosen));
            Ui.Press(window, "Enter");
            string inserted = document.Text.Snapshot.ToString();
            Assert.True(inserted.Contains("items.push_back(const_reference x)", StringComparison.Ordinal), inserted);
            editor.ApplyEdits([new TextEdit(At(document, "const_reference x"), "const_reference x".Length, "10")]);
            editor.GoTo(document.Text.Snapshot.GetPosition(push + "push_back(".Length));
            Ui.Run(window, AppActions.ParameterInfo);
            Ui.WaitFor(() => window.Assist.SignatureText?.Contains("cppreference", StringComparison.Ordinal) == true,
                () => $"bundled documentation under the real overloads. Actual card: {window.Assist.SignatureText}", TimeSpan.FromSeconds(20));
            Assert.Contains("const_reference x", window.Assist.SignatureText, StringComparison.Ordinal);
            Assert.Contains("value_type &&x", window.Assist.SignatureText, StringComparison.Ordinal);
            Assert.Equal(2, window.Assist.SignatureCard!.GetVisualDescendants().OfType<ColouredCode>().Count(code => code.Marked is not null));
            Assert.True(window.Assist.StepsOverloads);
            ChooseVariant(window.Assist.SignatureCard!, "const_reference x");
            Assert.Contains("copy of value", window.Assist.SignatureText, StringComparison.Ordinal);
            ChooseVariant(window.Assist.SignatureCard!, "value_type &&x");
            Assert.Contains("moved into the new element", window.Assist.SignatureText, StringComparison.Ordinal);
            Capture(window, "call-overloads");
            Ui.Press(window, "Escape");

            ExpectHover("items.push_back(10)", "moved into the new element");
            ExpectHover("items.push_back(value)", "copy of value");

            Complete("items.reserve", "reserve", "cppreference");
            Assert.Contains("void reserve(size_type n)", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Assert.Contains("capacity", window.Assist.ItemDocumentation, StringComparison.OrdinalIgnoreCase);
            Capture(window, "completion-reserve");
            Ui.Press(window, "Escape");

            Complete("local.push_back", "push_back", "Adds an item to the project queue");
            Assert.DoesNotContain("cppreference", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Assert.Same(lsp, window.Session.Cpp!.For(document)!.Lsp);

            static void ChooseVariant(Control card, string signature) =>
                Ui.Click(Assert.Single(card.GetVisualDescendants().OfType<Button>(),
                    button => AutomationProperties.GetName(button)?.Contains(signature, StringComparison.Ordinal) == true));

            void ExpectHover(string call, string description)
            {
                Place(window, document, call, "items.push".Length);
                Ui.Run(window, AppActions.QuickDocumentation);
                Ui.WaitFor(() => window.Assist.HoverText?.Contains(description, StringComparison.Ordinal) == true,
                    () => $"offline overload documentation for {call}. Actual hover: {window.Assist.HoverText}", TimeSpan.FromSeconds(15));
                Ui.Press(window, "Escape");
            }

            void Complete(string expression, string member, string description)
            {
                Place(window, document, expression, expression.Length);
                Ui.Run(window, AppActions.Complete);
                Ui.WaitFor(() => window.Assist.CompletionChosen?.Trim() == member
                    && window.Assist.ItemDocumentation?.Contains(description, StringComparison.Ordinal) == true,
                    () => $"documentation for {expression}. Actual card: {window.Assist.ItemDocumentation}", TimeSpan.FromSeconds(20));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Cpp_overload_cards_show_the_selected_declarations_own_documentation()
    {
        (string folder, _) = Configure("headers", "cxx23");
        TestFolders.Write(folder, "main.cpp", """
            struct ReportError {};

            struct Report {
                /// Writes an event number to the report.
                /// \param event The number assigned to the event.
                void write(int event) const {}

                /// Writes a text message to the report.
                /// \param message The text to append to the report.
                /// \throws ReportError If the report is closed.
                void write(const char* message) const {}

                /// Writes an event with its status code.
                void write(int event, int code) const {}
            };

            int main() {
                Report report;
                report.write(42);
                report.write("Ready");
            }
            """);
        MainWindow window = Ui.OpenFolder(folder, width: 1320, height: 760, languageServer: false, autosaves: false);
        try
        {
            OpenDocument document = Open(window, "main.cpp");
            _ = Ready(window, document);
            Place(window, document, """report.write("Ready")""", "report.wr".Length);
            Ui.Run(window, AppActions.Complete);
            Ui.WaitFor(() => window.Assist.ItemDocumentation?.Contains("3 overloads", StringComparison.Ordinal) == true,
                () => $"A grouped write completion. Actual card: {window.Assist.ItemDocumentation}", TimeSpan.FromSeconds(20));
            Assert.Single(window.Assist.CompletionLabels, label => label.Trim() == "write");

            Select(window.Assist.ItemCard!, "(int event)");
            ExpectEvent(window.Assist.ItemDocumentation);
            Ui.Run(window, AppActions.KeysIn(AppActions.NextOverload));
            Assert.DoesNotContain("Writes an event number", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Select(window.Assist.ItemCard!, "const char *message");
            ExpectMessage(window.Assist.ItemDocumentation);
            Assert.Contains("(const char *message) const -> void", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Capture(window, "completion-overload-docs");
            Ui.Press(window, "Escape");

            Place(window, document, "report.write(42)", "report.write(".Length);
            Ui.Run(window, AppActions.ParameterInfo);
            Ui.WaitFor(() => window.Assist.SignatureText?.Contains("The number assigned to the event", StringComparison.Ordinal) == true,
                () => $"Call documentation for the integer overload. Actual card: {window.Assist.SignatureText}");
            Ui.Click(Assert.Single(window.Assist.SignatureCard!.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "Next overload"));
            Assert.DoesNotContain("Writes an event number", window.Assist.SignatureText, StringComparison.Ordinal);
            Select(window.Assist.SignatureCard!, "const char *message");
            ExpectMessage(window.Assist.SignatureText);
            Capture(window, "call-overload-docs");
            Ui.Press(window, "Escape");

            Place(window, document, """report.write("Ready")""", "report.wri".Length);
            Ui.Run(window, AppActions.QuickDocumentation);
            Ui.WaitFor(() => window.Assist.HoverText?.Contains("If the report is closed", StringComparison.Ordinal) == true,
                () => $"Hover for the invoked overload. Actual card: {window.Assist.HoverText}");
            ExpectMessage(window.Assist.HoverText);
            Assert.Contains("void write(const char *message) const", window.Assist.HoverText, StringComparison.Ordinal);
            Capture(window, "hover-overload-docs");
        }
        finally
        {
            window.Close();
        }

        static void Select(Control card, string signature) =>
            Ui.Click(Assert.Single(card.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button)?.Contains(signature, StringComparison.Ordinal) == true));

        static void ExpectEvent(string? text)
        {
            Assert.Contains("Writes an event number", text, StringComparison.Ordinal);
            Assert.Contains("The number assigned to the event", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Writes a text message", text, StringComparison.Ordinal);
        }

        static void ExpectMessage(string? text)
        {
            Assert.Contains("Writes a text message", text, StringComparison.Ordinal);
            Assert.Contains("Parameters", text, StringComparison.Ordinal);
            Assert.Contains("The text to append", text, StringComparison.Ordinal);
            Assert.Contains("Exceptions", text, StringComparison.Ordinal);
            Assert.Contains("ReportError", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Writes an event number", text, StringComparison.Ordinal);
            Assert.DoesNotContain(@"\param", text, StringComparison.Ordinal);
            Assert.DoesNotContain(@"\throws", text, StringComparison.Ordinal);
        }
    }

    [AvaloniaFact]
    public void Cpp_completion_joins_the_standard_using_reference_and_preserves_name_only_insertion()
    {
        (string folder, _) = Configure("headers", "cxx23");
        TestFolders.Write(folder, "main.cpp", """
            #include <cstdio>
            int main() {
                std::printf("ok %d\n", 1);
                std::pri
                return 0;
            }
            """);
        MainWindow window = Ui.OpenFolder(folder, width: 1240, height: 760, languageServer: false, autosaves: false);
        try
        {
            OpenDocument document = Open(window, "main.cpp");
            _ = Ready(window, document);
            CodeEditor editor = window.EditorArea.CodeEditor;
            int name = document.Text.Snapshot.ToString().LastIndexOf("std::pri", StringComparison.Ordinal) + "std::".Length;

            Complete(3);
            Assert.Single(window.Assist.CompletionLabels, label => label.Trim() == "printf");
            Assert.Contains("Provided by <cstdio>", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Assert.Contains("int printf(", window.Assist.ItemDocumentation, StringComparison.Ordinal);
            Capture(window, "completion-printf");
            Ui.ClickButton(window.Assist.ItemCard!, "Insert name only");
            string bare = document.Text.Snapshot.ToString();
            Assert.Contains("std::printf\n", bare.ReplaceLineEndings("\n"), StringComparison.Ordinal);

            Complete("printf".Length);
            Ui.Press(window, "Enter");
            Assert.StartsWith("printf(const char", document.Text.Snapshot.GetText(name, 17), StringComparison.Ordinal);

            void Complete(int characters)
            {
                editor.GoTo(document.Text.Snapshot.GetPosition(name + characters));
                Ui.Run(window, AppActions.Complete);
                Ui.WaitFor(() => window.Assist.ItemDocumentation?.Contains("Writes formatted text to stdout", StringComparison.Ordinal) == true,
                    () => $"local printf documentation. Actual card: {window.Assist.ItemDocumentation}", TimeSpan.FromSeconds(20));
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static void CheckModules(string standard, bool capture)
    {
        (string folder, string originalDatabase) = Configure("modules", standard);
        MainWindow window = Ui.OpenFolder(folder, width: 1240, height: 760, languageServer: false, autosaves: false);
        try
        {
            OpenDocument consumer = Open(window, "main.cpp");
            LspDocument original = Ready(window, consumer);
            Assert.DoesNotContain(window.Session.Cpp!.For(consumer)!.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.NotNull(Ui.Await(original.HoverAsync(At(consumer, "module_value")), "the exported symbol hover"));
            Assert.Contains(Ui.Await(original.ReferencesAsync(At(consumer, "module_value")), "references for the exported symbol"),
                place => place.Uri.EndsWith("main.cpp", StringComparison.Ordinal));
            Assert.Contains(Ui.Await(original.DefinitionAsync(At(consumer, "module_value")), "the module interface definition"),
                place => place.Uri.EndsWith("arithmetic.cppm", StringComparison.Ordinal));
            Assert.Contains(Ui.Await(original.DefinitionAsync(At(consumer, "base_number")), "the exported partition definition"),
                place => place.Uri.EndsWith("numbers.cppm", StringComparison.Ordinal));

            Place(window, consumer, "module_value", 7);
            Ui.Run(window, AppActions.Complete);
            Ui.WaitFor(() => window.Assist.CompletionLabels.Any(label => label.Contains("module_value", StringComparison.Ordinal)),
                () => "completion for the exported module symbol");
            if (capture)
            {
                Capture(window, "completion");
            }
            Ui.Press(window, "ESCAPE");

            Place(window, consumer, "base_number", 2);
            Assert.True(window.Perform(AppActions.GoToCppDefinition));
            Ui.WaitFor(() => window.EditorArea.Active?.Name == "numbers.cppm", () => "navigation into the exported partition");
            if (capture)
            {
                Capture(window, "partition");
            }

            OpenDocument implementation = Open(window, "implementation.cpp");
            LspDocument implementationServer = Ready(window, implementation);
            IReadOnlyList<LspLocation> internalLinks = Ui.Await(implementationServer.DefinitionAsync(At(implementation, "increment")), "navigation into the internal partition");
            Assert.Contains(internalLinks, place => place.Uri.EndsWith("detail.cppm", StringComparison.Ordinal));
            OpenDocument provider = Open(window, "arithmetic.cppm");
            _ = Ready(window, provider);
            Open(window, "main.cpp");
            int replace = At(consumer, "module_value");
            window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(replace, "module_value".Length, "fresh_value")]);
            string unsaved = consumer.Text.Snapshot.ToString();
            Ui.WaitFor(() => consumer.Markers.Any(m => m.Kind == MarkerKind.Error), () => "clangd to diagnose the undeclared export");
            if (capture)
            {
                window.DockHost.Show(ToolWindowIds.Problems);
                Capture(window, "diagnostics");
            }

            Open(window, "arithmetic.cppm");
            window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(provider.Text.Snapshot.Length, 0, "\nexport constexpr int fresh_value() { return 42; }\n")]);
            provider.Save();
            Ui.WaitFor(() => window.Session.Cpp?.For(consumer)?.Lsp is { } current && current != original
                && window.Session.Cpp.For(consumer)!.HasDiagnostics, () => window.LanguageShown ?? "clangd to replay the unsaved consumer");
            LspDocument renewed = window.Session.Cpp!.For(consumer)!.Lsp!;
            Assert.Equal(unsaved, consumer.Text.Snapshot.ToString());
            Assert.DoesNotContain("fresh_value", File.ReadAllText(consumer.Path), StringComparison.Ordinal);
            Assert.DoesNotContain(consumer.Markers, marker => marker.Kind == MarkerKind.Error);
            Assert.Contains(Ui.Await(renewed.DefinitionAsync(At(consumer, "fresh_value")), "navigation to the newly saved export"),
                place => place.Uri.EndsWith("arithmetic.cppm", StringComparison.Ordinal));
            Assert.Equal(originalDatabase, File.ReadAllText(Path.Combine(folder, "compile_commands.json")));
        }
        finally
        {
            window.Close();
        }
    }

    private static (string Folder, string Database) Configure(string fixture, string standard)
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        string? xmake = Environment.GetEnvironmentVariable(XmakeService.ExecutableVariable);
        string? clangd = Environment.GetEnvironmentVariable(Clangd.ExecutableVariable);
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || xmake is null || clangd is null
            || !Directory.Exists(llvm) || !File.Exists(xmake) || !File.Exists(clangd),
            "The Windows x64 native test requires PITSTOP_XMAKE, PITSTOP_CLANGD and PITSTOP_TEST_LLVM_MINGW for the Phase 1 toolchain.");
        string root = PathNames.Canonical(TestFolders.Create("cpp-language-"));
        string source = Path.Combine(Debuggees.Root, "tests", "CppWorkspaces", fixture);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(root, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
        string script = Path.Combine(root, XmakeService.ProjectFile);
        File.WriteAllText(script, File.ReadAllText(script).Replace("cxx23", standard, StringComparison.Ordinal));
        const string existing = "user-owned compilation database";
        TestFolders.Write(root, "compile_commands.json", existing);
        System.Diagnostics.ProcessStartInfo start = ChildProcesses.Command(xmake!,
            ["f", "-m", "debug", "-p", "mingw", "--toolchain=llvm", $"--mingw={llvm}", $"--sdk={llvm}", "--require=no", "-y"], root);
        start.Environment["XMAKE_STATS"] = "false";
        ChildResult configured = Ui.Await(ChildProcesses.RunAsync(start, limit: TimeSpan.FromSeconds(60)), "LLVM-MinGW to configure");
        Assert.True(configured.Succeeded, configured.Output + configured.Error);
        return (root, existing);
    }

    private static OpenDocument Open(MainWindow window, string file)
    {
        Assert.Null(window.OpenFile(Path.Combine(window.Folder!, file)));
        return window.EditorArea.Active!;
    }

    private static LspDocument Ready(MainWindow window, OpenDocument document)
    {
        Ui.WaitFor(() => window.Session.Cpp?.For(document) is { Lsp: not null, HasDiagnostics: true },
            () => $"versioned clangd diagnostics for {document.Name} ({window.LanguageShown})");
        return window.Session.Cpp!.For(document)!.Lsp!;
    }

    private static int At(OpenDocument document, string name) => document.Text.Snapshot.ToString().IndexOf(name, StringComparison.Ordinal);

    private static void Place(MainWindow window, OpenDocument document, string name, int after) =>
        window.EditorArea.CodeEditor.GoTo(document.Text.Snapshot.GetPosition(At(document, name) + after));

    private static void Capture(MainWindow window, string state)
    {
        if (Environment.GetEnvironmentVariable("PITSTOP_TEST_CPP_SHOTS") is not { Length: > 0 } directory)
        {
            return;
        }
        Directory.CreateDirectory(directory);
        ThemeVariant? previous = window.RequestedThemeVariant;
        try
        {
            foreach ((string name, ThemeVariant theme) in new[] { ("light", ThemeVariant.Light), ("dark", ThemeVariant.Dark) })
            {
                window.RequestedThemeVariant = theme;
                Ui.Settle();
                using WriteableBitmap frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No editor frame was drawn.");
                frame.Save(Path.Combine(directory, $"cpp-{state}-{name}.png"), PngBitmapEncoderOptions.Default);
            }
        }
        finally
        {
            window.RequestedThemeVariant = previous;
        }
    }
}
