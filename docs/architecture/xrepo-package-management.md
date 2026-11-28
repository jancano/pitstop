# Xrepo packages

Pitstop uses the selected Xmake installation for package operations. The Windows x64 reference tools are Xmake and Xrepo 3.1.2+HEAD.5d21e9daf and LLVM-MinGW 23.1.6 with libc++. Windows provides Xrepo as a batch shim that delegates normal operations to `xmake lua private.xrepo`. Pitstop validates that backend through the selected Xmake executable. [Xmake workspace architecture](xmake-workspaces.md)

## Capability probe

Run this from the repository root with an empty output directory.

```powershell
python -I tools/xrepo-probe.py <xmake.exe> <llvm-mingw-root> artifacts/xrepo-evidence
```

The probe uses a local repository, a configurable header-only package and a named C++ module package. It sets `XMAKE_GLOBALDIR`, `XMAKE_TMPDIR`, `XMAKE_PKG_INSTALLDIR`, `XMAKE_MAIN_REPO` and `XMAKE_BINARY_REPO` for its child processes. The header consumer compiles only when the installed header contains the value selected by the package option. The C++23 consumer imports the installed module and checks its exported value. The probe keeps its raw outputs local and omits the values printed by `xrepo env`. For the optional fourth argument, supply a Pitstop executable and put the output directory outside any Git worktree.

| Command | Reference-profile result |
| --- | --- |
| `xrepo search <name>`, `xmake require --search <name>` | Both matched the local fixture. The output is presentation text. |
| `xrepo info --format=json <name>`, `xmake require --info --format=json <name>` | Both emit a package array with requested requirement, resolved version, repository, description, license, platform, architecture, and optional configuration definitions and installed fetch information. |
| `xrepo info --depgraph --format=json <name>`, `xmake require --depgraph --format=json <name>` | Both emit `root_packages` and `packages`. The fixture package entry includes `name`, `version` and `deps`. |
| `xrepo add-repo`, `xrepo list-repo`, `xrepo rm-repo`, `xmake repo --list` | The disposable global source could be added, listed and removed. The listing is presentation text. |
| `xrepo install -y -p mingw <name>`, `xrepo fetch --json -p mingw <name>` | Standalone install and fetch succeeded. Fetch returned the resolved version, include directories and license of that installation. |
| `xrepo env --show` | Prints environment data. Pitstop does not use this output. |
| `xrepo list` | The installed backend rejects this action. |
| `xrepo scan <name>` | Lists cached package versions and variant hashes with architecture and platform. Empty cache entries appear as a distinct state. The output is presentation text. |
| `xmake repo --update -y` | The update succeeded against the isolated local sources. |
| `xmake repo --add --global`, `xmake repo --remove --global` | The exact global commands used by Pitstop added and removed a local source in an isolated Xmake profile. |
| `xmake require -y`, `xmake require --list`, `xmake require --upgrade -y` | Project restore, listing and upgrade returned success. The project built against an explicit package option value. |

The catalog reads local file names under the evaluated repository directories reported by `core.package.repository.repositories`. Its export disables network sorting. Reading the list of local recipe paths avoids evaluating every recipe for incremental search. **Read Package Details** asks the resolver to evaluate metadata for the selected package and reads the recipe's available versions and homepage through the Xmake API when present. Available versions describe the current local recipe. Xmake resolves the chosen version or constraint for the active profile.

## Package Manager

