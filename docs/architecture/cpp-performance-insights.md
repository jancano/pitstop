# C++ Performance Insights

Pitstop uses the installed Clang to identify source-level C++ operations in the active native compilation context. Evidence for selected copies, moves and storage is distinct from library behavior, possible runtime effects and optimization opportunities. Runtime counts and physical memory placement need separate evidence.

The verified profile is Windows x64 with LLVM-MinGW 23.1.6 and libc++. It includes Xmake/Xrepo 3.1.2 and the CMake 4.3.1 Ninja provider. A CMake command awaiting module maps needs a build before it can supply complete compiler evidence. Files without an eligible command show an unavailable state. [Compiler and analyzer probes](cpp-performance-probes.md) · [CMake verification](cmake-phase12-verification.md)

## Use Performance Insights

- Choose **View → Toggle C++ Performance Overlay** while editing a source in a trusted, configured Xmake or CMake workspace. The temporary overlay uses solid underlines with details on hover. It includes quiet facts such as storage duration, trivial copies and reference binding. Toggle it again to use your saved preferences.
- In **Settings → C++ Performance Insights**, enable automatic analysis, choose underlines, hints, both or Explorer only, and select inspection groups. **Include low-impact details** enables additional storage, lifetime and reference annotations. Automatic analysis and visual hints are off initially.
- Hover a marked expression or hint. The card explains the operation and the evidence. Inspect the initialization around `std::move` to see whether Clang selected a copy, move or reference binding. **Named return value candidate** means optional elision. **Direct construction from a prvalue** shows where the language constructs the destination directly.
- Open **View → Performance Insights**, choose a scope, then **Analyze**. Search by name, file, type or finding, or filter by category or evidence. Select **Go to Source** for the site and **Go to Declaration** when available. Counts describe static findings. A workspace pass is explicit and bounded to 80 files. Narrow the scope to inspect other files.
- Filter **Allocation** or **Reallocation** to inspect effects for facilities such as `make_shared`, `vector::push_back` and PMR. The explanation identifies deciding conditions. An automatic `std::vector` object can own allocator-managed storage with a separate lifetime. Filter **Temporary** to inspect materialization and lifetime extension.
- Use **Inspect Performance** in the Module API dialog or **Inspect Module Performance** in the Modules tree. Analyze the module scope and group by source unit, module, package or function. Findings belong to operations observed in those source units.
- Use **Select C++ Analysis Context** to select the target for a shared translation unit. Performance findings follow the editor's selected target. The active Xmake build configuration remains separate.

At a verified ineffective move, **Show Context Actions** can offer **Review removal of ineffective move**. It applies to a contiguous `std::move(name)` around a const lvalue only when private Clang replay selects the same source-declared copy constructor with the proposed edit. The preview requires confirmation and checks the document version again before applying. Package sources remain read-only.

## Analysis and evidence

`Pitstop.Modules.Performance` projects Clang 23.1.6 JSON into source expressions and resolved declarations. `ModuleSemanticAnalyzer` shares Phase 11's authoritative compilation-row reader, safe flag replay, compiler identity and UTF-8 offset conversion. The native workspace supplies target and configuration. The current Phase 11 snapshot supplies confirmed module, partition, implementation-unit and installed-package ownership. Clang's AST supplies operations and locations. P1689 supplies dependency evidence.

The projector streams past SDK declarations and retains source nodes and selected declaration metadata for all inspection groups in one compiler run. Editor ranges are UTF-16. Separate declaration links retain compiler byte offsets and convert them during navigation. Macro spelling or expansion locations, incomplete references and unsupported template shapes can be omitted. Repeated findings for the same operation, type, range and function are deduplicated.

| Evidence | Meaning |
| --- | --- |
| Clang semantic evidence | The compiler selected a source operation, such as copy construction, storage or materialization. |
| Library contract | The relevant declaration resolves in the verified SDK. The contract may describe a confirmed action, a conditional effect or a possibility. |
| Declared library model | The project's schema matches a resolved qualified name and Clang-rendered signature. The claim comes from the project model. |
| Optimization opportunity | The selected operation or candidate matters to an optimization. This does not establish generated-code behavior. |
| Unknown effect | Clang establishes a selection whose implementation effect is uncertain, such as a custom allocation function. |

