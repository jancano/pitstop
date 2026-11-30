using System.Text.RegularExpressions;
using Pitstop.App.Editors;

namespace Pitstop.App.CSharp;

/// <summary>clangd leaves Doxygen commands in Markdown prose, escaping the command's backslash.</summary>
internal static partial class CppCommentDocumentation
{
    internal static bool IsStandardSection(string text) => StandardSection().IsMatch(text.Trim());

    public static IReadOnlyList<Markdown.Block> Parse(string text)
    {
        List<Markdown.Block> blocks = [];
        foreach (Markdown.Placed placed in Markdown.ParsePlaced(HoverMarkdown.Dataless(text)))
        {
            if (placed.Block is not Markdown.Paragraph || !AddSections(placed.Source.Split('\n'), blocks))
            {
                blocks.Add(placed.Block);
            }
        }
        return blocks;
    }

    private static bool AddSections(string[] lines, List<Markdown.Block> blocks)
    {
        Match[] commands = lines.Select(line => Command().Match(line)).ToArray();
        int first = Array.FindIndex(commands, command => command.Success);
        if (first < 0)
        {
            return false;
        }
        if (first > 0)
        {
            blocks.Add(new Markdown.Paragraph(string.Join(' ', lines.Take(first).Select(line => line.Trim()))));
        }
        string? previous = null;
        for (int at = first; at < lines.Length;)
        {
            Match command = commands[at];
            int next = at + 1;
            while (next < lines.Length && !commands[next].Success)
            {
                next++;
            }
            string description = string.Join(' ', lines[(at + 1)..next].Prepend(command.Groups["description"].Value).Select(line => line.Trim())).Trim();
            at = next;
            if (description.Length == 0)
            {
                continue;
            }
            string section = command.Groups["kind"].Value switch
            {
                "param" => "Parameters",
                "tparam" => "Template parameters",
                "return" or "returns" => "Returns",
                _ => "Exceptions",
            };
            if (section != previous)
            {
                blocks.Add(new Markdown.Heading(4, section));
                previous = section;
            }
            string name = command.Groups["name"].Value;
            blocks.Add(new Markdown.Paragraph(name.Length == 0 ? description : $"**{name}** — {description}"));
        }
        return true;
    }

    [GeneratedRegex("""^[ \t]{0,3}(?:\\{1,2}|@)(?:(?<kind>param|tparam|throws|throw|exception)(?:\[[a-z, ]+\])?[ \t]+(?<name>[\w:]+)|(?<kind>returns?))(?:[ \t]+(?<description>\S.*))?[ \t]*$""",
        RegexOptions.CultureInvariant)]
    private static partial Regex Command();

    [GeneratedRegex("""\A\\{0,2}\[[a-z][a-z0-9_.]*\.[a-z0-9_.]+\\{0,2}\](?:, [a-z][a-z ]*)?\z""", RegexOptions.CultureInvariant)]
    private static partial Regex StandardSection();
}
