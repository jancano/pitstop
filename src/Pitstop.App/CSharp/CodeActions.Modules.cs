using Pitstop.App.Editors;
using Pitstop.App.Workspace;
using Pitstop.Lsp;
using Pitstop.Text;

namespace Pitstop.App.CSharp;

internal sealed partial class CodeActions
{
    private IEnumerable<EditorFix> ModuleImportFixes(OpenDocument file, int offset)
    {
        if (file.IsReadOnly || context.Cpp?.Invoke() is not { } cpp || cpp.For(file) is not { HasDiagnostics: true } document)
        {
            yield break;
        }
        TextSnapshot text = file.Text.Snapshot;
        if (offset < 0 || offset > text.Length)
        {
            yield break;
        }
        int line = text.GetPosition(offset).Line;
        if (!document.Diagnostics.Any(item => item.Range.Start.Line == line
            && item.Code is "undeclared_var_use" or "no_member" or "unknown_typename" or "typename_nested_not_found"))
        {
            yield break;
        }
        int end = offset;
        while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] == '_'))
        {
            end++;
        }
        if (!ModuleEditor.IsCode(file, end) || ModuleEditor.Autoimport(context.Modules?.Invoke(), file.Path, cpp.TargetFor(file.Path), text, end) is not { } matches)
        {
            yield break;
        }
        string token = text.GetText(matches.Start, end - matches.Start);
        string? chosenTarget = cpp.TargetFor(file.Path);
        foreach (CompletionItem item in matches.Items.Where(item => item.Label == token && item.AdditionalTextEdits is [LspTextEdit]).DistinctBy(item => item.AdditionalTextEdits![0].NewText))
        {
            LspTextEdit import = item.AdditionalTextEdits![0];
            int at = ServerLines.Of(text).OffsetOf(import.Range.Start);
            string declaration = import.NewText.TrimEnd();
            string eol = file.Text.LineEnding;
            List<TextEdit> edits = [new(at, 0, declaration + eol)];
            if (item.InsertText is { } qualified && qualified != token)
            {
                edits.Add(new(matches.Start, token.Length, qualified));
            }
            bool Current() => file == context.Editors.Active && file.Text.Snapshot == text && !file.IsReadOnly
                && cpp.TargetFor(file.Path) == chosenTarget && matches.Accept?.Invoke(item, text) == true;

            yield return new($"Preview {declaration}", "C++ module import", new(matches.Start, token.Length), token)
            {
                Again = current => current == text && Current() ? new($"Preview {declaration}", "C++ module import", new(matches.Start, token.Length), token)
                {
                    Confirms = new(() => Task.FromResult<string?>(Current() ? $"Insert {declaration} on line {text.GetPosition(at).Line + 1}."
                        + (edits.Count > 1 ? $"\nReplace {token} with {item.InsertText}." : "") : null), "Apply Import", _ =>
                    {
                        if (!Current())
                        {
                            return Task.FromResult(RefactorOutcome.Refused("The source or analysis context changed. Request the import again."));
                        }
                        WorkspaceEdits.ApplyTo(context.Editors, file, edits);
                        return Task.FromResult(new RefactorOutcome($"Inserted {declaration}", null,
                            [new(file.Path, RefactoredChange.Changed, [text.GetPosition(at).Line + 1])], []));
                    }),
                } : null,
            };
        }
    }
}
