# C++ performance semantics probes

The Windows x64 references are Xmake/Xrepo 3.1.2 and LLVM-MinGW 23.1.6 at `5b10d2d74929eae78912771222c9855af97496f4`. The installation contains the Clang driver, clangd, clang-tidy, clang-scan-deps and the Clang Static Analyzer. It has the Clang C++ runtime DLL and libc++ headers. The installed tree lacks the Clang SDK headers and import libraries for a supported LibTooling helper. Phase 11 uses the compiler executable and its JSON AST in the same referenced installation.

Locked restore and the complete solution build passed before the changes. The build reported zero warnings and errors and took 139 seconds on this run.

## Reproduce

```powershell
python tools/performance-semantic-probe.py --llvm <llvm-root> --xmake <xmake-executable> --output artifacts/perf-23 --standard 23 --keep-ast
python tools/performance-semantic-probe.py --llvm <llvm-root> --xmake <xmake-executable> --output artifacts/perf-26 --standard 26 --keep-ast
```

The probe creates a fresh fixture, configures and builds it, runs the consumer, exports the authoritative compilation database, and captures the compiler version, installed inspection lists, AST evidence and command timings. The optional complete ASTs can contain SDK source paths and should stay local.

The reference's `mingw32-common.cfg` selects libc++. `--no-default-config` also removes that library selection. Passing `-stdlib=libc++` explicitly reproduced the compiler's header lookup while avoiding default configuration replay. C++23 and C++26 both built and ran. The two Xmake contexts for `shared.cpp` produced different ASTs from their evaluated definitions.

## Structured observations

| Operation | Clang evidence |
| --- | --- |
| Copy and move construction | `CXXConstructExpr.ctorType.qualType` records the selected signature, such as `void (const Record &)` or `void (Record &&) noexcept`. The expression does not carry a constructor declaration ID. A forwarding overload can require separate declaration evidence. |
| Copy and move assignment | `CXXOperatorCallExpr` has a `DeclRefExpr` for its selected `operator=` plus receiver and operand nodes. The selected method type and first parameter distinguish the verified cases. |
| Ineffective move | The `std::move` call resolves to the libc++ template through the referenced and found declarations. Its enclosing construct selects a copy for const and copy-only cases. A reference argument is a separate case. |
| Elision | A same-type prvalue return lacks an intervening selected copy or move. `VarDecl.nrvo` identifies a candidate and the return AST can still show a fallback constructor. Explicit `std::move` removed the candidate in the fixture. |
| Storage and lifetime | `VarDecl.storageClass`, `tls`, declaration context and reference type distinguish the tested storage durations and bindings. `MaterializeTemporaryExpr.storageDuration` and `extendingDecl` carry evidence about a temporary. `CXXBindTemporaryExpr` carries cleanup evidence. |
| Allocation | `CXXNewExpr` distinguishes array and placement forms and reports the selected allocation function. The real plain placement overload has `void *(std::size_t, void *) noexcept`. Nothrow uses a different resolved overload. The custom class overload's storage behavior cannot be inferred from the expression. |
| Library effects | Calls reference AST declaration IDs. Vector growth and string append resolve to member declarations under the installed libc++ tree. The fixture's unrelated `malloc` and `vector::push_back` resolve to different declarations. |
| Lambda captures | A `LambdaExpr` includes capture initializers, which can contain ordinary copy or move construction. Clang also emits closure machinery and the body. An occurrence must not be counted twice based on those children. |
| Coroutines | The expanded fixture emits `CoroutineBodyStmt` plus generated frame machinery. The body node alone establishes coroutine semantics. It cannot establish a physical frame allocation or its size. |
| `import std` | With an existing BMI, both modes emitted the consumer's AST. The member expression for `push_back` referenced a declaration ID absent from the emitted `TranslationUnitDecl`. Repeating C++23 with `-ast-dump-all=json` returned the same 16,522-byte projection and no resolved declaration for that ID. The header-based case emitted the selected declaration with its SDK provenance. |

clang-tidy advertised `performance-move-const-arg`, `performance-unnecessary-copy-initialization`, `performance-unnecessary-value-param`, `performance-for-range-copy`, `performance-no-automatic-move` and `bugprone-use-after-move`. The last check reported a later read after a `std::move` whose selected constructor was actually a copy. Preserve such results as clang-tidy's conservative diagnostics. They cannot prove a semantic move. Optimization remarks from `-O2 -Rpass=.*` included inlining decisions. They do not constitute a site-by-site allocation or copy profile.

Separate C++23 LLVM IR captures for the allocating branch of `shared.cpp` contained `_Znwy` and `_ZdlPv` calls at both `-O0` and `-O2`. At `-O2` the optimizer folded the returned value to `2`. These are generated-code observations for two commands in the disposable fixture. They cannot establish counts for an actual execution.

On the C++23 run, Clang emitted 23,316,432 bytes of JSON for the language operations in 0.267 s and 414,407,380 bytes for the library-heavy file in 2.245 s. A partition emitted about 32 KiB in 0.057 s. This measures the compiler writing to a file, excluding IDE read and classification time. Whole-document JSON buffering would be costly for large libc++ translation units.
