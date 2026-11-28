# Pitstop 0.3.0 — Phase 7: Native-first IDE Transformation

## 1. Context and mission

Pitstop is an independent, open-source, modules-first C and C++ IDE derived from Passenger.

The Hello Modules milestone is complete. Pitstop currently provides:

- Independent application identity, branding, packaging and state.
- Evaluated Xmake workspaces.
- Target and source-file discovery.
- C and C++ editing powered by clangd.
- Native Build, Rebuild, Clean, Cancel, Run, Stop and Rerun.
- Compiler and linker diagnostics.
- Native run configurations.
- Named-module intelligence powered by P1689.
- Module Explorer.
- Interactive module dependency graph.
- Contextual module import completion.
- Module navigation and potential impact analysis.
- Module creation wizard.
- Read-only module intelligence through MCP.

The validated reference profile is:

- Windows x64.
- Xmake/Xrepo 3.1.2.
- LLVM-MinGW 23.1.6.
- clangd 23.1.6.
- libc++.
- C++23 and C++26.

Pitstop still contains substantial inherited .NET-specific functionality, terminology, project creation workflows and infrastructure.

The objective of this milestone is to transform Pitstop into a genuinely native-first IDE rather than a .NET IDE with additional C++ support.

Pitstop's defining principles are:

- **C++-first:** a dedicated environment for native C and C++ development.
- **Modules-first:** named modules are first-class architectural entities.
- **Xmake-first:** Xmake is the preferred and most deeply integrated project system.
- **Extensible:** future CMake integration must be architecturally possible.
- **Open source:** no mandatory proprietary components.
- **Integrated:** users should not need to assemble an IDE from unrelated extensions.

The IDE itself remains implemented in C#, .NET and Avalonia.

Removing .NET development support from the product does not mean removing .NET as its implementation platform.

---

## 2. General engineering approach

Before making changes:

- Read AGENTS.md and CLAUDE.md.
- Read all existing Pitstop architecture documents.
- Inspect the actual current repository and working tree.
- Review all native functionality implemented during the previous milestones.
- Inspect inherited Passenger components and their dependency relationships.
- Preserve existing user changes.
- Establish the current build and test baseline.

Implement this milestone incrementally through coherent commits.

Keep the application buildable and runnable throughout the migration.

Do not perform a destructive repository-wide rewrite.

Do not combine large mechanical renames with functional architectural changes.

Reuse existing infrastructure whenever it is suitable.

Produce an initial migration plan describing:

- Components to retain.
- Components to refactor.
- Components to replace.
- Components to remove.
- Dependencies between these components.
- Required regression tests.
- The proposed implementation sequence.

Proceed with implementation after establishing this plan.

---

## 3. Native project-system architecture

Introduce a dedicated provider-neutral native project-system layer, tentatively named `Pitstop.ProjectSystem`.

Its design must be based on the existing working Xmake implementation rather than speculative requirements.

The project-system layer should represent:

- Native workspace identity.
- Project-system provider identity.
- Evaluated workspace snapshots.
- Targets and target kinds.
- Target identity and ownership.
- Source-file membership.
- Target dependency relationships.
- External dependencies.
- Active configurations.
- Build modes.
- Platforms and architectures.
- Toolchains.
- Language standards.
- Compilation contexts.
- Compilation databases.
- Runtime artifacts.
- Build and execution operations.
- Diagnostics.
- Project-system capabilities.

Use immutable snapshots wherever appropriate.

Maintain cancellation, generation isolation and stale-result rejection.

### Provider boundaries

Adapt `Pitstop.Xmake` to implement the native project-system contract.

Shared components should consume provider-neutral models wherever practical:

- Pitstop.Cpp.
- Pitstop.Modules.
- Explorer.
- Build and Run.
- Project creation.
- Future native debugger.
- Future native testing infrastructure.
- MCP.

Do not unnecessarily expose Xmake-specific types throughout shared IDE infrastructure.

However, do not reduce Xmake integration to the lowest common denominator of different build systems.

Preserve provider-specific information, including:

- Xmake policies.
- Package configurations.
- Module bindings.
- Evaluated Lua project data.
- Build and run hooks.
- Xrepo metadata.
- Provider-specific diagnostic information.
- Provider-specific project editing capabilities.

Use explicit capabilities to represent functionality that is not available through every project-system provider.

### Future CMake support

CMake support is an explicit future architectural requirement.

Document how a future `Pitstop.CMake` provider could use:

- CMake File API.
- CMake Presets.
- CMake codemodel.
- Compilation databases.
- Compiler dependency scanning.
- CMake build operations.
- CTest.
- Native target artifacts.
- External package-management integrations.

Avoid assumptions that only hold for Xmake, such as requiring `.objs` or `.gens` paths in shared components.

Keep provider-specific compilation-context resolution inside the corresponding provider.

Do not implement CMake integration during this milestone.

Do not introduce a general-purpose plugin framework unless a concrete architectural requirement justifies it.

---

## 4. Extensible language-standard catalog

Language standards must be data-driven.

Do not hard-code individual C or C++ standard versions into Avalonia views, fixed radio-button groups or language-standard enums.

Create an extensible language-standard catalog, for example:

`catalogs/language-standards.json`