A selected move may allocate or release storage through its implementation. Vector growth depends on existing capacity and the allocator. Shared pointer copies can update ownership bookkeeping without copying the pointee. Copy depth requires evidence from the selected implementation.

The negative fixtures cover a forwarding constructor selected in place of a copy, a reference bound to an unrelated `move`, a `new` expression in an unevaluated `sizeof`, an unrelated `malloc` and `vector::push_back`, and the standard non-allocating placement overload. Reference binding, trivial copies and possible growth retain their individual evidence. Suppressing unsupported macro and imported declaration shapes can omit real sites. The validation applies to the stated test cases.

### Local library effects

The version 1 built-in catalog covers selected libc++ and MinGW allocation functions, container growth, strings, callable type erasure, smart pointers and allocator operations. It preserves custom allocator behavior and uses no assumed small-buffer capacity. `fmt` supports allocator-dependent buffers. spdlog's asynchronous backend has queue state that affects its behavior. These libraries have no automatic effects until resolved versions, variants and overloads have been verified. [fmt allocator API](https://fmt.dev/latest/api/#custom-allocators) · [spdlog asynchronous logging](https://github.com/gabime/spdlog/wiki/Asynchronous-logging)

Create `.pitstop/performance-models.json` to declare an effect for a local library. Copy the exact Clang-rendered signature, including qualifiers. Models are bounded to 64 entries and 32 KiB. Supported effects are `allocation`, `reallocation` and `ownership`.

```json
{
  "schemaVersion": 1,
  "models": [
    {
      "function": "app::memory::allocate_buffer",
      "signature": "void *(int)",
      "effect": "allocation",
      "description": "The configured memory resource may request storage."
    }
  ]
}
```

The model matches the selected declaration and signature. The tooltip labels it **User-declared effect**. Invalid models leave built-in analysis available. Models contain data only.

### Capability and limitation matrix

| Area | Supported evidence and remaining boundary |
| --- | --- |
| Allocation and storage | Scalar, array, nothrow and aligned new, standard placement, custom allocation functions, selected C allocations, and automatic, static, thread and subobject storage. Current AST evidence cannot establish exact type layouts, aggregate resource sizes or physical placement. |
| Copy and move | Selected constructors and assignments when the AST supplies a usable signature and type. References and `std::move` have separate facts. Ambiguous type and forwarding-constructor shapes can be omitted. |
| Temporaries and lifetime | Materialization, lifetime extension, conversions, delete and temporary cleanup. General RAII release and branch-sensitive moved-from ownership remain open. |
| Elision | Same-type direct prvalue construction and Clang's NRVO candidate flag with its fallback. Generated-code decisions are separate. |
| Library and ownership | Verified factories, growth effects and ownership models for resolved SDK declarations. Existing BMIs let Clang analyze users of `import std`. The reference AST omitted the imported declaration behind `push_back`, so that call cannot receive the header-based model solely from its name. |
| Calls and templates | Up to two resolved direct calls per allocation propagation path in one translation unit. Call graph completeness, cross-module propagation, indirect calls and unsupported instantiations remain open. |
| Lambda, virtual calls and coroutines | Selected capture construction, source-marked virtual members and possible coroutine frame storage. General capture mode reconstruction, exact physical frame size and runtime dispatch need more evidence. |
| Static Analyzer and clang-tidy | Probed and kept separate. `bugprone-use-after-move` flagged a later use after an rvalue cast that selected a copy. Performance Insights does not promote that diagnostic into a compiler-confirmed move. |
| Fixes | One revalidated const-lvalue ineffective move rewrite. General API, reference, ownership and allocation rewrites need stronger validation. |

## Lifecycle and security

Automatic analysis runs after an 850 ms editor pause. The workspace snapshot, selected target and current editor version must match when a result publishes. Existing marks disappear on edits. A private VFS overlay lets Clang read an unsaved existing UTF-8 source without writing the real file. Inputs with a byte-order mark or unsupported encoding are unavailable. Other unsaved headers and module providers remain outside the single-file overlay. Sources needing missing BMIs show an unavailable or failed state until suitable artifacts exist.

