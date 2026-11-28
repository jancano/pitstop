using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace Pitstop.Modules;

/// <summary>A conservative insertion point in an ordinary or named-module source preamble.</summary>
public sealed partial record ModuleImportPlacement(int Offset, ImmutableArray<string> ExistingImports, string? Owner)
{
    private const string Name = ClangModuleDirectives.DottedName;

    [GeneratedRegex("^(?:export[ \\t]+)?module[ \\t]+(?<name>" + Name + "(?::" + Name + ")?)[ \\t]*;$", RegexOptions.CultureInvariant)]
    private static partial Regex Declaration();

    [GeneratedRegex("^(?:export[ \\t]+)?import[ \\t]+(?<name>:?" + Name + "|<[^>]+>|\"[^\"]+\")[ \\t]*;$", RegexOptions.CultureInvariant)]
    private static partial Regex Import();

    [GeneratedRegex("^#[ \\t]*include[ \\t]*(?:<[^>]+>|\"[^\"]+\")$", RegexOptions.CultureInvariant)]
    private static partial Regex Include();

    [GeneratedRegex("\\bmodule\\b|^[ \\t]*(?:export[ \\t]+)?import\\b", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex LaterDirective();

    [GeneratedRegex("^[ \\t]*#[ \\t]*(?:if|ifdef|ifndef|elif|else|endif)\\b", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ConditionalDirective();

    public static ModuleImportPlacement? Find(string text, int caret, string? expectedOwner = null)
    {
        if (text.Length > 512 * 1024 || caret < 0 || caret > text.Length)
        {
            return null;
        }
        int anchor = 0;
        int offset = 0;
        string? owner = null;
        bool fragment = false;
        bool hasIncludes = false;
        bool inComment = false;
        bool hasImports = false;
        ImmutableArray<string>.Builder imports = ImmutableArray.CreateBuilder<string>();
        while (offset < text.Length && offset < caret)
        {
            int newline = text.IndexOf('\n', offset);
            int end = newline < 0 ? text.Length : newline;
            string line = text[offset..end].Trim();
            int next = newline < 0 ? end : end + 1;
            if (line.EndsWith('\\') || line.EndsWith("??/", StringComparison.Ordinal))
            {
                return null;
            }
            if (inComment || line.StartsWith("/*", StringComparison.Ordinal))
            {
                int close = line.IndexOf("*/", inComment ? 0 : 2, StringComparison.Ordinal);
                if (close >= 0 && line[(close + 2)..].Trim().Length > 0)
                {
                    return null;
                }
                inComment = close < 0;
            }
            else if (line.StartsWith("//", StringComparison.Ordinal) || line.Length == 0)
            {
                offset = next;
                continue;
            }
            else if (line.StartsWith('#'))
            {
                if (owner is not null || hasImports || !Include().IsMatch(line) || next > caret)
                {
                    return null;
                }
                hasIncludes = true;
                anchor = next;
            }
            else if (line == "module;" && !fragment && !hasIncludes && !hasImports && owner is null)
            {
                fragment = true;
            }
            else if (!hasImports && owner is null && Declaration().Match(line) is { Success: true } declaration)
            {
                if ((hasIncludes && !fragment) || next > caret || newline < 0)
                {
                    return null;
                }
                owner = declaration.Groups["name"].Value;
                anchor = next;
            }
            else if (Import().Match(line) is { Success: true } import)
            {
                if (fragment && owner is null || next > caret || newline < 0)
                {
                    return null;
                }
                hasImports = true;
                string name = import.Groups["name"].Value;
                imports.Add(ModuleSemantics.ResolveName(owner, name) ?? name);
                anchor = next;
            }
            else
            {
                break;
            }
            offset = next;
        }
        return inComment || fragment && owner is null || expectedOwner != owner || anchor >= caret || LaterDirective().IsMatch(text, offset)
            || ConditionalDirective().IsMatch(text[..caret], Math.Min(offset, caret))
            ? null : new(anchor, imports.ToImmutable(), owner);
    }
}