Each entry should support appropriate metadata:

- Stable string identifier.
- Display label.
- Programming language.
- Standard revision.
- Display order.
- Recommended status.
- Stability or experimental status where appropriate.
- Relevant language requirements.
- Associated capabilities.

Use string identifiers such as:

- c99.
- c11.
- c17.
- c23.
- c++11.
- c++14.
- c++17.
- c++20.
- c++23.
- c++26.

The available standards should reflect the capabilities of the selected project-system provider and toolchain.

### Language-standard selector

Use a ComboBox for language-standard selection.

Do not use radio buttons.

The available choices must be dynamically filtered according to:

- Selected programming language.
- Selected project template.
- Selected project-system provider.
- Selected toolchain.
- Verified compiler capabilities.
- Template-specific minimum requirements.

C++23 should be the recommended default for suitable modern C++ templates.

C++26 should be available where supported by the selected toolchain.

Older standards must remain selectable for traditional projects where supported.

Adding future standards must not require changing the wizard's XAML or its control-generation logic.

### Capability separation

Distinguish between:

- Language-standard support.
- Named-module support.
- Module partition support.
- Standard library module support.
- Standard library availability.
- Compiler and platform limitations.

Supporting C++23 does not automatically imply support for `import std;`.

Do not enable unsupported functionality merely because a selected language revision theoretically defines it.

When capabilities are unknown, represent them as unknown rather than claiming compatibility.

Delegate provider-specific standard mapping to the project-system provider.

For example, Xmake and CMake may represent the same standard differently.

Keep compiler capability detection separate from presentation metadata.

---

## 5. Declarative project-template engine

Create a dedicated provider-neutral template subsystem, tentatively named `Pitstop.Templates`.

The template engine must not depend on:

- Avalonia.
- Xmake internals.
- CMake internals.
- MSBuild project models.
- Roslyn.
- NuGet project-management functionality.

Its purpose is to discover, validate, configure, preview and generate project templates.

### Evaluate existing engines

Before implementing the renderer, evaluate suitable open-source .NET template engines, including:

- Microsoft.TemplateEngine.
- Scriban.
- Fluid.
- A minimal purpose-built declarative renderer.

Document the trade-offs concerning:

- Complexity.
- Dependencies.
- Security.
- Conditional file generation.
- Parameter validation.
- Filename substitution.
- Long-term maintainability.
- Suitability for third-party templates.

Choose the smallest maintainable solution that satisfies the actual requirements.

Microsoft.TemplateEngine must not be rejected merely because it originates from the .NET ecosystem.

Do not create a general-purpose programming or scripting language for templates.

### Template directory structure

Store templates as real source files and declarative metadata rather than hard-coded C# source-generation strings.

Use a structure similar to:

```text
templates/
├── schemas/
│   └── template.schema.json
├── catalogs/
│   └── language-standards.json
└── xmake/
    ├── c-console/
    │   ├── template.json
    │   ├── icon.svg
    │   └── content/
    ├── cpp-console/
    ├── cpp-static-library/
    ├── cpp-shared-library/
    ├── cpp-module-library/
    ├── cpp-multi-target/
    └── empty/
```

The precise structure may be refined after inspecting packaging and resource-loading conventions.

Future CMake templates should be addable without redesigning the template engine.

### Template manifests

Define a versioned, publicly documented JSON schema.

Each template manifest should support:

- Schema version.
- Stable template identifier.
- Template version.
- Display name.
- Description.
- Author.
- License.
- Category.
- Programming language.
- Project-system provider.
- Icon.
- Tags.
- Compatibility requirements.
- Required capabilities.
- Parameters.
- Default values.
- Validation rules.
- Conditional file inclusion.
- Conditional content generation.
- Filename and directory substitution.

An illustrative manifest is:

```json
{
  "schemaVersion": 1,
  "id": "pitstop.xmake.cpp.console",
  "version": "1.0.0",
  "name": "Console Application",
  "description": "Modern C++ console application.",
  "author": "Pitstop",
  "license": "MIT",
  "category": "Application",
  "language": "cpp",
  "buildSystem": "xmake",
  "icon": "icon.svg",
  "tags": [
    "console",
    "native",
    "modules"
  ],
  "parameters": [
    {
      "id": "projectName",
      "label": "Project name",
      "type": "string",
      "required": true
    },
    {
      "id": "standard",
      "label": "Language standard",
      "type": "languageStandard",
      "default": "c++23"
    },
    {
      "id": "modules",
      "label": "Use named modules",
      "type": "boolean",
      "default": true
    },
    {
      "id": "standardLibraryModule",
      "label": "Import standard library",
      "type": "boolean",
      "requiresCapability": "cpp.std-module",
      "default": true
    }
  ]
}
```

This is an illustrative design, not a mandatory final schema.

Refine it according to the chosen template engine and actual project requirements.

### Typed template parameters

Support at least:

| Parameter type | UI representation |
|---|---|
| string | TextBox |
| boolean | CheckBox |
| choice | ComboBox |
| languageStandard | Dynamic standard ComboBox |
| toolchain | Toolchain selector |
| directory | Directory picker |
| integer | Numeric input |

Support:

