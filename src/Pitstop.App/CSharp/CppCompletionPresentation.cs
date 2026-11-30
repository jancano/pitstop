using System.Text;
using System.Text.RegularExpressions;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Lsp;
using Pitstop.Text;

namespace Pitstop.App.CSharp;

/// <summary>Presentation of clangd's completion rows. The original items remain the source of every editor edit.</summary>
internal static partial class CppCompletionPresentation
{
    internal static int? ReceiverAt(TextSnapshot text, int memberStart)
    {
        int end = memberStart - 1;
        if (end <= 0 || end >= text.Length)
        {
            return null;
        }
        if (text[end] == '>' && text[end - 1] == '-')
        {
            end--;
        }
        else if (text[end] != '.')
        {
            return null;
        }
        while (end > 0 && text[end - 1] is ' ' or '\t')
        {
            end--;
        }
        int start = end;
        while (start > 0 && end - start < 128 && AssistContext.IsIdentifierChar(text[start - 1]))
        {
            start--;
        }
        return start < end && AssistContext.IsIdentifierStart(text[start]) ? start : null;
    }

    internal static string? ReceiverType(Hover? hover)
    {
        string text = hover is null ? string.Empty : Shapes.Text(hover.Contents);
        foreach (string line in text.Split('\n').Take(8))
        {
            if (line.StartsWith("Type: ", StringComparison.Ordinal) && StandardType().Match(line.TrimEnd('\r')) is { Success: true } match)
            {
                return match.Groups[1].Value;
            }
        }
        return null;
    }

    internal static async Task<string?> VerifiedReceiverAsync(LspDocument document, int receiver, string? workspace, CancellationToken cancel)
    {
        if (!document.Supports("hoverProvider") || !document.Supports("typeDefinitionProvider")
            || ReceiverType(await document.HoverAsync(receiver, cancel)) is not { } type)
        {
            return null;
        }
        IReadOnlyList<LspLocation> places = await document.TypeDefinitionAsync(receiver, cancel);
        return places is [{ } place] && Uri.TryCreate(place.Uri, UriKind.Absolute, out Uri? address) && address.IsFile && !address.IsUnc
            && (workspace is null || !PathNames.IsUnder(DocumentUris.ToPath(place.Uri), workspace)) ? type : null;
    }

    internal static (string Member, int Receiver)? CalledMember(TextSnapshot text, int caret, string label)
    {
        int opening = label.IndexOf('(');
        if (opening <= 0 || !label.AsSpan(0, opening).AllIdentifier())
        {
            return null;
        }
        string name = label[..opening];
        int depth = 0;
        int limit = Math.Max(0, caret - 512);
        for (int i = caret - 1; i >= limit; i--)
        {
            if (text[i] is '\r' or '\n' or ';' or '{' or '}' or '"' or '\'')
            {
                break;
            }
            char c = text[i];
            if (c == ')')
            {
                depth++;
            }
            if (c != '(')
            {
                continue;
            }
            if (depth > 0)
            {
                depth--;
                continue;
            }
            int end = i;
            while (end > 0 && text[end - 1] is ' ' or '\t')
            {
                end--;
            }
            int start = end - name.Length;
            return start > 0 && text.GetText(start, name.Length) == name && ReceiverAt(text, start) is { } receiver ? (name, receiver) : null;
        }
        return null;
    }

    private static bool AllIdentifier(this ReadOnlySpan<char> name)
    {
        foreach (char c in name)
        {
            if (!AssistContext.IsIdentifierChar(c))
            {
                return false;
            }
        }
        return !name.IsEmpty && AssistContext.IsIdentifierStart(name[0]);
    }

    internal static string? Import(CompletionItem item) => item.AdditionalTextEdits?.Select(edit => edit.NewText.Trim())
        .FirstOrDefault(text => ImportDirective().IsMatch(text));

    internal static string Name(CompletionItem item) => item.Label.Trim();

    internal static string Signature(CompletionItem item)
    {
        if (item.LabelDetails?.Detail is { Length: > 0 } suffix)
        {
            string label = Name(item) + suffix;
            return item.Detail is { Length: > 0 } type ? $"{type} {label}" : label;
        }
        return item.Detail is { Length: > 0 } detail && !detail.Contains(" · import ", StringComparison.Ordinal)
            ? detail + " " + Name(item) : Name(item);
    }

    internal static bool HasProse(string documentation) =>
        !string.IsNullOrWhiteSpace(documentation) && !CppCommentDocumentation.IsStandardSection(documentation);

    internal static string OverloadLabel(CompletionItem item)
    {
        string arguments = item.LabelDetails?.Detail ?? Name(item);
        return item.Detail is { Length: > 0 } type ? $"{arguments} -> {type}" : arguments;
    }

    internal static bool StandardScopeAt(TextSnapshot text, int start)
    {
        const string qualifier = "std::";
        int before = start - qualifier.Length;
        if (before < 0 || start > text.Length || text.GetText(before, qualifier.Length) != qualifier)
        {
            return false;
        }
        if (before >= 2 && text.GetText(before - 2, 2) == "::")
        {
            before -= 2;
        }
        return before == 0 || !AssistContext.IsIdentifierChar(text[before - 1]) && text[before - 1] is not (':' or '.' or '>');
    }

    internal sealed record HeaderReference(string Header, CompletionItem Item);

