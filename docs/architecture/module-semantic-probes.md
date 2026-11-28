# Phase 11 semantic capability investigation

The Windows x64 reference run used Xmake/Xrepo 3.1.2, LLVM-MinGW 23.1.6 at LLVM commit `5b10d2d74929eae78912771222c9855af97496f4`, and libc++. Both C++23 and C++26 configured, built, and ran the local fixture successfully. Its consumer calls an exported function template through a re-exported interface partition. It also accesses ordinary headers and calls functions defined in two separate implementation units.

## Reproduce

```powershell
python tools/module-semantic-probe.py --llvm <llvm-root> --xmake <xmake-executable> --output artifacts/phase11-probe-23 --standard 23
python tools/module-semantic-probe.py --llvm <llvm-root> --xmake <xmake-executable> --output artifacts/phase11-probe-26 --standard 26
```

Each command copies the fixture into a fresh output directory, configures and builds it explicitly, runs the consumer, and captures compiler output and the stdin/stdout LSP transcript. The source overlay experiment writes only to that disposable copy. `lsp.json` records the request results and `lsp-trace.json` records notifications and their versions. The report includes compile commands and source paths, so keep it local when capturing anything beyond the bundled fixture.

Add `--pitstop <Pitstop.exe>` to also verify the selected binary through stdio MCP. For this mode use a fresh output directory outside any Git working tree, such as under `$env:TEMP`. The probe creates an isolated state directory and trusts only the disposable fixture. It checks re-exported symbols, both implementation units and a read-only rename preview before closing the MCP connection.

## clangd 23.1.6 results

Both language modes produced the same observed results with `--experimental-modules-support`, a private compilation database, and Xmake BMI flags removed from that database. The initial consumer had no diagnostics.

| Request | Observed behavior |
| --- | --- |
| Completion | `phase_api::twi` produced `twice(T value)` with the module imported. No `additionalTextEdits` were returned. Without the import it produced no items. |
| Code actions | Neither the incomplete qualified-id nor the undeclared namespace diagnostic carried an import fix. |
| Document symbols | The primary exposed overloads, a type alias and namespace scopes. The outline contained no export-visibility or module-ownership field. An implementation unit exposed `phase_api::total` as a symbol. |
| Workspace symbols | `overload` returned two entries. `twice` and `Record` returned entries. Searching for the module name `phase.evidence` returned none. |
| Declaration and definition | Both resolved `twice` in the consumer to the owning interface partition. Definition on the module name in `import phase.evidence;` returned no locations in this request. |
| References | From the consumer, clangd found the declaration and that use of `twice`. For `Record` it found the primary declaration, a parameter type, and the consumer use. Coverage beyond these occurrences is unverified. |
| Rename | Renaming `twice` in the consumer returned edits to its use and the partition declaration. This does not establish whole-workspace coverage. |
| `textDocument/symbolInfo` extension | `twice` returned a symbol and its namespace container. It did not report the module that exported or re-exported the symbol. |
| Unsaved provider overlay | `didChange` added `phase_probe_new` to the provider outline. Completion for it in the importing consumer remained empty. |
| Saved provider with the same server | A disk write, `didSave`, watched-file notification and consumer edit still produced no completion for the added symbol in the same server. The existing Pitstop server restart on a saved interface remains important. |

Representative result for an imported symbol:

```json
{
  "completionLabel": " twice(T value)",
  "definition": {"file": "surface.cppm", "line": 7, "character": 6},
  "additionalTextEdits": null,
  "renameFiles": ["consumer.cpp", "surface.cppm"]
}
```

LLVM documents this clangd module mode as experimental. The installed server advertised general LSP operations. The fixture distinguishes actual behavior from that advertisement. [clangd features](https://clangd.llvm.org/features)

The expanded overlay probe edited both the provider and the external consumer in memory. C++23 and C++26 produced the same results.

| Unsaved change | Consumer observation |
| --- | --- |
| Add a field to the exported `Record` | Completion for the new field was empty. |
| Add a re-export of `phase.standalone` | Completion returned two `sizeof` keywords and no `Size` alias. |
| Remove the `marker` declaration | The consumer still suggested `marker`. |
| Add a parameter to `read(Record)` | Signature help returned no signatures in the edited consumer at that request position. |
| Add `detail_bonus` to the internal partition | Completion in the implementation unit returned no matching symbol. |
| Edit the primary and partition overlays together | The external consumer did not see the newly exported partition function. |

## Clang evidence

- P1689 provides the compilation dependency graph. It does not identify the reason a requirement exists or distinguish a re-export from an ordinary import.
- Clang `-E` emitted `export __preprocessed_import :surface;` and `__preprocessed_module phase.evidence;`. It retained source line markers, skipped inactive branches, and emitted the conditional import when the matching compile definition was active. The markers must be mapped back to exact source spelling before editing.
- A separate single-unit fixture compiled a private module fragment with both `-std=c++23` and `-std=c++26`. Both preprocessor runs emitted `__preprocessed_module :private;` before the private definition.
- A successful `-fsyntax-only -Xclang -ast-dump=json` returned explicit `ExportDecl` nodes for the export block and exported namespace. It contained distinct `mangledName` and `type.qualType` values for the overloads. Non-exported declarations were outside the export wrappers. `ImportDecl` did not carry the name or an export flag. The implicit import in an implementation unit pointed at the `module` declaration token. Named module declarations were absent from the JSON AST.
- `-extract-api` did not provide a usable module API on this profile. It failed on module-interface inputs and emitted preprocessed text for the ordinary fixture source inputs.
- LLVM-MinGW exposed the Clang C++ DLL but shipped neither the Clang AST SDK headers nor `libclang.dll` in this installation. A dedicated LibTooling helper would require a matched SDK, a reviewed distribution payload and a versioned protocol. Clang does not promise a stable JSON AST schema across major releases. [Clang JSON AST dumper source](https://clang.llvm.org/doxygen/JSONNodeDumper_8h_source.html)

## Baseline timings

Elapsed wall time in seconds. The two probe processes ran concurrently on the reference machine. These are fixture timings, not a performance comparison.

| Standard | Configure | Build | Run | Export compilation database |
| --- | ---: | ---: | ---: | ---: |
| C++23 | 2.24 | 6.94 | 1.20 | 1.83 |
| C++26 | 1.86 | 7.60 | 1.03 | 2.00 |

The C++23 per-unit AST processes took 0.05–0.07 seconds and returned approximately 6–43 KB of JSON. This excluded Xmake and tested a fixture with existing Xmake BMIs. Larger workspaces and incremental equivalence require separate measurement.