- Required and optional parameters.
- Default values.
- Allowed values.
- Validation.
- Descriptive help.
- Conditional visibility.
- Conditional availability.
- Dependencies between parameters.
- Capability requirements.
- Derived values.

Future parameter types, such as a package selector, should be possible without redesigning the wizard.

Do not implement Xrepo package installation in this milestone.

### Template discovery

Implement a template registry capable of discovering:

- Bundled official templates.
- Local user templates.

Design the discovery boundary so future community template repositories can be introduced.

Do not implement an online marketplace or automatic remote template installation yet.

Handle:

- Duplicate identifiers.
- Template versions.
- Invalid manifests.
- Unsupported schema versions.
- Missing template resources.
- Incompatible templates.
- Deterministic template ordering.

Invalid user templates must not prevent the IDE or the official catalog from loading.

Provide actionable validation errors.

### Generation model

Support:

- Parameter substitution.
- Conditional text generation.
- Conditional inclusion and exclusion of files.
- Filename substitution.
- Directory substitution.
- Derived identifiers.
- Binary resource copying.
- Appropriate text encoding and line endings.

Generate ordinary, portable source files and build scripts.

Generated projects must not require Pitstop to build.

Do not embed machine-specific absolute paths in generated project files.

Do not create template-specific C# generators when declarative content is sufficient.

### Generation preview

Before writing files, construct a complete generation plan.

The plan should identify:

- Files to create.
- Directories to create.
- Generated filenames.
- Generated file contents.
- Potential conflicts.
- Required toolchain capabilities.
- Optional initialization operations.

The same generation plan should power the preview and actual generation.

Do not let preview output diverge from the files ultimately generated.

### Template security

Treat templates as untrusted input.

Prevent:

- Path traversal.
- Absolute paths escaping the destination.
- Symlink-based destination escapes.
- Accidental file overwrites.
- Invalid filenames.
- Duplicate output paths.
- Unsafe parameter substitution.
- Uncontrolled filesystem access.
- Arbitrary code execution.

Validate project names, target names, C and C++ identifiers, module names and filenames independently.

Apply escaping appropriate to the generated file format.

Do not assume a valid folder name is necessarily a valid C++ identifier or Lua string.

Do not execute arbitrary scripts supplied by templates.

Do not expose unrestricted host APIs to template rendering.

Project generation and Xmake project evaluation must remain separate operations.

Generated Xmake projects must respect the existing workspace-trust system.

Optional Git initialization must be an explicit, controlled IDE operation.

Avoid leaving partially generated projects after failed or canceled creation.

Never delete pre-existing user files during cleanup.

### Extensibility requirement

Adding a new valid local template must not require modifying or recompiling Pitstop.

Adding a new template parameter combination must not require implementing a new Avalonia dialog.

Document the template authoring process so community contributors can create templates without knowing C#.

---

## 6. Native project templates

Provide an initial catalog of real, validated Xmake project templates.

### C Console Application

Features:

- Conventional C source files.
- Appropriate C language-standard selection.
- Executable target.
- Debug and Release configurations.
- Portable project structure.

### C++ Console Application

Features:

- Modern C++23 by default.
- Named modules enabled by default where supported.
- Optional traditional header-based structure.
- Optional `import std;` where supported.
- Executable target.
- Debug and Release configurations.

### Static Library

Features:

- Reusable native static library.
- Public interface.
- Optional named modules.
- Optional conventional public headers.
- Appropriate consumer-facing configuration.

### Shared Library

Features:

- Native shared library.
- Correct platform-specific symbol visibility.
- Public interface.
- Optional named modules where validated.
- Appropriate import/export handling.

Do not assume exporting a C++ module automatically exports symbols from a shared library.

### Module-only Library

Features:

- Named module interfaces.
- Appropriate Xmake module-only target configuration.
- Reusable exported functionality.
- A validated consumer fixture.

Do not treat a module-only target as a runnable executable.

### Multi-target Application

Features:

- An executable target.
- A reusable library target.
- Explicit target dependencies.
- Named modules.
- Exported interface partitions.
- Optional internal partitions.
- Optional standard library module.

This should be an excellent demonstration of Pitstop's modules-first philosophy.

### Empty Xmake Workspace

Features:

- Minimal valid Xmake configuration.
- No mandatory executable target.
- Suitable initial configuration.
- A clear empty-workspace experience.

### Shared template options

Where applicable, support:

- Project name.
- Project location.
- Target name.
- Programming language.
- Language standard.
- Toolchain.
- Named modules.
- Standard library module.
- Git initialization.
- README generation.
- Git ignore generation.
- Dependency lockfile policy.
- Optional conventional header-based organization.

Do not offer irrelevant options for a selected template.

For example:

- C projects must not display C++ module options.
- Module-only templates must not permit disabling named modules.
- Unsupported standard library modules must not be enabled by default.

All advertised templates must have real generation and build-validation tests.

For templates without executable output, validate their intended target kind and consumption through an appropriate fixture.

---

## 7. Native-first welcome experience

Replace the inherited .NET-centric onboarding and welcome experience.

The welcome screen should provide:

- New Project.
- Open Project.
- Open Folder.
- Clone Repository.
- Recent Projects.
- Toolchains.
- Settings.
- Documentation.

Remove inherited references to:

- Visual Studio solutions.
- Creating .NET solutions.
- Installing .NET SDKs for user projects.
- ASP.NET project templates.
- Avalonia application templates.
- MAUI application templates.
- NuGet development workflows.

Use Pitstop branding and terminology consistently.

Retain reusable recent-project history, repository cloning and onboarding infrastructure.

Show meaningful native toolchain status.

Missing tools should produce actionable guidance rather than preventing the editor from starting.

Do not automatically download or install native tools without explicit user consent.

Full automatic toolchain installation belongs to a later milestone.

---

## 8. New Project wizard

Replace New Solution with New Project throughout the application.

Create a native project-creation experience comparable in quality to modern professional IDEs.

Reuse existing dialog, theme, icon, accessibility and input infrastructure where practical.

### Template catalog

The template selection UI should support:

- Search.
- Category filtering.
- Programming-language filtering.
- Project-system filtering.
- Template icons.
- Descriptions.
- Compatibility information.
- Clear indication of incompatible templates.

The initial project-system selection is Xmake.

Future providers must be addable without redesigning the wizard.

Do not present CMake as available until its provider exists.

### Dynamic configuration form

Generate template-specific controls from manifest metadata.

Do not create a separate hard-coded dialog for every template.

Use appropriate controls for each parameter type.

In particular:

- Language: ComboBox.
- Build system: ComboBox.
- Language standard: ComboBox.
- Toolchain: selector.
- Optional features: CheckBox.
- Project name: TextBox.
- Project location: directory selector.

Support dynamic visibility and availability.

When a user changes a language, standard or toolchain, reevaluate dependent parameters.

For example:

- Selecting C removes C++ module options.
- Selecting a pre-C++20 standard disables named modules.
- Selecting a toolchain without standard library module support disables `import std;`.
- Selecting a module-only template requires named modules.

Never retain an incompatible hidden option that affects the generated project.

### Preview

Display:

- Proposed project destination.
- Generated project tree.
- Important build configuration.
- Selected standard and toolchain.
- Relevant warnings.
- File conflicts.

Where useful, allow inspecting the generated `xmake.lua` before creation.

### Completion

After successful generation:

- Open the generated workspace.
- Select its native project view.
- Open an appropriate initial source file when one exists.
- Preserve workspace-trust requirements.
- Evaluate Xmake after trust is established.
- Initialize language intelligence when appropriate.
- Provide actionable diagnostics if the required tools are missing.

Do not automatically execute generated projects.

---

## 9. Native project editing

Replace inherited .NET-specific project-editing commands with native equivalents.

Provide appropriate workflows for:

- Add Target.
- Add C Source File.
- Add C++ Source File.
- Add Header.
- Add Module.
- Add Partition.
- Add Implementation Unit.
- Add Folder.
- Manage Target Dependencies.

Reuse the existing Module Creation wizard.

Consider extending the declarative template engine to support item templates where this can be done without unnecessary complexity.

Use evaluated project information to determine source membership.

Do not infer target membership exclusively from directory structure.

Never silently rewrite arbitrary Lua scripts.

When project changes are required:

- Identify the appropriate provider-owned project file.
- Construct an explicit proposed change.
- Display an editable preview.
- Require confirmation before applying it.
- Refresh the evaluated workspace after the change.

For unsupported editing scenarios, provide clear guidance instead of attempting unsafe transformations.

Preserve manually maintained Lua scripts.

---

## 10. Native-first Project Explorer

Replace Solution Explorer terminology with Project Explorer where appropriate.

The existing Xmake workspace view should become the default project view for Xmake projects.

Preserve:

- Targets view.
- Modules view.
- Files view.

Display native project information consistently:

- Workspace root.
- Target names and kinds.
- Source files.
- Dependencies.
- Declared packages.
- Named modules.
- Module partitions.
- Runtime artifacts.
- Active configuration.
- Platform and architecture.
- Toolchain information.

Keep provider-specific information where it adds value.

Remove inherited .NET project nodes and solution-specific commands from the native experience.

Preserve virtualized tree rendering, selection synchronization, file operations and Git decorations.

Do not regress existing Module Explorer functionality.

---

## 11. Native toolchain settings

Replace inherited .NET SDK settings for user projects with dedicated native toolchain settings.

Provide configuration and discovery for:

- Xmake.
- Xrepo.
- Clang.
- clangd.
- clang-scan-deps.
- clang-format.
- clang-tidy.
- LLVM installation.
- Compiler toolchain.
- Standard library.
- Platform SDKs.

Prepare the architectural location for future LLDB configuration without implementing the native debugger.

Support:

- Automatic discovery.
- Explicit executable paths.
- Existing environment-variable overrides.
- Version display.
- Capability detection.
- Validation.
- Actionable missing-tool messages.
- Refresh and rediscovery.

Preserve existing supported environment variables.

Do not silently change the user's compiler toolchain.

Keep the validated Windows reference profile available as the recommended configuration.

Do not claim unsupported toolchains are fully compatible.

Automatic installation and comprehensive managed toolchain distribution remain future work.

---

## 12. Remove inherited .NET-specific product functionality

Audit and incrementally remove or deactivate functionality intended exclusively for managed .NET development.

This includes:

