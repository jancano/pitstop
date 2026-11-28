using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Pitstop.Core;

namespace Pitstop.Modules;

internal static partial class ClangModuleDirectives
{
    private const string Identifier = "[A-Za-z_][A-Za-z_0-9]*";
    internal const string DottedName = Identifier + "(?:\\." + Identifier + ")*";

    [GeneratedRegex("^[ \\t]*(?<export>export[ \\t]+)?(?<keyword>module|import)(?:[ \\t]+(?<name>" + DottedName
        + "(?:[ \\t]*:[ \\t]*" + DottedName + ")?|:[ \\t]*" + DottedName + "|<[^>\\r\\n]+>|\"[^\"\\r\\n]+\"))?[ \\t]*;[ \\t]*(?://.*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Directive();

    [GeneratedRegex("^# (?<line>[1-9][0-9]*) \"(?<file>(?:[^\"\\\\]|\\\\.)*)\"(?: [0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex LineMarker();

    [GeneratedRegex("[ \\t]", RegexOptions.CultureInvariant)]
    private static partial Regex Spacing();

    [GeneratedRegex("^[ \\t]*#(?:[ \\t]*line\\b|[ \\t]*[0-9])", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex RemappedLine();

    internal static (ImmutableArray<ModuleDirective> Directives, bool Complete) Read(string preprocessed, string source,
        string sourcePath, string directory)
    {
        if (RemappedLine().IsMatch(source))
        {
            return ([], false);
        }

        string[] lines = source.Split('\n');
        int[] offsets = new int[lines.Length];
        for (int i = 1; i < lines.Length; i++)
        {
            offsets[i] = offsets[i - 1] + lines[i - 1].Length + 1;
        }

        ImmutableArray<ModuleDirective>.Builder directives = ImmutableArray.CreateBuilder<ModuleDirective>();
        bool complete = true;
        bool main = false;
        int line = -1;
        HashSet<int> mapped = [];
        using StringReader output = new(preprocessed);
        while (output.ReadLine() is { } entry)
        {
            Match marker = LineMarker().Match(entry);
            if (marker.Success)
            {
                string file = marker.Groups["file"].Value.Replace("\\\\", "\\", StringComparison.Ordinal);
                main = !file.StartsWith('<') && PathNames.Same(Path.GetFullPath(file, directory), sourcePath);
                line = int.TryParse(marker.Groups["line"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number - 1 : -1;
                continue;
            }
            int row = line++;
            if (!entry.Contains("__preprocessed_module", StringComparison.Ordinal) && !entry.Contains("__preprocessed_import", StringComparison.Ordinal))
            {
                continue;
            }
            if (!main || row < 0 || row >= lines.Length || !mapped.Add(row))
            {
                complete = false;
                continue;
            }
            Match emitted = Directive().Match(entry.Replace("__preprocessed_module", "module", StringComparison.Ordinal)
                .Replace("__preprocessed_import", "import", StringComparison.Ordinal));
            Match original = Directive().Match(lines[row].TrimEnd('\r'));
            if (!TryRead(original, offsets[row], out ModuleDirective? directive) || !Equivalent(original, emitted))
            {
                complete = false;
                continue;
            }
            directives.Add(directive!);
        }
        return (directives.ToImmutable(), complete);
    }

    private static bool Equivalent(Match source, Match emitted) => emitted.Success
        && source.Groups["keyword"].Value == emitted.Groups["keyword"].Value
        && source.Groups["export"].Success == emitted.Groups["export"].Success
        && Normalize(source.Groups["name"].Value) == Normalize(emitted.Groups["name"].Value);

    private static string Normalize(string name) => name.StartsWith('<') || name.StartsWith('"') ? name : Spacing().Replace(name, "");

    internal static IEnumerable<ModuleDirective> SpelledDirectives(string source)
    {
        int offset = 0;
        foreach (string line in source.Split('\n'))
        {
            if (TryRead(Directive().Match(line.TrimEnd('\r')), offset, out ModuleDirective? directive))
            {
                yield return directive!;
            }
            offset += line.Length + 1;
        }
    }

    private static bool TryRead(Match match, int offset, out ModuleDirective? directive)
    {
        directive = null;
        if (!match.Success)
        {
            return false;
        }
        Group keyword = match.Groups["keyword"];
        Group nameGroup = match.Groups["name"];
        string? name = nameGroup.Success ? Normalize(nameGroup.Value) : null;
        bool exported = match.Groups["export"].Success;
        bool module = keyword.Value == "module";
        bool header = name?.StartsWith('<') == true || name?.StartsWith('"') == true;
        if (module && (header || (name is null or ":private" && exported) || (name?.StartsWith(':') == true && name != ":private"))
            || !module && name is null)
        {
            return false;
        }
        ModuleDirectiveKind kind = module ? name switch
        {
            null => ModuleDirectiveKind.GlobalFragment,
            ":private" => ModuleDirectiveKind.PrivateFragment,
            _ => ModuleDirectiveKind.Declaration,
        } : (exported, header) switch
        {
            (true, true) => ModuleDirectiveKind.HeaderReexport,
            (false, true) => ModuleDirectiveKind.HeaderImport,
            (true, false) => ModuleDirectiveKind.Reexport,
            _ => ModuleDirectiveKind.Import,
        };
        int start = exported ? match.Groups["export"].Index : keyword.Index;
        int end = match.Value.IndexOf(';', nameGroup.Success ? nameGroup.Index + nameGroup.Length : keyword.Index + keyword.Length) + 1;
        directive = new(kind, name, new(offset + start, end - start),
            nameGroup.Success ? new(offset + nameGroup.Index, nameGroup.Length) : null, exported && module);
        return true;
    }
}