1. Open a trusted Xmake project. Choose **Tools → Manage Xrepo Packages** or use the Xmake Explorer context menu.
2. Choose **Refresh Catalog**, filter the list and select a package. Use **Update Repositories** when you want Xmake to refresh repository data. Choose **Read Package Details**. You can select a recipe version or enter a constraint and read the details again to see Xmake's resolution.
3. Set any recipe-backed options and select consuming targets in the root `xmake.lua`. Choose **Preview Add**, review the declaration and target bindings, then choose **Apply and Restore**.
4. To remove a binding created in this workflow, select its package and target and choose **Preview Remove Bindings**. A marked block is recognized only while its generated declaration and bindings retain their expected form. Removing a subset keeps the remaining bindings and requirement. Removing its last binding checks for other evaluated consumers.
5. To change a version constraint on a dependency added in Pitstop, enter the new constraint, read its details, select one of the existing consuming targets, and choose **Preview Change Constraint**. The reviewed edit preserves the alias, configuration overrides, and all target bindings. **Updates → Upgrade Within Constraints** asks Xmake to upgrade the whole project with the saved requirements.

The generated declaration uses an explicit Xmake alias for a repository-qualified package. This lets the generated targets bind the alias while the resolver selects the requested repository. The IDE test adds one package to two targets and compiles both using the configured header. It then removes one binding and checks that the other remains.

Pitstop rejects stale previews and unsaved project scripts. Package changes use the native workspace's operation gate. After applying a reviewed change, restore runs using the project's own Xmake executable and active configuration. A restore failure leaves the reviewed script change available for retry or editing. Xmake owns package resolution, installation directories, integrity checks and lockfile behavior. Re-evaluation refreshes target membership and the semantic compilation database through the existing workspace lifecycle.

**Package sources** distinguishes global and project sources. Preview and apply each scope explicitly. Pitstop can add a project repository to the root script and can remove its own unchanged declaration. Xmake's project repository syntax requires a path without spaces. Configure authentication through Git or SSH and enter a URL without inline credentials.

**Installed for this project** lists the bindings and versions Xmake reported for the active configuration. Filter by target to see its installed bindings and any packages whose installation files were unavailable. Select an installed binding to inspect its directory or open it in the file manager. **Dependency graph** asks Xmake for the current project's graph and labels direct requirements, transitive packages and dependency edges. **Inspect Cache Variants** reads the reported installed cache entries for the selected package, including Xrepo's variant hashes. Installation directories and Xrepo hashes distinguish variants with the same version.

**Package locking** displays Xmake's evaluated `package.requires_lock` policy and available locked entries for the active platform and architecture. **Preview Enable Package Locking** proposes the policy change in the root script. Apply and restore lets Xmake write `xmake-requires.lock`. Commit the lockfile to share the recorded resolutions with collaborators.

Module ownership needs both an installed package's module metadata for the evaluated target and a compiler-confirmed module provider for that exact source and logical name. The module index keeps unknown ownership when either source is missing or ambiguous. The Module Explorer groups confirmed providers by package name. [Module Intelligence](module-intelligence.md)

To reproduce the named-module example, run the capability probe and open its `run/module-consumer` folder. Build the `consumer` target and open `main.cpp`. The installed package provides `pitstop.probe` and the consumer imports it with `import pitstop.probe;`. The package recipe installs a module interface and the Xmake metadata that declares its path and logical name.

Template authors can put ordinary `add_requires` and `add_packages` calls in the generated `xmake.lua`. Review them with the rest of the generated project, open the project as a trusted workspace, and choose **Restore Project Packages** when ready to install. [Template authoring](../templates/authoring.md)

## Windows verification

The reference probe verified a configurable header with a transitive dependency and a separate C++23 named-module package. Actual MCP client calls read evaluated declarations, installed target bindings, sources and catalog results. The client requested an authorized Xmake restore and retrieved compiler-confirmed package ownership through `module_workspace`.

Locked restore and `just build` passed with zero warnings and errors. `just test XrepoPackageTests 1` passed on the reference tools. The fixture tests package details when the resolver returns multiple rows, a direct requirement also used transitively, two target bindings, clangd completion and navigation after restore, an exact version change and lock, repository edits, and binding removal. It preserves a user-owned compilation database. The focused unit suite passed 23 tests and skipped its opt-in module scale test. Set `PITSTOP_XMAKE`, `PITSTOP_TEST_LLVM_MINGW`, and `PITSTOP_CLANGD` to the reference tool paths to repeat the headless check.

