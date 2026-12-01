# Advanced C++ code intelligence

The native refactoring catalog is in `Pitstop.Cpp.Refactorings`. Refactor This and Context Actions discover operations from the active clangd document and the native project's evaluated compilation context. The same planner serves `cpp_refactoring_plan`. It uses local compiler evidence and works without an AI provider.

## Plan and review a change

1. Open a source file in a trusted CMake or Xmake project and wait for clangd to attach.
2. Select code or place the caret on the applicable declaration. Open **Refactor This** or **Generate** and choose an offered operation. For a new local name, confirm the suggestion or enter your own before opening the preview.
3. Review the files in the diff and the provider and target named above it. For applicable changes, the preview shows existing static Performance Insights that intersect the edit.
4. Choose **Apply Refactoring** to update the open buffers. Save explicitly when ready to build. If the file, the active context, or workspace trust changes, request a fresh preview.

The plan captures the workspace root, provider, target, editor versions, source snapshots, per-file contexts and replacements. Plans accept existing open workspace sources. Selection-local operations can also edit an ordinary source shared by two to four targets when each evaluated row resolves to its owner and the replayable compiler, flags and working directory agree. The plan records the equivalent targets and the compilation database stamp. It rejects different or ambiguous commands, overlapping ranges, package and read-only files, CMake-generated sources, and sources inside native build directories. Applying a plan preflights every open buffer and uses the existing workspace-edit and editor command recording infrastructure.

The planner captures and validates clangd's `workspace/applyEdit` messages without applying them. Selection-local operations request an AST bounded by the containing source function or record and use clangd references where the transformation needs them. Validation runs Clang against edited copies in a private VFS overlay with the evaluated provider arguments. It rejects commands outside the native replay allowlist and uses no production build outputs. Syntactic acceptance establishes that Clang accepts the proposed source in that context. Behavioral claims require separate evidence.

## Operations and boundaries

| Workflow | Scope |
| --- | --- |
| Extract Variable | Select a built-in arithmetic subexpression in a direct return or local initializer. The planner previews the clangd edit. |
| Extract Local Function | Select a complete arithmetic return expression. The planner can extract it into a local lambda. |
| Extract Function | Select a complete arithmetic return expression in a `static int` function. The planner can introduce an internal helper when the only inputs are its plain `int` parameters. |
| Introduce Constant | Select a plain positive decimal `int` literal in a simple return or local initializer. The result uses a local `constexpr int` and preserves the original prvalue type. |
| Inline Variable | Select the declaration of a plain integer local initialized by a literal and used once as the direct value of a return. |
| Inline Function Call | Select a resolved call to a same-file `static int` function whose whole definition is a literal return and which takes no arguments. The definition remains available for other users. |
| Swap Parameters | Select the name of a `static int` definition with two plain integer parameters. The planner requires direct calls with two integer literals and rejects other known references. |
| Safe Delete | Select an integer local initialized by a literal. The planner requires both clangd references and its enclosing AST to show no uses. |
| Generate Constructor | Select a class or struct that clangd accepts for its memberwise-constructor operation. |
| Generate Special Members | clangd supplies declarations for implicit members when it offers the action. Review changes to construction and assignment behavior before applying. |
| Generate Equality and Getter | Plain structs whose members are integer fields. Defaulted equality requires C++20. Select a field for its getter. |
| Declare Virtual Overrides | Uses clangd's pure-virtual tweak. Verified placeholder bodies become declarations for the developer to implement. |
| Generate Definition | Eligible `static void` declarations can receive an empty body with a TODO. Complete the body before relying on its behavior. |
| Move Definition to Implementation Unit | Open the published primary interface and its single empty implementation unit in the same target. Select an exported free function with a plain integer signature. The preview keeps the export in the interface and validates the relocated definition with a private BMI. |

Inlining with arguments or across files, public change signature, standalone field or function removal, file operations and edits across differing compiler contexts need stronger evidence. Module placement is limited to the validated pair. Template, inline, namespace-changing and dependency-heavy definitions require additional evidence. Existing module and partition rename and conservative duplicate import organization use their existing compiler-evidence workflows.

## Inspect and modernize

**Code Analysis** uses the curated clang-tidy metadata and filters it against the checks advertised by the selected installed executable, the active C++ standard and the inspection profile. Choose the **Modern C++** inspection profile to analyze selected modernization rules. **Review Cleanup** offers Safe Cleanup, Modern C++, Modules Cleanup, Performance Cleanup, and Custom. Performance Cleanup displays the enabled clang-tidy rule for ineffective moves when it supplies replacements. Custom starts with corrections unchecked. Review each diff and choose corrections or whole files before applying. Shared sources require results for every evaluated target and equivalent groups of edits across those results.

