# Agent Workspace

Pitstop offers Codex App Server and Claude Code in **Git → Agent Workspace**. It starts as an editor tab in the default layout. A saved layout keeps its chosen view mode. Worktree management is available independently.

## Connect and run tasks

1. In **Settings → AI Agents**, select the default agent and point Pitstop to the installed executables or leave discovery on PATH. **Check Codex** reports its version, account state and available models. Sign in through the selected provider's CLI.
2. With a trusted project open, describe the task in the composer. For **This workspace**, **Send** or **Ctrl+Enter** creates a task using your selected agent and model and sends the first message. Pitstop uses the first nonempty prompt line for the session title, trimmed to 72 characters. Use **Configure…** to set a custom title, an existing or new worktree, a custom model name and, for Codex, the permission and optional MCP connection.
3. If you choose a new or existing worktree, confirm the task configuration, then open and trust that worktree. Your draft follows the task to its window. Each worktree accepts one active session. The concurrency setting defaults to two.
4. Open **Agent Sessions** from the IDE's left sidebar or the **Git** menu. Filter the current repository's sessions by title, branch or agent. Click a session or press Enter on the selected row to open the conversation in the editor. **New session** opens a fresh draft. Closing the sessions panel leaves the conversation open. Use **Interrupt** to stop the current turn and the session menu to **Disconnect**, **Resume Session**, **Archive** or **Restore Task**. Review any provider approval before allowing it once or denying it. Closing or switching the workspace, revoking trust or losing the provider connection ends the live session.

The composer keeps **Attach Context**, **Agent**, **Model**, **Reasoning effort** and **Send** with the draft. Opening Codex's model picker queries the installed App Server. Effort values follow the chosen model's catalog. Select a model and effort before the next message. Changing providers in an existing session opens a new conversation after confirmation. The previous session remains available to resume.

Select code and choose **Ask Agent About This Code** from the editor or Navigate menu to add context containing a relative range, saved or unsaved state, editor version, target and bounded excerpt. Use **Attach Context** to preview editor selection, the evaluated native context or the current file's problems from the task's worktree. Each attachment can be removed from the composer before sending. Drafts and attachments stay in memory while switching sessions. The task can separately request compiler-backed module data, navigation, diagnostics, performance evidence and code-inspection results through its scoped MCP server.

## Review and integrate

Select **Review Changes** in a task with its worktree open. The review page shows Git working-tree changes and changes committed since the task's starting revision. Double-click a file or press Enter to open its diff. Return to the Agent Workspace tab to keep reviewing from the same selection. Select a changed file to record feedback at a line and add that feedback to the composer when ready. Feedback records a content fingerprint and is shown as stale after that file changes. **Build for Verification** records the observed IDE result with the revision and working-tree fingerprint for the evaluated target.

Use the existing Git stage, commit, log and branch commands to integrate an approved change. Task completion and archiving leave integration under user control. The prior task state stays available when an agent fails or disconnects.

## Commit messages

The **Commit** window has two buttons above the message field. The wand drafts a message with the default provider in **Settings → AI Agents**, and the shuffle button requests a random message. Codex and Claude Code implement the same generation capability. Both run in a temporary directory with workspace tools disabled. Review the exact outgoing prompt, including any commit subjects used for history matching, before choosing **Send Context**. Subject or body, language, style, model override, history and exclusions are configured in **Settings → Commit Messages**.

For a regular commit the prompt describes the checked changes or the Git index. With **Amend** it describes the replacement commit against its first parent, or the empty tree for an initial commit. It includes retained changes from the previous commit and applies checked files and hunks or the index on top. A message-only amend uses the committed tree. The preview reads checked working files as stored on disk and does not run Git clean filters. Binary, large and special entries can appear as summaries. Sensitive filename patterns apply to retained changes and known rename pairs as well.

The random control uses an independent plain-text GET. Both operations are cancelable, retain the previous message on failure, and produce editable text. A stale selection or changed text discards a late AI result. **Restore Previous** restores the pre-generation text. [What The Commit endpoint](https://whatthecommit.com/index.txt)

Use **Ctrl+F** in the **Commit** panel to find changes by name or path, including a rename's old path. The count shows how many files are visible and how many are included or staged across the whole repository. Press Down from the filter to enter the results, Space to toggle inclusion, Enter to view a diff and Escape in the filter to clear it. If a commit is unavailable, the reason appears beside the commit buttons.

## Protocol and lifecycle

A scoped task can request `cpp_refactoring_plan` to see the compiler-validated edits a native refactoring would make in its worktree. Review and apply the operation in the editor. [Advanced C++ code intelligence](advanced-code-intelligence.md)

`IAgentProvider` and `IAgentSession` separate settings, task state and review from the Codex provider. The provider launches a child process with safe arguments. It initializes the versioned App Server JSON-RPC protocol over stdio, reads account and model metadata, checks the returned workspace, sandbox and approval policy, and correlates notifications and requests with its thread. It bounds pending requests, line length, transcript entries and retained history. It recognizes message deltas, structured plan and tool activity, commands and approval events where the installed provider emits them.

Pitstop records the task ID, repository common directory, worktree root, branch, starting revision, provider, model, effort, policy, timestamps, thread ID, review comments and verification in `agent-tasks.json` in the state root. The provider owns conversation history and authentication. Pitstop leaves credentials and the durable transcript in the provider and uses its resume operation when a conversation ID exists.

The optional MCP bridge is a separate, authenticated endpoint per task. The endpoint is bound to the exact window and `ProjectSession` generation. It is absent from external attach discovery. It checks trust and canonical path scope when a tool is called and checks again after existing IDE admission. Read-only tasks receive inspection tools. Editing-enabled tasks can also use allowed native execution tools under the existing IDE permission model. The bridge sends MCP messages to the same handlers the IDE already uses. It offers no workspace switching, Git commit or general editor mutation tools. The provider's own process tools remain subject to the selected Codex sandbox and approval policy.

Starting a conversation sends the prompt and context the provider needs to that provider. Review editor attachments and commit prompts before sending them. Provider-side transcript retention follows the provider's configuration. What The Commit receives only its independent HTTP request.

## Provider and platform boundaries

Codex App Server supports the workspace sandbox, approval requests, streaming and the optional scoped MCP bridge. Claude Code runs a bounded JSON turn in an isolated Pitstop state folder. The Claude session uses the user’s message and explicit attachments. Built-in tools and MCP are disabled, and Claude’s workspace editing and approval controls are unavailable. Pitstop uses Claude’s provider session ID to continue the conversation. Model aliases and available effort depend on the installed CLI and account. The Windows portable and installer packages discover installed providers.

[Codex App Server protocol](https://developers.openai.com/codex/app-server/) · [Claude Code CLI reference](https://code.claude.com/docs/en/cli-reference) · [Git worktrees](git-worktrees.md) · [Native project system](native-project-system.md) · [Phase 12.25 verification](phase12.25-verification.md)
