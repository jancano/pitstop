# Phase 12 verification and readiness

## Baseline

The Phase 11.75 closeout verified real module and partition rename builds, stale edit rejection, and the Xmake scale workload. At 1,000 modules the controlled run spent most of the project-context stage exporting compilation commands through Xmake. The closeout distinguishes the measured IDE overhead from concurrent runs that exhausted the Xmake export deadline. [Phase 11.75 closeout](code-intelligence-foundation.md)

The local Phase 12 tools were Windows x64, CMake 4.3.1-msvc1, Ninja 1.13.2, LLVM-MinGW 23.1.6 and the installed libc++. CMake came from the existing Visual Studio installation. The verification used explicit compiler paths and kept the toolchain installation intact.

## Compiler and desktop evidence

| Workflow | Evidence |
| --- | --- |
| File API | The installed release returned codemodel v2.10, cache v2.0, toolchains v1.1 and cmakeFiles v1.1. The configure operation identifier was echoed in the client reply. |
| Named modules | The CMake fixture built and ran with C++23 and C++26. An interface re-exports a partition and a separate implementation imports an internal partition. Two consumers compile common files with different defines. |
| Build directory and database | A headless desktop test configured the fixture into a separate external directory. It preserved the generated database while replaying a validated private view and refreshing module bindings after build. |
| Desktop Run and Debug | The test ran the evaluated executable, set an LLDB source breakpoint, paused in the consuming target, resumed to exit code 0 and verified a real build error with a source location. |
| C++ context selection | The evaluated clangd context list exposed both owners of the same source file. The Run/Debug selection remained distinct. |
| Build presets and source membership | A real build preset selected one executable. An explicit target override rebuilt the other. Clean left the CMake cache intact. A reviewed source membership insertion appeared in the next File API reply and built successfully. |
| Local dependencies and configurations | CMake listed an inherited user Release preset and configured its external tree alongside a separate Debug tree. The Release project built a generated translation unit, used an imported `find_package` compile definition and ran with the emitted shared-library path for a checked-in `FetchContent` dependency. |
| Templates | The seven generated templates built from their public debug presets outside Pitstop. The matrix includes traditional C++17 and C++23 and named-module C++23 and C++26. |
| MCP | An attached Model Context Protocol client read the actual workspace, evaluated target dependencies, P1689 module providers and the active native debug session. |
| Code intelligence | The desktop test retrieved the exported module API, an explicit allocation finding and a real `modernize-use-nullptr` edit through MCP. The compilation directory was outside the source root. |
| Standard modules | Explicit experimental profiles built and ran `import std;` and `import std.compat;` in both C++23 and C++26. CMake reported `CMAKE_CXX_COMPILER_IMPORT_STD=23;26`. Launch depended on the LLVM-MinGW runtime directory being available. |

Fresh command-line standard-module configurations took 1.88 s for C++23 and 2.03 s for C++26 on the reference machine. Their first builds took 6.98 s and 7.90 s respectively, including SDK module compilation.

## Scale measurements

An isolated run generated a linear chain of C++23 module interfaces in a static library. Each row used a fresh Ninja build directory. The provider configured the project, processed its File API replies, normalized the compilation database and ran the actual LLVM P1689 scanner. This workload ends at dependency indexing and uses source evidence before the first Ninja build.

| Module providers | Dependency edges | CMake configure | File API read | Semantic database | Total configuration | P1689 scan | Process peak working set |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 10 | 9 | 1.949 s | 0.012 s | 0.026 s | 2.189 s | 0.896 s | 47.4 MiB |
| 100 | 99 | 2.233 s | 0.004 s | 0.059 s | 2.402 s | 0.398 s | 58.5 MiB |
| 500 | 499 | 1.962 s | 0.004 s | 0.272 s | 2.363 s | 1.575 s | 69.7 MiB |
| 1,000 | 999 | 3.325 s | 0.007 s | 0.527 s | 3.972 s | 2.190 s | 86.0 MiB |

The working set is the cumulative peak of the .NET benchmark process. The first row includes process warm-up. These figures cover one target and a linear graph. The Phase 11.75 Xmake workload used a distinct project and included additional semantic work. Timings for a large Clang AST pass, the desktop first-paint path and large incremental edits are still open.

## Validation commands

```powershell
dotnet restore Pitstop.slnx --locked-mode
just build
just test CMake 1
```

