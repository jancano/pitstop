# Pitstop repository guide

Pitstop is an open-source, modules-first C++ IDE. Trusted Xmake and CMake workspaces supply evaluated targets to Explorer and Build, Run and Debug, compilation contexts to clangd, and inputs to the P1689 module index. The foundation uses C# on .NET and Avalonia and retains Passenger's editor, workspace, debugger presentation and language-server infrastructure. Windows x64 is the native reference profile.

## Working in this repository

- Keep worktree discovery and mutation in `Pitstop.Vcs`. Bind an agent session and its MCP endpoint to the exact trusted workspace generation. Build commit-message context from the selected diff and keep generation separate from Git writes. [Git worktrees](docs/architecture/git-worktrees.md) · [Agent Workspace](docs/architecture/agent-workspace.md)

- Build `Pitstop.slnx`. Keep project and namespace migrations separate from functional changes. Use Pitstop for product UI, application metadata, help, registration and distribution.
- Keep product data under the Pitstop state root and use `PITSTOP_*` for product-owned environment overrides. Keep Pitstop's caches, logs, temporary files, sockets and registrations isolated from Passenger's.
- Keep application updates and release publishing disabled. CI can build, test and upload workflow artifacts. Deployment needs a separate Pitstop release design.
- Preserve the original MIT license and attribution in `THIRD_PARTY_NOTICES.md`. Use open-source dependencies and follow the repository's dependency and attribution conventions.
- Reuse existing editor, workspace, background work, process and settings mechanisms. Preserve the .NET build infrastructure and keep the legacy managed verification profile usable while isolating it from the desktop and native MCP defaults.
- Keep the Windows distribution on the native payload profile. Preserve the shared runtime, bundled native templates and third-party notices, and verify the installed and portable inventories when changing packaging.
- Keep provider-specific compilation ownership in the provider. Project templates use versioned manifests and produce an inspectable generation plan before writing. [Native project system](docs/architecture/native-project-system.md) · [Template authoring](docs/templates/authoring.md)
- Evaluate CMake through the File API on explicit configuration. Keep authoritative build files in CMake's ownership and validate commands before semantic replay. [CMake workspaces](docs/architecture/cmake-integration.md)
- Use Xmake for native package resolution and locking. Review project changes against the current saved scripts, and keep package operations behind the trusted workspace gate. [Xrepo package management](docs/architecture/xrepo-package-management.md)
- Keep P1689 dependencies distinct from Clang source evidence. Preserve compiler binding precedence and preview module edits against the current source and document versions. [Advanced module intelligence](docs/architecture/advanced-module-intelligence.md)
- Keep C++ performance findings tied to the active compiler context and document version. Distinguish Clang operations, library effects and measured behavior. [C++ Performance Insights](docs/architecture/cpp-performance-insights.md)
- Run C++ inspections against validated native compilation rows and keep compiler diagnostics separate from inspection settings. Apply fixes through reviewed, version-checked editor edits. [C++ Code Intelligence](docs/architecture/code-intelligence-foundation.md)
- Route native refactoring through the shared compiler-backed planner and recheck source and context before applying reviewed edits. [Advanced C++ code intelligence](docs/architecture/advanced-code-intelligence.md)
- Use the provider's evaluated launch plan and build gate for LLDB. Keep native debugger UI and MCP on the same current session, preserve attach ownership, and require explicit execution for expressions that may run debuggee code. [Native debugging](docs/architecture/native-debugging.md)
- Run `just build` and the relevant `just test <FILTER>` suites. Keep warnings as errors. For direct `dotnet` or IDE builds set `AVALONIA_TELEMETRY_OPTOUT=1`.

[CLAUDE.md](CLAUDE.md) describes subsystem conventions and test infrastructure. [Codebase consolidation](docs/architecture/codebase-consolidation.md) records the Windows package boundary, retained verification backends and upstream integration policy.
