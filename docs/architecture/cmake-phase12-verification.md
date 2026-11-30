# Phase 12 verification and readiness

## Baseline

The Phase 11.75 closeout verified real module and partition rename builds, stale edit rejection, and the Xmake scale workload. At 1,000 modules the controlled run spent most of the project-context stage exporting compilation commands through Xmake. The closeout distinguishes the measured IDE overhead from concurrent runs that exhausted the Xmake export deadline. [Phase 11.75 closeout](code-intelligence-foundation.md)

The local Phase 12 tools were Windows x64, CMake 4.3.1-msvc1, Ninja 1.13.2, LLVM-MinGW 23.1.6 and the installed libc++. CMake came from the existing Visual Studio installation. The verification used explicit compiler paths and kept the toolchain installation intact.

## Compiler and desktop evidence

| Workflow | Evidence |
| --- | --- |
| File API | The installed release returned codemodel v2.10, cache v2.0, toolchains v1.1 and cmakeFiles v1.1. The configure operation identifier was echoed in the client reply. |
| Named modules | The CMake fixture built and ran with C++23 and C++26. An interface re-exports a partition and a separate implementation imports an internal partition. Two consumers compile common files with different defines. |
| Module and partition rename | A real MCP client requested read-only plans from the packaged application. Replaying the reviewed edits in a disposable CMake project changed five files for the primary module and two for the internal partition. The project rebuilt and ran after each rename. The primary plan included both evaluated targets of the shared consumer. |
| Build directory and database | A headless desktop test configured the fixture into a separate external directory. It preserved the generated database while replaying a validated private view and refreshing module bindings after build. |
| Desktop Run and Debug | The test ran the evaluated executable, set an LLDB source breakpoint, paused in the consuming target, resumed to exit code 0 and verified a real build error with a source location. |
| C++ context selection | The evaluated clangd context list exposed both owners of the same source file. The Run/Debug selection remained distinct. |
| Build presets and source membership | A build preset inherited through shared, included and user preset files selected one executable, applied its jobs and refused an association with a different build directory. An explicit target override rebuilt the other executable. Clean left the CMake cache intact. A reviewed source membership insertion appeared in the next File API reply and built successfully. |
| Reviewed project changes | The native fixtures exercised creation of a target, dependency insertion and removal, named-module interfaces, partitions and an implementation unit. The desktop applied a reviewed change, then verified its membership in the next File API reply and built the affected target. |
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

The working set is the cumulative peak of the .NET benchmark process. The first row includes process warm-up. These figures cover one target and a linear graph. The Phase 11.75 Xmake workload used a distinct project and included additional semantic work.

### Desktop workload with shared translation units

The opt-in headless Avalonia run creates 10, 100, 500 and 1,000 independent module interfaces, a static library and two executable targets with a shared translation unit. It measures the editor, an analysis context switch, autoimport, the Module API dialog, a saved export and a change in a header used by one interface. On the 100-module fixture, a fresh Clang analysis returned the same symbols, signatures and visibility as the incremental analysis. That comparison took 5.24 s.

| Modules | Usable editor | CMake CLI | File API | Semantic DB | Context switch | Autoimport | Module API | Saved source refresh | Header refresh | Reused ASTs per edit | Desktop peak |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 10 | 2.285 s | 1.609 s | 0.044 s | 0.032 s | 1.520 s | 0.160 s | 0.103 s | 1.026 s | 0.992 s | 9 | 245 MiB |
| 100 | 0.871 s | 1.416 s | 0.023 s | 0.093 s | 0.709 s | 0.031 s | 0.037 s | 3.808 s | 3.648 s | 99 | 292 MiB |
| 500 | 0.283 s | 1.952 s | 0.025 s | 0.386 s | 0.801 s | 0.039 s | 0.025 s | 15.245 s | 15.241 s | 499 | 296 MiB |
| 1,000 | 0.304 s | 2.553 s | 0.035 s | 0.653 s | 0.909 s | 0.033 s | 0.030 s | 43.546 s | 42.661 s | 511 | 313 MiB |

At 1,000 interfaces, the P1689 subprocess measured 1.9 s on the initial scan. The first run's configure-to-idle action took 61.1 s. The benchmark reports peak memory for the headless .NET process, cumulative across fixture sizes, and excludes child-process working sets. Its private compilation database grew from 10,189 to 801,959 bytes.

The final build was measured again in an isolated cold run. The editor column starts at window open. The other columns start when the user accepts **Configure**. The dependency graph column records the snapshot publication, which includes the scan and its dependent IDE work. The API column records the complete compiler-backed symbol snapshot for this fixture.

