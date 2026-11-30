# Native project system

`Pitstop.ProjectSystem` defines the evaluated workspace boundary used by clangd and module scanning. The workspace exposes provider identity, configuration, source and header membership, target dependencies, compiler languages, output paths and the two compilation databases. Providers resolve ambiguous command ownership. Xmake implements the contract on its immutable workspace snapshot, so callers can still use snapshot identity to reject obsolete results.

Xmake owns its `.objs` and `.gens` output conventions and its authoritative export. Clangd reads the source-oriented database and selects one target for a shared source. Module scanning reads both databases and preserves provider and configuration identity in its compilation contexts. The exported Xmake target models still carry package, script and toolchain details. Xmake workspace discovery, evaluation, edit previews and build and run currently remain in the existing Xmake integration.

The workspace also exposes installed package bindings. A binding includes its evaluated target and installation directory, and it can include reported package module sources. The module scanner joins that evidence with compiler providers for the same target. Xmake-specific catalog queries, dependency resolution and reviewed Lua edits stay in the Xmake provider. [Native package management](xrepo-package-management.md)

## Verification

Opening linked Git worktrees creates separate project sessions. Use a distinct CMake binary directory for each worktree and keep custom Xmake output locations separate. Task MCP reads and runs through the assigned project's existing provider and trust boundary. [Git worktree isolation](git-worktrees.md#keep-native-builds-separate) · [Task MCP binding](agent-workspace.md#protocol-and-lifecycle)

Locked restore and the complete solution build passed with zero warnings and errors. The focused module suite recorded five passes and skipped its opt-in scale benchmark. A synthetic provider resolved target ownership from its own output layout. Four focused headless checks passed, covering deterministic command selection, module navigation and saved-interface refresh with clangd, and real module scanning across Xmake configurations. These are focused checks for this boundary change.

## CMake provider

Code Analysis uses the same `INativeWorkspace` boundary for evaluated compilation rows and target ownership. The IDE selects an active Xmake or CMake session for its shared native consumers. [C++ Code Intelligence](code-intelligence-foundation.md)

`Pitstop.CMake` consumes File API codemodel, cache, toolchains and input replies for the selected Ninja tree. It resolves shared-source ownership from evaluated source membership and the per-target object path. The shared interface distinguishes the authoritative compilation database, an optional provider-evaluated view of compiler bindings, and the semantic database. An external analysis directory requires a verified provider build tree. [CMake workspaces](cmake-integration.md)
