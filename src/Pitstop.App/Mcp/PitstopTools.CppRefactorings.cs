using System.ComponentModel;
using ModelContextProtocol.Server;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Cpp.Refactorings;
using Pitstop.Lsp;
using Pitstop.Text;

namespace Pitstop.App.Mcp;

public sealed partial class PitstopTools
{
    [McpServerTool(Name = "cpp_refactoring_plan", Title = "Preview a C++ refactoring", ReadOnly = true), Description(
        "List compiler-backed refactorings for a C++ selection, or return the reviewed source edits for one offered operation. "
        + "Use a workspace-relative file and one-based source coordinates. This tool changes no files and runs no build.")]
    public Task<object> PlanCppRefactoring(string? file = null, int line = 1, int column = 1, int? endLine = null,
        int? endColumn = null, string? operation = null, string? name = null, bool catalog = false, CancellationToken cancel = default) =>
        OnUi<object>(cancel, async () =>
        {
            if (catalog)
            {
                return new { operations = NativeRefactoringCatalog.Operations };
            }
            if (!Session.Trusted || Session.Folder is not { } root || Session.Cpp is not { } cpp || file is null)
            {
                return new { status = "Select a file in a trusted C++ workspace." };
            }
            string path = PathNames.Canonical(Path.GetFullPath(file, root));
            if (Path.IsPathRooted(file) || !PathNames.Within(path, root))
            {
                return new { status = "Supply a workspace-relative file inside this worktree." };
            }
            ProjectSession owner = Session;
            OpenDocument document = await DocumentAsync(file, cancel);
            if (Session != owner || cpp.For(document)?.Lsp is null)
            {
                return new { status = "The active file has no evaluated clangd context. Open it in the editor and wait for clangd." };
            }
            int start = Offset(document, line, column);
            int end = endLine is { } last ? Offset(document, last, endColumn ?? 1) : start;
            TextRange selection = TextRange.FromBounds(Math.Min(start, end), Math.Max(start, end));
            CppRefactoringSession planner = new(cpp, Editors, document, Session.Modules);
            try
            {
                IReadOnlyList<NativeRefactoringOffer> offers = await planner.OfferAsync(selection, null, cancel);
                if (Session != owner || !planner.Current)
                {
                    return new { status = "The analysis context changed." };
                }
                if (operation is null)
                {
                    return new { operations = offers.Select(offer => offer.Operation), status = planner.UnavailableReason };
                }
                if (offers.FirstOrDefault(offer => offer.Operation.Id == operation) is not { } offered)
                {
                    return new { status = planner.UnavailableReason ?? "This operation is unavailable for the current selection and context.", operation };
                }
                NativeRefactoringPlan plan = await planner.PlanAsync(offered with { Name = name }, selection, cancel);
                if (Session != owner || !planner.IsCurrent(plan))
                {
                    return new { status = "The analysis context changed." };
                }
                if (plan.Files.Sum(item => item.Edits.Sum(edit => edit.Text.Length)) > 16_384)
                {
                    return new { status = "The resulting edit is too large for MCP. Review it in the editor." };
                }
                return new
                {
                    operation = plan.Operation.Id, plan.Provider, plan.Target, plan.EquivalentTargets, plan.Operation.Evidence,
                    plan.Operation.ChangesInterface,
                    files = plan.Files.Select(item => new
                    {
                        path = Path.GetRelativePath(root, item.Path), item.Version,
                        digest = Modules.ModuleSemanticAnalyzer.Digest(item.Before.ToString()), item.Edits,
                    }),
                };
            }
            catch (Exception issue) when (issue is IOException or LanguageServerFailed)
            {
                return new { status = issue.Message };
            }
        }, projects: false);
}
