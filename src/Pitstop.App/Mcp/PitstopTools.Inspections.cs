using System.ComponentModel;
using ModelContextProtocol.Server;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Modules.Inspections;

namespace Pitstop.App.Mcp;

public sealed partial class PitstopTools
{
    [McpServerTool(Name = "cpp_inspections", Title = "Inspect C++ code analysis findings", ReadOnly = true), Description(
        "List the C++ inspection catalog or query the IDE's current findings. Set analyze to true with a workspace-relative source file to inspect that translation unit without applying edits or running a build.")]
    public Task<object> InspectCppCode(string? file = null, string? target = null, string? module = null, string? rule = null, string? provider = null,
        string? severity = null, bool catalog = false, bool analyze = false, bool includeFixes = false, int limit = 40, CancellationToken cancel = default) =>
        OnUi<object>(cancel, async () =>
        {
            InspectionWorkspaceSession? current = Session.Inspections;
            if (catalog)
            {
                return new { rules = InspectionCatalog.Rules, profiles = Enum.GetNames<InspectionProfile>(),
                    effective = Session.Trusted && current?.IsReady == true ? current.Effective : [],
                    status = Session.Trusted ? current?.Status : null };
            }
            if (!Session.Trusted || Session.Folder is not { } root || current?.IsReady != true)
            {
                return new { status = "Open a trusted, evaluated C++ workspace." };
            }
            string? path = null;
            if (file is not null)
            {
                try
                {
                    string requested = Path.GetFullPath(file, root);
                    if (!PathNames.Within(requested, root))
                    {
                        return new { status = "Supply a workspace-relative source file." };
                    }
                    path = PathNames.Canonical(requested);
                }
                catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
                {
                    return new { status = "Supply a valid workspace-relative source file." };
                }
                if (!PathNames.Within(path, root))
                {
                    return new { status = "Supply a source file inside the workspace." };
                }
            }
            InspectionSnapshot? inspected = null;
            if (analyze)
            {
                if (path is null || !current.MayEdit(path))
                {
                    return new { status = "Supply an evaluated workspace C++ translation unit." };
                }
                inspected = await current.AnalyzeAsync(path, target ?? current.TargetFor(path), null, cancel);
                if (current != Session.Inspections || !current.IsReady)
                {
                    return new { status = "The workspace changed during inspection." };
                }
                if (inspected is null)
                {
                    return new { status = "Unavailable", detail = current.ConfigurationProblem ?? current.Status };
                }
            }
            int bound = Math.Clamp(limit, 1, includeFixes ? 15 : 100);
            InspectionSnapshot[] snapshots = [.. current.Snapshots.Where(snapshot => (path is null || PathNames.Same(snapshot.Context.File, path))
                && (target is null || snapshot.Context.Target == target)
                && (module is null || snapshot.Context.Module == module || snapshot.Context.Module?.StartsWith(module + ":", StringComparison.Ordinal) == true))];
            var rows = snapshots.SelectMany(snapshot => current.Findings(snapshot).Where(finding => (rule is null || finding.RuleId == rule)
                    && (provider is null || finding.Provider.ToString().Equals(provider, StringComparison.OrdinalIgnoreCase))
                    && (severity is null || finding.Severity.ToString().Equals(severity, StringComparison.OrdinalIgnoreCase))).Select(finding => new
                    {
                        file = Path.GetRelativePath(root, snapshot.Context.File), snapshot.Context.Target, snapshot.Context.Module, snapshot.Context.Standard,
                        snapshot.Generation, snapshot.DocumentVersion, snapshot.SourceDigest, finding.RuleId, finding.Provider, finding.Severity,
                        finding.Title, finding.Message, finding.Range, finding.Evidence, finding.Related,
                        hasFix = !finding.Fix.IsEmpty || !finding.WorkspaceFix.IsEmpty,
                        fix = includeFixes && finding.Fix.Length <= 10 && finding.Fix.All(edit => edit.Replacement.Length <= 1024) ? finding.Fix : [],
                        workspaceFix = includeFixes && finding.WorkspaceFix.All(item => item.Edits.Length <= 10
                            && item.Edits.All(edit => edit.Replacement.Length <= 1024))
                            ? finding.WorkspaceFix.Select(item => new { file = Path.GetRelativePath(root, item.Path), item.Digest, item.Version, item.Edits })
                            : null,
                    })).Take(bound + 1).ToArray();
            return new
            {
                status = inspected?.Status.ToString() ?? current.Status, detail = inspected?.Detail,
                coverage = snapshots.GroupBy(snapshot => snapshot.Status).ToDictionary(group => group.Key.ToString(), group => group.Count()),
                truncated = rows.Length > bound, findings = rows.Take(bound),
            };
        }, projects: false);
}