The editor, Explorer and MCP reuse bounded snapshots by file and target. Watched source, header, package or configuration changes and workspace trust invalidate affected evidence. Phase 11 keeps its own AST projections, so Performance Insights cannot reuse raw Phase 11 output after that pass. Changed sources receive a fresh AST. There is no persistent AST cache. Independently changed files outside the watched workspace require refresh if Xmake has not published a new package or toolchain context.

Analysis checks workspace trust before replay and before launching Clang. It enforces a 25 s analyzer limit, two concurrent compiler jobs, a 32 MiB compilation database ceiling, 512 KiB of source, 512 MiB of streamed AST, 128 KiB of diagnostics and 2,000 findings per source. The allowed flags exclude unsupervised compiler plugins, arbitrary analyzer extensions and project response files. The runner disables default configuration and implicit BMI output. It uses no package install, ordinary build or source write. Temporary overlays use the Pitstop state boundary and stay out of the workspace and distribution. Child-process logs use a fixed label for the private replay.

## MCP and future profiling

`cpp_performance_insights` exposes the catalog and bounded read-only queries by file, offset, function, module, target, category or certainty. `analyze: true` together with a workspace-relative file requests analysis against the applied context. The UI and MCP share snapshots and trust. Results include a generation and optional document version. External declaration paths use filenames. This MCP operation has no mutation path.

A future profiler can correlate static sites with generated-code and runtime evidence in a separate store keyed by build identity, target, module, symbol and source digest. Counts, allocation sizes, stack traces and workload identity belong to the measured run. Such observations can corroborate a site without assigning the same runtime behavior to every source occurrence.

## Verification

`tools/performance-semantic-probe.py` reproduces real Xmake build and run, AST evidence and compiler timings. `PerformanceFindingTests` includes deterministic coverage and genuine captures when `PITSTOP_TEST_PERFORMANCE_AST` points to a probe. `PerformanceInsightsTests` exercises the editor, analyzer and attached MCP in C++23 and C++26. The installed-module scenario uses the deterministic local Xrepo repository.

Final locked restore and `just build` passed with zero warnings and errors. `just test PerformanceInsightsTests 1` passed both native cases after registering and inspecting the Settings controls.

The first complete editor runs on the reference profile recorded these wall times. The host working set includes the IDE and test infrastructure.

| Workload | C++23 | C++26 |
| --- | ---: | ---: |
| First decorations from toggle | 1.25 s | 1.52 s |
| Language fixture analysis | 0.35 s | 0.64 s |
| Unsaved refresh from restoring automatic analysis | 1.21 s | 1.38 s |
| Library-heavy source analysis | 2.17 s | 2.80 s |
| Shared-source target switch | 4.26 s | 2.94 s |
| Test host working set at end of workflow | 293 MiB | 286 MiB |

Clang separately emitted 414 MB for the library-heavy source. The streaming projector discards most SDK bytes. With automatic analysis and the overlay off, the editor does not start Performance Insights analysis.

`tools/performance-mcp-smoke.py` also generated independent module workspaces and measured real requests against ten modules in each workspace. Time to a trusted context includes app bootstrap and Xmake workspace evaluation. The cold column sums the ten source analysis round trips. Cache time is the median repeat query for an unchanged snapshot. Scans, builds and test processes shared the machine during portions of this run.

| Primary modules | Explicit Xmake configure | Startup to evaluated context | Ten cold source requests | Cached query median |
| ---: | ---: | ---: | ---: | ---: |
| 10 | 1.49 s | 9.95 s | 1.84 s | 1.2 ms |
| 100 | 1.41 s | 19.55 s | 1.88 s | 1.1 ms |
| 500 | 1.67 s | 36.52 s | 3.41 s | 1.0 ms |
| 1,000 | 1.94 s | 79.42 s | 3.80 s | 0.9 ms |

