# C++ Code Intelligence

The [advanced code intelligence guide](advanced-code-intelligence.md) covers the compiler-backed refactoring planner and cleanup profiles added after this foundation.

Pitstop uses the selected native compilation row to inspect a translation unit. The editor, Code Analysis window and MCP read the same inspection snapshots. The ordinary clangd server still owns compiler diagnostics, completion and language-server actions.

The CMake Ninja provider supplies the same inspection interface through its evaluated File API and validated compilation database. A Windows LLVM-MinGW workspace with its binary tree outside the project returned both a real clang-tidy edit and an allocation finding. [CMake analysis walkthrough](cmake-integration.md#inspect-c-code) · [CMake verification](cmake-phase12-verification.md)

The phase started from `82e063fcd`. The existing module analyzer used Clang preprocessing and AST evidence alongside the P1689 index. Performance Insights used a separate streaming AST projection. The new provider reuses their compiler replay and lifecycle safeguards and acquires clang-tidy findings directly from its replacement reports. Existing clangd and native workspace entry points remain in use.

## Evidence and execution

| Source | Evidence | Consumer |
| --- | --- | --- |
| clangd | Live diagnostics and language-server actions | Editor and Context Actions |
| clang-tidy | Structured YAML diagnostics and replacements | Inspections, Context Actions, Code Analysis and MCP |
| Clang source and P1689 | Preprocessed imports and confirmed provider bindings | Existing Module Intelligence and duplicate-import findings |
| Clang AST projection | Resolved operations, static effects and library evidence | Performance Insights and compatible Code Analysis snapshots |

The analyzer takes an `INativeWorkspace` and chooses an authoritative command by source, selected target and output identity. The App adapter supplies the active Xmake snapshot and editor version. The core does not interpret Xmake paths for target ownership. The provider resolves ambiguous output ownership. A new provider needs an authoritative compilation database and equivalent source ownership.

Module, performance and inspection acquisition share two Clang execution slots, the existing argument allowlist, tool verification and the private overlay helper. A current inspection is identified by source, target, configuration, a source digest, document version and generation. Repeated overlapping requests for the same file and target in one window share the in-flight task. An explicit repeat runs clang-tidy again. Source changes, tracked header and BMI changes, workspace updates, compilation-context changes and profile changes clear current results. Performance evidence is reused in the results view when its source digest, target and configuration agree. The module AST fingerprint cache stays in use for its supported preprocessing cases. The two existing JSON AST projections remain separate.

clang-tidy runs from the selected Clang installation with an IDE-generated, one-row compilation database. The reproducer uses LLVM-MinGW 23.1.6. Pitstop passes its own declarative tool configuration and discovered allowlisted checks. It never passes automatic fix or plugin flags. Compiler drivers inside the project, unsupported flags, local response files and project analyzer extensions are refused. Replay clears inherited compiler option overrides. Trust is checked before launch and before publishing. The analyzer owns the temporary files and child process. A single unsaved UTF-8 source can be overlaid without saving it. Unsaved headers and updated module interfaces still need compiler support for cross-file and cross-module propagation.

The verified tool exposes `--list-checks`, `--verify-config`, `--export-fixes` and `--vfsoverlay`. Pitstop keeps clangd's `--enable-config=false`. Clang Static Analyzer check discovery works in the reference installation. Path-sensitive analysis is outside the integrated provider. The installed LLVM-MinGW tree lacks the matched LibTooling headers and SDK libraries needed to ship a compatible compact helper. See the [LLVM documentation](https://clang.llvm.org/extra/clang-tidy/) and the [local Clang probes](cpp-performance-probes.md).

The local C++23 catalog probe emitted one diagnostic from each of the nine registered clang-tidy checks. A separate Static Analyzer run emitted a 4,374-byte SARIF report for `core.NullDereference` with an event path. That experiment establishes a structured input for a future explicit-analysis provider.

## Inspect and fix code

1. Open a trusted evaluated C++ workspace. In **Settings → C++ Inspections**, choose a profile and review the effective enablement, severity and source for individual rules. Analysis after an editor pause is opt-in.
2. Open **Code Analysis** from the Code menu or Find Action. Select a current file, open files, directory, named module, target or the workspace. Use **Analyze** to start and **Cancel** to stop. Module scope requires current module evidence. Package and generated build output are excluded from editable analysis scopes.
3. Inspect the results by provider, severity and search text. Change the group order by file, target, module, rule or severity. Open a finding to navigate to its source. The progress line counts completed, limited, failed, skipped and pending translation units. The retained results are bounded to the latest 512 contexts and the list displays up to 2,000 matching findings.
4. On a line with a finding, open **Context Actions**. The selected correction's source diff appears beside the menu when the whole change fits. Use the arrow keys to compare actions and **Enter** to apply the displayed change. **Ctrl+Q** toggles the inline preview. A change without a visible inline preview opens the full review. Applying either preview checks the workspace, snapshot, editable path and document version.
5. To suppress a clang-tidy finding, select **Suppress on this line** and check the proposed `NOLINTNEXTLINE` comment. Disable the rule through a profile or project override to suppress it broadly.
6. **Review Cleanup** combines supported replacements across the analyzed part of the chosen scope and shows a diff for each affected file. The initial cleanup catalog uses `modernize-use-nullptr`. Conflicting edits and disagreement across inspected contexts are refused. Open files remain in their editor buffers and specifically approved closed files use the workspace's recorded write path. The workspace retains ordinary compiler diagnostics regardless of inspection severity.

The provider accepts replacements with exact UTF-8 boundaries in the analyzed source and converts them to UTF-16 editor offsets. A finding can contain several disjoint replacements in the same translation unit. Cross-file replacements are withheld. Existing module rename and symbol refactoring retain their own reviewed multi-file workflows.

## Profiles and project configuration

Pitstop ships Recommended, Strict, Performance, Modern C++ and Minimal profiles. Profile import and export use the same versioned JSON read by `.pitstop/inspections.json`. A project file overrides the selected user profile and then applies its category and rule settings over user overrides. Rule settings take precedence over category settings within each scope. Project configuration stays declarative. Unknown fields or rule IDs make the configuration unavailable with a diagnostic.

```json
{
  "schemaVersion": 1,
  "profile": "recommended",
  "rules": {
    "modernize-use-nullptr": { "severity": "hint" },
    "performance-move-const-arg": {
      "enabled": true,
      "options": { "CheckTriviallyCopyableMove": false }
    }
  }
}
```

The catalog exposes provider and category metadata. The active compiler standard and installed check list determine available clang-tidy checks. Provider results retain their own evidence and certainty. Existing Performance Insights settings still control its editor overlay and inlay presentation.

Supported boolean options appear on the selected rule in Settings with their effective value and origin. Project options take precedence individually over user options. They use the same validated profile schema and are translated into a private clang-tidy configuration. When the range-loop policy includes intentional copies, Pitstop shows the finding and withholds the suggested replacement. [Range-loop options](https://clang.llvm.org/extra/clang-tidy/checks/performance/for-range-copy.html) · [Move options](https://clang.llvm.org/extra/clang-tidy/checks/performance/move-const-arg.html)

## MCP

`cpp_inspections` lists the catalog and effective settings, requests one evaluated file, or returns current findings. File, target, module, provider, rule and severity filters narrow the result. `includeFixes` returns small replacement plans with the source digest and editor version. This is a read-only operation with the same trusted analysis path as the editor. Existing module and performance tools remain available.

## Measurement and backend decision

The [performance probe](cpp-performance-probes.md#reproduce) was repeated on Windows x64 with LLVM-MinGW 23.1.6 and Xmake 3.1.2. Xmake configure, build and database export took 6.816, 11.548 and 0.941 seconds respectively. Clang serialized the library-heavy translation unit to 415,100,227 bytes in 2.753 seconds. The named partition emitted 32,743 bytes in 0.074 seconds. The `import std` sample emitted 16,534 bytes in 0.130 seconds and retained the previously documented provenance gap. These figures describe compiler output and elapsed process time. They do not measure UI startup, IDE memory or a matched before-and-after optimization.

The final Windows x64 portable smoke test connected through stdio MCP using an isolated settings directory. It reached the trusted Xmake context in 6.888 seconds. Two explicit clang-tidy queries on a C++23 unit including `<vector>` took 0.796 and 0.783 seconds and returned the same `nullptr` replacement. Each query reran analysis. The source remained unchanged and the process exited when stdin closed. A second run on the final portable verified a complete ten-module graph, saved-source evidence and fresh and cached Performance Insights findings. The portable packager checked state isolation and generated an unsigned installer. The ZIP contains YamlDotNet and uses the existing native payload. No compiler SDK, clang-tidy binary or compilation database was found in its inventory.

The portable also ran [`tools/performance-mcp-smoke.py`](../../tools/performance-mcp-smoke.py) with the same sampled translation units and reference tools as the earlier [Performance Insights baseline](cpp-performance-insights.md). Each scale contains independent C++23 modules. The script queried ten units and checked both compiler evidence and warm snapshot generation. Warm times below are arithmetic means from the raw results. Configuring Xmake is measured separately from opening the trusted context. Cold analysis is the sum of the ten first requests.

| Modules | Xmake configure before → after | Ready before → after | Cold analysis before → after | Warm query before → after |
| ---: | ---: | ---: | ---: | ---: |
| 10 | 1.49 → 1.58 s | 9.95 → 12.50 s | 1.84 → 1.67 s | 1.28 → 1.45 ms |
| 100 | 1.41 → 2.91 s | 19.55 → 20.75 s | 1.88 → 1.23 s | 1.45 → 0.89 ms |
| 500 | 1.67 → 3.48 s | 36.52 → 56.03 s | 3.41 → 3.83 s | 2.04 → 1.57 ms |
| 1,000 | 1.94 → 2.29 s | 79.42 → 126.02 s | 3.80 → 6.45 s | 0.89 → 1.67 ms |

The historical runs above sampled each size once. The 1,000-module after run overlapped a native integration test. The controlled reruns below use the same generated C++23 workload and toolchain.

### Investigation of the 1,000-module run

| Isolated run | Xmake configure | Trusted context ready | Ten cold Performance Insights requests | Mean warm request |
| --- | ---: | ---: | ---: | ---: |
| Phase 11.5 reference binary | 1.922 s | 65.888 s | 3.858 s | 0.880 ms |
| Phase 11.75 reference portable | 2.069 s | 58.887 s | 2.974 s | 0.750 ms |

The 126.02-second observation did not recur in the sequential comparison. An additional staged run on the Phase 11.75 binary reached MCP initialization at 0.543 seconds, a trusted compilation context at 85.021 seconds, a complete dependency graph at 88.063 seconds and saved module semantics at 206.527 seconds. The trusted-context metric ends before Pitstop's graph scan and saved-source analysis. Saved-source analysis took about 118.5 seconds after publication of the graph in that staged run.

Use `--scale 1000 --startup-stages` with the performance smoke tool to record those milestones. In a separate run, `tools/module-scale.py --modules 1000 --targets 1 --topology independent` measured Xmake metadata queries at 10.733 seconds and compilation database export at 66.957 seconds. A standalone batched P1689 scan took 3.798 seconds. Xmake 3.1.2 collects the target's module build commands during export and its Clang rule can launch the dependency scanner for each source. The measurements identify that native export as the main cost before the IDE has a trusted compilation context. [Xmake compilation database exporter](https://github.com/xmake-io/xmake/blob/v3.1.2/xmake/plugins/project/clang/compile_commands.lua) · [Xmake Clang module scanner](https://github.com/xmake-io/xmake/blob/v3.1.2/xmake/rules/c%2B%2B/modules/clang/scanner.lua)

Running the same Xmake export again in the same workspace, with identical sources and the module dependency records retained, took 8.562 seconds. Both output directories contained the same 2,003 compilation rows after sorting. This is evidence that preparing the cold dependency records dominates the export. The IDE continues to use the provider's authoritative commands.

The contention test ran two fresh 1,000-module workspaces simultaneously with the same Phase 11.75 portable and configuration. Both initial attempts lost their compilation database. The repeat recorded workspace publication at 127.900 and 127.485 seconds respectively. Both workspaces reported that Xmake exceeded the existing two-minute limit specifically while exporting `compile_commands.json`. Performance analysis was unavailable in both runs. Those measurements describe a failed export under overlapping native work. The successful isolated runs and the warm export distinguish that contention and native setup cost from the time taken by Pitstop's later analyzers. The smoke tool retains partial measurements and the dependency diagnostic when its first source query fails.

## Regression results

Locked restore, `just build` and `just notices` completed. The full unit suite reported 694 passed and seven skipped. The skipped cases require a different platform or opt-in compiler and scale fixtures. The three additional inspection integration cases passed with Xmake and LLVM-MinGW in C++17, C++23 and C++26. They exercised structured findings, a real MCP client, unsaved buffers, reviewed single-file fixes and two-file cleanup. A recorded compilation database test verified the effect of two rule options using clang-tidy without Xmake objects.

The repository runner passed all five `InspectionCatalogTests`. Its additional `CppInspectionTests` invocation reached the outer command deadline. Direct runs of the three native inspection cases completed on the final build.

The shared clangd context, compiler-confirmed module API and re-export autoimport, interactive Xmake Build and Run, LLDB launch and local Xrepo workflow each passed. Both native Performance Insights cases passed. An earlier Performance Insights attempt hit the test runner deadline. The isolated rerun finished in 149 seconds. The Xrepo test wrote a successful final test result before its command monitor expired during teardown.

The former rename timeout was reproduced when reopening the dialog after rejecting a stale plan. The new name field had keyboard focus and an empty selection, so the test waited for the original name to become selected. The shared module and partition dialog now keeps its selection across focus transitions. The native regression enters names through keyboard input and checks the stale plan refusal and unsaved buffer, the edited declarations and references, and the build and run of each renamed project. The primary module, interface partition and internal partition cases passed in one run of 96 seconds. Six captured previews in `artifacts/phase1175-close/screenshots` were inspected in light and dark themes. [Avalonia TextBox selection behavior](https://raw.githubusercontent.com/AvaloniaUI/Avalonia/master/src/Avalonia.Controls/TextBox.cs)

The full module semantic integration suite also completed through `just test ModuleSemanticIntegrationTests 1` after the fix. The final locked restore, solution build, three native inspection cases and full unit run passed. The final unit totals were 694 passed, seven skipped and zero failed.

The C++23 inspection fixture additionally verified progressive workspace analysis with twelve named modules and two ordinary translation units. It canceled after the first module result, checked the pending count, inspected one named module with clang-tidy, and completed a new run across all fourteen units. The canceled in-flight unit stays in the pending count. The named-module and partial-coverage views were inspected in both themes at `artifacts/phase1175-close/galeria.html`.

The inspection and rename galleries use live Xmake data in both themes. The final portable ZIP and unsigned installer are under `artifacts/phase1175-close-package`. Portable startup, analysis and shutdown were verified with a separate state directory. The installer was built and its installation workflow remains unverified.

## Capability and verification matrix

| Area | State |
| --- | --- |
| Provider-neutral analysis | Verified with the LLVM-MinGW toolchain and a recorded authoritative database that uses no Xmake objects. The IDE adapter currently loads Xmake workspaces. |
| C++17, C++23 and C++26 | Verified with real Xmake projects, structured fixes, Context Actions, reviewed edits and actual MCP connections. |
| Security and lifecycle | Verified that untrusted replay and a project response file are refused. A temporary source overlay and a project-local `.clang-tidy` file with invalid extra arguments were included in the native test. |
| Profiles | Built-in profiles, file import and export, user and project settings, effective origin, severity and three verified rule options are implemented. Temporary analysis profiles remain open. |
| Cleanup | Verified on a target with two files. The open file kept its change in the editor and the closed file used a recorded write. Cross-file clang-tidy replacements and aggressive cleanup remain unsupported. |
| Scope and coverage | Verified progressive findings, cancellation with pending units, named-module inspection and a complete rerun on a 14-unit native workspace. The 1,000-module run measured publication and sampled Performance Insights. It did not run clang-tidy across all 1,001 sources. |
| Visual verification | The local galleries under `artifacts/phase1175`, `artifacts/inspection-ux` and `artifacts/phase1175-close` use real Xmake inspection data in both themes. Dedicated missing-analyzer, live progress and conflicting-edit captures remain open. |
| Semantic performance | Shared process limits, compiler discovery reuse, source overlays and reuse of existing performance projections are in place. Compact multi-projection acquisition and incremental workspace benchmarks remain open. |
| Distribution | The Windows x64 portable copy started, analyzed a real project through MCP, returned a fix plan and shut down. The unsigned installer was created. Installation, Linux and macOS verification remain open. |

## Phase 12 and 12.5 boundaries

| Area | Current boundary |
| --- | --- |
| CMake | Map File API codemodel sources and compile groups to authoritative database rows, preserving preset, configuration, target and toolchain identity. Ninja and module artifacts stay in the provider. [CMake File API](https://cmake.org/cmake/help/latest/manual/cmake-file-api.7.html) |
| Future inspection extensions | A provider supplies stable rule metadata and bounded findings with explicit evidence and edit plans. Any SDK must version those contracts and review trust before allowing extension code. |
| Introduce or extract, inline and change signature | Require resolved symbols, value category and control-flow information, complete reference coverage and validated workspace edits. |
| Safe delete and structural module changes | Require complete reference and ownership evidence, target membership, module attachment and linkage, plus a reviewed compatibility impact. |
| Code generation | Reuse clangd actions when verified. More extensive generation needs exact source ranges, declaration identities and template and overload semantics. |
| Open verification | Full cross-file clang-tidy edits, path-sensitive analysis, temporary profiles, workspace inspection performance metrics and the complete screenshot and distribution matrix remain outside the verified workflows. |

The provider-neutral inspection input is ready to prototype with CMake File API recordings. The rename regression and the 1,000-module investigation are closed. The remaining verification and unsupported capabilities are recorded in the matrix. Production CMake integration has not started.
