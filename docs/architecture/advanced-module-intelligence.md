# Advanced module intelligence

Pitstop uses evaluated native targets, P1689 and local Clang evidence to answer different questions about C++ modules. The Windows x64 reference uses Xmake/Xrepo 3.1.2 with LLVM-MinGW and clangd 23.1.6, libc++ and C++23 or C++26. [Compiler and LSP probes](module-semantic-probes.md)

## Evidence and lifecycle

| Evidence | Use | Limits |
| --- | --- | --- |
| Native project evaluation | Targets, configuration, compilation commands and Xrepo installations | The workspace's evaluated configuration controls the available contexts. |
| P1689 and authoritative compiler bindings | Named providers, compiler requirements, provider candidates and dependency reachability | A requirement may be implicit. This evidence alone cannot establish visibility or implementation ownership. |
| Clang 23.1.6 preprocessor output | Active module declarations, fragments, imports and re-exports mapped to exact source locations | Macro, remapped, multiline and ambiguous locations can make the evidence incomplete. Inactive branches are outside the active context. |
| Successful Clang 23.1.6 JSON AST | Source-spelled export wrappers, named declarations, signatures and selected definitions | Requires compatible existing BMIs when the compilation has module inputs. Macro-generated declarations, members, using declarations and unsupported AST shapes can be absent. |
| clangd | Live completion, diagnostics, navigation, references and symbol rename | The probe did not expose export ownership or provide named-module completion edits before import. |
| Installation metadata | Confirmed package owner, version and consuming target | Package names are distinct from module names. A recipe cannot establish a module's API. |

The dependency scan publishes independently. `ModuleSemantics` has a generation and refers to the precise dependency snapshot it describes. An analyzed unit carries its compiler context, active directives, source digest, declarations and any evidence problem. An implementation unit must have its own declaration and a resolved primary-module binding to appear under the interface. Units without analysis keep unknown semantic classification. A source-analysis retry after a build retains the dependency snapshot used by the debugger and module views.

An explicit export wrapper is evidence that a declaration is exported. Source declarations outside those wrappers with unconfirmed prior declarations use unknown visibility. Clang's linkage names distinguish overloads and can connect a declaration to a definition in a unit already bound to the same named module. Namespaces follow AST scope. A dotted module name has no implied namespace. Re-exports require mapped `export import` directives and corresponding compiler requirements. The API view follows resolved re-export chains.

The analyzer finds Clang through an explicitly configured LLVM location or the installed compiler on the tool path. It verifies the deployed version and uses a restricted set of authoritative arguments in analysis-only jobs. The jobs require workspace trust, run with two concurrent units and are cancellable. Limits are ten seconds per process, 512 KiB of UTF-8 source without a byte-order mark, 4 MiB of preprocessor output and 8 MiB of AST output. Failed or unsupported evidence stays unavailable. The analyzer disables default driver configuration and implicit module output. It preserves source files, authoritative compilation databases and Xmake-managed BMIs. Only the current trusted generation may publish. The analysis uses the installed compiler executable and adds no LLVM SDK or native helper to the package.

### Saved and unsaved interfaces

Analysis locations refer to saved sources. Navigation checks the source digest before opening a location. The clangd probe added a declaration to an unsaved provider and saw it in that provider's outline. The importing consumer still missed it after both the overlay and a disk save with LSP notifications in the same server. Pitstop retains its saved-interface restart, which replays the open buffers into the replacement server. Cross-module unsaved propagation remains unsupported in the tested configuration. A private artifact pipeline would need ownership, storage and invalidation rules and a matched LLVM API. [Reproduction](module-semantic-probes.md#clangd-2316-results)

### Incremental analysis

The analyzer can reuse a successful AST result for an import-free module unit after re-running the preprocessor and comparing its output, source digest, tool-binary identity, compiler arguments and evaluated context. The in-memory limit is 512 entries with up to 200 declarations each. Units with imports, implicit primary imports, injected headers or BMI flags run fresh AST analysis. A new evaluated workspace clears the cache. Package and configuration changes follow the existing native workspace lifecycle.

