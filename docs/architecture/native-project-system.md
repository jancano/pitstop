# Native project system

`Pitstop.ProjectSystem` defines the evaluated workspace boundary used by clangd and module scanning. The workspace exposes provider identity, configuration, source and header membership, target dependencies, compiler languages, output paths and the two compilation databases. Providers resolve ambiguous command ownership. Xmake implements the contract on its immutable workspace snapshot, so callers can still use snapshot identity to reject obsolete results.

Xmake owns its `.objs` and `.gens` output conventions and its authoritative export. Clangd reads the source-oriented database and selects one target for a shared source. Module scanning reads both databases and preserves provider and configuration identity in its compilation contexts. The exported Xmake target models still carry package, script and toolchain details. Xmake workspace discovery, evaluation, edit previews and build and run currently remain in the existing Xmake integration.

The workspace also exposes installed package bindings. A binding includes its evaluated target and installation directory, and it can include reported package module sources. The module scanner joins that evidence with compiler providers for the same target. Xmake-specific catalog queries, dependency resolution and reviewed Lua edits stay in the Xmake provider. [Native package management](xrepo-package-management.md)

## Verification

Locked restore and the complete solution build passed with zero warnings and errors. The focused module suite recorded five passes and skipped its opt-in scale benchmark. A synthetic provider resolved target ownership from its own output layout. Four focused headless checks passed, covering deterministic command selection, module navigation and saved-interface refresh with clangd, and real module scanning across Xmake configurations. These are focused checks for this boundary change.

## Future CMake provider

Code Analysis uses the same `INativeWorkspace` boundary for authoritative compilation rows and target ownership. The IDE session adapter currently binds it to evaluated Xmake workspaces. [C++ Code Intelligence](code-intelligence-foundation.md)

A CMake provider can use the File API codemodel for target identity, sources, dependencies, compile groups and artifacts. Presets can supply configuration and toolchain identity. A provider-owned mapping from compilation database commands to codemodel targets can resolve shared-source ownership. Once a supported generator emits usable commands, clangd and P1689 can consume those commands through the same boundary. CMake build operations, CTest discovery, external package integrations and project editing will need their own capabilities when concrete consumers exist. CMake evaluation and execution must go through workspace trust and the existing cancellation lifecycle.
