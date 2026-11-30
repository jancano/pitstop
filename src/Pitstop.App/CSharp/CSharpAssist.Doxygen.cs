using Pitstop.App.Editors;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Lsp;
using Pitstop.Text;

namespace Pitstop.App.CSharp;

internal sealed partial class CSharpAssist
{
    private readonly record struct DoxygenPosition(int Caret, LineSpan Comment, int DeclarationStart);

    private DoxygenPosition? DoxygenSite(LspDocument? lsp, string marks)
    {
        if (lsp is null || !lsp.Supports("astProvider") || !lsp.Supports("documentSymbolProvider")
            || context.Editors.Active is not { IsReadOnly: false } file || context.Editor.Selections.HasMultiple
            || context.Editor.Selections.Primary is not { IsEmpty: true, Caret: int caret })
        {
            return null;
        }
        TextSnapshot text = file.Text.Snapshot;
        int at = text.GetLineFromOffset(caret);
        if (at + 1 >= text.LineCount || !OnlyBefore(text, caret, marks) || HasDoxygenAbove(text, at))
        {
            return null;
        }
        string next = text.GetLineText(at + 1);
        ReadOnlySpan<char> declaration = next.AsSpan().TrimStart();
        if (declaration.IsEmpty || declaration[0] is '#' or '}' or '{'
            || declaration.StartsWith("//", StringComparison.Ordinal) || declaration.StartsWith("/*", StringComparison.Ordinal))
        {
            return null;
        }
        return new DoxygenPosition(caret, text.GetLine(at), text.GetLine(at + 1).Start + next.Length - declaration.Length);
    }

    private static bool HasDoxygenAbove(TextSnapshot text, int at)
    {
        int before = at - 1;
        while (before >= 0 && string.IsNullOrWhiteSpace(text.GetLineText(before)))
        {
            before--;
        }
        if (before < 0)
        {
            return false;
        }
        string previous = text.GetLineText(before).Trim();
        if (DocumentationLine(text, before) || previous.StartsWith("//!", StringComparison.Ordinal) || (at - before == 1 && previous.EndsWith('\\')))
        {
            return true;
        }
        if (!previous.EndsWith("*/", StringComparison.Ordinal))
        {
            return false;
        }
        int end = text.GetLine(before).End;
        int start = Math.Max(0, end - 4096);
        string nearby = text.GetText(start, end - start).TrimEnd();
        int opener = nearby.LastIndexOf("/*", StringComparison.Ordinal);
        return opener < 0 || nearby.AsSpan(opener).StartsWith("/**", StringComparison.Ordinal)
            || nearby.AsSpan(opener).StartsWith("/*!", StringComparison.Ordinal);
    }

    private async Task WriteDoxygenAsync(LspDocument lsp, DoxygenPosition site)
    {
        using IDisposable work = BackgroundWork.Scope();
        using CancellationTokenSource patience = new(TimeSpan.FromSeconds(4));
        CancellationToken cancel = patience.Token;
        CodeEditor editor = context.Editor;
        OpenDocument file = context.Editors.Active!;
        TextSnapshot asked = file.Text.Snapshot;
        try
        {
            ServerLines lines = ServerLines.Of(asked);
            LspPosition start = lines.PositionOf(site.DeclarationStart);
            IReadOnlyList<DocumentSymbol> outline = await lsp.OutlineAsync(cancel);
            if (!Current() || Following(outline, start.Line).MinBy(symbol => (symbol.Range.Start.Line, symbol.Range.Start.Character)) is not
                { Kind: SymbolKind.Method or SymbolKind.Function or SymbolKind.Constructor or SymbolKind.Operator } symbol)
            {
                return;
            }
            int end = lines.OffsetOf(symbol.SelectionRange.End);
            if (end <= site.DeclarationStart || end - site.DeclarationStart > 4096 || lines.OffsetOf(symbol.Range.End) - end > 128 * 1024)
            {
                return;
            }
            ClangAstNode? ast = await lsp.ClangAstAsync(TextRange.FromBounds(site.DeclarationStart, end), cancel);
            if (!Current() || Declaration(ast, start, symbol, asked, lines) is not ({ } function, { } template)
                || (function.Children ?? []).FirstOrDefault(child => child is { Role: "type", Kind: "FunctionProto" or "FunctionNoProto" }) is not { } prototype)
            {
                return;
            }

            bool? returns = function.Kind is "CXXConstructor" or "CXXDestructor" ? false
                : ReturnType(prototype.Children?.FirstOrDefault(child => child.Role == "type"));
            if (returns is null && lsp.Supports("hoverProvider"))
            {
                Hover? hover = await lsp.HoverAsync(lines.OffsetOf(symbol.SelectionRange.Start), cancel);
                returns = HoverReturns(hover);
            }
            if (!Current())
            {
                return;
            }
            IEnumerable<string> tags = Names(template, "TemplateTypeParm", "NonTypeTemplateParm", "TemplateTemplateParm").Select(name => "\\tparam " + name)
                .Concat(Names(prototype.Children ?? [], "ParmVar").Select(name => "\\param " + name));
            if (returns == true)
            {
                tags = tags.Append("\\return");
            }
            string body = " $SUMMARY$" + string.Concat(tags.Select((tag, index) => $"\n/// {tag} $FIELD{index}$")) + "$END$";
            string indent = asked.GetText(site.Comment.Start, site.Caret - site.Comment.Start - 3);
            Snippet snippet = Snippet.Parse(body, [], indent, editor.Indent.Unit) with { ContinuationPrefix = indent + "/// " };
            editor.FormatSnippetAt(asked, TextRange.FromBounds(site.Caret, site.Comment.End), snippet);
        }
        catch (OperationCanceledException)
        {
        }
        catch (LanguageServerFailed)
        {
            // Keep the typed slashes when clangd cannot describe the declaration.
        }

        bool Current() => !cancel.IsCancellationRequested && context.Editor == editor && context.Editors.Active == file
            && context.Current?.Lsp == lsp && ReferenceEquals(file.Text.Snapshot, asked)
            && !editor.Selections.HasMultiple && editor.Selections.Primary is { IsEmpty: true } selection && selection.Caret == site.Caret;
    }