The real CMake tests require `PITSTOP_TEST_LLVM_MINGW` to point to the LLVM-MinGW 23.1.6 installation and need a discoverable CMake and Ninja. Set `PITSTOP_CLANGD`, `PITSTOP_CLANG_SCAN_DEPS`, and `PITSTOP_LLDB_DAP` to the corresponding installed tools where PATH discovery needs help. The native tests give an explicit skip reason when these prerequisites are absent. Set `PITSTOP_TEST_MODULE_SEMANTIC_SHOTS` to collect the rendered desktop images in both theme variants.

Locked restore and the complete solution build passed with zero warnings and errors. The unit run passed 700 tests with 7 skips, zero failures and zero timeouts. The broader desktop regression passed 35 tests with zero skips, failures or timeouts. It covered native templates, Xmake and Xrepo, module refactoring, clangd, inspections and LLDB through desktop and MCP workflows. After the external debug artifact change, a focused CMake, LLDB and debugger MCP run passed 14 tests. The expanded CMake suite passed all four tests after the shutdown fix. Both focused runs had zero skips, failures or timeouts. The runs overlap.

## Windows package

The Windows x64 portable ZIP and unsigned setup executable were created locally. The portable inventory included the CMake provider and all seven templates. The check examined 7,725 entries for CMake caches, generated builds, compilation databases and BMI artifacts.

A real stdio MCP client launched the final portable app twice with separate state directories. The first workspace inspection completed in about 1.33 s in both runs. It configured and built the CMake example, launched it to exit code 0, and read the module graph and exported API. It also obtained a real clang-tidy fix and allocation finding. LLDB paused at a breakpoint and the debuggee exited with code 0. Both shutdowns removed the private analysis generation. The setup executable was generated for distribution verification. Installation verification remains open.

The initial strict-trust packaging check found that LLDB declined an executable in CMake's approved external build tree. Native launch now checks that the proposed path is the exact evaluated target artifact inside the provider's binary tree. The source workspace must still be trusted.

A subsequent run found a selected-context compilation database remaining after shutdown. The provider now cancels its session and waits for native language workers before removing its private analysis directory. The desktop integration test reproduced an actual nested selected-context database, exercised shutdown, and checked that the authoritative CMake database was preserved.

## Screenshots and remaining acceptance items

The desktop fixture captured 11 scenes in light and dark, including provider selection, configure presets, targets, context selection, Run, build diagnostics, LLDB, the Module API and Code Analysis. The local gallery is under `artifacts/phase12/galeria.html`.

Build presets with indirect binary-directory associations still need a reliable link to the active tree. The installed CMake CLI lists preset names and display labels, and the File API supplies effective configuration after a configure operation. Pitstop currently verifies direct shared preset bindings before handing a build to CMake. Editing support covers adding existing traditional sources and headers to Pitstop-managed target scripts. Target creation, dependency edits and module membership edits are still open.

## Capability and readiness matrix

| Area | Status | Boundary |
| --- | --- | --- |
| CMake discovery, File API and manual configuration | Verified | Windows x64, Ninja and the installed CMake 4.3.1 reference toolchain. |
| Presets | Partial | Configure presets are listed and evaluated by CMake. Build presets require a verified binary-directory association. |
| Native editor, build, run and LLDB launch | Verified | CMake-owned build state, separate editor analysis contexts and trusted evaluated artifacts. The CMake attach workflow remains unverified. |
| Dependency resolution | Verified for local fixtures | `find_package` and `FetchContent` retain their CMake-defined semantics. Dedicated Conan and vcpkg management is deferred. |
| C++ named modules | Verified | C++23 and C++26 fixtures, P1689 providers and an exported API read through MCP. |
| Standard-library modules | Partial | `std` and `std.compat` built and ran with the experimental CMake 4.3.1 gate. Full IDE SDK module semantics remain unverified. |
| CMake project creation and editing | Partial | Seven verified templates and reviewed existing traditional source and header membership. Other project edits are deferred. |
| Generator support | Unsupported | The CMake provider accepts single-configuration Ninja. Other generators need their own artifact and context validation. |
| Platform support | Unverified | Native testing and distribution covered Windows x64. |
| Performance | Partial | The recorded scale workload covers configure, normalized compilation and dependency indexing through 1,000 modules. Full AST, first-paint and edit latency remain unmeasured at scale. |
| Visual verification | Partial | Eleven real desktop scenes were rendered in both themes. The remaining acceptance matrix is open. |
| Distribution | Partial | The portable runtime and its inventory passed. The installer was created and installation remains unverified. |

The core Windows Ninja workflow is available. Full Phase 12 acceptance still requires the remaining fixture combinations, screenshots and end-to-end performance measurements. Phase 12.5 has not started.