| Modules | Usable editor | Evaluated project | Both owners visible | P1689 graph published | Semantic API published |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 10 | 2.548 s | 3.357 s | 5.219 s | 5.296 s | 5.995 s |
| 100 | 0.658 s | 2.557 s | 3.402 s | 3.746 s | 17.661 s |
| 500 | 0.333 s | 3.671 s | 4.875 s | 6.187 s | 73.002 s |
| 1,000 | 0.304 s | 4.314 s | 5.038 s | 7.322 s | 140.935 s |

At 1,000 interfaces in the final run, the CMake subprocess took 3.00 s, File API parsing took 0.04 s and semantic database creation took 0.72 s. The expensive stage was compiler replay after the dependency graph became available. Clang preprocesses the translation units to verify cache keys, and the 512-entry AST cache retained 511 entries across the earlier measured edits at that size. The independent runs show substantial timing variation. An intermediate run hit the test harness's general 90-second idle wait after the targets and graph had already published. The benchmark now waits for each state transition and records the complete result with a five-minute per-stage limit.

The final native run's traditional C++23 console project took 4.09 s to configure Debug, 4.29 s to switch to a fresh Release tree, and 3.79 s to return to the existing Debug tree. These are desktop action wall times through idle. The native integration runs observed 0.120–0.569 s for Performance Insights and 0.217–0.433 s for clang-tidy. These measurements cover explicit MCP calls on the same CMake translation unit, including the provider's response processing. The upper measurements were taken while building and testing the distribution.

Set `PITSTOP_TEST_CMAKE_TIMINGS` to an output directory and run `just test CMakeScaleTests 1` with the reference tools. This opt-in benchmark also supports `PITSTOP_TEST_CMAKE_PUBLICATION_ONLY=1` to measure configuration, ownership and publication without running the edit stages. The integration tests record the traditional profile switches and MCP request timings in the same directory.

## Validation commands

```powershell
dotnet restore Pitstop.slnx --locked-mode
just build
just test CMake 1
```

The real CMake tests require `PITSTOP_TEST_LLVM_MINGW` to point to the LLVM-MinGW 23.1.6 installation and need a discoverable CMake and Ninja. Set `PITSTOP_CLANGD`, `PITSTOP_CLANG_SCAN_DEPS`, and `PITSTOP_LLDB_DAP` to the corresponding installed tools where PATH discovery needs help. The native tests give an explicit skip reason when these prerequisites are absent. Set `PITSTOP_TEST_MODULE_SEMANTIC_SHOTS` to collect the rendered desktop images in both theme variants.

Locked restore and the complete solution build passed with zero warnings and errors. The unit run passed 701 tests with 7 skips, zero failures and zero timeouts. The seven skips were platform-dependent cases and optional reference captures. All six real CMake integration tests passed with zero failures, skips or timeouts. They cover the seven template variants and the C++23 and C++26 standard-module workflow. The initial broader desktop regression passed 35 tests with zero skips, failures or timeouts. It covered native templates, Xmake and Xrepo, module refactoring, clangd, inspections and LLDB through desktop and MCP workflows. A closure rerun of the broad regression reached its 850-second command deadline during the Xrepo fixture and produced no complete suite result. The separate Xrepo test passed on the final build with zero failures, skips or timeouts.

## Windows package

The Windows x64 portable ZIP and unsigned setup executable were created locally. The portable inventory included the CMake provider and all seven templates. The check examined 7,725 entries for CMake caches, generated builds, compilation databases and BMI artifacts.

A real stdio MCP client previously launched the portable app twice with separate state directories. The first workspace inspection took about 1.33 s in both runs. The app configured, built and ran the CMake example, exposed the module graph and exported API, returned a real clang-tidy fix and allocation finding, paused at an LLDB breakpoint and cleaned up its private analysis generation when it closed.

