# Pitstop — Phase 10: Xrepo Package Manager

## 1. Context and mission

Pitstop is an independent, open-source, modules-first C and C++ IDE derived from Passenger.

Previous milestones established:

- Independent application identity and distribution.
- Native-first project creation.
- Declarative project templates.
- Extensible language-standard catalog.
- Provider-neutral native project-system architecture.
- First-class Xmake integration.
- clangd language intelligence.
- P1689 module indexing.
- Module Explorer.
- Module dependency visualization.
- Contextual import completion.
- Native Build and Run.
- Compiler and linker diagnostics.
- Native run configurations.
- Integrated LLDB debugging.
- Advanced native debugging.
- MCP integration.
- Consolidated Pitstop project and namespace identity.
- Preserved general-purpose IDE infrastructure.

Phase 9.5 must be completed and its changes integrated before starting this implementation.

Read the actual Phase 9 and Phase 9.5 reports rather than assuming that every proposed debugging capability was implemented.

The next major milestone is a professional native dependency-management experience powered by Xmake and Xrepo.

The objective is to provide a package-management experience comparable in usability and integration to NuGet in Rider or Visual Studio and Cargo in the Rust ecosystem.

Pitstop must not become merely a graphical wrapper around xrepo install.

Package management must be integrated with evaluated native projects, targets, configurations, compilation contexts, language intelligence and C++ module intelligence.

Pitstop remains implemented in C#, .NET and Avalonia.

---

## 2. Establish the actual baseline

Before making changes, read:

- AGENTS.md.
- CLAUDE.md.
- Existing native project-system architecture.
- Existing Xmake workspace architecture.
- Existing template-engine architecture.
- Existing C++ language-intelligence architecture.
- Existing Module Intelligence architecture.
- Existing Build and Run architecture.
- Phase 7.5 codebase consolidation report.
- Phase 8, Phase 9 and Phase 9.5 reports.
- Current package-manager presentation infrastructure.
- Current native workspace and target models.

Inspect the actual working tree.

Preserve existing user changes.

Determine:

- Which inherited package-management controls remain reusable.
- Whether a Pitstop.Packages project already exists.
- Which package information is already represented in Xmake snapshots.
- How declared package dependencies are currently displayed.
- How target configurations are represented.
- How native project changes are previewed and applied.
- How compilation databases are generated.
- How module providers are resolved.
- How process ownership, workspace trust and cancellation operate.

Establish the current build and regression baseline.

Do not reintroduce NuGet user-project services merely to recover reusable presentation code.

---

## 3. Product objectives

A user must be able to:

1. Open or create an Xmake project.
2. Open the Package Manager.
3. Search available packages.
4. Inspect package metadata.
5. Choose a version or version constraint.
6. Configure supported package options.
7. Select the targets that should consume the dependency.
8. Preview the proposed project changes.
9. Confirm installation.
10. Observe actual dependency resolution and installation progress.
11. Inspect direct and transitive dependencies.
12. Use the installed library from C or C++ code.
13. Obtain updated clangd completion and diagnostics.
14. Discover exported C++ modules where supported.
15. Update or remove dependencies safely.

All of this must happen inside Pitstop.

The project must remain an ordinary portable Xmake project that can be built outside Pitstop.

---

## 4. Reference profile and initial tool validation

The previously validated native development profile is:

- Windows x64.
- Xmake/Xrepo 3.1.2.
- LLVM-MinGW 23.1.6.
- libc++.
- C++23 and C++26.

Inspect actual installed tool versions.

Do not assume the reference profile remains unchanged after previous milestones.

Before implementing the complete package-manager UI, establish reproducible package-management probes.

Investigate and verify actual behavior of:

- xrepo search.
- xrepo info.
- xrepo info --depgraph --format=json.
- xrepo list.
- xrepo install.
- xrepo fetch.
- xrepo env.
- xrepo list-repo.
- xrepo add-repo.
- xrepo rm-repo.
- xmake require.
- xmake require --search.
- xmake require --info.
- xmake require --list.
- xmake require --depgraph --format=json.
- xmake require --upgrade.
- xmake repo.
- Relevant evaluated Xmake Lua APIs.

These commands are investigation candidates.

Verify exact argument syntax and behavior on the installed version before adopting them.

Do not assume that every command provides machine-readable output.

Capture representative outputs and document their schemas.

Prefer structured JSON and verified evaluated APIs.

Use conservative, tested output parsing only when no suitable structured interface exists.

Do not invent metadata fields or package capabilities.

---

## 5. Package-management architecture

Introduce or consolidate a focused provider-neutral package-management layer.

Potential project structure:

```
src/
├── Pitstop.Packages/
├── Pitstop.Xrepo/
├── Pitstop.ProjectSystem/
├── Pitstop.Xmake/
├── Pitstop.Cpp/
├── Pitstop.Modules/
└── Pitstop.App/
```

This structure is illustrative.

Reuse existing projects where their responsibilities already match.

Do not create empty assemblies or speculative plugin infrastructure.

### Package-management contracts

Define appropriate abstractions for:

- Package identity.
- Package source.
- Package catalog.
- Package metadata.
- Available versions.
- Version constraints.
- Package configuration.
- Declared dependencies.
- Resolved dependencies.
- Installed package instances.
- Target package bindings.
- Package operations.
- Package operation progress.
- Package operation results.
- Package dependency graphs.
- Package provider capabilities.

Use immutable snapshots where appropriate.

Keep provider-specific implementation details inside their corresponding providers.

Do not reduce Xrepo functionality to a lowest-common-denominator package-management model.

### Provider-neutral design

Xrepo is the initial and preferred package provider.

Preserve architectural compatibility with future providers such as:

- Conan.
- vcpkg.
- Other native package systems.

Do not implement these providers during Phase 10.

Future CMake integration must be able to use the package-management presentation and generic operation infrastructure without requiring a complete redesign.

### Reuse existing infrastructure

Reuse:

- Pitstop.ProjectSystem.
- Pitstop.Xmake.
- Workspace lifecycle.
- Child-process management.
- Background work.
- Workspace trust.
- Cancellation.
- Existing project-change previews.
- Existing package-management presentation.
- Existing graph visualization.
- Problems and diagnostics.
- Settings.
- MCP.

Do not introduce a second workspace model.

---

## 6. Xrepo discovery

Integrate Xrepo discovery with existing native toolchain discovery.

Investigate:

- Xrepo installed alongside Xmake.
- PATH discovery.
- Existing Xmake installation settings.
- Explicit executable configuration.
- Windows command-shim behavior.
- Tool version compatibility.

Support an explicit override if justified, for example:

`PITSTOP_XREPO`

Preserve the discovery precedence used by existing native tools.

Validate the actual executable or command shim.

Handle:

- Missing Xrepo.
- Missing Xmake.
- Incompatible versions.
- Invalid executable paths.
- Unsupported command behavior.
- Missing runtime dependencies.

Do not automatically download or install tools.

Provide actionable missing-tool diagnostics.

---

## 7. Package identity and configuration

Native packages must not be identified solely by their name and version.

Represent available identity information such as:

- Provider.
- Repository.
- Package name.
- Alias.
- Requested version constraint.
- Resolved version.
- Branch or commit where applicable.
- Target platform.
- Architecture.
- Compiler toolchain.
- Build mode.
- Static or shared configuration.
- Runtime configuration.
- Package-specific options.
- Installation identity.
- Repository revision.
- Package hash or equivalent identity where available.

Use evidence supplied by Xmake and Xrepo.

Do not fabricate an ABI compatibility guarantee.

Different package instances may have the same name and version while remaining incompatible or independently installed.

Distinguish:

1. Catalog package.
2. Project dependency declaration.
3. Resolved package.
4. Target binding.
5. Installed package instance.
6. Cached package artifact.

These are different concepts and must not be merged into one ambiguous status.

---

## 8. Package catalog and search

Implement a searchable package catalog.

Support:

- Package names.
- Descriptions.
- Categories where available.
- Tags where available.
- Repository identity.
- Available versions.
- Homepage.
- Source repository.
- License metadata.
- Supported platforms where available.
- Available package options.
- Dependency metadata.

Investigate the official Xmake package index and its actual machine-readable data availability.

Use it as a discovery source only when appropriate.

The locally configured repository and Xmake resolver remain authoritative for actual package availability and resolution.

Do not assume that an online catalog represents the exact local repository revision.

Support:

- Incremental search.
- Search cancellation.
- Result pagination or virtualization.
- Cached metadata.
- Offline browsing where cached information exists.
- Explicit refresh.
- Clear stale-data indicators.
- Missing-repository and network diagnostics.

Do not fetch every package's detailed metadata merely to populate the initial search list.

Do not execute arbitrary remote recipe code simply because the user types a search query.

Separate metadata browsing from operations that evaluate package recipes.

---

## 9. Package sources and repository management

Provide a Package Sources settings page or integrated manager.

Support verified workflows for:

- Official Xmake repositories.
- Configured global repositories.
- Project-local repositories.
- Private repositories.
- Local filesystem repositories.

Display:

- Repository name.
- Repository URL or local path.
- Scope.
- Enabled or available state.
- Branch where known.
- Revision where known.
- Refresh status.
- Last successful refresh where recorded.
- Relevant errors.

Distinguish project-scoped repository configuration from globally configured Xrepo repositories.

Allow:

- Adding a repository.
- Removing a repository.
- Refreshing a repository.
- Inspecting repository information.

Use the actual verified repository-management interfaces.

Do not silently modify global package sources as a side effect of opening a project.

Do not silently remove project repository declarations.

For project-level Lua changes, use the same explicit change-preview mechanism as native project editing.

Preserve repository authentication through existing secure mechanisms.

Do not store credentials in plaintext settings.

Do not expose credentials or private repository URLs unnecessarily in logs or MCP responses.

Repository installation and recipe evaluation must respect explicit user intent and workspace trust.

---

## 10. Package details

Implement a package-details view comparable in quality to modern package managers.

Display where verified and available:

- Name.
- Description.
- Package source.
- Version choices.
- Version constraints.
- Homepage.
- License.
- Available configurations.
- Supported platforms.
- Direct dependencies.
- Transitive dependencies.
- Installed variants.
- Current project usage.
- Current target usage.
- Header and library information.
- Available module information.
- Relevant package warnings.

Do not fabricate:

- Download counts.
- Popularity.
- Package quality scores.
- Platform compatibility.
- License information.
- Vulnerability status.
- Module support.

If information is unavailable, represent it as unavailable.

Distinguish actual verified compatibility from recipe-declared platform support.

---

## 11. Version selection

Provide a version selector using appropriate UI controls.

Support Xmake's verified version-selection semantics, including where supported:

- Latest available version.
- Exact version.
- Version range.
- Wildcards.
- Semantic version constraints.
- Branch references.
- Commit references.
- Repository-qualified package references.

Do not implement an independent package resolver.

Use Xmake to validate and resolve version constraints.

Display separately:

- Requested constraint.
- Resolved version.
- Locked version.
- Available update.

Do not equate the newest repository version with a compatible update.

Preserve existing user constraints.

Do not silently relax a project's version constraint to install a newer version.

Do not silently replace a branch or commit dependency with a release version.

---

## 12. Dynamic package configuration

One of Xrepo's distinguishing capabilities is configurable native packages.

Use actual recipe metadata to generate appropriate configuration controls.

Support where verified:

- Boolean configuration options.
- Enumerated choices.
- Integer values.
- String values.
- Default values.
- Required values.
- Configuration descriptions.
- Static or shared library selection.
- Debug package variants.
- Runtime options.
- Optional package features.
- System-library preferences.
- Package aliases.

Reuse the dynamic parameter-form infrastructure established for declarative project templates where appropriate.

