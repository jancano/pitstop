# CMake workspaces

Pitstop opens existing CMake projects from their source directory. The reference configuration uses single-configuration Ninja on Windows x64 with CMake 4.3.1-msvc1, Ninja 1.13.2 and LLVM-MinGW 23.1.6. Xmake and Xrepo remain available for Xmake workspaces.

## Open, configure and build

1. Open a directory containing `CMakeLists.txt`. If the directory also contains `xmake.lua`, use **Select Project System** to choose the provider. Pitstop remembers the choice per source directory.
2. Trust the folder to enable configuration. **Settings → Native Toolchains → Advanced** shows the CMake and Ninja executable paths. The provider also discovers both tools on `PATH` and looks for CMake in existing Visual Studio installations on Windows. `PITSTOP_CMAKE` and `PITSTOP_NINJA` select explicit executables.
3. Choose **Configure** in **Targets**. Use the suggested private build directory or choose a dedicated external directory. In manual mode, choose a build type and optionally set the C and C++ compilers and a toolchain file. To use an existing preset, select **Load Presets** and choose a configure preset. The directory in the dialog is supplied explicitly to CMake as `-B`.
4. Select a target in **Targets** or the Run/Debug toolbar. Build compiles it with CMake. Rebuild requests `--clean-first`. Clean acts on the complete build tree. An executable configuration can supply arguments, its working directory and environment, and can launch in the integrated terminal.
5. Set a source breakpoint and choose **Debug** to use the existing LLDB adapter. Build-before-launch uses the current CMake target. The analysis context for a shared file is selected independently through **Select C++ Analysis Context**.

Try the project in [examples/cmake-modules](../../examples/cmake-modules). Select the LLVM-MinGW `clang.exe` and `clang++.exe` in the manual configuration. Build and run **CMake: cmake_demo**. It prints `CMake demo: 43`. Open `shared.cpp` to see two target contexts with different values of `DEMO_OFFSET`. Open `lib/arithmetic.cppm` and choose **Inspect Module API** to view the saved compiler evidence after the first build.

**New Project → Build system → CMake** offers C and C++ console applications, static and shared library consumers, a multi-target application, a named-module application and an empty workspace. The wizard previews files through the normal declarative template engine. Generated shared presets contain portable project settings. Compiler paths belong to the local machine or a local preset.

## Inspect C++ code

Build the module example once to generate its module maps. Open `shared.cpp` and select the context for `cmake_demo`. Run **Analyze C++ Code**, choose the current file as the scope and select **Analyze**. The `nullable_example` function contains a `modernize-use-nullptr` finding. Choose **Review Fix** to inspect the proposed edit before applying it.

Open **Performance Insights**, choose the same file and analyze it. The `new int` expression in `allocating_example` produces a dynamic storage request. The finding links back to the expression and explains the source-level evidence. [Code Intelligence](code-intelligence-foundation.md) · [Performance Insights](cpp-performance-insights.md)

## Provider and evidence