    /// <summary>The standard header can arrive on a separate reference row for the function's using declaration.</summary>
    internal static CompletionRow[] JoinHeaderReferences(CompletionRow[] rows)
    {
        HashSet<int> joined = [];
        for (int i = 0; i < rows.Length; i++)
        {
            CompletionItem reference = rows[i].Item;
            if (reference.Kind != CompletionItemKind.Reference || reference.Command is not null || reference.Data is not null
                || reference.InsertTextFormat == InsertTextFormat.Snippet || reference.TextEdit is not { } plain
                || Name(reference) != plain.NewText || StandardHeader().Match(Shapes.Text(reference.Documentation).Trim()) is not { Success: true } header)
            {
                continue;
            }
            int[] matches = [.. Enumerable.Range(0, rows.Length).Where(index => IsCallableReference(rows[index].Item, reference, plain)).Take(2)];
            if (matches is [int callable] && rows[callable].HeaderReference is null)
            {
                rows[callable] = rows[callable] with { HeaderReference = new HeaderReference(header.Groups[1].Value, reference) };
                joined.Add(i);
            }
        }
        return joined.Count == 0 ? rows : [.. rows.Where((_, index) => !joined.Contains(index))];
    }

    private static bool IsCallableReference(CompletionItem item, CompletionItem reference, LspTextEdit plain) =>
        item.Kind == CompletionItemKind.Function && item.Command is null && item.Data is null
        && Name(item) == plain.NewText && item.FilterText == reference.FilterText
        && item.LabelDetails?.Description == reference.LabelDetails?.Description && item.TextEdit is { } edit && edit.Range == plain.Range
        && (edit.NewText == plain.NewText || item.InsertTextFormat == InsertTextFormat.Snippet && edit.NewText.StartsWith(plain.NewText + "(", StringComparison.Ordinal))
        && SameExtraEdits(item, reference);

    internal static CompletionRow[] Group(CompletionRow[] rows, bool standardScope = false)
    {
        List<CompletionRow> grouped = [];
        Dictionary<(CompletionItemKind Kind, string Label, string Filter, string? Scope, LspRange Range, string Edit, InsertTextFormat? Format), List<int>> seen = [];
        foreach (CompletionRow row in rows)
        {
            CompletionItem item = row.Item;
            if (item.Kind is not { } kind || (kind != CompletionItemKind.Method && (!standardScope || kind != CompletionItemKind.Function))
                || row.HeaderReference is not null || item.Command is not null || item.Data is not null
                || item.TextEdit is not { } edit || item.LabelDetails?.Detail is not { Length: > 0 })
            {
                grouped.Add(row);
                continue;
            }

            (CompletionItemKind Kind, string Label, string Filter, string? Scope, LspRange Range, string Edit, InsertTextFormat? Format) key =
                (kind, Name(item), item.FilterText ?? Name(item), item.LabelDetails.Description, edit.Range, CallShape(item, edit.NewText), item.InsertTextFormat);
            if (!seen.TryGetValue(key, out List<int>? candidates))
            {
                seen[key] = candidates = [];
            }
            int at = candidates.FirstOrDefault(index => SameExtraEdits(grouped[index].Item, item), -1);
            if (at < 0)
            {
                candidates.Add(grouped.Count);
                grouped.Add(row);
                continue;
            }
            CompletionRow first = grouped[at];
            IReadOnlyList<CompletionItem> variants = first.Variants ?? [first.Item];
            if (!variants.Any(variant => Signature(variant) == Signature(item)))
            {
                grouped[at] = first with { Variants = [.. variants, item], Detail = first.Detail == row.Detail ? first.Detail : string.Empty };
            }
        }
        return [.. grouped];
    }

    private static bool SameExtraEdits(CompletionItem first, CompletionItem second) =>
        (first.AdditionalTextEdits ?? []).SequenceEqual(second.AdditionalTextEdits ?? [])
        && (first.CommitCharacters ?? []).SequenceEqual(second.CommitCharacters ?? []);

    // Clangd completes calls with editable parameter labels. Recognize that pattern across arities while retaining
    // the selected variant's literal snippet. Meaningful defaults or other edits still need to match exactly.
    private static string CallShape(CompletionItem item, string edit)
    {
        if (item.InsertTextFormat != InsertTextFormat.Snippet || edit.Length > 2048)
        {
            return edit;
        }
        string name = Name(item);
        string signature = name + item.LabelDetails?.Detail;
        IReadOnlyList<(int Start, int Length)> parameters = Languages.SignatureLines.Parameters(signature);
        Snippet snippet = Snippet.FromProtocol(edit);
        if (snippet.Fields.Count != parameters.Count || snippet.End != new TextRange(snippet.Text.Length, 0))
        {
            return edit;
        }
        StringBuilder shape = new();
        int after = 0;
        for (int i = 0; i < parameters.Count; i++)
        {
            (int start, int length) = parameters[i];
            if (snippet.Fields[i] is not [var field] || field.Start < after || field.Length != length
                || !snippet.Text.AsSpan(field.Start, field.Length).SequenceEqual(signature.AsSpan(start, length)))
            {
                return edit;
            }
            shape.Append(snippet.Text.AsSpan(after, field.Start - after)).Append('$').Append(i + 1);
            after = field.End;
        }
        string call = shape.Append(snippet.Text.AsSpan(after)).ToString();
        string arguments = string.Join(", ", Enumerable.Range(1, parameters.Count).Select(at => $"${at}"));
        return call == $"{name}({arguments})" ? name + "()" : call;
    }

    [GeneratedRegex(@"\AType: `?(std::[\w:]+(?:<[^`\r\n]{1,400}>)?)(?:\s*\*)?`?\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex StandardType();

    [GeneratedRegex("""\A(?:#\s*include\s*(?:<[^>\r\n]+>|"[^"\r\n]+")|import\s+[:\w.]+;)\z""", RegexOptions.CultureInvariant)]
    private static partial Regex ImportDirective();

    [GeneratedRegex(@"\AFrom `(<[a-zA-Z0-9_.]{1,60}>)`\z", RegexOptions.CultureInvariant)]
    private static partial Regex StandardHeader();
}
