# C++ Code Intelligence

Pitstop uses the selected native compilation row to inspect a translation unit. The editor, Code Analysis window and MCP read the same inspection snapshots. The ordinary clangd server still owns compiler diagnostics, completion and language-server actions.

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

The Windows x64 portable smoke test connected through stdio MCP using an isolated settings directory. Trusted Xmake context was ready 5.371 seconds after launch. Two explicit clang-tidy queries on a C++23 unit including `<vector>` took 0.721 and 0.620 seconds and returned the same `nullptr` replacement. Each query reran analysis. The source remained unchanged and the process exited when stdin closed. The existing portable packager checked state isolation, and the unsigned installer was generated. The ZIP contains YamlDotNet and otherwise uses the existing native payload. It contains no LLVM SDK, clang-tidy binary or compilation database.

The portable also ran [`tools/performance-mcp-smoke.py`](../../tools/performance-mcp-smoke.py) with the same sampled translation units and reference tools as the earlier [Performance Insights baseline](cpp-performance-insights.md). Each scale contains independent C++23 modules. The script queried ten units and checked both compiler evidence and warm snapshot generation. Warm times below are arithmetic means from the raw results. Configuring Xmake is measured separately from opening the trusted context. Cold analysis is the sum of the ten first requests.

| Modules | Xmake configure before → after | Ready before → after | Cold analysis before → after | Warm query before → after |
| ---: | ---: | ---: | ---: | ---: |
| 10 | 1.49 → 1.58 s | 9.95 → 12.50 s | 1.84 → 1.67 s | 1.28 → 1.45 ms |
| 100 | 1.41 → 2.91 s | 19.55 → 20.75 s | 1.88 → 1.23 s | 1.45 → 0.89 ms |
| 500 | 1.67 → 3.48 s | 36.52 → 56.03 s | 3.41 → 3.83 s | 2.04 → 1.57 ms |
| 1,000 | 1.94 → 2.29 s | 79.42 → 126.02 s | 3.80 → 6.45 s | 0.89 → 1.67 ms |

Startup is slower in the recorded after runs, especially at 500 and 1,000 modules. The historical baseline and this run were sampled once per size. The measurement cannot isolate the cause of the slowdown. The result verifies sampled Performance Insights reuse through MCP. Workspace-wide inspection throughput, memory, incremental edits and mixed-provider scheduling still need controlled measurements.

## Regression results

Locked restore, `just build` and `just notices` completed. The full unit suite reported 694 passed and seven skipped. The skipped cases require a different platform or opt-in compiler and scale fixtures. The three additional inspection integration cases passed with Xmake and LLVM-MinGW in C++17, C++23 and C++26. They exercised structured findings, a real MCP client, unsaved buffers, reviewed single-file fixes and two-file cleanup. A recorded compilation database test verified the effect of two rule options using clang-tidy without Xmake objects.

The repository runner passed all five `InspectionCatalogTests`. Its additional `CppInspectionTests` invocation reached the outer command deadline. Direct runs of the three native inspection cases completed on the final build.

The shared clangd context, compiler-confirmed module API and re-export autoimport, interactive Xmake Build and Run, LLDB launch and local Xrepo workflow each passed. Both native Performance Insights cases passed. An earlier Performance Insights attempt hit the test runner deadline. The isolated rerun finished in 149 seconds. The Xrepo test wrote a successful final test result before its command monitor expired during teardown. The combined module semantic regression command reached its deadline without publishing a summary. The isolated module and partition rename test also reached its 300-second deadline without a result. A current end-to-end rename, rebuild and run remains unverified.

Fourteen screenshots in `artifacts/phase1175/galeria.html` show the analyzed file, hover, Context Actions, correction preview, cleanup review, stale state and inspection settings in both themes. The screenshots use the live Xmake inspection fixture. The portable smoke test started the archived application with a separate state directory and closed it after a real MCP exchange. The Windows installer was built. The installed application was outside this verification.

## Capability and verification matrix

| Area | State |
| --- | --- |
| Provider-neutral analysis | Verified with the LLVM-MinGW toolchain and a recorded authoritative database that uses no Xmake objects. The IDE adapter currently loads Xmake workspaces. |
| C++17, C++23 and C++26 | Verified with real Xmake projects, structured fixes, Context Actions, reviewed edits and actual MCP connections. |
| Security and lifecycle | Verified that untrusted replay and a project response file are refused. A temporary source overlay and a project-local `.clang-tidy` file with invalid extra arguments were included in the native test. |
| Profiles | Built-in profiles, file import and export, user and project settings, effective origin, severity and three verified rule options are implemented. Temporary analysis profiles remain open. |
| Cleanup | Verified on a target with two files. The open file kept its change in the editor and the closed file used a recorded write. Cross-file clang-tidy replacements and aggressive cleanup remain unsupported. |
| Scope and coverage | The explorer schedules one item at a time and reports the status of attempted units. Named module scope depends on current module evidence. A complete native walkthrough of cancellation and resumed workspace analysis at scale remains open. |
| Visual verification | The local gallery under `artifacts/phase1175` uses real Xmake inspection data in both themes. Additional module, missing-analyzer, progress and conflict scenes remain open. |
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

The provider-neutral inspection input is ready to prototype with CMake File API recordings. Phase 11.75 acceptance remains partial and production CMake integration has not started.
