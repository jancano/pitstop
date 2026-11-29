using System.Text.RegularExpressions;
using Pitstop.App.Editors;
using Pitstop.Text;

namespace Pitstop.App.CSharp;

/// <summary>Named bindings from clangd's instantiated hover and its single resolved template declaration.</summary>
internal sealed partial record CppTemplateHover(string OriginalSignature, string DisplaySignature, string Declaration, TextPosition Position, string Path,
    IReadOnlyList<CppTemplateHover.Binding> Bindings, bool ExplicitSpecialization = false)
{
    internal sealed record Binding(string Name, string Value, string? Origin);

    private const int DeclarationLookback = 4096;

    internal sealed record Instance(string Name, bool Function, string Signature, int Open, int Close, IReadOnlyList<string> Arguments);

    internal static Instance? ReadInstance(string markdown)
    {
        if (markdown.Length is 0 or > 32768
            || Markdown.Parse(markdown) is not [Markdown.Heading heading, .., Markdown.Code code])
        {
            return null;
        }
        if (Markdown.Inlines(heading.Text) is not [Markdown.Words { Text: var kind }, Markdown.CodeSpan { Text: var label }]
            || kind is not ("function " or "struct " or "class " or "union ")
            || !InstantiationPrefix().IsMatch(code.Text))
        {
            return null;
        }

        string name = label.Split('<', 2)[0];
        if (!Identifier().IsMatch(name))
        {
            return null;
        }
        bool function = kind == "function ";
        // A template-id in the return type is separate from the function's own template arguments.
        Instance? result = null;
        foreach (Match occurrence in Regex.Matches(code.Text, $@"\b{Regex.Escape(name)}\s*(?=<)"))
        {
            int at = occurrence.Index + occurrence.Length;
            if (Angles(code.Text, at) is not ({ } arguments, int close) || arguments.Count == 0)
            {
                continue;
            }
            ReadOnlySpan<char> rest = code.Text.AsSpan(close + 1).TrimStart();
            if (rest.IsEmpty || (function ? rest[0] != '(' : rest[0] is not ('{' or ';')))
            {
                continue;
            }
            if (result is not null)
            {
                return null;
            }
            result = new Instance(name, function, code.Text, at, close, arguments);
        }
        return result;
    }

    internal static CppTemplateHover? Match(Instance instance, string definition, int nameOffset, string afterUse,
        TextPosition position, string path)
    {
        int afterName = nameOffset + instance.Name.Length;
        if (nameOffset < 0 || afterName >= definition.Length || !definition.AsSpan(nameOffset).StartsWith(instance.Name, StringComparison.Ordinal)
            || definition.AsSpan(afterName).TrimStart() is not { IsEmpty: false } tail)
        {
            return null;
        }

        (int Start, int Close, IReadOnlyList<string> Parameters)? nearest = null;
        foreach (Match template in TemplatePrefix().Matches(definition[..nameOffset]))
        {
            if (nearest is { } enclosing && template.Index < enclosing.Close)
            {
                continue;
            }
            if (Angles(definition, template.Index + template.Length - 1) is ({ } items, int end) && end < nameOffset)
            {
                nearest = (template.Index, end, items);
            }
        }
        if (nearest is not (int start, int close, { } parameters))
        {
            return null;
        }
        string beforeName = definition[(close + 1)..nameOffset];
        if (beforeName.AsSpan().ContainsAny(";{}#")
            || beforeName.Contains("//", StringComparison.Ordinal) || beforeName.Contains("/*", StringComparison.Ordinal))
        {
            return null;
        }
        if (parameters.Count == 0 && (tail[0] == '<' || (instance.Function && tail[0] == '(')))
        {
            return new CppTemplateHover(instance.Signature, instance.Signature, definition[start..(close + 1)], position, path, [], ExplicitSpecialization: true);
        }
        // A partial specialization can have different parameters from the instantiated template-id.
        if (parameters.Count != instance.Arguments.Count || (instance.Function ? tail[0] != '(' : tail[0] is not ('{' or ':' or ';')))
        {
            return null;
        }

        afterUse = afterUse.TrimStart();
        (IReadOnlyList<string> Items, int Close)? written = afterUse.StartsWith('<') ? Angles(afterUse, 0) : null;
        List<Binding> bindings = [];
        for (int parameter = 0; parameter < parameters.Count; parameter++)
        {
            string formal = parameters[parameter];
            string value = instance.Arguments[parameter];
            string[] sides = formal.Split('=', 2, StringSplitOptions.TrimEntries);
            Match named = ParameterName().Match(sides[0]);
            bool packed = value.StartsWith('<') && value.EndsWith('>');
            if (packed != sides[0].Contains("...", StringComparison.Ordinal))
            {
                return null;
            }
            if (!named.Success || FundamentalType().IsMatch(named.Groups[1].Value)
                || sides[0].AsSpan(0, named.Groups[1].Index).TrimEnd().EndsWith("::", StringComparison.Ordinal))
            {
                continue; // The original signature preserves arguments such as an unnamed SFINAE parameter.
            }
            string? origin = !instance.Function && written is { } supplied && parameter >= supplied.Items.Count && sides.Length == 2 ? "default"
                : instance.Function && afterUse.StartsWith('(') && sides.Length == 1 && !packed ? "deduced" : null;
            bindings.Add(new Binding(named.Groups[1].Value + (packed ? "..." : string.Empty), packed ? $"[{value[1..^1]}]" : value, origin));
        }
        return bindings.Count == 0 ? null : new CppTemplateHover(instance.Signature, Display(instance, afterUse, written?.Close, bindings.Count),
            definition[start..(close + 1)], position, path, bindings);
    }

    private static string Display(Instance instance, string afterUse, int? writtenClose, int named)
    {
        string signature = instance.Signature;
        if (instance.Function && writtenClose is { } close && afterUse.AsSpan(close + 1).TrimStart().StartsWith('('))
        {
            signature = signature[..instance.Open] + afterUse[..(close + 1)] + signature[(instance.Close + 1)..];
        }
        else if (instance.Function && (named != instance.Arguments.Count || instance.Arguments.Any(a => a.StartsWith('<'))))
        {
            // Intermediate arguments in the printed AST can include anonymous implementation parameters and packs.
            signature = signature[..instance.Open] + signature[(instance.Close + 1)..];
        }
        Group prefix = InstantiationPrefix().Match(signature).Groups["marker"];
        return signature.Remove(prefix.Index, prefix.Length);
    }

    // This only splits balanced lists in clangd's printed signatures and a bounded declaration excerpt. Unsupported
    // spellings (for example angle operators inside a non-type argument) can leave the existing hover as the fallback.
    internal static (IReadOnlyList<string> Items, int Close)? Angles(string text, int open)
    {
        List<string> items = [];
        Stack<char> end = new();
        int start = open + 1;
        char quote = '\0';
        for (int i = start; i < text.Length && i - open < DeclarationLookback; i++)
        {
            char c = text[i];
            if (quote != '\0')
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == quote)
                {
                    quote = '\0';
                }
                continue;
            }
            if (c is '"' or '\'')
            {
                quote = c;
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] is '/' or '*')
            {
                return null;
            }
            char enclosing = end.TryPeek(out char closing) ? closing : '>';
            if (c == '>' && enclosing == '>' && i > 0 && text[i - 1] == '-')
            {
                continue;
            }
            if (c == enclosing)
            {
                if (end.Count == 0)
                {
                    string last = text[start..i].Trim();
                    if (last.Length > 0)
                    {
                        items.Add(last);
                    }
                    return last.Length == 0 && items.Count != 0 ? null : (items, i);
                }
                end.Pop();
            }
            else if (c == ',' && end.Count == 0)
            {
                string item = text[start..i].Trim();
                if (item.Length == 0 || items.Count == 32)
                {
                    return null;
                }
                items.Add(item);
                start = i + 1;
            }
            else if (c is '(' or '[' or '{' || (c == '<' && enclosing == '>'))
            {
                end.Push(c switch { '(' => ')', '[' => ']', '{' => '}', _ => '>' });
            }
        }
        return null;
    }

    [GeneratedRegex(@"\A(?:\s*//[^\n]*\n)*\s*(?<marker>template\s*<\s*>\s*)", RegexOptions.CultureInvariant)]
    private static partial Regex InstantiationPrefix();

    [GeneratedRegex(@"\btemplate\s*<", RegexOptions.CultureInvariant)]
    private static partial Regex TemplatePrefix();

    [GeneratedRegex(@"\A[A-Za-z_]\w*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();

    [GeneratedRegex(@"\S(?:\s+|\.\.\.\s*|[&*]\s*)([A-Za-z_]\w*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterName();

    [GeneratedRegex(@"\A(?:auto|bool|char|char8_t|char16_t|char32_t|class|double|float|int|long|short|signed|typename|unsigned|void|wchar_t)\z", RegexOptions.CultureInvariant)]
    private static partial Regex FundamentalType();
}