The combined native regression run reached its time limit. Split runs passed 22 workspace, Explorer, template, and native MCP tests, nine clangd, module, and MCP tests, and three build and run tests. The split runs recorded zero failures or skips. Previously verified native debugger cases are recorded in the Phase 9.5 report. [Advanced native debugging](advanced-native-debugging.md#verification-on-windows-x64)

The unsigned Windows x64 portable archive was freshly extracted and exercised over MCP for package operations, native build and run, and advanced LLDB inspection. A clean per-user installation passed the same Xrepo and LLDB smoke tests. Uninstall restored the user PATH and removed the installed application, shortcut, and registrations. The packaging command validated portable state isolation. Portable inventory checks found no package repositories, compilation databases, or package cache directories.

| Package | Bytes | SHA-256 |
| --- | ---: | --- |
| Portable ZIP | 143,753,671 | `bd0f28e1952ed0c9b835742f34d5f042e821d9343b9ced387817654104ed6640` |
| Installer | 157,681,772 | `ea0a7efe212bb5c3a090573cf1c93ebe9cb572b228a4242d899b751e7d70169d` |

The light and dark captures show a real local recipe, its Boolean build option, two consuming targets, and the reviewed Lua edit. [Light preview](../screenshots/xrepo-preview-light.png) · [Dark preview](../screenshots/xrepo-preview-dark.png)

### Performance observations

The probe writes wall-clock durations to `durations.json`. Set `PITSTOP_XREPO_PROBE_CATALOG_SIZE=2500` when supplying a Pitstop executable to repeat the catalog measurement. On a Windows x64 machine with a Ryzen 9 3900X, the portable build took 0.82 seconds to find a real fixture in a repository containing 2,500 additional synthetic catalog entries. A query paging to the last synthetic entry took 0.63 seconds. Both measurements include child-process launch, source enumeration, filtering, and MCP transport. The synthetic entries only exercise local filename discovery. In the same run, Xmake project metadata and graph queries took 1.04 seconds and 0.63 seconds. MCP restore of the already installed fixture took 0.94 seconds. Switching to the named-module workspace and waiting for compiler-backed ownership took 7.85 seconds. Downloads and first-time builds have separate durations and vary by package.

## MCP and remaining scope

`native_packages` reads bounded declarations, installed target bindings, local catalog matches and source availability. The tool omits private repository paths and URLs. `native_package_restore` uses the existing authorization boundary because restoration can execute trusted package recipes. It supports restoring declared dependencies and requesting an Xmake upgrade with the existing constraints.

Pitstop supports automatic edits to the saved root script and its own intact package and repository blocks. Use the Lua editor for included targets, conditional declarations, custom repositories with unsupported path syntax, and hand-written package changes. The Updates panel offers an explicit project-wide Xmake upgrade and reviewed version-constraint changes for generated package declarations. An independent compatibility check or an update matrix is unavailable. Cache inspection is available on Windows x64. Global cache deletion remains an external Xrepo operation.

Catalog search covers package and repository names. Description, category, and tag filters would require indexed metadata beyond the local recipe filenames. The installation view shows evaluated target bindings, and the dependency graph comes from an explicit Xmake query. Repository revision, refresh history, and package file browsing have limited coverage. Verification used isolated local sources on Windows x64. Remote authentication workflows and other native profiles remain unverified.

The package views share the workspace model, trust checks, Xmake's process gate and child-process ownership. Native package records live in `Pitstop.ProjectSystem`. Xmake-specific resolver metadata, configuration options, repositories, and Lua edits stay in `Pitstop.Xmake`. Future CMake, Conan, and vcpkg providers can supply installed bindings and module evidence through the same workspace and target contracts while retaining their own resolution, versions and configuration models.
