# Phase 12.25 verification

Phase 12.25 verification is complete for the Windows x64 reference profile.

The supplied specification was `docs/Phase12.25.md`. The reference profile used for native verification is Windows x64, Git 2.45.1, Xmake 3.1.2, CMake 4.3.1 with Ninja 1.13.2, and LLVM-MinGW 23.1.6. Codex CLI 0.172.0 returned an authenticated ChatGPT account, five available models, and a thread with the requested workspace and read-only sandbox in the direct protocol probe. The public What The Commit text endpoint returned a valid plain-text response.

Locked restore and `just build` completed with zero warnings and errors. The unfiltered unit suite passed 700 tests and reported eight skips for platform, fixture or opt-in conditions.

The focused suite passed ten tests, including the native worktree workflows, desktop review and permission paths, and live Codex and What The Commit. The adjacent regression run passed twelve tests covering partial commits, CMake, Xrepo, module MCP and native debugging. Its remaining test expected the obsolete Xmake-specific trust wording. The corrected native MCP regression passed in the focused suite.

## Codex and commit generation

The authenticated integration test sent distinct synthetic prompts through two independent Codex sessions, resumed one recorded thread and generated a structured commit message in a temporary directory. In the actual CMake window, the Agent Workspace sent a prompt through Codex and displayed its completed call to the task-scoped `native_project` tool. A second worktree connected with a different Codex thread before the first session stopped. The text returned by the real What The Commit endpoint reached the editable Commit field, and Restore Previous restored the original text.

The local protocol fixture supplies explicit approval, plan, interrupt and malformed-response test cases. Its screenshots carry the fixture designation. The Git selection test verifies that the commit prompt includes staged changes or the chosen hunks, excludes sensitive files and preserves the original index. The test verifies draft editing separately from actual Git commit creation.

## Real native worktrees

`AgentNativeWorktreeTests` creates two actual linked worktrees per provider from the checked-in module examples. Both windows keep separate authoritative and semantic compilation databases. The test verifies independent build artifacts, different real executable output, indexed modules and separate clangd outlines. Two MCP SDK clients exercise the dedicated stdio bridges, enforce cross-worktree path rejection and distinguish read-only and editing-enabled task tool lists. The primary checkout remains untouched and trust revocation makes the bridge reject subsequent calls.

The first successful run captured these wall-clock measurements. Configuration includes opening both windows, preparing their MCP clients and evaluating both projects. Build and run includes both targets with their default parallel build jobs.

| Provider | Create two worktrees | Configure and connect | Build and run both |
|---|---:|---:|---:|
| CMake | 2.28 s | 23.94 s | 14.66 s |
| Xmake | 2.07 s | 42.57 s | 30.49 s |

These are cold fixture timings for this machine. They do not measure throughput under load or model inference.

The later worktree fixture overlapped an IDE build in one worktree with a separately approved MCP build in the other. The total build-and-run samples were 18.46 s for CMake and 19.16 s for Xmake. These are separate runs with their own fixture and machine conditions.

An independent stdio probe measured two active Codex App Server processes with concurrent synthetic turns. Initialization took 0.397 s and 0.719 s. The first streamed deltas arrived after 2.376 s and 3.411 s. Turns completed after 2.526 s and 3.544 s. The server processes had working sets of 123.28 and 123.55 MiB and used 1.141 and 1.047 CPU seconds since start. An already-running server answered a resume request in 0.024 s. A separate active turn reported interruption in 0.034 s. Codex rejected an interrupt sent immediately after acknowledging `turn/start` but before emitting `turn/started`. Pitstop waits for that event when the user interrupts a queued turn. These measurements include provider transport and inference where relevant. Pitstop's rendering latency and event-queue peaks were outside this probe.

A separate Git-only exercise created a linked checkout of 5,000 tracked files in 8.013 s, then edited 200 files. Median porcelain status took 0.738 s before edits and 0.122 s in the subsequent warm samples. The 44,710-byte diff took 0.641 s. These measurements describe this run and include Git and filesystem overhead.

The local protocol fixture delivered 430 command events and 327,680 characters of streamed command output. The session retained 400 entries and 32,768 characters of command output. In the final fixture run, interruption took 0.151 s, including the wait for the queued turn to become active. A separate headless UI sample took 0.089 s from observing a streamed delta in the session model to publishing it in the conversation view. The view coalesces updates into at most one scheduled render per panel. The transport caps in-flight requests at 32.