Do not create a hard-coded configuration form for every package.

Do not hard-code Drogon, Boost, OpenSSL, Qt or other package-specific options.

Only display package configurations actually supported by the current recipe.

Use actual configuration keys, not labels guessed from documentation.

Distinguish:

- Recipe defaults.
- Explicit project overrides.
- Effective resolved configurations.
- Inherited configurations.

Preserve user configuration choices when updating package versions where compatible.

Report options that are no longer valid in a newly selected version.

Do not silently discard configuration values.

Do not disable package verification or integrity checks automatically.

---

## 13. Target-aware dependency management

Xmake distinguishes between global package declarations and target bindings.

Respect the difference between:

- add_requires.
- add_packages.
- add_requireconfs.
- Repository declarations.
- Evaluated package instances.

A package can be declared once and consumed by several targets.

A target can consume multiple packages.

An alias can represent a specific package declaration.

Support:

- Adding a package declaration.
- Binding a declared package to a target.
- Binding it to multiple targets.
- Unbinding it from one target.
- Updating a package declaration.
- Editing its configuration.
- Removing a declaration when explicitly requested.

Do not remove a global declaration merely because a package is removed from one target.

Other targets or project logic may still depend on it.

Preserve aliases.

Preserve conditional platform and configuration behavior.

Use the evaluated target model to identify target usage.

Do not infer target bindings solely by searching text in xmake.lua.

---

## 14. Safe project mutation

Xmake projects are executable Lua programs, not static dependency manifests.

This is a critical design constraint.

Do not parse arbitrary Lua scripts using regular expressions.

Do not assume that every dependency declaration is a simple literal call.

Projects may contain:

- Multiple xmake.lua files.
- Included scripts.
- Variables.
- Functions.
- Conditional declarations.
- Loops.
- Computed package names.
- Computed target names.
- Shared declarations.
- Platform-specific dependencies.
- Configuration-specific dependencies.
- Custom package recipes.

Reuse the existing native project-editing architecture.

### Change planning

Before modifying a project, construct a change plan identifying:

- Affected files.
- Existing document versions.
- Intended dependency declaration changes.
- Intended target binding changes.
- Relevant configuration changes.
- Potential conflicts.
- Known unsupported editing scenarios.

### Preview

Display an editable preview or diff.

Require explicit confirmation before applying project mutations.

When a safe automated edit is unavailable:

- Explain the limitation.
- Provide an appropriate editable Lua suggestion.
- Allow the user to apply it explicitly.
- Reevaluate the project after modification.

Do not rewrite the user's complete xmake.lua.

Preserve comments, formatting, ordering and unrelated code.

### Editor integration

Use the existing text-document and edit application infrastructure.

Preserve undo where practical.

Respect open unsaved buffers.

Do not overwrite a user edit that occurred after the change plan was generated.

Reject obsolete plans or regenerate them.

Where project evaluation requires saved files, make that requirement explicit.

Do not silently save unrelated documents.

### Failure handling

If installation or reevaluation fails after applying a project change:

- Display the actual failure.
- Preserve the relevant operation context.
- Offer retry.
- Offer an explicit reversal of the dependency edit where safe.
- Preserve unrelated user changes.

Do not automatically restore entire files from stale snapshots.

Do not claim complete rollback of package installations or caches when only project edits were reversed.

---

## 15. Install and restore workflows

Implement project-aware installation and restoration.

Distinguish:

- Declaring a dependency in the project.
- Resolving its version and configuration.
- Downloading its sources or artifacts.
- Building the package.
- Installing it into the appropriate cache.
- Linking it to a target through Xmake.

Use Xmake's verified package-resolution workflow.

Do not treat a successful global xrepo install as proof that a project consumes that package.

Preserve:

- Active platform.
- Architecture.
- Toolchain.
- Build configuration.
- Package options.
- Repository configuration.
- Existing dependency constraints.
- Lockfile policy.
- Package integrity verification.

Expose actual progress where available.

Report download, configuration, compilation and installation phases when supported by evidence.

If progress is indeterminate, use an indeterminate progress presentation.

Do not invent percentages.

Provide:

- Installation output.
- Cancellation.
- Retry.
- Operation duration.
- Exit status.
- Useful failure diagnostics.

Package builds may take substantial time.

Keep the IDE responsive.

Do not use arbitrary short timeouts for package compilation.

Serialize conflicting project operations appropriately.

Prevent package installation and workspace evaluation from corrupting shared state.

---

## 16. Installed packages and target usage

Implement an Installed view.

Distinguish:

- Declared dependencies.
- Resolved dependencies.
- Direct dependencies.
- Transitive dependencies.
- Installed packages.
- Missing packages.
- Optional dependencies that were not resolved.
- System-provided dependencies.
- Globally cached packages.
- Packages belonging to another configuration.

Display where available:

- Package name.
- Requested version.
- Resolved version.
- Repository.
- Configuration.
- Consuming targets.
- Installation location.
- Package kind.
- Dependency state.

Provide filters for:

- All project dependencies.
- Selected target.
- Direct dependencies.
- Transitive dependencies.
- Missing packages.
- Active configuration.
- Installed variants.

Do not report all globally installed Xrepo packages as dependencies of the current project.

Do not report a declared package as successfully installed without evidence.

---

## 17. Package update management

Implement an Updates view based on actual available metadata.

Distinguish:

- Newer available versions.
- Updates permitted by current constraints.
- Updates requiring a changed constraint.
- Locked versions.
- Repository changes.
- Configuration incompatibilities.
- Unknown update availability.

Support:

- Inspecting available updates.
- Updating an individual dependency where verified.
- Updating selected dependencies where supported.
- Reviewing changes to constraints.
- Reviewing changes to resolved versions.
- Reviewing affected targets.
- Refreshing the workspace after successful updates.

Investigate the actual behavior of xmake require --upgrade on the reference version.

Do not assume that every upgrade command can target a single package.