- MSBuild workspace support for user projects.
- Visual Studio solution handling as a supported development workflow.
- Roslyn language-server integration.
- Razor language-server integration.
- dotnet new project templates.
- NuGet package-management workflows.
- .NET SDK installation for user projects.
- Entity Framework migrations.
- Aspire orchestration.
- MAUI development.
- WPF development.
- XAML design tools.
- Managed Hot Reload.
- Managed runtime profiling.
- Managed-only debugger features.
- Godot-specific integration.
- Other exclusively managed development workflows.

Distinguish between product functionality and the technologies required to build Pitstop itself.

Do not remove:

- The .NET SDK used to build Pitstop.
- Avalonia.
- NuGet dependencies used internally by Pitstop.
- C# source code.
- MSBuild files required to compile the IDE.
- Existing .NET build infrastructure required by the repository.

Generic text editing of C#, XML and other file types may remain where it does not require managed project-system support.

### Removal strategy

Perform removals in coherent, independently verifiable commits.

Before deleting a subsystem:

- Identify its consumers.
- Extract reusable infrastructure.
- Replace or remove dependent product commands.
- Review relevant tests.
- Review packaging dependencies.
- Verify that shared components remain operational.

Do not merely hide obsolete UI while retaining unnecessary background services, startup behavior or bundled executables.

Where immediate removal would jeopardize reusable infrastructure, isolate the subsystem, deactivate its product entry points and document the remaining technical debt.

---

## 13. Preserve reusable Passenger infrastructure

Retain and improve generic IDE infrastructure, including:

- Core utilities.
- Editor.
- Text documents.
- Undo and redo.
- Syntax highlighting.
- Language Server Protocol transport.
- Debug Adapter Protocol transport.
- Terminal.
- Process management.
- Git.
- Docking.
- Themes.
- Settings.
- Workspace trust.
- Navigation history.
- Search.
- File watching.
- Problems infrastructure.
- Notifications.
- Background work.
- Cancellation.
- Headless testing.
- Screenshot testing.
- MCP.
- Generic HTTP tooling.
- Generic Docker and container tooling.

### Future native debugger

Preserve the reusable debugger UI and protocol infrastructure required for the upcoming LLDB integration.

Identify and decouple dependencies on managed debugging.

Preserve, where reusable:

- Debugger tool windows.
- Breakpoint storage.
- Breakpoint presentation.
- Stack-frame rendering.
- Variable trees.
- Watches.
- Debug console.
- Session lifecycle.
- DAP messages and transport.
- Source navigation.
- Capability-driven debugger controls.

Do not delete the debugger UI merely because the existing backend targets .NET.

Remove the managed backend only after its reusable infrastructure has been separated safely.

Do not implement LLDB during this milestone.

Native Debug commands must not invoke the inherited managed debugger.

### Future Xrepo Manager

Preserve or extract reusable components from the inherited package-management UI.

Useful components may include:

- Package search.
- Package lists.
- Version selectors.
- Dependency presentation.
- Installed-package views.
- Update indicators.
- Progress and error reporting.

Remove NuGet-specific product functionality.

Do not implement Xrepo package installation or management yet.

### Future native testing

Preserve or extract reusable Test Explorer infrastructure, including:

- Test tree.
- Test status.
- Test execution lifecycle.
- Test results.
- Filtering.
- Navigation.
- Run and debug commands.
- Output presentation.

Remove managed test-runner dependencies when no longer needed.

Do not implement Catch2, GoogleTest or CTest integration during this milestone.

---

## 14. Native-first UI and terminology audit

Audit the entire application experience.

Include:

- Main menu.
- Toolbar.
- Context menus.
- Keyboard shortcuts.
- Command palette.
- Welcome screen.
- Project creation.
- Project Explorer.
- Settings.
- Build.
- Run.
- Debug.
- Test.
- Packages.
- Problems.
- Status bar.
- Onboarding.
- Notifications.
- Dialogs.
- Help.
- Documentation.
- File associations.
- MCP tools and descriptions.

Replace inherited terminology with native terminology where appropriate.

Examples:

| Inherited terminology | Native terminology |
|---|---|
| New Solution | New Project |
| Solution Explorer | Project Explorer |
| Recent Solutions | Recent Projects |
| .NET SDK | Native Toolchain |
| Project framework | Language Standard or relevant native configuration |
| Project reference | Target Dependency |
| NuGet Packages | Package management, when implemented |

Do not mechanically replace words where their meaning differs.

Preserve correct terminology for generic functionality.

Disable or remove actions that cannot operate on native projects.

Do not advertise unimplemented native debugging, package management or testing capabilities.

Keep theme consistency, accessibility, localization readiness and existing keyboard interaction patterns.

---

## 15. MCP and agent integration

Preserve Pitstop's existing MCP infrastructure.

Audit every exposed operation.

Remove or deactivate managed-only operations that no longer apply.

Update descriptions to reflect the native-first product.

Preserve useful operations for:

- Workspace inspection.
- File editing.
- Diagnostics.
- Symbol navigation.
- References.
- Formatting.
- Build.
- Run.
- Module intelligence.
- Dependency inspection.
- Potential impact analysis.
- Git.
- Terminal.
- IDE screenshots.

Consider exposing project-template discovery and generation through MCP if this fits the existing architecture.