These fixtures measure bounded requests in an evaluated large workspace. Full-workspace compilation and exhaustive dependency analysis are separate workloads. The host CPU sample was cumulative across each test process, so it does not isolate Clang CPU or per-inspection CPU. The scale results are in `artifacts/phase115-benchmark`.

### Regression coverage

| Test group | Passed | Failed | Skipped | Timed out |
| --- | ---: | ---: | ---: | ---: |
| Complete unit suite, including genuine reference ASTs and decoration lifecycle | 644 | 0 | 4 | 0 |
| Performance Insights editor and attached MCP in C++23 and C++26 | 2 | 0 | 0 | 0 |
| Local Xrepo workflow and installed-module performance attribution | 1 | 0 | 0 | 0 |
| Native clangd, module intelligence and refactoring, Build and Run, and module MCP | 15 | 0 | 0 | 0 |
| LLDB, debugger IDE, debugger ownership and DAP with real native MCP | 19 | 0 | 0 | 0 |
| Native template, project setup, tool discovery and Explorer regression | 17 | 0 | 1 | 0 |
| Protected editor, Git, terminal, Discord, OpenAPI, Dockerfile and trust regression | 16 | 0 | 4 | 0 |

Skips were inherited Windows permission and filesystem checks, a macOS Dock check, and Docker or shell stand-ins unavailable on this host. Earlier validation exposed a timing dependency in the dock test and missing registration of the Settings rows. The verification uses the actual mounted UI. A concurrent attempt to rebuild the test recipe was canceled when Windows held its loaded assemblies. The final build and focused recipe run sequentially.

### Visual verification

The light and dark contact sheets in `artifacts/phase115-screenshots/inspection-light.png` and `inspection-dark.png` cover 22 scene pairs. They use actual native fixture findings. The matrix includes explicit and hidden allocation, conditional growth, copy and move, ineffective move and its preview, elision, temporaries, automatic storage, tooltips, inline hints, settings, the overlay, filtered Explorer rows, module and package attribution, C++26 and traditional C++, plus stale and unevaluated-source states. The package pair uses the installed deterministic Xrepo fixture.

### Windows distribution

The Windows x64 recipe created and checked an unsigned installer and portable ZIP in `artifacts/phase115-package`. Portable startup isolated state. The extracted application analyzed actual C++23 and C++26 code over MCP, including a traditional library-heavy unit, a named interface partition, an implementation unit and an `import std` consumer. A C++23 request matched exactly one overload of a local declarative model. Canceling a request left no snapshot and the application answered the next query. The packaged native smoke also exercised local Xrepo, Build and Run, advanced LLDB inspection and process shutdown. The inventory contains the application's managed projector. LLVM and temporary AST captures are external to the distribution. Installer verification covered package creation and inventory. Execution used the extracted portable build.

| Artifact | Bytes | SHA-256 |
| --- | ---: | --- |
| `Pitstop-windows-x64-portable.zip` | 144,259,244 | `3DD1BBD40FDC0972F7A8AF1E40E3BBCD1A17C98B0EC35EC4D3631502F7D0461A` |
| `Pitstop-windows-x64.exe` | 158,202,991 | `BC485C932769AD021C693589F7DD279234308EF7D3CD31CBD482AEEE0437A475` |

### Phase 12 readiness

| Phase 11.5 acceptance area | Reference evidence |
| --- | --- |
| Semantic correctness, allocation, storage and ownership | Reference adversarial and representative Clang captures passed. The capability matrix records compiler and library boundaries. |
| Editor and native integration | Verified through the C++23 and C++26 editor workflows, both themes, the selectable Xmake targets and the installed Xrepo module. |
| Lifecycle and security | Verified with open unsaved buffers, canceled MCP requests, trust revocation, bounded analysis, retained diagnostic layers and unchanged authoritative inputs. |
| Verification and distribution | Locked restore, complete build, native and deterministic suites, scale measurements, actual MCP and Windows portable checks are recorded above. |

The open limits on SDK declarations imported from BMIs, cross-unit propagation, physical layout, general lifetime tracking and runtime effects remain explicit. Imported declarations need separate compiler provenance before their library models can expand. Phase 12 remains unopened.
