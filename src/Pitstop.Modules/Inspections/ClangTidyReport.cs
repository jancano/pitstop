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
        => ReadWithHeaders(yaml, file, directory, source, "", null, [], rules, cancel);

    internal static ImmutableArray<InspectionFinding> ReadWithHeaders(string yaml, string file, string directory, ReadOnlySpan<byte> source,
        string digest, int? version, ImmutableArray<InspectionBuffer> headers, IReadOnlyDictionary<string, EffectiveInspection> rules,
        CancellationToken cancel)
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
        Dictionary<string, SourceLocations> inputs = new(PathNames.Comparer)
        {
            [file] = new(Utf16Offsets(source), digest, version),
        };
        foreach (InspectionBuffer header in headers)
        {
            inputs.Add(header.Path, new(Utf16Offsets(Encoding.UTF8.GetBytes(header.Text)), ModuleSemanticAnalyzer.Digest(header.Text), header.Version));
        }
        ImmutableArray<InspectionFinding>.Builder found = ImmutableArray.CreateBuilder<InspectionFinding>();
        HashSet<(string Rule, string LocationFile, int Location)> seen = [];
        foreach (YamlNode diagnosis in diagnostics)
        {
            cancel.ThrowIfCancellationRequested();
            if (Scalar(diagnosis, "DiagnosticName") is not { } id || !rules.TryGetValue(id, out EffectiveInspection? rule)
                || Child(diagnosis, "DiagnosticMessage") is not { } message || Scalar(message, "Message") is not { Length: > 0 } explanation
                || PathIn(message, "FilePath", directory) is not { } location || !inputs.TryGetValue(location, out SourceLocations? input)
                || !Offset(message, "FileOffset", input.Positions, out int offset)
                || !seen.Add((id, location, offset)))
            {
                continue;
            }
            bool primary = PathNames.Same(location, file);
            ImmutableArray<InspectionFixFile> replacements = rule.Rule.Options.Any(option =>
                option.WithholdFixWhenEnabled && rule.Options.GetValueOrDefault(option.Id)) ? [] : ReadEdits(message, directory, inputs);
            ImmutableArray<InspectionEdit> edits = replacements is [var only] && primary && PathNames.Same(only.Path, file) ? only.Edits : [];
            bool linked = id == "modernize-use-default-member-init" && replacements.Length == 2
                && replacements.Any(change => PathNames.Same(change.Path, file))
                && replacements.Any(change => PathNames.Same(change.Path, location));
            if (!primary && !linked)
            {
                continue;
            }
            if (linked)
            {
                replacements = CompleteSingleInitializerRemoval(replacements, file, source);
            }
            ModuleSourceRange range = primary
                ? edits.FirstOrDefault(edit => edit.Range.Start <= offset && offset < edit.Range.End)?.Range
                    ?? new(offset, offset < input.Positions[^1] ? 1 : 0)
                : replacements.First(change => PathNames.Same(change.Path, file)).Edits[0].Range;
            ImmutableArray<ModuleSourceRange> related = primary && Child(diagnosis, "Notes") is YamlSequenceNode notes
                ? [.. notes.Children.Where(note => InSource(note, "FilePath", file, directory) && Offset(note, "FileOffset", input.Positions, out _))
                    .Select(note => { Offset(note, "FileOffset", input.Positions, out int at); return new ModuleSourceRange(at, 0); })]
                : [];
            found.Add(new(id, InspectionProvider.ClangTidy, "clang-tidy diagnostic", rule.Severity, rule.Rule.Title, explanation, range, edits)
            {
                Related = related,
                WorkspaceFix = linked ? replacements : [],
            });
        }
        return found.ToImmutable();
    }

    private static ImmutableArray<InspectionFixFile> ReadEdits(YamlNode message, string directory,
        IReadOnlyDictionary<string, SourceLocations> inputs)
    {
        if (Child(message, "Replacements") is not YamlSequenceNode edits || edits.Children.Count > 100)
        {
            return [];
        }
        Dictionary<string, List<InspectionEdit>> changes = new(PathNames.Comparer);
        foreach (YamlNode edit in edits)
        {
            if (PathIn(edit, "FilePath", directory) is not { } path || !inputs.TryGetValue(path, out SourceLocations? input))
            {
                return [];
            }
            int[] positions = input.Positions;
            if (!Index(edit, "Offset", out int start) || !Index(edit, "Length", out int length)
                || (uint)start >= (uint)positions.Length || length > positions.Length - 1 - start
                || positions[start] < 0 || positions[start + length] < 0
                || Scalar(edit, "ReplacementText") is not { } replacement || replacement.Contains('\0'))
            {
                return [];
            }
            if (!changes.TryGetValue(path, out List<InspectionEdit>? destination))
            {
                changes.Add(path, destination = []);
            }
            destination.Add(new(new(positions[start], positions[start + length] - positions[start]), replacement));
        }
        ImmutableArray<InspectionFixFile>.Builder result = ImmutableArray.CreateBuilder<InspectionFixFile>();
        foreach ((string path, List<InspectionEdit> destination) in changes)
        {
            SourceLocations input = inputs[path];
            if (InspectionEdits.Combine(destination, input.Positions[^1]) is not { } combined)
            {
                return [];
            }
            result.Add(new(path, input.Digest, input.Version, combined));
        }
        return result.ToImmutable();
    }

    // LLVM 23.1.6 can leave the constructor's colon when its only initializer is removed.
    // Finish that exact source shape before the analyzer compiles the entire linked change.
    private static ImmutableArray<InspectionFixFile> CompleteSingleInitializerRemoval(ImmutableArray<InspectionFixFile> changes,
        string sourceFile, ReadOnlySpan<byte> source)
    {
        InspectionFixFile implementation = changes.First(file => PathNames.Same(file.Path, sourceFile));
        InspectionFixFile header = changes.First(file => !PathNames.Same(file.Path, sourceFile));
        if (implementation.Edits is not [{ Replacement.Length: 0 } remove] || header.Edits is not [{ Range.Length: 0 } insert])
        {
            return changes;
        }
        string text = Encoding.UTF8.GetString(source);
        string initializer = text.Substring(remove.Range.Start, remove.Range.Length).Trim();
        int paren = initializer.IndexOf('(');
        if (paren < 1 || !initializer.EndsWith(')') || !char.IsAsciiLetter(initializer[0])
            || !initializer[..paren].All(character => char.IsAsciiLetterOrDigit(character) || character == '_'))
        {
            return changes;
        }
        string value = initializer[(paren + 1)..^1];
        if (value.Length == 0 || !value.All(char.IsAsciiDigit) || insert.Replacement != "{" + value + "}")
        {
            return changes;
        }
        int colon = remove.Range.Start - 1;
        while (colon >= 0 && text[colon] is ' ' or '\t')
        {
            colon--;
        }
        int signature = colon - 1;
        while (signature >= 0 && text[signature] is ' ' or '\t')
        {
            signature--;
        }
        int body = remove.Range.End;
        while (body < text.Length && text[body] is ' ' or '\t')
        {
            body++;
        }
        if (signature < 0 || text[colon] != ':' || text[signature] != ')' || body == text.Length || text[body] != '{')
        {
            return changes;
        }
        InspectionEdit complete = new(new(signature + 1, remove.Range.End - signature - 1), "");
        return changes.Replace(implementation, implementation with { Edits = [complete] });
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
        PathIn(node, key, directory) is { } path && PathNames.Same(path, file);

    private static string? PathIn(YamlNode node, string key, string directory) =>
        Scalar(node, key) is { Length: > 0 } path ? Path.GetFullPath(path, directory) : null;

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

    private sealed record SourceLocations(int[] Positions, string Digest, int? Version);
}