Any project-generation operation must use the same validation, preview, trust and filesystem boundaries as the UI.

Do not introduce a separate project model for coding agents.

---

## 16. Repository identity and internal project organization

Now that Pitstop has its own product identity and native architecture, evaluate renaming inherited internal projects and namespaces.

The eventual repository should consistently use Pitstop naming.

Possible retained or new projects include:

```text
src/
├── Pitstop.App/
├── Pitstop.Core/
├── Pitstop.Editor/
├── Pitstop.Text/
├── Pitstop.Languages/
├── Pitstop.Lsp/
├── Pitstop.Dap/
├── Pitstop.Terminal/
├── Pitstop.Vcs/
├── Pitstop.ProjectSystem/
├── Pitstop.Templates/
├── Pitstop.Xmake/
├── Pitstop.Cpp/
└── Pitstop.Modules/
```

This is a proposed structure, not a requirement to create unnecessary projects.

Use existing architecture and dependency boundaries to determine the final organization.

Perform mechanical renames separately from functional changes.

Review:

- Solution filename.
- Project filenames.
- Namespaces.
- Assembly names.
- Resource references.
- Embedded resources.
- XAML namespace references.
- Build scripts.
- Packaging scripts.
- Test identifiers.
- CI.
- Documentation.
- Internal environment variables.
- IPC identifiers.
- Generated code.

Preserve compatibility for relevant existing Pitstop settings and project state.

Do not unnecessarily invalidate previously created native projects or user configuration.

Preserve attribution to Passenger.

Do not remove original copyright notices.

Preserve the MIT license and third-party notices.

---

## 17. Packaging and distribution cleanup

Review the application's distribution after removing managed-only product functionality.

Identify unnecessary bundled components, such as:

- Managed language servers.
- Managed debugger executables.
- Managed project hosts.
- Managed profiler helpers.
- XAML preview tooling.
- Mobile inspection helpers.
- Managed template packages.
- Managed runtime-specific support files.

Remove components that are no longer required.

Do not remove files needed by generic IDE functionality.

Measure the resulting package size before and after cleanup.

Preserve independent Pitstop application identity.

Preserve existing isolation from Passenger's:

- Settings.
- Caches.
- Logs.
- Temporary files.
- Workspace trust.
- Updates.
- IPC.

Verify Windows installer and portable packaging using the existing infrastructure.

Keep upstream Passenger publishing and update mechanisms disabled.

Do not publish releases or tags without explicit approval.

---

## 18. Testing strategy

Maintain the existing high standard of deterministic unit tests, headless integration tests and real native toolchain tests.

Classify inherited tests into:

1. Generic and reusable.
2. Requiring adaptation.
3. Obsolete because the corresponding managed-only product functionality has been removed.

Do not simply delete failing tests to obtain a green suite.

Document why obsolete tests no longer apply.

Preserve equivalent coverage for reusable infrastructure.

### Template-engine unit tests

Cover:

- Manifest deserialization.
- JSON schema validation.
- Unsupported schema versions.
- Template discovery.
- Duplicate identifiers.
- Local user templates.
- Invalid templates.
- Parameter defaults.
- Parameter validation.
- Conditional parameter visibility.
- Capability filtering.
- Language-standard catalog loading.
- Provider-specific standard mapping.
- Conditional content.
- Conditional files.
- Filename substitution.
- Directory substitution.
- Binary resources.
- Text encodings.
- Escaping.
- Invalid identifiers.
- Path traversal.
- Symlink escapes.
- Output collisions.
- Existing-file protection.
- Cancellation.
- Failed-generation cleanup.
- Deterministic generation.
- Preview consistency.

Verify that adding a synthetic language-standard catalog entry does not require changing the wizard implementation.

Verify that adding a valid synthetic user template makes it discoverable without rebuilding the IDE.

### Native template integration tests

Generate and validate every bundled template.

Cover representative combinations of:

- C language standards.
- C++17 or another supported traditional standard.
- C++20.
- C++23.
- C++26.
- Named modules enabled.
- Named modules disabled.
- Standard library module enabled where supported.
- Standard library module disabled.
- Static libraries.
- Shared libraries.
- Module-only libraries.
- Multiple targets.
- Empty workspaces.

Validate generated projects with the actual reference toolchain.

Do not merely compare generated strings against expected output.

For executable templates, verify successful execution.

For library templates, verify successful consumption by another target or appropriate fixture.

For empty workspaces, verify valid Xmake evaluation.

Every advertised capability must have appropriate validation coverage.

### Headless UI tests

Cover:

- Fresh native welcome screen.
- New Project command.
- Template catalog.
- Template search.
- Category filtering.
- Dynamic parameter forms.
- Language-standard ComboBox.
- Toolchain-dependent options.
- Conditional module options.
- Project tree preview.
- Generated file preview.
- Destination validation.
- Existing-file conflicts.
- Project creation.
- Opening the generated project.
- Native Project Explorer.
- Recent Projects.
- Native toolchain settings.
- Add Target.
- Add Module.
- Add Source File.
- Safe project-change previews.
- Missing-toolchain behavior.
- Workspace trust.
- Cancellation.
- Absence of obsolete managed product actions.

### Project-system architecture tests

