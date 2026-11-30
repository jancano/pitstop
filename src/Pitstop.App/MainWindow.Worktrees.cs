using Pitstop.App.Vcs;
using Pitstop.Core;

namespace Pitstop.App;

public partial class MainWindow
{
    private void AddGitWorktrees()
    {
        actions!.Add(new IdeAction(AppActions.GitWorktrees, "Worktrees…", "Git", _ => ShowGitWorktrees())
        {
            WhyNot = context => context.ByAgent ? Refusals.AsksThePerson : !session.Trusted ? Refusals.Untrusted
                : session.Vcs.Repository is null ? session.Vcs.NoRepository : null,
            Menus = [new MenuPlace("Git", 0, 5)],
        });
    }

    private void ShowGitWorktrees()
    {
        if (session.Trusted && session.Vcs.Repository is { } repository)
        {
            WorktreeDialog dialog = new(repository, StateFolder, Settings.Agents.WorktreeStorage, OpenWorktree, WorktreeRemovalRefusal);
            IdeErrors.Observe(dialog.ShowDialog(this));
        }
    }

    private void OpenWorktree(string path)
    {
        if (Directory.Exists(path))
        {
            PitstopApp.OpenProject(path, OpenTarget.NewWindow, this);
        }
    }

    private static string? WorktreeRemovalRefusal(string path) => Pitstop.App.Agents.AgentTasks.UsesWorktree(path)
        ? "Stop the worktree's active agent before removing it."
        : PitstopApp.Windows.Any(window => window.FolderHeld is { } folder && PathNames.Within(folder, path))
            ? "Close the worktree window, including its editors, terminal and native processes, before removing it." : null;
}