Pitstop reads structured clang-tidy diagnostics and writes only through the reviewed edit pipeline. Open both the implementation and its declared header before analyzing the implementation. Enable the `modernize-use-default-member-init` rule. For a trusted project with one target and one authoritative translation unit, clang-tidy can return a linked move from the constructor initializer to the header field. Choose **Review Fix** to inspect both diffs and apply the linked change. Both destinations must remain editable and match the analyzed UTF-8 bytes and document versions. LLVM 23.1.6 can leave a colon after removing the sole initializer. Pitstop completes the removal for the verified decimal integer shape and Clang compiles both resulting files in a private overlay. The review applies both buffer edits together and leaves saving to the developer. Projects with multiple translation units need verified include coverage before using this linked correction. Cleanup can also review independent corrections collected from multiple translation units.

## MCP and worktrees

Call `cpp_refactoring_plan` with a workspace-relative file, one-based coordinates and an optional operation ID. Without an operation ID the tool lists actions. Use `name` when the operation introduces a local identifier. A plan returns the validated edits, relative affected paths, document versions, source digests and any equivalent targets. `cpp_inspections` with `includeFixes` reports the vetted linked replacements and their source versions under `workspaceFix`. Both read-only endpoints respect the task's worktree and trust. Open the reviewed action in the IDE to apply it.

## Compiler capability probe

Run `tools/cpp-refactoring-probe.py` with `--clangd` pointing to the installed executable and `--output` set to a scratch directory. Add `--clang-tidy` with the matching executable to capture the cross-file export. The Windows LLVM-MinGW 23.1.6 run captured stable tweak IDs for extract variable, memberwise constructor, special members and pure virtual overrides. Clangd supplied no extract action for the tested statement block, and no direct change signature, delete or definition-generation action on the tested declarations. The probe records `workspace/applyEdit` payloads without changing the opened source. An extraction may arrive together with formatter replacements. Pitstop checks the generated declaration and use and keeps the editor's existing indentation. The protocol timings cover the compiler requests on a small fixture.

The examined LLVM-MinGW distribution provides clangd and clang-tidy. Compatible LibTooling development archives and `clang-refactor` were absent from this distribution. Pitstop currently uses clangd's selection AST and the existing Clang replay pipeline. [clangd protocol](https://clangd.llvm.org/extensions.html) · [Clang refactoring engine](https://clang.llvm.org/docs/RefactoringEngine.html)

## Verification

The reference configuration is Windows x64, LLVM-MinGW 23.1.6 and Xmake 3.1.2. The CMake tests use Ninja with the same LLVM compiler. The native fixtures exercise the evaluated provider, clangd, the real review UI and actual builds. Set `PITSTOP_TEST_LLVM_MINGW` to the LLVM-MinGW root and `PITSTOP_XMAKE` to `xmake.exe`. CMake and Ninja must be discoverable. Enable screenshots with `PITSTOP_TEST_MODULE_SEMANTIC_SHOTS`.

- `CppRefactoringIntegrationTests` passed five C++23 scenarios. The real CMake and Xmake applications build and run after changing the signature, extracting with a chosen name, introducing a constant, inlining a literal-returning call and an integer local, deleting a local, and applying code generation. Another scenario relocates an exported definition and rebuilds and runs its CMake consumer. Two scenarios exercise equivalent and conflicting contexts for shared CMake sources. The suite also checks a real MCP client, stale previews, short-circuit evaluation, and files staying untouched before save.
- `CppInspectionTests` passed five scenarios. C++17, C++23 and C++26 Xmake fixtures exercise modernization, custom and performance profile previews, and selection of individual corrections. A CMake and an Xmake project each exercise the linked header/source correction, its two destinations over MCP, refusal after a destination becomes read-only, explicit saving, and native compilation and execution.
- The existing Xmake rename test passed through `just test`. It reviews and applies a module rename and both interface and internal partition renames, rejects a stale preview, then rebuilds and runs each updated project.
- The final regression run passed 23 tests. It exercised a local Xrepo package recipe and bindings, LLDB through the IDE, clangd recovery, real Git and Amend projections, CMake and Xmake worktree isolation, MCP permissions, and bounded agent event delivery. One test required an opt-in authenticated Codex account and was skipped. The remaining agent protocols ran with local fixtures.
- Locked restore and `just build` completed with zero warnings and errors in the full solution build. The standard unit run passed 701 tests with eight environment-specific or opt-in skips. Earlier runs exposed clangd formatting edits during extraction, a C++23 implicit move cast during inline analysis, and clang-tidy's incomplete constructor edit. The final native suite covers those cases.

The 28 inspected light and dark pairs use native Avalonia controls with real CMake, Xmake and Git fixtures. They cover Refactor This, the applicable code-generation and local refactoring previews, module movement with static Performance Insights, linked corrections, cleanup profiles, an incompatible context, a rejected stale preview, the IDE view of a plan queried over MCP, and the Commit message buttons. The local gallery is in `artifacts/phase12.5/capturas.html`.

