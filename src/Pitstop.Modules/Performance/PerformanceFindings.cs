using System.Collections.Immutable;
using Pitstop.ProjectSystem;

namespace Pitstop.Modules.Performance;

public enum PerformanceCategory
{
    Allocation, Reallocation, Copy, Move, IneffectiveMove, Elision, Storage, Reference, Temporary, Ownership, Lifetime, Dispatch,
}

public enum PerformanceEvidence { ClangSemantic, LibraryContract, DeclaredLibraryModel }

public enum PerformanceEffect { ConfirmedOperation, Conditional, Potential, OptimizationOpportunity, Unknown }

public sealed record PerformanceLocation(string File, int ByteOffset, int ByteLength);

public sealed record PerformanceFinding(string Id, PerformanceCategory Category, string Title, string Explanation,
    ModuleSourceRange Range, string? Type, string? Function, string? Signature, PerformanceLocation? Declaration,
    PerformanceEvidence Evidence, PerformanceEffect Effect, bool VisibleByDefault)
{
    public PerformanceRewrite? Rewrite { get; init; }
}

public sealed record PerformanceRewrite(ModuleSourceRange Range, string Replacement, int CopyStart, string CopySignature, PerformanceLocation CopyDeclaration);

public sealed record PerformanceContext(string File, string Target, NativeConfiguration Configuration, string Standard,
    string? Module, ModuleUnitKind? UnitKind, string? Package, string? PackageVersion);

public enum PerformanceStatus { Ready, Unavailable, Failed, Limited }

public sealed record PerformanceSnapshot(Guid Generation, DateTimeOffset CreatedAt, int? DocumentVersion, string SourceDigest,
    PerformanceContext Context, PerformanceStatus Status, string? Detail, ImmutableArray<PerformanceFinding> Findings, TimeSpan Elapsed);

public sealed record PerformanceRequest(string Source, string? Target, string? Output = null, string? Buffer = null, int? DocumentVersion = null)
{
    public string? ConfiguredLlvmBin { get; init; }
    public bool BufferExceedsLimit { get; init; }
}
