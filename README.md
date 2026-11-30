# Pitstop

Pitstop is an open-source, modules-first C and C++ IDE. It uses evaluated Xmake and CMake projects, clangd, and compiler dependency scans to show how named modules, partitions and targets fit together. Windows x64 is the reference platform, with native validation for C and for C++23 and C++26.

![Pitstop showing a module interface, its partition and their consumers in the dark theme](docs/screenshots/module-graph-dark.png)

[View the same workspace in the light theme](docs/screenshots/module-graph-light.png).

[Native welcome screen](docs/screenshots/native-welcome-dark.png) · [New Project preview](docs/screenshots/native-wizard-dark.png) · [Hello Modules in Project Explorer](docs/screenshots/native-explorer-dark.png)

[LLDB paused in a module partition](docs/screenshots/native-debug-partition-dark.png) · [Light theme](docs/screenshots/native-debug-partition-light.png)

## Windows setup

On Windows x64, open **Settings → Native Toolchains → Download…** to choose a version of LLVM-MinGW or GCC. Downloads include Xmake and Xrepo 3.1.2 and live side by side under the Pitstop installation. **Set Active** followed by **Apply** puts the selected toolchain first on the `PATH` of new integrated terminals. You can also add a local compiler or use environment overrides. [Toolchain validation and setup](docs/architecture/cpp-toolchain.md)

Open **Settings → Native Toolchains** to check tool versions and enter explicit paths. Xmake selects the build compiler and SDK for each project. Native debugging uses the `lldb-dap.exe` included in the reference LLVM-MinGW distribution. Set its full path in Native Toolchains or use `PITSTOP_LLDB_DAP`. [Native debugger setup](docs/architecture/native-debugging.md)