The local Windows x64 installer and portable ZIP for `0.3.0-alpha.1250` passed the package smoke tests. Both built and ran a CMake fixture, displayed its exported API and inspection results, returned a compiler-validated refactoring plan to a real MCP client, stopped at an LLDB breakpoint and shut down. The isolated installer test verified Start menu registration, desktop rendering, uninstall and the existing user settings hash. The packages are unsigned. The other platforms were outside this run.

## Semantic publication at scale

`CMakeScaleTests` with `PITSTOP_TEST_CMAKE_PUBLICATION_ONLY=1` measures a C++23 project with independently exported modules and a shared translation unit. The editor column measures opening the fixture and its source file. The other columns are elapsed from starting CMake configuration to each milestone. The values come from a single sequential run with the package and refactoring tests stopped.

| Modules | Editor usable | CMake evaluated | P1689 graph | Complete module API |
| ---: | ---: | ---: | ---: | ---: |
| 10 | 2.37 s | 1.72 s | 2.57 s | 3.22 s |
| 100 | 0.51 s | 1.99 s | 2.74 s | 8.78 s |
| 500 | 0.28 s | 2.38 s | 4.09 s | 33.01 s |
| 1,000 | 0.28 s | 3.19 s | 5.85 s | 63.50 s |

The first fixture includes desktop initialization. A run alongside packaging and tests reached 72.89 s for the 1,000-module API. The gap after P1689 publication includes Clang preprocessing, declaration extraction and publication. Local refactoring discovery uses the selected clangd document and runs independently of the complete module API snapshot. The clangd probe measured 0.24–0.47 ms for its action requests and 0.25–0.73 ms for selection AST requests.

The full `CMakeScaleTests` run additionally switches context, queries autoimport, opens the API window and edits a saved source and an included header. It passed at every size. The incremental results matched a clean scan at 100 modules. The memory column is the cumulative peak working set of the headless desktop test process.

| Modules | Context switch | Autoimport | API window | Saved edit | Header edit | ASTs reused per edit | Desktop peak | Semantic database |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 10 | 1.11 s | 159 ms | 98 ms | 1.28 s | 1.00 s | 9 | 252 MiB | 10 KiB |
| 100 | 0.49 s | 42 ms | 42 ms | 4.53 s | 4.07 s | 99 | 297 MiB | 80 KiB |
| 500 | 0.57 s | 38 ms | 63 ms | 17.87 s | 17.67 s | 499 | 304 MiB | 390 KiB |
| 1,000 | 0.67 s | 29 ms | 61 ms | 44.81 s | 45.13 s | 511 | 316 MiB | 783 KiB |

This full run published the 1,000-module graph in 5.55 s and the complete API in 68.77 s. The AST cache remains capped at 512 entries. A separate direct Clang syntax check of a traditional C++23 source using libc++ containers and ranges reached 77 MiB observed peak working set, sampled every 20 ms. The two-worktree regressions validate independent progress and isolation. The measurements do not establish a speedup over an earlier phase or cover compiler memory for every workspace shape.

The small shared CMake source fixture records selection to discovery, planning with compiler validation, and first preview. One run recorded 32.36 ms, 93.11 ms and 47.93 ms respectively. The final suite, with the Windows packaging run in parallel, measured 31.48 ms, 497.53 ms and 34.61 ms. These are individual samples and include the Avalonia test harness where the step crosses the UI. Set `PITSTOP_TEST_REFACTORING_TIMINGS` to capture a new sample.

## Acceptance and readiness

| Area | Status | Boundary |
| --- | --- | --- |
| Refactor This, edit planning and stale-plan rejection | Implemented and exercised | The plan requires authoritative source contexts and handles open editable files. CMake supplies explicit generated-source metadata. Xmake exclusions cover its known build and metadata directories. |
| Local AST transformations and code generation | Bounded support | The operation table specifies the accepted forms. Arbitrary statement extraction, inlining with arguments, and public or overloaded signature changes are outside the verified scope. Virtual overrides generate declarations that the developer implements. |
| Module definition placement | Verified | The CMake exported definition fixture builds and runs after relocating the definition. General relocation, export and make-internal refactorings are deferred. |
| Inspections and cleanup | Verified for supported rules and projects | Five cleanup profiles and a combined header/source fix are available. Broader linked edits require complete include and context evidence. |
| MCP and worktrees | Verified for read-only planning | The IDE and MCP use the same planner. Editor review and apply are local. Agent mutation and tool-assisted refactoring review are deferred. |
| Symbol navigation and broad regression | Existing workflows retained | This phase adds no new symbol navigation behavior. The verification filters cover the affected areas. |

The Windows x64 reference profile is ready for Phase 12.75 within the supported ranges above. Unresolved references, differing compilation contexts and incomplete include coverage remain reasons to withhold a change. Future extensions can broaden the evidence without changing the existing preview, trust, and document-version boundaries.
