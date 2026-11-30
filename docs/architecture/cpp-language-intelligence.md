# C++ language intelligence

Pitstop connects clangd to evaluated Xmake workspaces. The reference profile is Windows x64, Xmake 3.1.2, LLVM-MinGW 23.1.6, and libc++. [Phase 1 toolchain results](cpp-toolchain.md) · [Phase 2 workspace architecture](xmake-workspaces.md)

Both evaluated Xmake and CMake workspaces supply clangd contexts. The CMake provider validates its Ninja commands and tracks the compiler-generated module maps used by the active configuration. [CMake workspaces](cmake-integration.md)

## Setup

Configure the project as described in the Xmake workspace guide. Launch Pitstop with LLVM-MinGW's `bin` directory on PATH, set `PITSTOP_LLVM_BIN` to that directory, or set `PITSTOP_CLANGD` to the full executable path. The executable override takes precedence. Windows discovery also checks the conventional LLVM install directory. Open the folder, grant workspace trust, and open a native source file. The language status shows clangd, the active target context when available, and startup, refresh, or failure details.

## Architecture

- **Offline editing.** The language registry identifies C, C++, and Lua files, including `xmake.lua` and conventional module suffixes. TextMate handles lexical highlighting and bracket matching, with the existing editor's comment commands, indentation, and indentation-based folding. Ambiguous `.h` files use an explicit compile command or the owning targets' compiler kinds when they agree. A lowercase `.h` otherwise defaults to C.
- **Tool discovery and lifecycle.** `Pitstop.Cpp` probes clangd's version and module flag. It starts the server through Passenger's child-process runner and stdio LSP transport after trust. The app attaches clangd to the existing editor and shares its text documents, completion, diagnostics, outline, navigation, and edit application. Trust revocation, workspace closure, and Xmake context changes cancel the old generation and disconnect its documents. One automatic recovery is allowed per Xmake snapshot after a server crash.
- **Compilation contexts.** The Xmake snapshot supplies the source-oriented semantic database. For shared sources, Pitstop defaults to the first identifiable target by ordinal name and keeps its commands in Xmake's original order. The analysis target widget can choose another evaluated command. Selection uses the target segment of Xmake object or generated output paths. When a target cannot be identified, a stable output and command ordering selects one row. The choice is written to a private clangd view. The Xmake export, unfiltered semantic database and project's compilation database stay intact.
- **Module refresh.** The compilation commands identify module inputs through module compile and precompile flags. Saves of matching inputs coalesce into a clangd restart. The new session opens every attached document from its current editor snapshot, including unsaved buffers. It can recover the new exported symbol from the saved file without invoking Xmake build. Diagnostics are accepted only from the currently attached LSP document for the current text version. The former server's requests are canceled, and its editor popups and decorations are cleared.
- **Project execution boundary.** The app checks workspace trust before discovery and startup. The clangd invocation disables project YAML configuration and supplies no compiler-driver execution allowlist. Compilation contexts come from trusted Xmake evaluation. Neither Lua highlighting nor ordinary file-type detection evaluates a project.

## Scope and limits

The editor routes clangd completion, hover, definition and declaration, references, signature help, document and workspace symbols, semantic tokens, inlay hints, rename, code actions, and formatting through the inherited controls. On the reference version, completion documentation is returned with the completion item. Semantic highlighting uses full-document tokens, as advertised by clangd. The tests below distinguish protocol checks from UI flows.

For a resolved template, hover can pair the instantiated arguments printed by clangd with parameters from its definition result. **View template** opens the parameter list and a link to the declaration. **Original signature** exposes the exact server signature for inspection and copying. Partial specializations and unresolved or unsupported spellings fall back to clangd's ordinary hover. The existing Parameter Info popup opens inside `<…>` when clangd provides template parameter labels and highlights its active parameter.

Use the pin in Quick Documentation or invoke the keyboard action twice at the same symbol to keep a snapshot beside the editor. The panel is resizable and keeps its contents as you edit or switch files. Its close button dismisses it.

Native completion separates the symbol name, parameters and return type. The documentation card shows the selected signature, source documentation or a verified offline standard-library summary, and any include or module import in the item's additional edits. The documentation toggle leaves the list open. For direct member access, Pitstop groups clangd methods when their scope and editor edits agree. Clangd's editable argument labels may vary between grouped snippets, and acceptance applies the original selected variant. Parameter Info displays the available signatures, highlights the active argument, and dims a row only when the server marks it inapplicable.

When clangd supplies signature details alone, Pitstop can look up a free function or member in a bundled cppreference index. The lookup uses the standard header and the namespace or owning type reported by clangd. The importer pairs explicitly numbered declarations with their numbered descriptions. The editor compares parameter types and available qualifiers to show the description for a unique match. The two `std::vector::push_back` signatures resolve separately, including clangd's `const_reference` and `value_type&&` spellings for the primary vector template. Shared introductory text and the article link remain available when a signature is ambiguous or unsupported. Existing documentation from clangd takes precedence. [cppreference archive](https://en.cppreference.com/Cppreference:Archives)