The dependency layer still performs a full P1689 scan. In the fixture a single compiler command with `-MD -MT primary -MF primary.d` produced `primary: evidence.cppm legacy.hpp`. A P1689 database with only the `total.cpp` row omitted `source-path` for its requirements. The full database supplied `internal.cppm` and `evidence.cppm` for those requirements. A per-file cache must preserve this evidence and account for newly found headers, generated sources and external inputs. [Clang dependency scanning](https://clang.llvm.org/docs/StandardCPlusPlusModules.html#discovering-dependencies)

## Workflows

### Inspect a module

Open a trusted Xmake workspace, choose **View → Show Modules in Explorer** and expand a target and module. The tree shows interfaces, partitions and confirmed implementation units. Run **Inspect Module API** from an interface or its Explorer context menu. Filter by name, kind, visibility, owning unit, partition, target or package. Choose **Go to Declaration** or **Go to Definition**. Definitions in implementation units require a confirmed compiler linkage identity.

**Find Module Re-exporters** opens the module graph with **Re-exports only** enabled. The regular graph shows compilation dependencies, direct consumers and potential transitive impact. Potential impact is compilation reachability.

**Inspect Performance** opens the named module's source scope in Performance Insights. Confirmed ownership from the current module snapshot attributes findings to their interface, partition, implementation unit or installed package. [C++ Performance Insights](cpp-performance-insights.md)

### Autoimport a symbol

Use completion for a symbol from a module tied to the active target or its installed package bindings. A verified suggestion shows the proposed import. Accepting it applies the symbol and import as one editor edit. Placement uses the supported preamble and existing import block. Ambiguous conditional placement is refused. Existing imports through re-exports count when checking visibility. clangd still supplies ordinary completion and header insertion.

For a matching unresolved symbol with a relevant clangd diagnostic, use **Show Context Actions** to review the import. **Review Duplicate Module Imports** previews repeated named imports in a compiler-confirmed contiguous block. Import sorting and unused-import removal require more evidence.

### Rename a module or partition

Open a primary interface or partition, or select it in the Modules view. Use **Rename Module** or **Rename Partition**, type over the selected name, and choose **Next**. Select an affected file to see its read-only **Before** and **After** comparison. Choose **Back** to edit the name or **Apply Rename** to apply the reviewed changes. Save edited buffers and run the normal native validation. Xmake 3.1.2 can retain old partition-dependency flags, so this workflow may need a clean build.

Plans edit confirmed declarations, imports and re-exports in the evaluated configuration. Affected inactive spellings, collisions, ambiguous providers, stale versions and read-only sources can block a plan. Open buffers stay open and closed files use the workspace command's guarded writes and rollback reporting. File names, generated sources, installed packages and `xmake.lua` stay outside these edits. The preview cannot enumerate downstream workspaces or contexts Xmake has not evaluated. Filesystem-level atomicity is unavailable.

Clangd still provides symbol rename. The fixture returned edits in a re-exported template's owning partition and its consumer. That result does not prove coverage of all consumers, package symbols or configurations.

### Select the editor analysis context

When several evaluated targets compile a file, use the status bar target widget or **Select C++ Analysis Context**. Select a target to inspect its configuration, architecture, toolchain, language standard, compile command and provider information if available. Choose **Use Context** to update the private clangd database, cancel old requests and replay open buffers. Xmake continues to use the active build configuration.

### Inspect an installed package module

Confirmed package modules appear in the package group of the Modules view. Use **Inspect Module API** when source evidence is available or **Reveal in Xrepo Package Manager** to open the installed variant and target binding. Verified module exports can participate in the same autoimport workflow. Package files remain read-only.

## Standard library and header units

The reference profile built and ran a consumer using `import std;`, `import std.compat;` and a textual C header in C++23 and C++26. A standalone Clang probe compiled and consumed a local header-unit BMI, with Clang's experimental header-unit warning. The named-module index does not treat that BMI as a named provider or replace textual includes. Standard-library source analysis uses the same output bounds as other modules. Pitstop does not synthesize `import std.compat;` based on a C library symbol's spelling.

## MCP

`module_workspace` queries dependencies. `module_semantics` accepts a full module name, optional target, symbol filter and limit. It returns the current generation, source locations, known definitions, re-exports and implementation units. External source results avoid disclosing absolute package-cache paths. `module_rename_plan` previews the same planner used by the IDE. Applying a plan remains an explicit IDE action.

## Structural refactoring and API impact

See the [native refactoring validation boundary](advanced-code-intelligence.md) for additional operations and their module placement limits.

Moving declarations across module purviews requires validating attachment, dependent lookup, linkage and build membership. Moving a template or inline definition also changes where its definition must be available. Header conversion must check existing textual consumers and macro dependencies. The verified AST and clangd interfaces cannot guarantee those transformations, so Move Declaration, Extract Module, Extract Partition and Convert Header remain deferred.

**Observed API Changes** compares two saved semantic generations of the same evaluated workspace. It reports observed exported declarations and direct re-exports that appear or disappear and lists direct workspace consumers. A signature change can appear as a removal and an addition. The comparison requires usable evidence for both re-export chains and is bounded. Complete API comparisons would also need coverage of type members, imported names and constraints. There is no ABI compatibility analysis.

## Verification and readiness

Use `ModuleSemanticEvidenceTests` and `ModuleSemanticIntegrationTests` with the reference tooling paths in `PITSTOP_XMAKE`, `PITSTOP_TEST_LLVM_MINGW`, `PITSTOP_LLVM_BIN`, `PITSTOP_CLANGD` and `PITSTOP_CLANG_SCAN_DEPS`. `PITSTOP_TEST_MODULE_SEMANTIC_SHOTS` captures light and dark Avalonia renders of actual fixture state. `PITSTOP_TEST_XREPO_SHOTS` also exercises the installed local package fixture.

Independent workspaces generated by `tools/module-scale.py` completed the native stages at four sizes. Times exclude editor startup and semantic analysis.

| Primary modules | Xmake metadata | Xmake compile database | P1689 | Pitstop graph construction |
| ---: | ---: | ---: | ---: | ---: |
| 10 | 3.14 s | 3.60 s | 0.84 s | 0.017 s |
| 100 | 4.10 s | 8.54 s | 1.11 s | 0.024 s |
| 500 | 7.09 s | 24.50 s | 2.03 s | 0.028 s |
| 1,000 | 11.56 s | 45.34 s | 3.76 s | 0.027 s |

The graph measurements used the captured dependency rows. These fixtures have independent primary modules and one resolved consumer edge, so the times do not characterize heavily connected graphs.

The opt-in editor benchmark, `ModuleScaleTests`, ran against the same configured C++23 workspaces. Cold semantic time begins after the dependency snapshot arrives. Saved refresh time starts at the edit's save and includes the new dependency scan. Autoimport and API times include editor dispatch. Working sets were sampled after first clangd analysis and include the test host, UI and other IDE state. Other verification processes were active during portions of these measurements.

| Primary modules | Cold source analysis | Saved semantic refresh | Reused ASTs | Autoimport | Open API | Editor / clangd working sets |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 10 | 1.07 s | 3.55 s | 9 | 55 ms | 57 ms | 227 / 98 MiB |
| 100 | 6.74 s | 4.93 s | 99 | 41 ms | 51 ms | 230 / 113 MiB |
| 500 | 78.46 s | 27.59 s | 499 | 56 ms | 89 ms | 238 / 189 MiB |
| 1,000 | 156.54 s | 132.73 s | 512 | 54 ms | 79 ms | 263 / 162 MiB |

Cold source analysis is the largest cost in the bigger fixtures. The 1,000-module warm run reached the AST cache entry limit. It still preprocesses every eligible source. One measured editor switch between two targets for a shared file took 3.93 s from selection to updated diagnostics. Header and package invalidation were checked for correctness without separate latency measurements. The benchmark recorded cached entry counts and working sets. It did not isolate the cache's memory footprint.

### Capability matrix

| Area | Status | Boundary |
| --- | --- | --- |
| Module API, implementation units and re-exports | Implemented on the reference profile | Uses saved, bounded source evidence. Imported symbols, macro-generated symbols and many type members remain outside the AST reader. |
| Symbol autoimport and diagnostics | Implemented for verified candidates | Offers import previews for known unresolved symbols. Target-dependency editing and package installation are separate explicit workflows. |
| Organize Imports | Partial | Reviews confirmed duplicate ordinary imports. Ordering and unused-import decisions require more evidence. |
| Module and partition rename | Implemented for the evaluated configuration | Unsupported spellings, ambiguous bindings and stale sources prevent application. Downstream workspaces require separate validation. |
| Context selection | Implemented for targets in the current configuration | The selected analysis command changes independently of the build profile. |
| C++ symbol refactoring | Existing clangd engine with measured coverage | No supplemental cross-workspace rename or general structural transform. |
| Graph and architectural inspections | Partial | Supports compiler dependencies, confirmed re-exports, consumers, ambiguity and duplicate-provider evidence. Cross-configuration overlays and a combined target or package relationship view remain open. |
| Public API impact | Partial | Compares observed declaration signatures and direct re-exports across two saved generations of the same evaluated workspace. |
| Package modules | Reference fixture verified | Installed source evidence and an active target binding are required for autoimport. |
| Standard library and header units | Reference standard-library builds verified. Header units experimental in Clang. | Pitstop's named-module features require separate evidence for header units and large SDK exports. |
| Unsaved cross-module propagation | Unsupported in the reference probe | The saved-interface restart remains the recovery path. |
| Incremental indexing | Partial | Reuses bounded AST results after preprocessing. Full P1689 scans preserve batch provider evidence. |
| MCP | Read-only API inspection and rename preview | The user reviews and applies edits through the IDE. |
| Structural refactorings | Deferred | The compiler and LSP interfaces do not establish the transformation and ownership guarantees needed. |

### Regression and distribution checks

The full solution passed locked restore and `just build` with warnings treated as errors. The first broad regression run timed out before the remaining workspace tests returned. It also exposed a race in the C++23 debugger case when a post-build source-analysis retry cleared the dependency snapshot. The retry now retains the graph. The focused debugger rerun passed in C++23 and C++26 and confirmed that an attached MCP client shares the LLDB session.

| Verification run | Passed | Failed | Skipped | Timed out |
| --- | ---: | ---: | ---: | ---: |
| Focused deterministic module, package, LSP and DAP coverage | 38 | 0 | 1 | 0 |
| Opt-in graph and editor scale runs | 8 | 0 | 0 | 0 |
| Phase 11 native editor and MCP workflows | 3 | 0 | 0 | 0 |
| Native workspace, Explorer, template and native MCP regression | 22 | 0 | 0 | 0 |
| Native clangd, module Explorer and module MCP regression | 9 | 0 | 0 | 0 |
| Native debugger partition and attached debugger MCP rerun | 3 | 0 | 0 | 0 |
| Native Build and Run cases reported before the broad run ended | 3 | 0 | 0 | 0 |
| Git status, terminal emulation and status line regression | 3 | 0 | 0 | 0 |
| Xrepo desktop local-repository regression | 1 | 0 | 0 | 0 |
| General-purpose UI and workspace trust regression | 14 | 0 | 4 | 0 |

The initial deterministic skip was the opt-in graph benchmark. It ran explicitly at each scale. The general-purpose batch exercised asset preview, Discord, OpenAPI requests, Dockerfile and Compose editing, and workspace trust. The remaining skips required Docker, a shell-based Docker stand-in, or a symlink privilege unavailable to the Windows test account. The Xrepo fixture verified target options, lockfiles, installed-source protection, package-module API navigation and symbol autoimport.

The native editor tests exercised confirmed APIs, declaration and definition navigation, re-exports, the missing-import quick fix, autoimport, and a clean comparison after incremental source analysis. The context test verified that the shared buffer survived the switch and that the authoritative database stayed byte-identical. The rename test checked stale-buffer refusal and performed an explicit clean build and run after each module, interface partition and internal partition rename.

### Visual verification

The native integration tests produced 34 Avalonia renders across 17 light and dark scene pairs. The reviewed contact sheets are `artifacts/phase11-shots/inspection-light.png` and `artifacts/phase11-shots/inspection-dark.png`. They cover public and internal API, re-exported declarations, symbol autoimport, import and duplicate-import previews, module and both partition rename previews, the context selector, the module graph, and stale and unavailable API states. The cycle fixture captures a failed compiler scan because Clang rejects the cycle before supplying a usable graph. The ambiguous-provider pair uses injected evaluated metadata with real P1689 scanning. The package API and completion pairs come from the installed local Xrepo fixture in `artifacts/phase11-package-shots`.

### Windows distribution

The Windows x64 packaging recipe produced an unsigned installer and portable ZIP in `artifacts/phase11-package-verified`. Its portable check isolated app state. A separately extracted copy answered real stdio requests for the module API, both confirmed implementations and the rename preview in C++23 and C++26. The portable native smoke also exercised local Xrepo, Build and Run, and LLVM-MinGW 23.1.6 LLDB with advanced inspection and process shutdown. Installer execution was outside the Phase 11 distribution check.

### Phase 12 readiness

The verified core workflows can be reviewed on the Windows reference profile. Phase 11 acceptance remains partial for general import organization, broad clangd cross-module symbol rename coverage, graph relationship and configuration overlays, and full per-file dependency scan reuse. The latter needs provider bindings equivalent to the complete P1689 scan. Unsaved cross-module propagation remains open because clangd's document overlay did not update the tested consumer. Structural transformations remain deferred because the available compiler evidence cannot validate changes to attachment, linkage and build membership. The roadmap remains at Phase 11 pending resolution or explicit acceptance of these boundaries.
