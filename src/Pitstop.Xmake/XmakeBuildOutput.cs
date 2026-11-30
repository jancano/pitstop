using System.Buffers;
using System.Text.RegularExpressions;
using Pitstop.Core;

namespace Pitstop.Xmake;

public enum XmakeDiagnosticSeverity
{
    Error,
    Warning,
    Note,
}

public sealed record XmakeDiagnostic(XmakeDiagnosticSeverity Severity, string Message, string? Path, int Line = 0, int Column = 0);

/// <summary>Reads diagnostic headers and adjacent Clang or LLD detail lines from Xmake's text output.</summary>
public sealed partial class XmakeBuildOutput(string root)
{
    private static readonly SearchValues<string> SeverityMarkers = SearchValues.Create(["error:", "warning:", "note:"], StringComparison.Ordinal);

    public readonly record struct Header(XmakeDiagnosticSeverity Severity, string Message, SourceLocation? Source);
    public readonly record struct SourceLocation(string Path, int Line, int Column, int Start, int Length);

    private readonly List<XmakeDiagnostic> problems = [];
    private readonly HashSet<XmakeDiagnostic> seen = [];
    private readonly Dictionary<XmakeDiagnostic, string> headers = new(ReferenceEqualityComparer.Instance);
    private XmakeDiagnostic? pending;
    private string pendingHeader = string.Empty;

    public void Read(string line)
    {
        string text = line.Trim();
        if (pending is { } before && IsDetail(text) && before.Message.Length < 8192)
        {
            pending = before with { Message = $"{before.Message}\n{line.TrimEnd()}" };
            return;
        }
        Flush();
        if (ReadHeader(line) is { } header)
        {
            pendingHeader = text;
            pending = header.Source is { } source && FullSourcePath(root, source.Path) is { } path
                ? new(header.Severity, header.Message, PathNames.Canonical(path), source.Line, source.Column)
                : new(header.Severity, header.Message, null);
        }
    }

    /// <summary>Reads the displayed diagnostic and the source link's range in the original log line.</summary>
    public static Header? ReadHeader(ReadOnlySpan<char> line)
    {
        if (!line.ContainsAny(SeverityMarkers))
        {
            return null;
        }
        ReadOnlySpan<char> left = line.TrimStart();
        string text = left.TrimEnd().ToString();
        // Xmake wraps compiler output in an outer error prefix on its first line.
        int prefix = text.StartsWith("error: ", StringComparison.Ordinal) ? "error: ".Length : 0;
        string unwrapped = text[prefix..];
        Match header = Located().Match(unwrapped);
        if (header.Success && int.TryParse(header.Groups["line"].ValueSpan, out int row) && row > 0)
        {
            Group columnGroup = header.Groups["column"];
            int column = 1;
            if (columnGroup.Success && (!int.TryParse(columnGroup.ValueSpan, out column) || column <= 0))
            {
                return null;
            }
            Group path = header.Groups["path"];
            Group end = columnGroup.Success ? columnGroup : header.Groups["line"];
            int start = line.Length - left.Length + prefix + path.Index;
            return new(Severity(header.Groups["severity"].Value), header.Groups["message"].Value,
                new SourceLocation(path.Value, row, column, start, end.Index + end.Length - path.Index));
        }
        header = Unlocated().Match(unwrapped);
        if (!header.Success)
        {
            header = Unlocated().Match(text);
        }
        return header.Success ? new(Severity(header.Groups["severity"].Value), text, null) : null;
    }

    public IReadOnlyList<XmakeDiagnostic> Complete()
    {
        Flush();
        return problems;
    }

    /// <summary>The compiler output line that began a completed diagnostic.</summary>
    public string OriginalHeader(XmakeDiagnostic diagnostic) => headers[diagnostic];

    private void Flush()
    {
        if (pending is { } problem && seen.Add(problem))
        {
            problems.Add(problem);
            headers.Add(problem, pendingHeader);
        }
        pending = null;
    }

    public static string? FullSourcePath(string root, string path)
    {
        if (path.StartsWith('<') || path.Contains(':') && !Path.IsPathFullyQualified(path))
        {
            return null;
        }
        try
        {
            return Path.GetFullPath(path, root);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static bool IsDetail(ReadOnlySpan<char> line)
    {
        ReadOnlySpan<char> text = line.TrimStart();
        return text.StartsWith(">>>", StringComparison.Ordinal)
            || (!text.IsEmpty && text[0] == '|') || Snippet().IsMatch(text)
            || text.StartsWith("> in ", StringComparison.Ordinal) || text.StartsWith("-> ", StringComparison.Ordinal);
    }

    private static XmakeDiagnosticSeverity Severity(string severity) => severity switch
    {
        "warning" => XmakeDiagnosticSeverity.Warning,
        "note" => XmakeDiagnosticSeverity.Note,
        _ => XmakeDiagnosticSeverity.Error,
    };

    [GeneratedRegex(@"^(?<path>.+?):(?<line>[0-9]+)(?::(?<column>[0-9]+))?: (?<severity>fatal error|error|warning|note): (?<message>.+)$")]
    private static partial Regex Located();

    [GeneratedRegex(@"^(?:[^:\s]+: )?(?<severity>fatal error|error|warning|note): ")]
    private static partial Regex Unlocated();

    [GeneratedRegex(@"^[0-9]+\s+\|")]
    private static partial Regex Snippet();
}