The **Refresh cppreference index** GitHub Actions workflow checks the HTML book weekly from the default branch. A newer stable book or importer revision triggers generation. The workflow checks the archive size and any published digest, validates the generated entries and overload coverage, and uploads the result. It opens a pull request for the two bundled index files when the repository allows Actions to create pull requests. The review can check the source tag and hashes in `CppReference.source.json`. Failed checks leave the previous snapshot in use. [Upstream HTML book](https://github.com/PeterFeicht/cppreference-doc/releases/latest)

Pitstop's desktop process checks the manifest on the project's `main` branch at startup and then daily while open. A failed check is retried after 15 minutes. When the archive tag or its revision advances, Pitstop downloads only the compressed index. It checks the SHA-256, size limits, record counts and article paths before replacing the cached snapshot in the Pitstop state folder. The cache is a single atomic write. Subsequent hovers use the new snapshot immediately. If the network or verification fails, Pitstop keeps the last valid cached index, with the bundled index available on a fresh installation. The app sends the same two documentation URLs regardless of the workspace and does not send source text or symbol searches. Screenshot and headless modes use the embedded snapshot.

Normal builds use the bundled snapshot offline. Each overload group adds a fifth TSV column containing the declaration numbers, spellings, and available descriptions. The manifest counts these groups. Older Pitstop builds keep their last valid index when they encounter the new format. Builds with overload support reject a candidate that reduces bundled overload coverage by more than 10%. The importer checks the documented header, so `std::move` in `<utility>` and `<algorithm>` leads to the respective articles.

Type `///` on the line immediately above a function or method to generate its Doxygen comment. Pitstop uses the active clangd outline and AST to identify the declaration and its named parameters. It adds `\tparam` for named template parameters and `\return` when the return type is known to carry a value. The caret starts in the summary. Press Enter to continue the current field on a new `///` line. Use Tab and Shift+Tab to move between fields, and Tab after the last field to exit the template. The template is undone with the keystroke that triggered it. If the declaration cannot be confirmed, the typed slashes remain. [clangd AST request](https://clangd.llvm.org/extensions#ast)

Cross-module changes are refreshed after saving a module input recognized in the compilation database. Unsaved provider edits can still leave consumers with stale module information. Newly added module inputs become eligible after Xmake refreshes their compile commands. Header commands may be inferred by clangd when Xmake has no command for a header. Module navigation follows the locations clangd reports, which can favor the interface over a separate definition in an implementation unit. The first target selection is automatic. It has no interactive per-file selector.

`xmake_ls` 0.5.0 initialized and shut down over stdio on Windows x64. A completion request on the fixture returned an empty result in the smoke probe. Its initialization also detects Xmake on PATH. Keep Lua editing available offline while Xmake API completion and project-tool behavior are validated separately. [xmake_ls 0.5.0](https://github.com/CppCXY/xmake_ls/releases/tag/0.5.0)

## Reproduce

```powershell
just build
dotnet test tests/Pitstop.Tests --no-build --filter 'FullyQualifiedName~CppLanguageTests|FullyQualifiedName~CppLanguageLifecycleTests'

$env:PITSTOP_XMAKE = '<xmake>/xmake.exe'
$env:PITSTOP_TEST_LLVM_MINGW = '<llvm-mingw>'
$env:PITSTOP_CLANGD = "$env:PITSTOP_TEST_LLVM_MINGW/bin/clangd.exe"
$env:Path = "$env:PITSTOP_TEST_LLVM_MINGW/bin;$env:Path"
$env:PITSTOP_TEST_CPP_SHOTS = "$PWD/artifacts/cpp-language-shots"
dotnet test tests/Pitstop.Tests --no-build --filter FullyQualifiedName~CppNativeLanguageTests
```

Native tests report why they skip if the reference installation is missing. They operate on copies of the Phase 1 fixtures. The optional capture directory receives light and dark frames for exported-symbol completion, navigation to the exported partition, and the undeclared-export diagnostic.

## Windows x64 verification

| Coverage | Observed result |
| --- | --- |
| Named modules in C++23 and C++26 | The consumer reported clean diagnostics. The editor completed `module_value` and opened the exported `numbers.cppm` partition. Clangd provided hover, consumer references, and locations in the primary interface. From the implementation unit, it resolved the function defined in the internal `detail.cppm` partition. |
| Saved export in both language modes | The client diagnosed `fresh_value` before the provider exported it. Saving `arithmetic.cppm` restarted clangd, cleared the error, and resolved the new definition. The consumer buffer remained unsaved, and no build ran. |
| Standard library modules | Clangd resolved `std::vector` to libc++ in the C++23 and C++26 `import std` fixtures. |
| Header-based protocol coverage | Clangd returned completion documentation, a function signature, declaration, document and workspace symbols, semantic tokens, a parameter hint, rename edits, formatting edits, and a fix for a missing semicolon. |
| Deterministic and inherited coverage | The fake server covered initialization, document changes, trust, compilation-context refresh, obsolete requests, one recovery after a crash, unsaved-buffer replay, and shutdown. Targeted inherited completion, reference, formatting, LSP transport, and Explorer tests passed. |

The captured frames show the actual completion popup, the caret in the exported partition, and the clangd error in both the editor and Problems.

Phase 11 adds an analysis target selector for shared translation units and navigation backed by verified implementation evidence. Validation outside the reference Windows profile remains open. [Advanced module intelligence](advanced-module-intelligence.md)

C++ Performance Insights follows the selected target for static Clang findings. Its marks and optional hints are separate from clangd diagnostics and keep the current editor version. [C++ Performance Insights](cpp-performance-insights.md)
