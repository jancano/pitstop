using System.Collections.Immutable;
using Pitstop.ProjectSystem;

namespace Pitstop.Modules.Inspections;

public enum InspectionStatus { Ready, Partial, Unavailable, Failed, Limited, Stale }

public sealed record InspectionContext(string File, string? Target, NativeConfiguration Configuration, string? Standard,
    string? Module = null, string? Package = null);

public sealed record InspectionRequest(string File, string? Target, string? Output, string? Buffer, int? DocumentVersion,
    string? ConfiguredLlvmBin)
{
    public ImmutableArray<InspectionBuffer> HeaderBuffers { get; init; } = [];
}

public sealed record InspectionBuffer(string Path, string Text, int Version);

public sealed record InspectionFixFile(string Path, string Digest, int? Version, ImmutableArray<InspectionEdit> Edits);

public sealed record InspectionEdit(ModuleSourceRange Range, string Replacement);

public sealed record InspectionFinding(string RuleId, InspectionProvider Provider, string Evidence, InspectionSeverity Severity,
    string Title, string Message, ModuleSourceRange Range, ImmutableArray<InspectionEdit> Fix)
{
    public ImmutableArray<ModuleSourceRange> Related { get; init; } = [];
    public ImmutableArray<InspectionFixFile> WorkspaceFix { get; init; } = [];
}

public sealed record InspectionSnapshot(Guid Generation, InspectionContext Context, string SourceDigest, int? DocumentVersion,
    InspectionStatus Status, string? Detail, ImmutableArray<InspectionFinding> Findings, ImmutableArray<string> AvailableChecks, TimeSpan Elapsed);

public static class InspectionEdits
{
    public static ImmutableArray<InspectionEdit>? Combine(IEnumerable<InspectionEdit> changes, int length)
    {
        InspectionEdit[] ordered = [.. changes.Distinct().OrderBy(change => change.Range.Start)];
        int end = 0;
        int previous = -1;
        foreach (InspectionEdit edit in ordered)
        {
            if (edit.Range.Start < end || edit.Range.Start == previous || edit.Range.Start > length ||
                edit.Range.Length < 0 || edit.Range.Length > length - edit.Range.Start)
            {
                return null;
            }
            previous = edit.Range.Start;
            end = edit.Range.End;
        }
        return [.. ordered];
    }
}