The Windows installer is `Pitstop-windows-x64.exe`. The portable package is `Pitstop-windows-x64-portable.zip`. Extract the entire ZIP and run `Pitstop.exe` from its `Pitstop` folder. Create a `pitstop-data` folder beside `Pitstop.exe` to keep state with the portable copy. The [Releases page](https://github.com/jancano/pitstop/releases) is the location for published builds. Until a release is published, build the candidate locally using the packaging command in the build section below.

## Quick start

Choose **New Project** from the welcome screen or **File → New Project**. Pick an Xmake or CMake template and a compiler-verified language standard. Review the generated files, then create the project in a new directory. Pitstop opens the generated folder through normal workspace trust. [Xmake setup](docs/architecture/xmake-workspaces.md) · [CMake setup](docs/architecture/cmake-integration.md) · [Local templates](docs/templates/authoring.md)

1. Configure the [Hello Modules example](examples/hello-modules) with the reference tools. Open the folder containing its `xmake.lua` in Pitstop and grant trust after reviewing the script.
2. Select **Xmake: hello-modules** in the toolbar and choose **Build** or **Run**. The executable prints `Hello, modules!`.
3. Open **View → Show Modules in Explorer** and **View → Module Dependencies**. Open `greetings.cppm` and invoke completion after `export import :` to see its interface partition.
4. With Xmake in Debug mode, set a breakpoint in `greetings-implementation.cpp` and press **F5** on the Visual Studio keymap. Inspect the stopped frame in **Debug**. [Hello Modules debugging tutorial](docs/architecture/native-debugging.md#debug-hello-modules)

To add a native dependency, open a trusted Xmake project and choose **Tools → Manage Xrepo Packages**. Refresh the catalog, select a package, read its details, and choose the consuming targets. Review the proposed `xmake.lua` changes before applying them and restoring the package. [Xrepo package tutorial](docs/architecture/xrepo-package-management.md#package-manager)

## What Pitstop supports

- Independent Git worktrees and a dockable Agent Workspace for the installed Codex App Server. Run tasks in separate trusted checkouts, review their actual Git changes, and use the existing Git actions to integrate them. [Git worktrees](docs/architecture/git-worktrees.md) · [Agent Workspace and commit messages](docs/architecture/agent-workspace.md)

- Xmake and CMake targets, source membership, dependencies, and active build configuration in the Explorer. CMake uses single-configuration Ninja in the verified profile. [CMake workspaces](docs/architecture/cmake-integration.md)
- Reviewed CMake project changes and standard-library module API inspection for the Windows LLVM-MinGW reference profile. [CMake standard-library example](examples/cmake-std)
- clangd completion, diagnostics, hover, navigation, reference search, and formatting. Saved interface changes trigger semantic recovery with open buffers preserved.
- A Module Explorer and dependency graph built from compiler evidence. Follow providers, navigate partitions, inspect direct consumers and potential transitive impact, and create module source files with an editable Xmake membership suggestion when needed.
- Inspect compiler-confirmed module declarations, implementations and re-exports. Complete symbols with verified module imports, select the analysis target for shared files, and preview module and partition renames. [Advanced module workflows](docs/architecture/advanced-module-intelligence.md#workflows)
- Inspect static C++ allocation, copy, move, lifetime and storage effects with an optional editor overlay and Performance Insights explorer. [C++ Performance Insights](docs/architecture/cpp-performance-insights.md)
- Run C++ inspections with the active compilation context, configure rule severity and profiles, and review clang-tidy fixes before applying them. [C++ Code Intelligence](docs/architecture/code-intelligence-foundation.md)
- Preview compiler-backed C++ refactorings and code generation in native projects, and request the same plans through MCP. [Advanced C++ code intelligence](docs/architecture/advanced-code-intelligence.md)
- Native build, rebuild, clean, cancellation, and run with compiler diagnostics, executable arguments, environment, working directory, console input and output, stop, and rerun.
- Native LLDB debugging on the Windows x64 reference profile with persistent breakpoints, stepping across modules, stack frames, lazy STL inspection, interactive terminal input and local attach and detach. [Debugger capabilities](docs/architecture/native-debugging.md)
- Memory, registers, disassembly, loaded images, and instruction and data breakpoints in native debugging sessions on the reference profile. [Advanced debugger guide](docs/architecture/advanced-native-debugging.md)
- A target-aware Xrepo Package Manager with catalog filters, recipe options, Xmake-backed update checks, reviewed project edits, and read-only browsing of installed files. [Package management](docs/architecture/xrepo-package-management.md)
- An HTTP client for workspace request files. Use **Tools → Endpoints** to send requests from `.http` or `.rest` files and inspect responses. **Generate Requests from OpenAPI** adds requests from an open OpenAPI JSON document so you can review and send them from the editor.
- Optional Discord Rich Presence. Set `PITSTOP_DISCORD_APPLICATION_ID` to a Discord application's numeric ID and choose in **Settings → Discord** whether to include workspace or file names. [Application and asset setup](docs/architecture/codebase-consolidation.md#discord-rich-presence).
- Read-only module intelligence for MCP clients. Enable MCP in Pitstop and configure a client to run `Pitstop.exe --mcp-attach`. Use `module_workspace` for dependencies, `module_semantics` for compiler-backed APIs and `module_rename_plan` for a reviewable rename preview. [Module MCP operations](docs/architecture/advanced-module-intelligence.md#mcp)
- MCP debugger inspection and authorized execution operations that use the same native debug session as the IDE. [Native debugger MCP tools](docs/architecture/native-debugging.md#mcp)

The editor, Git, terminal and shared debugger infrastructure come from Passenger. See the [Passenger repository](https://github.com/Zaneris/passenger) and the architecture guides for [Xmake](docs/architecture/xmake-workspaces.md), [clangd](docs/architecture/cpp-language-intelligence.md), [Build and Run](docs/architecture/native-build-run.md), and [module intelligence](docs/architecture/module-intelligence.md).

## Known limitations and roadmap

The Agent Workspace starts with Codex App Server. See the Phase 12.25 report for verification results and remaining work on provider coverage and task review. [Phase 12.25 verification](docs/architecture/phase12.25-verification.md)

Performance Insights covers the verified Windows Clang profile. Library effects depend on resolved declarations, and availability for imported SDK declarations is limited by Clang's AST projection. Native runtime profiling is a later milestone. [Performance capability and verification report](docs/architecture/cpp-performance-insights.md#verification)

The alpha validates the reference Windows x64 profile. Other Windows toolchains and Linux and macOS native workflows remain unverified. Native debugging launches evaluated Ninja artifacts and Xmake targets with default run behavior. Unsaved module interface changes can remain stale in consumers. Module API coverage depends on compiler evidence and the selected configuration. The project system controls which units rebuild. Included or hand-written Xrepo bindings need direct Lua edits. [CMake readiness](docs/architecture/cmake-phase12-verification.md) · [Module capability and readiness report](docs/architecture/advanced-module-intelligence.md#verification-and-readiness) · [Debugger limitations](docs/architecture/advanced-native-debugging.md) · [Package manager limitations](docs/architecture/xrepo-package-management.md#mcp-and-remaining-scope)

Report problems with the Pitstop version, toolchain versions, and a small reproducer in [GitHub Issues](https://github.com/jancano/pitstop/issues).

## Build and run

Install the .NET 11 SDK specified in [`global.json`](global.json), [just](https://github.com/casey/just), and Git. On Linux, install X11 and fontconfig libraries. Tests also use Python 3 and the .NET 10 SDK. Web language and container tests use Node.js and a Linux container engine, respectively.

```sh
just build                  # Debug build of Pitstop.slnx
just run                    # Open Pitstop
just test [FILTER]          # Run the test suite or matching tests
just screenshot pitstop.png # Render the window off-screen
```

The app is built under `artifacts/bin/Pitstop.App/debug/`. Run `Pitstop.exe` on Windows or `Pitstop` on macOS and Linux. Use `AVALONIA_TELEMETRY_OPTOUT=1` for builds outside `just`, including IDE builds.

To build the Windows candidate packages without a tag, run `just package-win win-x64` with `PITSTOP_RELEASE_VERSION=0.3.0-alpha.1` in the environment. The two packages are written to `artifacts/package/`. Set `PITSTOP_PACKAGE_DIRECTORY` to use a different directory under `artifacts/`. See [Codebase consolidation](docs/architecture/codebase-consolidation.md#windows-x64-package) for the native payload and installation checks.

## Application data

| Platform | Default data directory |
| --- | --- |
| Windows | `%LOCALAPPDATA%\Pitstop` |
| macOS | `~/Library/Application Support/Pitstop` |
| Linux | `$XDG_DATA_HOME/Pitstop` or `~/.local/share/Pitstop` |

`PITSTOP_SETTINGS` selects a different state directory. A `pitstop-data` directory beside a portable copy provides portable state. Settings, workspace state, cache and logs live under that root. The main log is `logs/pitstop.log`. Pitstop uses its own temporary directories and IPC names, and starts with its own workspace trust decisions.

CI builds and checks packages. Automatic application updates, release publishing, package registry publishing, and website deployment are disabled.

## Contribute

See [AGENTS.md](AGENTS.md) for repository conventions, [CLAUDE.md](CLAUDE.md) for architecture and testing details, and [CONTRIBUTING.md](CONTRIBUTING.md) for contribution guidance.

## License

Pitstop is distributed under the [MIT License](LICENSE). The original Passenger copyright and [third-party notices](THIRD_PARTY_NOTICES.md) accompany the source and builds.
