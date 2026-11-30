# Agent Workspace

Pitstop uses the installed Codex CLI's App Server for agent conversations. **Agent Workspace** is a dockable tool window in the **Git** menu. Worktree management is available independently.

## Connect and run tasks

1. In **Settings → AI Agents**, select the installed Codex executable or leave discovery on PATH. Select **Check Codex** to check the version, account state and available models. Sign in with the installed provider's `codex login` command if required.
2. Open a trusted project and choose **New Task**. Set a title and instructions, then choose the current workspace, an existing linked worktree or a new one. Review the model, editing permission and **Connect this task to Pitstop MCP** option.
3. Open and trust the assigned worktree. Press **Start Session**, then **Send** to submit the draft. Open another trusted worktree and create a second task to run two conversations in parallel. The concurrency setting defaults to two. Each worktree accepts one active session.
4. Review the contents of any approval request and approve it once or decline it. Use **Interrupt** to stop the current turn. Use **Stop Session** to disconnect, and **Resume Session** to reopen a recorded Codex thread. Closing or switching the workspace, revoking trust or losing the provider connection ends the live session.
5. Archive a task from its toolbar after review. The branch and checkout stay available. Restore the task from the archived list to resume it.

Select code and choose **Ask Agent About This Code** from the editor or Navigate menu to add a draft containing a relative range, saved or unsaved state, editor version, target and bounded excerpt. Use **Attach Context** to preview an editor selection, the evaluated native context or the current file's problems from the task's worktree. Review the draft before sending it. The task can separately request compiler-backed module data, navigation, diagnostics, performance evidence and code-inspection results through its scoped MCP server.

## Review and integrate

Select **Review Changes** in a task with its worktree open. The review shows live Git working-tree changes and changes committed since the task's starting revision. Open a file in the existing Diff Viewer. Select a changed file and record feedback at a line, then copy the feedback into the prompt to request a correction. Feedback records a content fingerprint and is shown as stale after that file changes. Explicit **Build** verification records the observed IDE result with the revision and working-tree fingerprint. An old build result can become stale, and a build result describes only the evaluated target.

Use the existing Git stage, commit, log and branch commands to integrate an approved change. Task completion and archiving leave integration under user control. The prior task state stays available when an agent fails or disconnects.

## Commit messages

The **Commit** window has **Generate with AI** and **Random Commit Message** controls. AI generation constructs a bounded prompt from the current checked selection or Git index, including selected hunks. Binary, large and special entries can appear as summaries. Sensitive filenames and configured patterns are excluded. Review the exact draft payload, including any commit subjects used in history matching, before choosing **Send Context**. The session runs read-only in a temporary directory. Subject or body, language, style, model, history and exclusions are configured in **Settings → Commit Messages**.

The random control uses an independent plain-text GET and works without Codex. Both operations are cancelable, retain the previous message on failure, and produce editable text. A stale selection or changed text discards a late AI result. **Restore Previous** restores the pre-generation text. [What The Commit endpoint](https://whatthecommit.com/index.txt)

## Protocol and lifecycle

`IAgentProvider` and `IAgentSession` separate settings, task state and review from the Codex provider. The provider launches a child process with safe arguments. It initializes the versioned App Server JSON-RPC protocol over stdio, reads account and model metadata, checks the returned workspace, sandbox and approval policy, and correlates notifications and requests with its thread. It bounds pending requests, line length, transcript entries and retained history. It recognizes message deltas, structured plan and tool activity, commands and approval events where the installed provider emits them.

Pitstop records the task ID, repository common directory, worktree root, branch, starting revision, model, policy, timestamps, thread ID, review comments and verification in `agent-tasks.json` in the state root. Codex owns the conversation history and authentication. Pitstop does not copy provider credentials or persist a second full transcript. It uses the official resume request when a thread exists.

The optional MCP bridge is a separate, authenticated endpoint per task. The endpoint is bound to the exact window and `ProjectSession` generation. It is absent from external attach discovery. It checks trust and canonical path scope when a tool is called and checks again after existing IDE admission. Read-only tasks receive inspection tools. Editing-enabled tasks can also use allowed native execution tools under the existing IDE permission model. The bridge sends MCP messages to the same handlers the IDE already uses. It offers no workspace switching, Git commit or general editor mutation tools. The provider's own process tools remain subject to the selected Codex sandbox and approval policy.

Starting a conversation sends the prompt and context the provider needs to that provider. Review editor attachments and commit prompts before sending them. Provider-side transcript retention follows the provider's configuration. What The Commit receives only its independent HTTP request.

## Provider and platform boundaries

The first provider is Codex App Server. A Claude Code or ACP implementation would implement the same provider/session interfaces with its own protocol and capability negotiation. Those integrations are design boundaries for future work. Tool availability, authorization and native runtime behavior depend on the installed provider and toolchain. The Windows portable and installer packages use the ordinary native Pitstop payload and discover Codex on the user's machine.

[Codex App Server protocol](https://developers.openai.com/codex/app-server/) · [Git worktrees](git-worktrees.md) · [Native project system](native-project-system.md) · [Phase 12.25 verification](phase12.25-verification.md)
