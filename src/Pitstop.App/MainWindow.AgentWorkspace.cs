using Pitstop.App.Agents;
using Pitstop.App.Editors;
using Pitstop.App.ToolWindows;
using Pitstop.App.Vcs;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Modules;
using Pitstop.ProjectSystem;
using Pitstop.Text;
using Pitstop.Vcs;

namespace Pitstop.App;

public partial class MainWindow
{
    private AgentWorkspaceView? agentWorkspace;
    private (ProjectSession Owner, EditorGroup Group, OpenDocument Document)? lastAgentSource;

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
        Editors.ActiveChanged += (_, _) =>
        {
            if (Editors.Active is { HoldsText: true } document)
            {
                lastAgentSource = (session, Editors.ActiveGroup, document);
            }
        };
        Dock.Add(new Docking.ToolWindow(ToolWindowIds.AgentWorkspace, "Agent Workspace", IconKeys.Conversation,
            AgentWorkspace, Docking.ToolAnchor.RightTop)
        {
            Serves = ToolWindowServes.EveryFolder,
            Action = AppActions.AgentWorkspace,
            Mode = Docking.ToolMode.Editor,
            Menus = [new MenuPlace("Git", 3, 5)],
        });
        Dock.Add(new Docking.ToolWindow(ToolWindowIds.AgentSessions, "Agent Sessions", IconKeys.Conversation,
            () => AgentWorkspace().BuildSessionsPanel(), Docking.ToolAnchor.LeftTop)
        {
            Serves = ToolWindowServes.EveryFolder,
            Action = AppActions.AgentSessions,
            TakesKeysAsShown = true,
            Menus = [new MenuPlace("Git", 3, 6)],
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

        AgentWorkspaceView AgentWorkspace() => agentWorkspace ??= new AgentWorkspaceView(this);
    }

    internal string? AgentAttachment(string kind)
    {
        if (session.Folder is not { } root || !session.Trusted || !WorkspaceTrust.Trusts(root))
        {
            return null;
        }
        (EditorGroup Group, OpenDocument Document)? source = Editors.Active is { HoldsText: true } active
            ? (Editors.ActiveGroup, active) : lastAgentSource is { } recent && recent.Owner == session ? (recent.Group, recent.Document) : null;
        if (source is { } candidate && (!candidate.Group.Has(candidate.Document) || !Allowed(candidate.Document.Path)))
        {
            source = null;
        }
        if (kind == "Native Context")
        {
            INativeWorkspace? model = session.NativeWorkspace;
            string? target = source is { } file ? session.Cpp?.TargetFor(file.Document.Path) : null;
            ModuleProvider? provider = source is { } recentFile && session.Modules?.Snapshot is { } modules
                ? ModuleEditor.ProviderAt(modules, recentFile.Document.Path, target, recentFile.Document.Text.Snapshot,
                    recentFile.Group.SelectionsOf(recentFile.Document).Primary.Caret) : null;
            return model is null ? null : $"{model.ProviderName} · {model.Configuration.Mode} · {model.Configuration.Platform} · {model.Configuration.Architecture}\n"
                + (target is null ? "" : $"Analysis target {target}\n")
                + (provider is { } module ? $"Module {module.Name} · target {module.Unit.Context.Target}\n" : "")
                + $"Evaluated targets: {string.Join(", ", model.Targets.Take(24).Select(item => item.Name))}"
                + (model.Targets.Count > 24 ? " [truncated]" : "");
        }
        if (source is not { } selectedSource)
        {
            return null;
        }
        (EditorGroup group, OpenDocument document) = selectedSource;
        TextSnapshot snapshot = document.Text.Snapshot;
        if (kind == "Current File Problems")
        {
            string path = Path.GetRelativePath(root, document.Path);
            Marker[] problems = [.. document.Markers.Where(marker => marker.Kind is MarkerKind.Error or MarkerKind.Warning or MarkerKind.Info).Take(21)];
            return problems.Length == 0 ? null
                : string.Join('\n', problems.Take(20).Select(marker => $"{path}:{snapshot.GetLineFromOffset(Math.Clamp(marker.Range.Start, 0, snapshot.Length)) + 1} "
                    + $"{marker.Kind} {Clip(marker.Message.Replace(root, ".", StringComparison.OrdinalIgnoreCase), 350)}"))
                + (problems.Length > 20 ? "\n[More problems omitted]" : "");
        }
        if (kind != "Editor Selection")
        {
            return null;
        }
        Selection selected = group.SelectionsOf(document).Primary;
        int begin = Math.Clamp(Math.Min(selected.Anchor, selected.Caret), 0, snapshot.Length);
        int end = Math.Clamp(Math.Max(selected.Anchor, selected.Caret), 0, snapshot.Length);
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
