using Pitstop.App.Agents;
using Pitstop.App.ToolWindows;
using Pitstop.App.Vcs;
using Pitstop.Core;
using Pitstop.ProjectSystem;
using Pitstop.Text;
using Pitstop.Vcs;

namespace Pitstop.App;

public partial class MainWindow
{
    private AgentWorkspaceView? agentWorkspace;

    internal async Task ShowCommittedTaskDiffAsync(FileChange file, string startingCommit, string revision)
    {
        ProjectSession owner = session;
        if (owner.Vcs.Repository is not { } repository || !owner.Trusted || await repository.HeadAsync() is not { } head || head.Hash != revision || owner != session)
        {
            status.Text = "The worktree changed. Refresh the task review before opening its committed diff.";
            return;
        }
        await ShowCommitDiffAsync(head with { Parents = [startingCommit], Subject = "Changes since task start" }, file);
    }

    private void AddAgentWorkspace()
    {
        Dock.Add(new Docking.ToolWindow(ToolWindowIds.AgentWorkspace, "Agent Workspace", IconKeys.Branch,
            () => agentWorkspace = new AgentWorkspaceView(this), Docking.ToolAnchor.RightTop)
        {
            Serves = ToolWindowServes.EveryFolder,
            Action = AppActions.AgentWorkspace,
            Menus = [new MenuPlace("Git", 3, 5)],
        });
        actions!.Add(new IdeAction(AppActions.AgentExplain, "Ask Agent About This Code…", "AI Agents", context =>
        {
            if (AgentAttachment("Editor Selection") is not { } attachment)
            {
                status.Text = "Open a source file in the task's worktree to attach editor context.";
                return;
            }
            ShowToolWindow(ToolWindowIds.AgentWorkspace);
            agentWorkspace?.PrepareAttachment("Explain this code and its role in the project.", attachment);
        })
        {
            WhyNot = context => context.ByAgent ? Refusals.AsksThePerson : !session.Trusted ? Refusals.Untrusted : Refusals.NeedsFile(context),
            Menus = [new MenuPlace("Navigate", 3, 8)],
        });
    }

    internal string? AgentAttachment(string kind)
    {
        if (session.Folder is not { } root || !session.Trusted || !WorkspaceTrust.Trusts(root))
        {
            return null;
        }
        if (kind == "Native Context")
        {
            INativeWorkspace? model = session.NativeWorkspace;
            return model is null ? null : $"{model.ProviderName} · {model.Configuration.Mode} · {model.Configuration.Platform} · {model.Configuration.Architecture}\n"
                + (Editors.Active is { } source && session.Cpp?.TargetFor(source.Path) is { } target ? $"Analysis target {target}\n" : "")
                + (ModuleAtCaret() is { } module ? $"Module {module.Name} · target {module.Unit.Context.Target}\n" : "")
                + $"Evaluated targets: {string.Join(", ", model.Targets.Take(24).Select(item => item.Name))}"
                + (model.Targets.Count > 24 ? " [truncated]" : "");
        }
        if (kind == "Current File Problems")
        {
            return fileProblemsOf is { } current && Allowed(current.Path) && fileProblems.Length > 0
                ? string.Join('\n', fileProblems.Take(20).Select(problem => $"{Path.GetRelativePath(root, current.Path)}:{problem.Position.Line + 1} "
                    + $"{problem.Severity} {problem.Code} {Clip(problem.Message.Replace(root, ".", StringComparison.OrdinalIgnoreCase), 350)}"))
                    + (fileProblems.Length > 20 ? "\n[More problems omitted]" : "")
                : null;
        }
        if (kind != "Editor Selection" || Editors.Active is not { HoldsText: true } document || !Allowed(document.Path))
        {
            return null;
        }
        TextSnapshot snapshot = document.Text.Snapshot;
        Selection selected = Editors.CodeEditor.Selections.Primary;
        int begin = Math.Min(selected.Anchor, selected.Caret);
        int end = Math.Max(selected.Anchor, selected.Caret);
        if (begin == end)
        {
            LineSpan line = snapshot.GetLine(snapshot.GetLineFromOffset(begin));
            begin = line.Start;
            end = begin + line.Length;
        }
        TextPosition first = snapshot.GetPosition(begin);
        TextPosition last = snapshot.GetPosition(end);
        int length = Math.Min(end - begin, 8000);
        return $"{Path.GetRelativePath(root, document.Path)}:{first.Line + 1}:{first.Column + 1}–{last.Line + 1}:{last.Column + 1}"
            + $" · {(document.IsModified ? "unsaved editor buffer" : "saved content")} · editor version {document.Text.Version}"
            + $" · {session.Cpp?.TargetFor(document.Path) ?? "No selected target"}"
            + $"\n{snapshot.GetText(begin, length)}" + (end - begin > length ? "\n[Selection truncated]" : "");

        bool Allowed(string path) => PathNames.Within(PathNames.Canonical(path), root)
            && !CommitMessages.Excludes(Path.GetRelativePath(root, path), Settings.CommitMessages);
        static string Clip(string line, int limit) => line.Length <= limit ? line : line[..limit] + "…";
    }
}
