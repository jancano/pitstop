# Advanced C++ code intelligence

The native refactoring catalog is in `Pitstop.Cpp.Refactorings`. Refactor This and Context Actions discover operations from the active clangd document and the native project's evaluated compilation context. The same planner serves `cpp_refactoring_plan`. It uses local compiler evidence and works without an AI provider.

## Plan and review a change

1. Open a source file in a trusted CMake or Xmake project and wait for clangd to attach.
2. Select code or place the caret on the applicable declaration. Open **Refactor This** or **Generate** and choose an offered operation. For a new local name, confirm the suggestion or enter your own before opening the preview.
3. Review the files in the diff and the provider and target named above it. For applicable changes, the preview shows existing static Performance Insights that intersect the edit.
4. Choose **Apply Refactoring** to update the open buffers. Save explicitly when ready to build. If the file, the active context, or workspace trust changes, request a fresh preview.

The plan captures the workspace root, provider, target, editor versions, source snapshots, per-file contexts and replacements. Plans accept existing open workspace sources with a single authoritative context. They reject overlapping ranges, package and read-only files, CMake-generated sources, and sources inside native build directories. Applying a plan preflights every open buffer and uses the existing workspace-edit and editor command recording infrastructure.

The planner captures and validates clangd's `workspace/applyEdit` messages without applying them. Selection-local operations request an AST bounded by the containing source function or record and use clangd references where the transformation needs them. Validation runs Clang against edited copies in a private VFS overlay with the evaluated provider arguments. It rejects commands outside the native replay allowlist and uses no production build outputs. Syntactic acceptance establishes that Clang accepts the proposed source in that context. Behavioral claims require separate evidence.

## Operations and boundaries

| Workflow | Scope |
| --- | --- |
| Extract Variable | Select a built-in arithmetic subexpression in a direct return or local initializer. The planner previews the clangd edit. |
| Extract Local Function | Select a complete arithmetic return expression. The planner can extract it into a local lambda. |
| Extract Function | Select a complete arithmetic return expression in a `static int` function. The planner can introduce an internal helper when the only inputs are its plain `int` parameters. |
| Introduce Constant | Select a plain positive decimal `int` literal in a simple return or local initializer. The result uses a local `constexpr int` and preserves the original prvalue type. |
| Inline Variable | Select the declaration of a plain integer local initialized by a literal and used once as the direct value of a return. |
| Swap Parameters | Select the name of a `static int` definition with two plain integer parameters. The planner requires direct calls with two integer literals and rejects other known references. |
| Safe Delete | Select an integer local initialized by a literal. The planner requires both clangd references and its enclosing AST to show no uses. |
| Generate Constructor | Select a class or struct that clangd accepts for its memberwise-constructor operation. |
| Generate Special Members | clangd supplies declarations for implicit members when it offers the action. Review changes to construction and assignment behavior before applying. |
| Generate Equality and Getter | Plain structs whose members are integer fields. Defaulted equality requires C++20. Select a field for its getter. |
| Declare Virtual Overrides | Uses clangd's pure-virtual tweak. Verified placeholder bodies become declarations for the developer to implement. |
| Generate Definition | Eligible `static void` declarations can receive an empty body with a TODO. Complete the body before relying on its behavior. |
| Move Definition to Implementation Unit | Open the published primary interface and its single empty implementation unit in the same target. Select an exported free function with a plain integer signature. The preview keeps the export in the interface and validates the relocated definition with a private BMI. |

General Inline Function, public change signature, standalone field or function removal, file operations and cross-context edits still need stronger semantics. Module placement is limited to the validated pair. Template, inline, namespace-changing and dependency-heavy definitions require additional evidence. Existing module and partition rename and conservative duplicate import organization use their existing compiler-evidence workflows.

## Inspect and modernize

**Code Analysis** uses the curated clang-tidy metadata and filters it against the checks advertised by the selected installed executable, the active C++ standard and the inspection profile. Choose the **Modern C++** inspection profile to analyze selected modernization rules. **Review Cleanup** offers Safe Cleanup, Modern C++, and Modules Cleanup. Review the diff for each file and uncheck individual corrections or whole files before applying. Shared sources require results for every evaluated target and equivalent groups of edits across those results.

Pitstop reads structured clang-tidy diagnostics and writes only through the reviewed edit pipeline. The optional clang-tidy probe captures `modernize-use-default-member-init` emitting one group with a field edit in `settings.hpp` and an initializer removal in `settings.cpp`. That group needs source and context validation for the header before either edit can be offered. These groups are currently withheld. Cleanup can review independent corrections collected from multiple translation units.