The Windows setup executable installed with Velopack to a disposable user directory. The test checked the installed `current` payload, the Start Menu shortcut target and the uninstall registration. The installed program rendered the workspace trust prompt. A real stdio MCP session in an isolated trusted fixture configured, built and ran the project, inspected its module API, returned clang-tidy and Performance Insights findings, and paused and continued an LLDB session. Run and Debug both exited with code 0. The application shut down with no private semantic generation left. Velopack then removed the binary, shortcut and uninstall entry. The existing Pitstop settings file kept the same SHA-256. The setup executable and portable ZIP are local unsigned artifacts. [Velopack Windows installer](https://github.com/velopack/velopack.docs/blob/master/docs/packaging/operating-systems/windows.mdx)

The initial strict-trust packaging check found that LLDB declined an executable in CMake's approved external build tree. Native launch now checks that the proposed path is the exact evaluated target artifact inside the provider's binary tree. The source workspace must still be trusted.

A subsequent run found a selected-context compilation database remaining after shutdown. The provider now cancels its session and waits for native language workers before removing its private analysis directory. The desktop integration test reproduced an actual nested selected-context database, exercised shutdown, and checked that the authoritative CMake database was preserved.

## Desktop evidence

Reviewed 56 screenshots across 28 light and dark scenes. The desktop fixtures capture provider selection, preset and profile selection, configure output, evaluated targets, the wizard and its generated project, CMake script editing, reviewed project edits, native Build and Run, LLDB, Module Explorer, public APIs, Performance Insights, Code Analysis, and the editor's inspection and context actions. The failure views use real CMake exit messages. The missing-tool cases deliberately point the profile at nonexistent executables, and the unsupported-module case configures the named-module fixture as C++17. The local gallery is under `artifacts/phase12-closure/galeria.html`.

Preset association now follows shared and user files, includes, inheritance and supported macros. CMake still evaluates the preset, targets and jobs. Pitstop compares the resulting association to the approved tree before starting a preset build. The CMake edit planner covers target creation, source and module membership, linking, and removal of uniquely identified links created by Pitstop. Other scripts receive editable proposals. [CMake workflow](cmake-integration.md)

The real C++23 libc++ probe verified 2,238 exported names in `std` and 2,706 accessible names in `std.compat`, including the re-export of `std`. The compiler confirmed `std::vector` and the global `puts` against the actual CMake BMIs. The AST stage took 24.67 s in that probe while another build was active. The IDE applies output and time limits and reuses verified symbols across unchanged workspace generations when the preprocessed fragments, compiler and BMI stamps match. In both C++23 and C++26, the desktop built and ran the sample, exposed the SDK API through MCP, completed `std::vector` with `import std;`, and navigated to `vector.inc` with the editor in read-only mode. The traditional target retained its separate compilation context and did not acquire the SDK-module dependency.

The packaged rename probe exposed a missing libc++ default during compiler replay for consumers that include headers such as `<cstdio>`. The verified LLVM-MinGW driver normally supplies that default through its configuration file. Pitstop explicitly restores the verified library when replay disables driver configurations and the evaluated command has no `-stdlib` argument. The native test now requires a complete rename plan for the shared consumer.

## Capability and readiness matrix

| Area | Status | Boundary |
| --- | --- | --- |
| CMake discovery, File API and manual configuration | Verified | Windows x64, Ninja and the installed CMake 4.3.1 reference toolchain. |
| Presets | Verified | CMake owns evaluation. Pitstop resolves the association through inherited fields, includes, user presets and supported macros before passing a build preset to CMake. |
| Native editor, build, run and LLDB launch | Verified | CMake-owned build state, separate editor analysis contexts and trusted evaluated artifacts. The CMake attach workflow remains unverified. |
| Dependency resolution | Verified for local fixtures | `find_package` and `FetchContent` retain their CMake-defined semantics. Dedicated Conan and vcpkg management is deferred. |
| C++ named modules | Verified | C++23 and C++26 fixtures, P1689 providers and an exported API read through MCP. |
| Standard-library modules | Verified in C++23 and C++26 | CMake 4.3.1 experimental gate and LLVM-MinGW 23.1.6 libc++. The API projects compiler-confirmed names in the SDK export fragments. Per-overload details remain with clangd. |
| CMake project creation and editing | Verified for supported managed edits | Seven verified templates, reviewed target and dependency changes, and membership for traditional source files and named module units. Arbitrary scripts get a proposal. |
| Generator support | Unsupported | The CMake provider accepts single-configuration Ninja. Other generators need their own artifact and context validation. |
| Platform support | Unverified | Native testing and distribution covered Windows x64. |
| Performance | Measured | Cold editor, evaluated context, target ownership, graph and API publication through 1,000 modules. Also measured profile switches, analysis-context switches, saved-source and header invalidation, autoimport and compiler tool requests. Full Clang semantic indexing remains the large-workspace cost. |
| Visual verification | Verified | 28 real desktop scenes rendered and inspected in both themes, including deliberately induced tool and configuration failures. |
| Distribution | Verified | Windows x64 portable runtime and inventory, actual Windows setup, installed launch and native workflow, uninstall, and state isolation. |

The Phase 12 closeout covers the Windows x64 Ninja and LLVM-MinGW reference profile. The boundaries above remain part of that support statement. The existing CTest discovery probe is the starting evidence for Phase 12.5. Native test discovery and execution have not begun.
