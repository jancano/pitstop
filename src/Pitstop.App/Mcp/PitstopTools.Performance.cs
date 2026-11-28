using System.ComponentModel;
using ModelContextProtocol.Server;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Modules.Performance;

namespace Pitstop.App.Mcp;

public sealed partial class PitstopTools
{
    [McpServerTool(Name = McpTools.CppPerformance, Title = "Inspect static C++ performance findings", ReadOnly = true), Description(
        "Query the same trusted C++ Performance Insights snapshots used by the IDE. Filter by workspace-relative file, UTF-16 offset, function, module, target, category, evidence or effect. "
        + "Set analyze to true and supply a file to request local analysis against its active context. This runs no build. Results describe source-level static effects. Use catalog to list categories and limits.")]
    public Task<object> InspectCppPerformance(string? file = null, string? function = null, string? module = null, string? target = null,
        string? category = null, string? evidence = null, int? offset = null, int limit = 40, bool analyze = false, bool catalog = false,
        CancellationToken cancel = default) => OnUi<object>(cancel, async () =>
    {
        if (catalog)
        {
            return new
            {
                kind = "Static source findings",
                categories = Enum.GetNames<PerformanceCategory>(),
                evidence = Enum.GetNames<PerformanceEvidence>(),
                effects = Enum.GetNames<PerformanceEffect>(),
                profile = "LLVM-MinGW 23.1.6 with libc++ on Windows x64, C++23 and C++26",
                offset = "Zero-based UTF-16 code units in the reported document version",
                maximumResults = 100,
            };
        }
        if (!Session.Trusted || Session.Folder is not { } root || !WorkspaceTrust.Trusts(root) || Session.Performance is not { IsReady: true } performance)
        {
            return new { status = "Open a trusted, evaluated C++ workspace." };
        }
        string? path = null;
        if (file is not null)
        {
            try
            {
                path = PathNames.Canonical(Path.GetFullPath(file, root));
            }
            catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
            {
                return new { status = "Supply a valid path inside the workspace." };
            }
            if (!PathNames.Within(path, root))
            {
                return new { status = "Supply a path inside the workspace. Query confirmed external modules by module name." };
            }
        }
        PerformanceSnapshot? requested = null;
        if (analyze)
        {
            if (path is null)
            {
                return new { status = "Supply a workspace file to request a fresh analysis." };
            }
            if (performance.Requests(PerformanceScope.File, target: target, file: path) is [var request])
            {
                requested = await performance.AnalyzeAsync(request, force: false, cancel);
            }
            if (Session.Performance != performance || !WorkspaceTrust.Trusts(root))
            {
                return new { status = "The trusted analysis context changed. Request findings again." };
            }
        }
        int bound = Math.Clamp(limit, 1, 100);
        var rows = performance.Snapshots.Where(snapshot => (path is null || PathNames.Same(snapshot.Context.File, path))
                && (module is null || snapshot.Context.Module == module || snapshot.Context.Module?.StartsWith(module + ":", StringComparison.Ordinal) == true)
                && (target is null || snapshot.Context.Target == target))
            .SelectMany(snapshot => snapshot.Findings.Where(finding => (function is null || finding.Function?.Contains(function, StringComparison.OrdinalIgnoreCase) == true)
                    && (category is null || finding.Category.ToString().Equals(category, StringComparison.OrdinalIgnoreCase))
                    && (evidence is null || finding.Evidence.ToString().Equals(evidence, StringComparison.OrdinalIgnoreCase) || finding.Effect.ToString().Equals(evidence, StringComparison.OrdinalIgnoreCase))
                    && (offset is null || finding.Range.Start <= offset && offset < finding.Range.End)).Select(finding => new
                    {
                        snapshot.Generation, snapshot.DocumentVersion, snapshot.CreatedAt,
                        path = DescribePath(root, snapshot.Context.File),
                        snapshot.Context.Target, snapshot.Context.Module, snapshot.Context.UnitKind, snapshot.Context.Package, snapshot.Context.PackageVersion,
                        snapshot.Context.Standard, snapshot.Context.Configuration,
                        finding.Id, finding.Category, finding.Title, finding.Explanation, finding.Range, finding.Type, finding.Function, finding.Signature, finding.Evidence, finding.Effect,
                        declaration = finding.Declaration is { } location ? new { path = DescribePath(root, location.File), location.ByteOffset, location.ByteLength } : null,
                    })).Take(bound + 1).ToArray();
        return new { status = requested?.Status.ToString() ?? performance.Status, detail = requested?.Detail, kind = "Static source findings", truncated = rows.Length > bound,
            findings = rows.Take(bound).ToArray() };
    }, projects: false);

    private static string DescribePath(string root, string file) => PathNames.Within(file, root) ? Path.GetRelativePath(root, file) : Path.GetFileName(file);
}
