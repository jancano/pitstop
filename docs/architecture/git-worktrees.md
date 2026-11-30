# Git worktrees

Open **Git → Worktrees** from a trusted Git repository. The manager works with Git alone and shows the primary checkout, linked worktrees, external worktrees, detached heads, locks and missing paths. Select a worktree to see its current status and open it in a separate Pitstop window. Each window has its own editors, terminal, native project and debugger.

## Create a worktree

1. Select **New Worktree**.
2. Select a starting branch, tag or commit. Use a new branch name to keep your changes together, choose an unused existing branch, or leave the new branch blank for a detached checkout.
3. Review the destination. Pitstop suggests a directory under its state root, grouped by the shared Git directory. **Settings → AI Agents** also controls the suggested storage for manually created worktrees.
4. Create and open the worktree. Review its project scripts before granting trust and configure its own native build directory.

The new checkout starts at a committed revision. Staged edits, working files, ignored files and unsaved buffers in the current window stay there. Worktrees share Git refs and objects. Each checkout owns its own HEAD and index. Git continues to enforce branch occupancy across worktrees.

## Keep native builds separate

Give each CMake worktree its own binary directory or use a preset that derives it from the source directory. CMake configuration checks cache ownership. Xmake's normal per-project configuration and build directories follow the worktree. Task MCP Build, Run and Debug require evaluated Xmake outputs to stay inside the worktree. Keep custom paths in trusted project scripts unique across checkouts.

Pitstop opens each worktree as an independent project. Its native provider owns the real compilation database and module artifacts. The IDE derives semantic contexts in its own state directories. Selecting a window leaves the other window's selected target and compilation context intact.

## Remove or repair

1. Stop sessions using the worktree, then close its Pitstop windows, builds, debug sessions and terminals.
2. Open **Git → Worktrees** from another checkout. Select the linked worktree and inspect its Git status.
3. Select **Remove** and confirm. Pitstop checks trust, the current list, locks, open windows and active tasks, and Git status again at execution. It invokes Git's normal removal without force and retains the branch.
4. Use **Repair** if a linked checkout was moved manually. Choose the new location. Pitstop verifies that the `.git` link refers to this repository before invoking Git's repair command.

Lock a linked worktree to preserve its registration. Unlock it explicitly when it is available again. Integration and branch cleanup use the existing Git actions after review.

[Git worktree reference](https://git-scm.com/docs/git-worktree) · [Agent Workspace](agent-workspace.md)