If a requested operation would update unrelated dependencies, clearly explain its scope before execution.

Do not silently perform a project-wide upgrade when the user selected one package.

Do not claim that an available update is compatible until resolved and validated appropriately.

Bulk updates must be explicit.

---

## 18. Dependency removal

Implement safe removal workflows.

Distinguish:

1. Unbinding a package from a target.
2. Removing a project dependency declaration.
3. Removing a package installation from a global cache.

These operations must not be conflated.

Removing a dependency from one target must preserve other target bindings.

Removing a project declaration must be explicit.

Identify potential shared or conditional usage before removal.

Do not automatically delete transitive package installations.

Do not automatically uninstall packages from the global cache merely because the current project no longer references them.

Provide a preview of the proposed project changes.

Reevaluate the workspace after removal.

Preserve Xmake's authority over dependency resolution.

---

## 19. Lockfile integration

Support Xmake dependency-lock functionality.

Investigate and validate:

- package.requires_lock policy.
- xmake-requires.lock generation.
- Lockfile updates.
- Platform-specific resolution.
- Repository revisions.
- Package configuration identities.
- Dependency upgrades.
- Restore behavior.

Display lockfile status.

Allow users to:

- Inspect whether dependency locking is enabled.
- Review available locked dependency information.
- Enable locking through an explicit project change.
- Restore according to the configured policy.
- Inspect changes after dependency operations.

Do not implement an independent Pitstop lockfile.

Do not rewrite Xmake's lockfile manually.

Treat Xmake as the authoritative owner of lockfile generation and interpretation.

Do not delete the lockfile automatically to resolve package conflicts.

Do not silently disable dependency locking.

Preserve project reproducibility wherever supported by Xmake.

---

## 20. Package dependency graph

Implement an interactive dependency graph based on actual evaluated package relationships.

Reuse the existing module-graph visualization infrastructure where practical.

Keep package and module graphs logically distinct.

Support:

- Root packages.
- Direct dependencies.
- Transitive dependencies.
- Reverse dependencies.
- Target filtering.
- Configuration filtering.
- Repository filtering.
- Dependency search.
- Node selection.
- Navigation to package details.
- Potential dependency impact.
- Zoom and pan.
- Large-graph handling.

Where available, show:

- Resolved versions.
- Requested constraints.
- Package variants.
- Package configurations.
- Dependency origins.
- Optional dependencies.
- Unresolved dependencies.
- Conflicts.

A catalog package dependency graph is not necessarily identical to the graph resolved for the user's actual project.

Clearly distinguish these views.

Do not collapse incompatible package variants into one node solely because their names match.

Use actual resolved graph identities wherever available.

Do not fabricate dependency edges.

Do not claim a package can be removed safely merely because a displayed graph lacks an incoming edge.

---

## 21. Project Explorer integration

Extend the existing native Project Explorer.

Display appropriate dependency nodes under:

- Workspace root.
- Native targets.
- Package groups.

Show where available:

- Declared packages.
- Resolved packages.
- Direct dependencies.
- Transitive dependencies.
- Package version.
- Package alias.
- Installation status.
- Target bindings.

Provide appropriate contextual actions:

- Open Package Manager.
- View Package Details.
- View Dependency Graph.
- Add Package.
- Change Version.
- Edit Configuration.
- Remove from Target.
- Navigate to Package Source where available.
- Inspect Package Files where supported.

Use existing virtualized tree infrastructure.

Do not duplicate package state in the Explorer.

Both Explorer and Package Manager must consume the same underlying package snapshot.

---

## 22. Integration with clangd

A package installation is not complete from the IDE's perspective until the language context reflects the evaluated project.

After confirmed project changes and successful resolution:

- Reevaluate Xmake.
- Refresh target membership.
- Refresh package metadata.
- Refresh authoritative compilation commands.
- Refresh the derived semantic compilation database.
- Update clangd's active configuration.
- Update relevant editor diagnostics.

Reuse existing workspace lifecycle and invalidation mechanisms.

Do not append guessed include directories or library paths manually.

Do not overwrite user-owned compilation databases.

Do not restart clangd indiscriminately after every package query.

Restart or refresh only when justified by actual compilation-context changes and the existing semantic recovery policy.

Preserve open documents and unsaved buffers.

Verify that previously unresolved package symbols become available after successful installation and semantic refresh.

---

## 23. Package-aware C++ module intelligence

Modules-first remains Pitstop's defining product philosophy.

Investigate real Xmake package workflows involving:

- Named module interfaces.
- Module-only libraries.
- Packages containing both headers and modules.
- Packages containing compiled native libraries and module interfaces.
- Module dependencies between packages.
- Package-provided module sources.
- Configuration-specific module availability.

Use actual package and compilation metadata.

Where verified, expose:

- Package-provided module names.
- Module providers.
- Owning package.
- Repository and version.
- Source location.
- Consuming targets.
- Active compilation context.
- External module dependency relationships.

Integrate confirmed package-provided modules into:

- Module Explorer.
- Module Dependency Graph.
- Contextual import completion.
- Go to Module.
- Module navigation.
- Package details.

Preserve visibility constraints.

Do not suggest a module that is not importable in the active context.

Do not infer module names from package names.

Do not classify a package as module-only from file extensions alone.

Do not infer exported symbols from dependency-scanning metadata.

Use clangd and existing module intelligence for verified semantic information.

Preserve uncertainty when package ownership or module visibility cannot be confirmed.

### Package module fixture

Create a reproducible local Xmake package repository containing a real named-module package.

Consume the package from a separate Xmake workspace.

Verify:

- Package declaration.
- Installation and resolution.
- Target binding.
- Compilation.
- Cross-package module import.
- Module discovery.
- Module navigation.
- Contextual import completion where supported.

Use deterministic local fixtures before relying on mutable remote packages.

---

## 24. Package files and source navigation

Investigate safe access to resolved package installation directories and available source information.