    private static IEnumerable<DocumentSymbol> Following(IReadOnlyList<DocumentSymbol> outline, int line)
    {
        foreach (DocumentSymbol symbol in outline)
        {
            if (symbol.Range.Start.Line >= line)
            {
                yield return symbol;
            }
            else if (symbol.Range.End.Line >= line && symbol.Children is { Count: > 0 } children)
            {
                foreach (DocumentSymbol member in Following(children, line))
                {
                    yield return member;
                }
            }
        }
    }

    private static (ClangAstNode Function, IReadOnlyList<ClangAstNode> Template)? Declaration(ClangAstNode? ast, LspPosition start,
        DocumentSymbol symbol, TextSnapshot text, ServerLines lines)
    {
        if (ast is { Role: "declaration", Kind: "Export", Range.Start: { } export, Children: [{ Range.Start: { } childStart } child] }
            && export == start)
        {
            int offset = lines.OffsetOf(export);
            int length = lines.OffsetOf(childStart) - offset;
            if (length <= 0 || text.GetText(offset, length).Trim() != "export")
            {
                return null;
            }
            start = childStart;
            ast = child;
        }
        if (ast is not { Role: "declaration", Range: { } range } || !range.Holds(symbol.SelectionRange.Start))
        {
            return null;
        }
        IReadOnlyList<ClangAstNode> children = ast.Children ?? [];
        if (ast.Kind == "FunctionTemplate" && range.Start == start)
        {
            ClangAstNode[] targets = [.. children.Where(node => Callable(node) && node.Range?.Holds(symbol.SelectionRange.Start) == true).Take(2)];
            return targets is [var templated] ? (templated, children) : null;
        }
        // clangd's declaration range excludes leading attributes. The attribute's own AST range still anchors the comment.
        bool adjacent = range.Start == start || children.Any(node => node.Role == "attribute" && node.Range?.Start.Line == start.Line);
        return adjacent && Callable(ast) ? (ast, []) : null;
    }

    private static bool Callable(ClangAstNode node) => node is
        { Role: "declaration", Kind: "Function" or "CXXMethod" or "CXXConstructor" or "CXXDestructor" or "CXXConversion" };

    private static IEnumerable<string> Names(IReadOnlyList<ClangAstNode> nodes, params string[] kinds) => nodes
        .Where(node => node is { Role: "declaration", Kind: { } kind, Detail: { Length: > 0 } name }
            && kinds.Contains(kind) && AssistContext.IsIdentifierStart(name[0]) && name.All(AssistContext.IsIdentifierChar))
        .Select(node => node.Detail!);

    private static bool? ReturnType(ClangAstNode? type) => type switch
    {
        { Kind: "Builtin", Detail: { Length: > 0 } name } when !name.StartsWith('<') => name != "void",
        { Kind: "Qualified" or "Elaborated" or "Paren", Children: { Count: > 0 } children } =>
            ReturnType(children.LastOrDefault(node => node.Role == "type")),
        { Kind: "Pointer" or "MemberPointer" or "LValueReference" or "RValueReference" or "Record" or "Enum" or "TemplateTypeParm" } => true,
        _ => null,
    };

    private static bool? HoverReturns(Hover? hover)
    {
        if (hover is null || Markdown.Parse(HoverMarkdown.Dataless(Shapes.Text(hover.Contents))).OfType<Markdown.Paragraph>()
            .FirstOrDefault(part => part.Text.StartsWith("→ ", StringComparison.Ordinal)) is not { } returns
            || Markdown.Inlines(returns.Text).OfType<Markdown.CodeSpan>().LastOrDefault()?.Text is not { Length: > 0 } type)
        {
            return null;
        }
        int alias = type.LastIndexOf(" (aka ", StringComparison.Ordinal);
        if (alias >= 0 && type.EndsWith(')'))
        {
            type = type[(alias + 6)..^1];
        }
        if (type is "auto" or "decltype(auto)" || type.StartsWith('<'))
        {
            return null;
        }
        string[] words = type.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return !words.Contains("void", StringComparer.Ordinal) || words.Any(word => word is not ("void" or "const" or "volatile"));
    }
}