Cover:

- Provider selection.
- Provider capabilities.
- Workspace evaluation.
- Target identity.
- Compilation contexts.
- Configuration isolation.
- Source membership.
- Stale-result rejection.
- Cancellation.
- Native workspace switching.
- Provider-neutral consumers.
- Preservation of Xmake-specific capabilities.

Use a small deterministic test provider where useful to verify architectural separation.

Do not implement a production CMake provider.

### Native regression tests

Preserve and rerun previous native functionality:

- Xmake workspace evaluation.
- clangd completion.
- Diagnostics.
- Hover.
- References.
- Navigation.
- Formatting.
- Module indexing.
- Module Explorer.
- Dependency graph.
- Contextual import completion.
- Module creation.
- P1689 scanning.
- Saved-interface semantic recovery.
- Build.
- Rebuild.
- Clean.
- Cancellation.
- Run.
- Stop.
- Rerun.
- Process-tree cleanup.
- Compilation database preservation.
- Configuration isolation.
- Workspace trust.

Use the validated C++23 and C++26 fixtures.

Native tests must report explicit skip reasons when the required toolchain is unavailable.

### Generic regression tests

Preserve coverage of:

- Editor.
- Undo and redo.
- File operations.
- Git.
- Terminal.
- Search.
- Docking.
- Themes.
- Settings.
- Process management.
- Workspace trust.
- LSP.
- DAP infrastructure.
- MCP.
- Generic diagnostics.
- Headless rendering.

Run locked restore, complete solution build and the applicable complete test suites.

Report passed, failed, skipped and timed-out tests separately.

Do not report selected test runs as complete validation.

---

## 19. Visual verification

Capture and inspect real light and dark screenshots of:

- Native welcome screen.
- Project template catalog.
- New Project wizard.
- Language-standard ComboBox.
- Dynamic template options.
- Project generation preview.
- Generated C++ module workspace.
- Project Explorer.
- Modules view.
- Native toolchain settings.
- Native Build and Run.
- Updated menus.
- Missing-toolchain guidance.

Follow the repository's screenshot and theme conventions.

Use existing theme tokens rather than hard-coded colors.

Ensure controls remain usable at different window sizes and display scaling factors.

Review keyboard navigation and accessibility.

Do not introduce a new visual design system unnecessarily.

The objective is a cohesive professional native IDE using the established Pitstop interface.

---

## 20. Documentation

Update:

- README.md.
- AGENTS.md.
- CLAUDE.md.
- CONTRIBUTING.md.
- Architecture documents.
- Quick-start documentation.
- Native project creation documentation.
- Template authoring documentation.
- Toolchain setup documentation.
- Roadmap.
- Supported-capability descriptions.
- Packaging documentation.
- MCP documentation.

Create or update:

- `docs/architecture/native-first-ide.md`
- `docs/architecture/native-project-system.md`
- `docs/architecture/template-engine.md`
- `docs/templates/authoring.md`

Document:

- Project-system provider architecture.
- Future CMake integration path.
- Template manifest schema.
- Language-standard catalog.
- Compiler capability model.
- Local template installation.
- Template security.
- Template validation.
- Creating a new template.
- Creating a native project.
- Supported toolchains.
- Removed managed functionality.
- Retained reusable infrastructure.
- Remaining technical debt.
- Test results.
- Packaging measurements.
- Platform limitations.

All documentation must describe actual implemented and verified behavior.

Do not present future functionality as currently available.

---

## 21. Recommended implementation sequence

Organize the work into the following subphases.

### Phase 7A — Architecture and dependency audit

- Map inherited subsystems.
- Establish the migration plan.
- Identify reusable infrastructure.
- Define native project-system boundaries.
- Establish regression baselines.

### Phase 7B — Native project-system foundation

- Implement provider-neutral contracts.
- Adapt Xmake.
- Separate shared native consumers from provider-specific details.
- Preserve module intelligence.
- Document future CMake support.

### Phase 7C — Declarative template engine

- Evaluate rendering engines.
- Implement manifest schemas.
- Implement language-standard catalog.
- Implement parameter validation.
- Implement generation planning and rendering.
- Implement bundled and local template discovery.
- Add security and generation tests.

### Phase 7D — Native template catalog

- Implement all initial Xmake templates.
- Validate generated projects with the reference toolchain.
- Document template requirements and capabilities.

### Phase 7E — Welcome and New Project

- Implement native onboarding.
- Implement template catalog UI.
- Implement dynamic configuration forms.
- Implement language-standard ComboBox.
- Implement generation preview.
- Open generated projects.

### Phase 7F — Native project editing and settings

- Implement native project-editing commands.
- Integrate the existing module wizard.
- Implement toolchain settings.
- Update Explorer terminology.
- Audit menus and command availability.

### Phase 7G — Managed functionality removal

- Remove inherited managed product entry points.
- Extract reusable debugger infrastructure.
- Extract reusable package-management UI.
- Extract reusable testing infrastructure.
- Remove obsolete managed implementations.
- Clean up packaging and dependencies.

### Phase 7H — Repository consolidation

- Perform appropriate mechanical renames.
- Update documentation.
- Update CI and packaging.
- Preserve license and attribution.
- Review state compatibility.