Where supported, provide:

- Header browsing.
- Library browsing.
- Module-interface browsing.
- Package installation location.
- Package-provided documentation.
- Source navigation through clangd.
- Open package homepage.
- Open package repository.

Distinguish installed files from source caches.

Do not assume the source code of a binary package is locally available.

Do not automatically download package source merely to display details.

Do not silently modify installed package files.

Present package-owned files as read-only by default where appropriate.

Preserve existing editor navigation behavior.

Do not expose package credentials or protected cache contents unnecessarily.

---

## 25. Global cache management

Provide limited, clearly separated cache-management functionality.

Investigate actual Xrepo support for:

- Listing installed package instances.
- Inspecting installation locations.
- Inspecting package variants.
- Cache size where measurable.
- Removing selected cached packages.
- Cleaning unused package artifacts where supported.

Global cache management is separate from project dependency management.

Do not automatically clean the global package cache.

Do not claim that a cached package is unused across all projects without reliable evidence.

Any cache deletion must be an explicit operation.

Display the actual scope and consequences.

Do not delete arbitrary directories directly when a suitable package-manager operation exists.

Do not remove unrelated toolchains or global repositories.

Global cache management may be limited to inspection in the initial implementation if safe cleanup cannot be established.

---

## 26. Package operation security

Package management can download and execute third-party build recipes.

Preserve all existing workspace-trust guarantees.

Distinguish:

- Passive catalog metadata browsing.
- Repository management.
- Recipe evaluation.
- Network downloads.
- Package installation.
- Build-script execution.
- Project-file modification.
- Global cache mutation.

Do not execute workspace-controlled Lua or package recipes before trust is granted.

Require explicit user intent for operations that install packages, add remote repositories or mutate global state.

Clearly communicate that installing a native package may execute third-party build scripts.

Use existing package-integrity verification.

Do not disable checksums or verification automatically.

Do not silently enable insecure package retrieval options.

Do not run arbitrary commands extracted from package descriptions.

Treat package descriptions, repository metadata and process output as untrusted content.

Do not expose:

- Authentication tokens.
- Repository credentials.
- Secret environment variables.
- Private connection strings.
- Unnecessary personal filesystem paths.

Sanitize logs and representative test outputs.

Preserve secure process argument handling.

---

## 27. Failure handling and lifecycle

Package operations must respect the current workspace, target and configuration.

Handle:

- Missing Xrepo.
- Missing Xmake.
- Missing repositories.
- Repository authentication failure.
- Network failure.
- Missing package.
- Invalid version constraint.
- Unavailable package version.
- Unsupported package configuration.
- Unsupported platform.
- Unsupported architecture.
- Toolchain incompatibility.
- Package checksum failure.
- Dependency conflict.
- Package download failure.
- Package compilation failure.
- Installation failure.
- Project mutation conflict.
- Lockfile resolution failure.
- Cancellation.

Present actionable diagnostics.

Preserve useful command output.

Reject obsolete asynchronous results.

When switching or closing workspaces, cancel operations where appropriate.

Do not let an old workspace operation update a newer workspace's package presentation.

Preserve existing child-process ownership and cancellation guarantees.

Do not terminate unrelated package-manager processes.

Do not automatically retry operations that could rerun arbitrary build scripts without user intent.

---

## 28. Package Manager user interface

Reuse the established Pitstop interface, docking, themes and accessibility infrastructure.

Provide an integrated Package Manager with views equivalent to:

- Browse.
- Installed.
- Updates.
- Dependency Graph.
- Package Sources.

Consider a separate Global Cache view where justified.

### Browse

Support:

- Search.
- Package source selection.
- Filters.
- Package result list.
- Package descriptions.
- Version selection.
- Package configuration.
- Target selection.
- Installation preview.

### Installed

Support:

- Direct and transitive dependency inspection.
- Target filtering.
- Resolved versions.
- Package configuration.
- Dependency status.
- Update and removal actions.

### Updates

Support verified update workflows and clear compatibility information.

### Package details

Use an appropriate details panel.

Avoid unnecessary modal dialogs.

### Operation progress

Use existing progress and tool-window infrastructure.

Provide:

- Current operation.
- Affected package.
- Affected target.
- Actual output.
- Cancellation.
- Duration.
- Result.

Keep package management responsive even during long-running native package builds.

Use theme tokens instead of hard-coded colors.

Preserve keyboard navigation.

Support high-DPI rendering.

---

## 29. Native project-template integration

Preserve the declarative template engine and existing project creation workflows.

Prepare an appropriate integration path for template-declared native dependencies.

Investigate whether existing template metadata can represent:

- Required packages.
- Optional packages.
- Version constraints.
- Package configuration choices.
- Target bindings.

Do not replace the existing template schema unnecessarily.

Project generation should still create ordinary portable Xmake files.

Dependency restoration must remain separate from file generation and respect explicit user intent and workspace trust.

Do not automatically install every package referenced by an untrusted template.

Consider adding one validated package-based example template if it can reuse the existing declarative engine without substantial scope expansion.

Do not implement a large new template catalog during Phase 10.

---

## 30. MCP integration

Expose native package-management capabilities through the existing MCP infrastructure.

Use the same package state and operation models as the UI.

Consider operations for:

- Searching packages.
- Inspecting package details.
- Listing available versions.
- Inspecting package configurations.
- Listing project dependencies.
- Inspecting target package bindings.
- Inspecting resolved dependency graphs.
- Listing configured package sources.
- Preparing dependency change plans.
- Inspecting package operation progress.

Mutation operations may include:

- Adding a project dependency.
- Updating a dependency.
- Changing package configuration.
- Removing a target binding.
- Removing a project declaration.
- Restoring dependencies.

Only expose mutation operations through appropriate explicit authorization boundaries.

Do not classify installation or project changes as read-only operations.

Do not allow an MCP call to bypass:

- Workspace trust.
- Project-change validation.
- File-conflict detection.
- Dependency-operation serialization.
- Process ownership.
- User permission requirements.

Do not create an independent package resolver for coding agents.

Do not expose unrestricted Xrepo command execution as a general package-management API.

Verify implemented MCP operations through an actual client connection.

---

## 31. Security auditing and future package capabilities

Do not invent security or vulnerability assessments.

Package vulnerability auditing requires reliable mapping between resolved package versions, source identities and advisory databases.

Investigate possible future integration with appropriate public advisory sources.

Do not implement a superficial vulnerability badge based solely on package-name matching.

Leave the following capabilities for future milestones unless already supported by verified reusable infrastructure:

- Comprehensive vulnerability auditing.
- Software bills of materials.
- License compatibility analysis.
- Automated dependency-policy enforcement.
- Package recipe authoring.
- Package publishing.
- Binary package publishing.
- Native package signing workflows.
- Dedicated Conan provider.
- Dedicated vcpkg provider.
- Online package reviews or ratings.

Preserve architecture that can accommodate these capabilities without overengineering Phase 10.

---

## 32. Deterministic unit tests

Add deterministic tests covering:

- Package metadata deserialization.
- Captured Xmake and Xrepo outputs.
- Missing metadata.
- Repository identities.
- Package identity.
- Package variants.
- Version-constraint presentation.
- Package configuration metadata.
- Dynamic configuration controls.
- Direct and transitive dependencies.
- Target package bindings.
- Package aliases.
- Dependency graph traversal.
- Ambiguous package identities.
- Unresolved dependencies.
- Package operation state transitions.
- Cancellation.
- Obsolete result rejection.
- Command construction.
- Argument escaping.
- Project-change planning.
- Project-change conflicts.
- Unsaved document protection.
- Dependency removal planning.
- Lockfile status.
- Error classification.
- Workspace trust.
- MCP operation permissions.

Use fake package-provider implementations or captured deterministic output where appropriate.

Do not require network access for ordinary unit tests.

Do not use fixed sleeps to hide lifecycle races.

---

## 33. Real native package fixtures

Create reproducible local package repositories and Xmake workspaces.

Include focused scenarios for:

- Header-only library.
- Static library.
- Shared library.
- Package with a configurable boolean option.
- Package with configurable enumerated values where supported.
- Package aliases.
- Package with transitive dependencies.
- Multiple packages sharing a dependency.
- Package bound to multiple targets.
- Package with different build configurations.
- Package with an exact version.
- Package with a version constraint.
- Optional package.
- Missing package.
- Installation failure.
- Package with named modules.
- Module-only package.
- Package with an external runtime library.

Use deterministic local package sources wherever possible.

Avoid introducing unnecessary network dependencies into the mandatory regression suite.

Where remote public packages are useful for additional verification, document:

- Package name.
- Recipe revision.
- Requested version.
- Resolved version.
- Toolchain.
- Configuration.
- Network requirements.
- Observed result.

Do not assume that every popular package builds with the LLVM-MinGW reference profile.

Use actual native build verification.

---

## 34. Real native integration tests

Validate complete user-facing package workflows.

At minimum, cover:

1. Open an Xmake workspace.
2. Open Package Manager.
3. Discover a package from a local fixture repository.
4. Inspect metadata and available configuration.
5. Select a version.
6. Select target bindings.
7. Preview project changes.
8. Apply changes.
9. Resolve and install the dependency.
10. Inspect actual operation output.
11. Verify package status.
12. Verify resolved target membership.
13. Build the consuming target.
14. Use a package-provided symbol.
15. Verify updated clangd completion or diagnostics.
16. Inspect transitive dependencies.
17. Update a dependency through a verified workflow.
18. Remove one target binding while preserving another.
19. Remove a project declaration safely.
20. Verify lockfile behavior where enabled.
21. Install and consume a named-module package.
22. Verify module visibility and navigation.
23. Cancel an operation.
24. Verify workspace-switch isolation.
25. Verify trust enforcement.
26. Verify that user-owned compilation databases remain intact.
27. Verify that unsaved editor changes remain intact.

Test Debug and Release configuration isolation.

Use C++23 and C++26 where relevant.

Native tests must report explicit skip reasons when required tools are unavailable.

A skipped test must not be presented as a verified capability.

---

## 35. Preserve existing functionality

Rerun relevant regression coverage for:

- Native project creation.
- Declarative templates.
- Native project editing.
- Language-standard catalog.
- Native toolchain settings.
- Xmake workspace evaluation.
- clangd completion.
- Diagnostics.
- Navigation.
- Module Explorer.
- Module Dependency Graph.
- Contextual import completion.
- P1689 scanning.
- Native Build and Run.
- Native Debugging.
- Advanced Native Debugging.
- Breakpoints.
- Memory Viewer where implemented.
- Registers where implemented.
- Disassembly where implemented.
- Terminal.
- Git.
- LSP.
- DAP.
- MCP.
- Process ownership.
- Workspace trust.

Preserve all general-purpose features protected during Phase 7.5.

In particular, do not remove:

- Discord Rich Presence.
- HTTP Client.
- OpenAPI.
- Docker and Docker Compose.
- Container Explorer.
- OpenTelemetry.
- BDD and Gherkin.
- Auxiliary language services.
- File previews.
- Generic automatic-update infrastructure.

Do not reintroduce obsolete managed package-management functionality.

Run locked restore, complete solution build and applicable regression suites.

Report passed, failed, skipped and timed-out tests separately.

---

## 36. Performance and responsiveness

Package management must remain responsive on repositories containing thousands of packages.

Measure representative behavior for:

- Initial catalog loading.
- Search.
- Filtering.
- Package metadata loading.
- Version selection.
- Configuration metadata loading.
- Installed dependency enumeration.
- Dependency graph construction.
- Project-change preview.
- Workspace refresh after dependency changes.

Separate package download and compilation time from Pitstop's own overhead.

Use:

- Cancellation.
- Asynchronous process communication.
- Lazy metadata loading.
- Bounded concurrency.
- Appropriate caching.
- Virtualized lists.
- Incremental presentation.
- Request coalescing where useful.

Do not evaluate every package recipe at startup.

Do not block the UI thread on repository or package operations.

Do not introduce speculative optimizations without evidence.

Record actual measurements, machine configuration and methodology.

---

## 37. Visual verification

Capture and inspect real light and dark screenshots of:

- Package Manager Browse.
- Package search results.
- Package details.
- Version selection.
- Dynamic package configuration.
- Target selection.
- Project-change preview.
- Active package installation.
- Successful installation.
- Installation failure.
- Installed view.
- Updates view.
- Dependency Graph.
- Package Sources.
- Project Explorer package nodes.
- Package-provided module nodes.
- clangd completion for an installed dependency.
- Contextual import completion for a module package.

Follow existing screenshot and theme conventions.

Use actual fixture data.

Clearly identify deterministic fake-provider screenshots.

Do not fabricate package versions, download counts, installed states, configuration options or dependency graphs.

---

## 38. Packaging verification

Build clean native distributions using the existing packaging infrastructure.

Verify:

- Application startup.
- Xmake discovery.
- Xrepo discovery.
- Package catalog loading.
- Package configuration.
- Local repository management.
- Dependency installation.
- Native project mutation.
- Build after package installation.
- Package-aware clangd refresh.
- Module package discovery.
- State persistence.
- Application shutdown.
- Process cleanup.

Verify Windows portable packaging.

Verify the installer, distinguishing package creation from actual installation.

Do not bundle unrelated package caches.

Do not bundle downloaded package sources or compiled libraries into Pitstop's distribution accidentally.

Review all new dependencies and licensing.

Do not claim Linux or macOS package-manager support unless actually verified.

---

## 39. Documentation

Create or update:

`docs/architecture/xrepo-package-management.md`

Document:

- Actual package-management architecture.
- Provider-neutral contracts.
- Xrepo integration.
- Tool discovery.
- Verified command interfaces.
- Structured metadata.
- Package identity.
- Package variants.
- Repository management.
- Package configuration.
- Version constraints.
- Target bindings.
- Safe project mutation.
- Dependency installation.
- Restore behavior.
- Updates.
- Dependency removal.
- Lockfile integration.
- Dependency graphs.
- Project Explorer integration.
- clangd integration.
- Package module intelligence.
- Cache inspection.
- Security boundaries.
- MCP operations.
- Test fixtures.
- Reproduction instructions.
- Performance observations.
- Test results.
- Packaging verification.
- Known limitations.
- Future Conan and vcpkg integration path.
- Future CMake integration path.

Update README.md, AGENTS.md, CLAUDE.md, quick-start documentation, native project documentation and the roadmap.

Provide practical tutorials for:

- Adding a C++ dependency.
- Selecting package configuration.
- Binding a package to multiple targets.
- Updating a package.
- Removing a target binding.
- Using a package-provided named module.

Document actual supported behavior rather than intended functionality.

---

## 40. Recommended implementation sequence

### Phase 10A — Xrepo capability validation

- Inspect current architecture.
- Validate Xmake and Xrepo commands.
- Capture actual metadata.
- Investigate repository and package APIs.
- Create reproducible package fixtures.
- Establish package identity and operation semantics.

### Phase 10B — Package-management foundation

- Implement provider-neutral package contracts.
- Implement the Xrepo provider.
- Implement discovery.
- Implement package metadata.
- Implement package configuration.
- Implement package snapshots.
- Implement operation lifecycle.

### Phase 10C — Catalog and Package Manager UI

- Implement searchable package catalog.
- Implement package details.
- Implement version selection.
- Implement dynamic package configuration.
- Implement target selection.
- Implement repository-source presentation.

### Phase 10D — Safe project integration

- Implement dependency change planning.
- Implement editable previews.
- Implement target binding changes.
- Implement installation and restore.
- Implement dependency updates.
- Implement dependency removal.
- Integrate lockfile behavior.

### Phase 10E — Resolved dependencies and graphs

- Implement Installed view.
- Implement Updates view.
- Implement dependency graph.
- Implement Project Explorer integration.
- Implement package variants and configuration filtering.

### Phase 10F — Language and module integration

- Integrate compilation database refresh.
- Integrate clangd.
- Verify completion after installation.
- Implement confirmed package-module ownership.
- Integrate external modules into Module Explorer.
- Verify real package module consumption.

### Phase 10G — Sources, cache and MCP

- Implement verified repository-management workflows.
- Implement bounded global cache inspection.
- Implement supported cache operations where safe.
- Integrate package management with MCP.
- Verify actual MCP client interactions.

### Phase 10H — Stabilization

- Run deterministic tests.
- Run real native package tests.
- Run applicable regression suites.
- Inspect screenshots.
- Validate clean packaging.
- Document capabilities and limitations.
- Prepare the next milestone.

Complete each subphase using coherent, reviewable commits.

Keep the solution buildable throughout the implementation.

Do not accumulate one enormous unreviewable diff.

---

## 41. Constraints and non-goals