`Pitstop.CMake` uses a client-owned stateful File API query. The reply must echo the configure operation identifier and match the selected source directory, binary directory and generator. Target identity comes from opaque codemodel IDs. Codemodel target replies supply source membership, compile groups, file sets, generated paths, language standards, dependencies and artifacts. Toolchain and CMake-input replies supply the evaluated compiler and script inputs. [Kitware File API](https://cmake.org/cmake/help/v4.3/manual/cmake-file-api.7.html)

CMake owns `compile_commands.json`. Pitstop writes a separate semantic database under private state. It validates the recorded compiler, source, object path, working directory and supported flags. For Ninja, evaluated source membership and the per-target object directory distinguish the commands for shared source files. Arguments that require unrelated external paths, unsupported compiler flags or arbitrary response files are excluded with a bounded status.

The verified Ninja and Clang profile uses an object-specific `.modmap`. Pitstop admits that map only at the path associated with the evaluated object. It expands a bounded set of module language, named BMI binding and module output arguments that resolve into the selected build tree. CMake generates these maps and BMIs during its own build. Before a build, UI status identifies commands that await maps. After a build, changed commands and BMI timestamps refresh clangd, P1689 and Clang analysis. A no-op build can retain the existing analysis generation.

Clangd, the module index, Performance Insights and Code Analysis consume the same native workspace contract. CMake launch plans use the existing native debugger session. `native_project` exposes the current model through MCP. `native_project_configure` uses the current profile and is classified as an execution operation. The existing `build`, `run`, module and native debugger tools use the desktop session.

## Lifecycle and limits

Opening a CMake folder is passive. Configure and build require trust and serialize operations against the same canonical binary directory within the application. Failed configure operations leave the last successful view available with a stale status. The IDE refuses subsequent builds when it knows the configuration inputs have changed. Use **Configure** to refresh them. A source edit alone leaves the CMake configuration in place.

Configure and Build presets are listed and evaluated by CMake. Pitstop follows project and user includes, inherited preset fields and path macros to suggest the binary directory and associate a Build preset with the approved tree. It checks the association again before running a Build preset. CMake applies the preset's targets and jobs. An explicit target choice supplies the target argument for that operation. When Pitstop cannot establish the association, use the directory build or select another preset. [Kitware CMake Presets](https://cmake.org/cmake/help/v4.3/manual/cmake-presets.7.html)

The build and launch profile covers Ninja targets whose artifacts are in the approved build tree. `CMakeLists.txt` and `.cmake` files have syntax highlighting and editor comments. Open **Edit CMake Project** from a configured workspace or target to preview new targets, dependency additions, managed dependency removals, C or C++ source files, headers, named module interfaces, partitions or implementation units. The preview shows the CMake command and the contents of a new file where applicable. **Apply and Configure** checks the captured script and document version, records changes in editor history and explicitly reconfigures. Managed insertion requires the project marker. Projects without that marker offer editable commands to review in the CMake editor. Existing source files can be enrolled from the target menu.

Package resolution remains with the project, including `find_package` and `FetchContent`. Xrepo operations belong to the Xmake provider.

The [local dependency example](../../examples/cmake-dependencies) combines a `find_package` interface target with a shared library from a checked-in `FetchContent` source directory. It verifies that CMake's compiler commands retain imported compile settings and Pitstop supplies the evaluated library directory to the launched executable. No package-manager identity is inferred from the target names.

For future native test discovery, a local CTest 4.3.1 probe with `enable_testing()` and `add_test(NAME local-dependencies COMMAND dependency_demo)` returned `ctestInfo` v1.0 through `ctest --test-dir <build> --show-only=json-v1`. It named the resolved executable, working directory and CMake backtrace without running the test. The evaluated provider build directory is the integration point for test discovery. IDE test discovery and execution remain deferred.

## Standard-library modules

Build the [standard-library module example](../../examples/cmake-std) to produce libc++'s `std` and `std.compat` BMIs. The example opts into the CMake 4.3.1 gate for C++23 and C++26. Pitstop leaves that gate to project configuration. The Modules view distinguishes the SDK providers from workspace modules. Open their API to find `std::vector` or `puts` and navigate to the corresponding read-only libc++ export fragment. Use `std` autoimport in a target with the evaluated standard-library compilation dependency. `std.compat` remains an explicit import choice. [Kitware C++ modules guide](https://cmake.org/cmake/help/v4.3/manual/cmake-cxxmodules.7.html) · [CMake 4.3.1 experimental gate](https://github.com/Kitware/CMake/blob/v4.3.1/Help/dev/experimental.rst#c-import-std-support)

The provider replays the two configured module source rows from the installed libc++ directory and their object-specific CMake module maps. P1689 associates imports with the BMI paths recorded by CMake. The API reads active `using` declarations in libc++'s verified export fragments. A private consumer imports the actual BMI and Clang resolves the candidate names. Pitstop streams the resulting AST to keep memory bounded and excludes unresolved optional aliases. With a resolved overload set it shows the exported name, while clangd supplies the overload details at a call site. Header units and other generators remain outside this profile.

[Phase 12 verification and readiness](cmake-phase12-verification.md)