## MCP and worktrees

Call `cpp_refactoring_plan` with a workspace-relative file, one-based coordinates and an optional operation ID. Without an operation ID the tool lists actions. Use `name` when the operation introduces a local identifier. A plan returns the validated edits, relative affected paths, document versions and source digests. It respects the task's worktree and trust and exposes no mutation through its read-only endpoint. Open the reviewed action in the IDE to apply it.

## Compiler capability probe

Run `tools/cpp-refactoring-probe.py` with `--clangd` pointing to the installed executable and `--output` set to a scratch directory. Add `--clang-tidy` with the matching executable to capture the cross-file export. The Windows LLVM-MinGW 23.1.6 run captured stable tweak IDs for extract variable, memberwise constructor, special members and pure virtual overrides. Clangd supplied no extract action for the tested statement block, and no direct change signature, delete or definition-generation action on the tested declarations. The probe records `workspace/applyEdit` payloads without changing the opened source. An extraction may arrive together with formatter replacements. Pitstop checks the generated declaration and use and keeps the editor's existing indentation. The protocol timings cover the compiler requests on a small fixture.

The examined LLVM-MinGW distribution provides clangd and clang-tidy. Compatible LibTooling development archives and `clang-refactor` were absent from this distribution. Pitstop currently uses clangd's selection AST and the existing Clang replay pipeline. [clangd protocol](https://clangd.llvm.org/extensions.html) · [Clang refactoring engine](https://clang.llvm.org/docs/RefactoringEngine.html)

## Verification

The reference configuration is Windows x64, LLVM-MinGW 23.1.6 and Xmake 3.1.2. The CMake tests use Ninja with the same LLVM compiler. The native fixtures exercise the evaluated provider, clangd, the real review UI and actual builds. Set `PITSTOP_TEST_LLVM_MINGW` to the LLVM-MinGW root and `PITSTOP_XMAKE` to `xmake.exe`. CMake and Ninja must be discoverable. Enable screenshots with `PITSTOP_TEST_MODULE_SEMANTIC_SHOTS`.

- `CppRefactoringIntegrationTests` covers CMake and Xmake C++23 applications and a CMake named-module project. The scenarios check compiler edits, plan discovery through an actual MCP connection, stale previews, short-circuit evaluation, unchanged files before save, and application execution before and after refactoring.
- `CppInspectionTests` runs real clang-tidy on C++17, C++23 and C++26 Xmake fixtures. It checks a modernization pass, individual correction selection, a multi-file cleanup review and native building.
- `AmendCommitProjectionTests`, `AgentNativeWorktreeTests`, `AgentWorktreeTests`, `AgentProtocolTests` and `AgentEventQueueTests` exercise Git, scoped MCP and agent regressions. Provider protocol fixtures run locally. The authenticated Codex test requires opt-in.

The light and dark captures use the native Avalonia controls with real CMake and Xmake fixtures. They include the extraction review, module relocation and modernization Cleanup. The test matrix does not cover every refactoring action or preview state.

## Acceptance and readiness

| Area | Status | Boundary |
| --- | --- | --- |
| Refactor This, edit planning and stale-plan rejection | Implemented and exercised | The plan requires authoritative source contexts and handles open editable files. |
| Local AST transformations and code generation | Bounded support | The operation table specifies the accepted forms. Full statement extraction, Inline Function and public or overloaded signature changes are outside the verified scope. Virtual overrides generate declarations that the developer implements. |
| Module definition placement | Verified | The CMake exported definition fixture builds and runs after relocating the definition. General relocation, export and make-internal refactorings are deferred. |
| Inspections and cleanup | Partially supported | Safe, Modern C++, and Modules profiles are available. Performance and custom cleanup profiles and atomic cross-destination clang-tidy groups remain pending. |
| MCP and worktrees | Verified for read-only planning | The IDE and MCP use the same planner. Editor review and apply are local. Agent mutation and tool-assisted refactoring review are deferred. |
| Symbol navigation and broad regression | Existing workflows retained | This phase adds no new symbol navigation behavior. The verification filters cover the affected areas. |

Phase 12.75 readiness is pending the remaining Phase 12.5 acceptance work, including cross-destination corrections, broader semantic operations and their validation, and the complete visual and performance matrices.