The CMake publication suite used 10, 100, 500 and 1,000 named modules. Figures are elapsed seconds from requesting configuration. The largest test completed with all 1,000 sets of Clang export evidence.

| Modules | Target contexts | P1689 snapshot | Complete export evidence |
|---|---:|---:|---:|
| 10 | 7.52 | 7.55 | 12.05 |
| 100 | 9.70 | 10.18 | 39.66 |
| 500 | 7.84 | 11.74 | 120.76 |
| 1,000 | 10.23 | 16.41 | 209.20 |

This publication suite measures CMake and the shared native semantic pipeline. The two-task Codex and MCP scenarios use the separate real module examples.

## Peak pending agent callbacks

`AgentEventQueueTests` measures the handoff from the agent sessions to the Avalonia dispatcher using Pitstop's existing named background-work tracking. The headless desktop test opens a conversation panel for each session, starts the protocol fixture's burst, and holds the dispatcher until all session notifications have arrived and each panel's refresh is pending. With the dispatcher held, callbacks accumulate until the measurement. Each turn produces 595 protocol notifications and two local send notifications.

| Concurrent tasks | Session notifications | Peak conversation refresh callbacks | Peak task-state callbacks | Peak total | After draining |
|---|---:|---:|---:|---:|---:|
| 1 | 597 | 1 | 1 | 2 | 0 |
| 2 | 1,194 | 2 | 2 | 4 | 0 |

Each panel displayed its final response after the dispatcher resumed. Three runs produced the same peaks and drained to zero. The counts cover work waiting in Pitstop's UI dispatcher. The stdio reader dispatches decoded protocol messages serially.

## Visual verification

The gallery contains 31 pairs of light and dark Avalonia renders. They cover agent settings, discovery, task creation and selection, worktrees, two live sessions, streaming, scoped MCP activity, approval, plans, review and its line-range comments, interruption, archiving, missing worktrees, provider failure, and the commit-message actions and their result states. The gallery labels captures from the local protocol fixture. The real CMake and Xmake runs and real provider discovery have separate captions.

## Reproduce

Run locked restore and the full `Pitstop.slnx` build before testing. Run `AgentWorktreeTests`, `AgentProtocolTests` and `AgentNativeWorktreeTests` from `tests/Pitstop.Tests/Pitstop.Tests.csproj`. Set `PITSTOP_TEST_LLVM_MINGW` to the reference toolchain root and `PITSTOP_XMAKE` to Xmake. Set `PITSTOP_VERIFY_CODEX` to an authenticated installed Codex executable to opt into sending the synthetic protocol test prompts. Set `PITSTOP_VERIFY_WHATTHECOMMIT=1` to exercise the network-backed Random control. The deterministic provider test uses a local Python JSON-RPC fixture. `PITSTOP_TEST_AGENT_TIMINGS` records worktree measurements and `PITSTOP_TEST_MODULE_SEMANTIC_SHOTS` captures the light and dark screenshots.

Run `just test FullyQualifiedName~AgentEventQueueTests 1` to repeat the queue measurement with the Python fixture. Set `PITSTOP_TEST_AGENT_TIMINGS` to save the one- and two-task readings as JSON.

## Windows distribution

`just package-win win-x64` built the local portable ZIP and Velopack installer for `0.3.0-alpha.1225`. The unzipped application started with portable state isolation. The installer registered a Start menu entry and opened the CMake fixture. An MCP client connected to the installed copy, built and ran the executable, inspected an exported module API and clang-tidy and performance findings, and paused and finished an LLDB session. The installed application exited cleanly and the isolated uninstall removed its registration and binary. The existing user's settings hash matched before and after the test. The artifacts are unsigned.

## Readiness boundaries

- Claude Code can run isolated conversations and draft commit messages. Fixture protocol tests cover both paths. Claude workspace editing, MCP and tool approvals and full ACP integration remain outside this support. The earlier real authenticated provider evidence above is for Codex.
- The task review makes observed IDE build results distinguishable from commands and claims in the provider transcript. Native build evidence covers the evaluated target. Local line and range comments track their file content and can become outdated. The comment editor and list live in task review. The Diff Viewer opens separately.
- Project scripts with explicitly shared external output directories can defeat ordinary worktree build isolation. The fixture verification uses independently configured per-worktree outputs.
- Package verification is scoped to the Windows native distribution. Platform behavior on Linux and macOS remains unverified.

[Agent Workspace guide](agent-workspace.md) · [Git worktrees](git-worktrees.md)