### Phase 7I — Stabilization

- Run complete applicable test suites.
- Run native toolchain validation.
- Inspect screenshots.
- Validate installer and portable packages.
- Document remaining limitations.
- Prepare release notes.

Complete and validate each subphase before moving to the next.

Do not accumulate a single unreviewable migration diff.

---

## 22. Constraints and non-goals

The following constraints apply throughout this milestone:

- Pitstop remains an open-source C# and Avalonia application.
- Pitstop becomes a dedicated native-first C/C++ IDE.
- Named modules remain a defining product feature.
- Xmake remains the preferred project system.
- Future CMake support must remain architecturally possible.
- Do not implement CMake integration yet.
- Do not implement LLDB integration yet.
- Do not implement Xrepo package installation UI yet.
- Do not implement native test-runner integration yet.
- Do not implement an online template marketplace.
- Do not implement arbitrary template scripting.
- Do not implement a custom C++ parser.
- Do not modify LLVM.
- Do not replace Xmake's build scheduler.
- Do not parse arbitrary Lua using regular expressions.
- Do not execute project-controlled tools before workspace trust.
- Do not silently overwrite user files.
- Do not overwrite user-owned compilation databases.
- Do not lose unsaved editor buffers.
- Do not introduce proprietary dependencies.
- Do not remove reusable infrastructure needed by upcoming milestones.
- Do not sacrifice Xmake-specific capabilities for provider neutrality.
- Do not introduce speculative abstractions without concrete requirements.
- Keep the IDE responsive.
- Keep the application buildable.
- Preserve licensing and attribution.
- Do not publish releases or tags without explicit approval.

---

## 23. Acceptance criteria

The milestone is complete when the following criteria have been evaluated successfully:

1. A fresh Pitstop installation presents a dedicated native C/C++ IDE experience.

2. New Solution has been replaced by New Project throughout the product.

3. The welcome screen supports native project creation, opening, cloning and recent projects.

4. The project wizard discovers templates from declarative manifests.

5. Template-specific configuration controls are generated dynamically.

6. Language Standard is a ComboBox driven by extensible catalog data.

7. Standard availability reflects the language, template, provider and verified toolchain capabilities.

8. Adding a future standard does not require changing the wizard UI.

9. Adding a valid local template does not require recompiling Pitstop.

10. Every bundled template generates a valid portable project.

11. Every advertised template has appropriate real toolchain validation.

12. Suitable modern C++ templates use named modules by default.

13. Unsupported `import std;` combinations are not enabled.

14. Users can preview generated files before project creation.

15. Project generation prevents filesystem escapes and accidental overwrites.

16. Generated projects open correctly in the native Project Explorer.

17. Native project-editing commands operate safely.

18. Xmake remains the authoritative project and build provider.

19. Shared native IDE components use provider-neutral models where appropriate.

20. Xmake-specific capabilities remain available.

21. Future CMake integration has a documented architectural path.

22. Obsolete .NET development commands, settings and onboarding are removed from the product experience.

23. Managed-only background services and distribution components are removed or explicitly isolated with documented justification.

24. Reusable debugger infrastructure remains available for LLDB.

25. Reusable package and testing infrastructure remains available for upcoming milestones.

26. Existing Xmake, clangd, Module Intelligence, Build and Run functionality remains operational.

27. Existing workspace-trust and process-ownership guarantees remain intact.

28. Generic editor, terminal, Git, LSP, DAP and MCP functionality remains operational.

29. Locked restore and the complete solution build pass.

30. Applicable complete regression suites pass, with failures and skips documented accurately.

31. Native template tests pass on the reference toolchain.

32. Light and dark screenshots have been captured and inspected.

33. Windows installer and portable packages have been validated.

34. Documentation accurately reflects the current product.

35. Remaining limitations and technical debt are explicitly documented.

---

## 24. Final deliverables

Provide:

- Native-first welcome experience.
- Native project-system architecture.
- Adapted Xmake provider.
- Declarative template engine.
- Versioned template manifest schema.
- Extensible language-standard catalog.
- Bundled and local template discovery.
- Validated initial Xmake template catalog.
- Dynamic New Project wizard.
- Safe project generation and preview.
- Native project-editing workflows.
- Native toolchain settings.
- Updated Project Explorer.
- Removal or isolation of obsolete managed product functionality.
- Preserved reusable debugger, package and testing infrastructure.
- Appropriate repository consolidation.
- Updated documentation.
- Complete test and regression report.
- Native toolchain compatibility results.
- Light and dark screenshots.
- Packaging verification.
- Package-size comparison.
- Release-readiness report.
- Documented future CMake integration plan.

The final report must distinguish:

- Implemented functionality.
- Verified functionality.
- Removed functionality.
- Retained infrastructure.
- Unverified behavior.
- Known limitations.
- Technical debt.
- Platform-specific restrictions.
- Follow-up work.

Do not claim that a capability works unless supported by appropriate verification.

Do not begin native debugging, Xrepo package management or CMake integration until this milestone's acceptance criteria have been evaluated.

The result should be a cohesive, independent, professional native C/C++ IDE.

Pitstop should feel purpose-built for modern C++ development, not like Passenger with its original features hidden.

**Pitstop — The modules-first C++ IDE.**