- Pitstop remains a C#, .NET and Avalonia application.
- Xmake remains the preferred native project system.
- Xrepo remains the preferred package provider.
- Xmake remains authoritative for package resolution and builds.
- Modules-first remains the defining product philosophy.
- Future CMake support must remain architecturally possible.
- Future Conan and vcpkg providers must remain architecturally possible.
- No dedicated Conan provider yet.
- No dedicated vcpkg provider yet.
- No CMake provider implementation yet.
- No custom package resolver.
- No custom version-resolution engine.
- No custom replacement for Xmake's lockfile.
- No arbitrary Lua parsing using regular expressions.
- No automatic global package-cache cleanup.
- No automatic repository installation.
- No automatic toolchain installation.
- No automatic disabling of integrity checks.
- No untrusted package-recipe execution.
- No proprietary dependencies.
- No unsupported vulnerability claims.
- No fabricated package metadata.
- No fabricated package configuration options.
- No fabricated package module ownership.
- No unrelated debugger development.
- No unrelated native profiling development.
- No reintroduction of obsolete NuGet user-project services.
- Do not remove protected general-purpose IDE capabilities.
- Do not regress existing native debugging.
- Do not regress advanced native debugging.
- Do not regress native project creation.
- Do not regress the declarative template engine.
- Do not regress Xmake.
- Do not regress clangd.
- Do not regress Module Intelligence.
- Do not regress native Build and Run.
- Do not weaken workspace trust.
- Do not weaken process ownership.
- Do not overwrite user-owned compilation databases.
- Do not discard unsaved editor buffers.
- Do not discard existing user changes.
- Preserve licensing and attribution.
- Keep the IDE responsive.
- Keep the complete solution buildable.
- Do not publish releases or tags without explicit approval.

---

## 42. Acceptance criteria

### Package-management foundation

1. Xrepo discovery works on the validated reference profile.
2. Actual package-management command behavior is documented.
3. The package provider uses verified metadata interfaces.
4. Package identity distinguishes incompatible configurations and variants.
5. Package operations respect cancellation and workspace generations.

### Package Manager

6. The user can search actual configured package sources.
7. The user can inspect package metadata.
8. The user can select available versions or supported constraints.
9. Package-specific configuration controls are driven by actual metadata.
10. The user can select consuming targets.
11. Package installation provides actual operation output.
12. Installed packages are distinguished from declared dependencies.
13. Direct and transitive dependencies are distinguishable.
14. Verified update operations are available.
15. Repository-management workflows operate within their intended scope.

### Safe project integration

16. Dependency changes have an explicit preview.
17. Arbitrary Lua scripts are not rewritten unsafely.
18. Existing comments and unrelated project code are preserved.
19. Stale change plans cannot overwrite newer user edits.
20. A package can be added to one or multiple targets.
21. Removing one target binding preserves other target bindings.
22. Removing a project dependency does not automatically delete global package installations.
23. Lockfile behavior remains controlled by Xmake.
24. Package operations respect the evaluated project configuration.

### Language and module intelligence

25. Successful dependency installation refreshes the native workspace.
26. Compilation contexts update correctly.
27. clangd recognizes newly available package symbols.
28. User-owned compilation databases remain intact.
29. Unsaved editor buffers remain intact.
30. A real named-module package can be installed and consumed on the validated reference profile.
31. Confirmed package modules appear in Module Explorer where supported.
32. Contextual import completion respects actual module visibility.
33. Unknown module ownership remains explicitly unknown.

### Security and lifecycle

34. Untrusted projects cannot automatically execute package recipes.
35. Global repository changes require explicit user intent.
36. Package installation does not disable integrity verification.
37. Credentials are not exposed unnecessarily.
38. Package operations can be canceled.
39. Workspace switching rejects obsolete package results.
40. Process ownership remains intact.
41. MCP operations respect read-only, mutation and execution boundaries.

### Validation and distribution

42. Real native package fixtures pass their relevant tests.
43. Deterministic unit tests pass.
44. Applicable headless integration tests pass.
45. Existing native project functionality remains operational.
46. Existing native and advanced debugging functionality remains operational.
47. Protected general-purpose functionality remains intact.
48. Actual MCP package-management verification is completed.
49. Locked restore passes.
50. The complete solution builds successfully.
51. Light and dark screenshots are captured and inspected.
52. Windows portable packaging is verified.
53. Installer verification distinguishes package creation from installation.
54. Documentation accurately describes supported capabilities and limitations.

If a core capability is blocked by the actual Xmake or Xrepo interface, identify the concrete blocker.

Do not silently replace real package-management behavior with simulated UI.

Do not claim support based solely on documented or advertised tool capabilities.

---

## 43. Final deliverables

Provide:

- Xrepo capability-validation report.
- Provider-neutral package-management architecture.
- Working Xrepo package provider.
- Package Manager UI.
- Searchable package catalog.
- Package details.
- Version selection.
- Dynamic package configuration.
- Target-aware dependency installation.
- Safe project-change previews.
- Restore workflows.
- Verified dependency updates.
- Verified dependency removal.
- Lockfile integration.
- Installed dependencies view.
- Updates view.
- Package Dependency Graph.
- Package Sources management.
- Project Explorer package integration.
- Package-aware clangd refresh.
- Package-aware module intelligence.
- Bounded cache inspection and verified cache operations where available.
- MCP package-management integration.
- Deterministic unit tests.
- Real native package fixtures.
- Headless integration tests.
- Real native integration tests.
- Performance measurements.
- Light and dark screenshots.
- Packaging verification.
- Architecture documentation.
- User-facing package-management tutorials.
- Explicit unsupported-capability and limitation list.
- Future CMake, Conan and vcpkg integration considerations.

The final implementation report must distinguish:

- Implemented functionality.
- Verified functionality.
- Partially supported functionality.
- Tool limitations.
- Platform limitations.
- Package-specific limitations.
- Unsupported project-mutation scenarios.
- Unverified capabilities.
- Test results.
- Performance observations.
- Packaging results.
- Follow-up work.

Do not begin Phase 11 until Phase 10 acceptance criteria have been evaluated.

---

## 44. Final principle

Pitstop should make native dependency management as natural as package management in modern managed and systems-programming ecosystems.

Do not build another package manager.

Use Xmake and Xrepo as the authoritative native dependency-management tools.

Make their capabilities discoverable, understandable and safely accessible through Pitstop.

Integrate package management with targets, configurations, the editor, the compiler, the debugger and named-module intelligence.

Preserve the user's control over project files, package sources and build configuration.

Do not sacrifice correctness for convenience.

The goal is a professional dependency-management experience that feels purpose-built for modern C++.

**Pitstop — The modules-first C++ IDE.**
