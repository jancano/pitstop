using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Pitstop.Core;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace Pitstop.Modules.Inspections;

/// <summary>Reads the bounded diagnostic export and accepts replacements with ranges in the analyzed UTF-8 source.</summary>
internal static class ClangTidyReport
{
    internal static ImmutableArray<InspectionFinding> Read(string yaml, string file, string directory, ReadOnlySpan<byte> source,
        IReadOnlyDictionary<string, EffectiveInspection> rules, CancellationToken cancel)
    {
        Parser parser = new(new StringReader(yaml));
        int depth = 0;
        while (parser.MoveNext())
        {
            cancel.ThrowIfCancellationRequested();
            if (parser.Current is AnchorAlias or NodeEvent { Anchor.IsEmpty: false })
            {
                throw new YamlException("Unexpected anchor in clang-tidy diagnostic export.");
            }
            if (parser.Current is MappingStart or SequenceStart && ++depth > 14)
            {
                throw new YamlException("The clang-tidy diagnostic export is too deeply nested.");
            }
            if (parser.Current is MappingEnd or SequenceEnd)
            {
                depth--;
            }
        }
        YamlStream report = new();
        report.Load(new StringReader(yaml));
        if (report.Documents.Count != 1 || Child(report.Documents[0].RootNode, "Diagnostics") is not YamlSequenceNode diagnostics)
        {
            throw new YamlException("The clang-tidy export has no diagnostics sequence.");
        }
        if (diagnostics.Children.Count > 1000)
        {
            throw new YamlException("The clang-tidy export exceeds the finding limit.");
        }
        int[] positions = Utf16Offsets(source);
        ImmutableArray<InspectionFinding>.Builder found = ImmutableArray.CreateBuilder<InspectionFinding>();
        HashSet<(string Rule, int Location)> seen = [];
        foreach (YamlNode diagnosis in diagnostics)
        {
            cancel.ThrowIfCancellationRequested();
            if (Scalar(diagnosis, "DiagnosticName") is not { } id || !rules.TryGetValue(id, out EffectiveInspection? rule)
                || Child(diagnosis, "DiagnosticMessage") is not { } message || Scalar(message, "Message") is not { Length: > 0 } explanation
                || !InSource(message, "FilePath", file, directory) || !Offset(message, "FileOffset", positions, out int offset)
                || !seen.Add((id, offset)))
            {
                continue;
            }
            ImmutableArray<InspectionEdit> edits = ReadEdits(message, file, directory, positions);
            ModuleSourceRange range = edits.FirstOrDefault(edit => edit.Range.Start <= offset && offset < edit.Range.End)?.Range
                ?? new(offset, offset < positions[^1] ? 1 : 0);
            if (rule.Rule.Options.Any(option => option.WithholdFixWhenEnabled && rule.Options.GetValueOrDefault(option.Id)))
            {
                edits = [];
            }
            ImmutableArray<ModuleSourceRange> related = Child(diagnosis, "Notes") is YamlSequenceNode notes
                ? [.. notes.Children.Where(note => InSource(note, "FilePath", file, directory) && Offset(note, "FileOffset", positions, out _))
                    .Select(note => { Offset(note, "FileOffset", positions, out int at); return new ModuleSourceRange(at, 0); })]
                : [];
            found.Add(new(id, InspectionProvider.ClangTidy, "clang-tidy diagnostic", rule.Severity, rule.Rule.Title, explanation, range, edits)
            {
                Related = related,
            });
        }
        return found.ToImmutable();
    }

    private static ImmutableArray<InspectionEdit> ReadEdits(YamlNode message, string file, string directory, int[] positions)
    {
        if (Child(message, "Replacements") is not YamlSequenceNode edits || edits.Children.Count > 100)
        {
            return [];
        }
        List<InspectionEdit> changes = [];
        foreach (YamlNode edit in edits)
        {
            if (!InSource(edit, "FilePath", file, directory) || !Index(edit, "Offset", out int start) || !Index(edit, "Length", out int length)
                || (uint)start >= (uint)positions.Length || length > positions.Length - 1 - start
                || positions[start] < 0 || positions[start + length] < 0
                || Scalar(edit, "ReplacementText") is not { } replacement || replacement.Contains('\0'))
            {
                return [];
            }
            changes.Add(new(new(positions[start], positions[start + length] - positions[start]), replacement));
        }
        return InspectionEdits.Combine(changes, positions[^1]) ?? [];
    }

    private static int[] Utf16Offsets(ReadOnlySpan<byte> text)
    {
        int[] map = new int[text.Length + 1];
        Array.Fill(map, -1);
        int chars = 0;
        for (int offset = 0; offset < text.Length;)
        {
            map[offset] = chars;
            if (Rune.DecodeFromUtf8(text[offset..], out Rune rune, out int length) != System.Buffers.OperationStatus.Done)
            {
                throw new ArgumentException("The inspected source must use UTF-8.");
            }
            chars += rune.Utf16SequenceLength;
            offset += length;
        }
        map[^1] = chars;
        return map;
    }

    private static bool InSource(YamlNode node, string key, string file, string directory) =>
        Scalar(node, key) is { Length: > 0 } path && PathNames.Same(Path.GetFullPath(path, directory), file);

    private static bool Offset(YamlNode node, string key, int[] positions, out int position)
    {
        position = -1;
        return Index(node, key, out int offset) && offset < positions.Length && (position = positions[offset]) >= 0;
    }

    private static bool Index(YamlNode node, string key, out int index) =>
        int.TryParse(Scalar(node, key), NumberStyles.None, CultureInfo.InvariantCulture, out index);

    private static YamlNode? Child(YamlNode node, string key) =>
        node is YamlMappingNode map && map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? value) ? value : null;

    private static string? Scalar(YamlNode node, string key) => (Child(node, key) as YamlScalarNode)?.Value;
}
