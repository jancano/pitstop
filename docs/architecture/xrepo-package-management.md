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
| `xmake require --info --format=json --upgrade` | Xmake resolves the whole project's saved requirements with their options in the active configuration and previews versions beyond the current lock. The reference fixture resolved a newer version under its existing range with the same effective options and left the lockfile byte-for-byte intact. |

The catalog reads local file names under the evaluated repository directories reported by `core.package.repository.repositories`. Its export disables network sorting. Reading the list of local recipe paths avoids evaluating every recipe for incremental search. **Read Package Details** asks the resolver to evaluate metadata for the selected package and reads the recipe's available versions and homepage through the Xmake API when present. Available versions describe the current local recipe. Xmake resolves the chosen version or constraint for the active profile.

### Catalog metadata

Catalog search covers names, repository names, and indexed descriptions. **Catalog filters** lets you narrow the list by repository, package kind, platform, license, and any supplied tags. The filters describe indexed metadata. Xmake supplies the evaluated platform and package configuration for a specific selection.

**Refresh Official Index** explicitly downloads the public Xmake discovery index. Pitstop saves it atomically under its own state directory and shows the index generation date. The app joins records to packages in a locally configured official repository. Offline browsing reuses the saved index. Private and local repositories can supply an optional `pitstop-catalog.json` file at the repository root using the index's package fields. The example uses a repository-specific tag. [Xmake Packages Index](https://github.com/xmake-io/xmake-packages-index)

```json
{
  "packages": [
    {
      "name": "example",
      "description": "A configurable local library",
      "kind": "library",
      "platforms": ["mingw"],
      "license": "MIT",
      "tags": ["local"]
    }
  ]
}
```

## Package Manager

1. Open a trusted Xmake project. Choose **Tools → Manage Xrepo Packages** or use the Xmake Explorer context menu.
2. In **Discover**, choose **Refresh Catalog**, filter the list and select a package. A local description appears when the catalog has one. Choose **Read Package Details** to inspect the recipe with Xmake. Select a recipe version or enter a constraint and read the details again to see Xmake's resolution. To refresh repositories, use **Update Repositories** in **Sources**.
3. Set any recipe-backed options and select consuming targets in the root `xmake.lua`. Choose **Preview Add**, review the declaration and target bindings, then choose **Apply and Restore**.
4. To remove a binding created in this workflow, select its package and target and choose **Preview Remove Bindings**. A marked block is recognized only while its generated declaration and bindings retain their expected form. Removing a subset keeps the remaining bindings and requirement. Removing its last binding checks for other evaluated consumers.
5. To change a version constraint on a dependency added in Pitstop, enter the new constraint, read its details, select one of the existing consuming targets, and choose **Preview Change Constraint**. The reviewed edit preserves the alias, configuration overrides, and all target bindings. **Updates → Upgrade Within Constraints** asks Xmake to upgrade the whole project with the saved requirements.

The generated declaration uses an explicit Xmake alias for a repository-qualified package. This lets the generated targets bind the alias while the resolver selects the requested repository. The IDE test adds one package to two targets and compiles both using the configured header. It then removes one binding and checks that the other remains.

Pitstop rejects stale previews and unsaved project scripts. Package changes use the native workspace's operation gate. After applying a reviewed change, restore runs using the project's own Xmake executable and active configuration. A restore failure leaves the reviewed script change available for retry or editing. Xmake owns package resolution, installation directories, integrity checks and lockfile behavior. Re-evaluation refreshes target membership and the semantic compilation database through the existing workspace lifecycle.

**Sources** distinguishes global and project repositories. Preview and apply each scope explicitly. Pitstop can add a project repository to the root script and can remove its own unchanged declaration. Xmake's project repository syntax requires a path without spaces. Configure authentication through Git or SSH and enter a URL without inline credentials.

**Installed** lists the bindings and versions Xmake reported for the active configuration. Filter by target to see its installed bindings and any packages whose installation files were unavailable. Select a binding to list its headers, libraries, module interfaces, and shared files or open its directory in the file manager. Pitstop learns the exact installation directories from the evaluated workspace and checks Xmake's installation manifest. Editor changes, workspace edits, Explorer operations, and MCP writes use the shared read-only file checks. Source navigation can still open these files.

**Dependency graph** asks Xmake for the current project's graph and labels direct requirements, transitive packages and dependency edges. **Inspect Cache Variants** shows Xrepo's variant hashes in **Output**, which also holds output from package operations. Installation directories and Xrepo hashes distinguish variants with the same version.

**Check for Updates** compares the normal and upgrade resolutions from Xmake. The result shows the installed and locked versions, saved requirement, resolver candidate, affected targets, and any repository or effective configuration change. Select a catalog entry before checking to compare its newest recipe release with the allowed resolution. Pitstop labels a candidate when Xmake resolves a newer supported numeric release with the same repository and effective options. Installing and building tests actual compatibility. **Upgrade Within Constraints** operates on the whole project. An individual change to the saved version constraint has its own reviewed preview.

**Locking** displays Xmake's evaluated `package.requires_lock` policy and available locked entries for the active platform and architecture. **Preview Enable Package Locking** proposes the policy change in the root script. Apply and restore lets Xmake write `xmake-requires.lock`. Commit the lockfile to share the recorded resolutions with collaborators.

Module ownership needs both an installed package's module metadata for the evaluated target and a compiler-confirmed module provider for that exact source and logical name. The module index keeps unknown ownership when either source is missing or ambiguous. The Module Explorer groups confirmed providers by package name. Import completion uses the active target's verified providers and package bindings. Pitstop displays those suggestions immediately and merges clangd results as they arrive. [Module Intelligence](module-intelligence.md)

The Package Manager screenshots show the `acl` recipe in a local catalog with 2,048 entries. [Light theme](../screenshots/xrepo/xrepo-local-details-light.png) · [Dark theme](../screenshots/xrepo/xrepo-local-details-dark.png)

To reproduce the named-module example, run the capability probe and open its `run/module-consumer` folder. Build the `consumer` target and open `main.cpp`. The installed package provides `pitstop.probe` and the consumer imports it with `import pitstop.probe;`. The package recipe installs a module interface and the Xmake metadata that declares its path and logical name.

Template authors can put ordinary `add_requires` and `add_packages` calls in the generated `xmake.lua`. Review them with the rest of the generated project, open the project as a trusted workspace, and choose **Restore Project Packages** when ready to install. [Template authoring](../templates/authoring.md)

## Windows verification

The reference probe verified a configurable header with a transitive dependency and a separate C++23 named-module package. Actual MCP client calls read evaluated declarations, installed target bindings, sources and catalog results. The client requested an authorized Xmake restore and retrieved compiler-confirmed package ownership through `module_workspace`.

Locked restore and `just build` passed with zero warnings and errors. `just test XrepoPackageTests 1` passed on the reference tools. The fixture covers catalog filtering, read-only browsing, two target bindings, clangd completion and navigation, package module import completion, a pinned release with an outside candidate, and an upgrade within the saved range. It verifies that previewing the upgrade preserves the lockfile, builds the upgraded configuration, checks repository edits and binding removal, and preserves a user-owned compilation database. The focused unit suite passed 23 tests and skipped its opt-in module scale test.

The final regression runs passed 22 workspace, Explorer, template, and native MCP tests and nine clangd, module, and MCP tests. They recorded zero failures or skips. Native build, run, and advanced debugger smoke tests also passed against both Windows packages. [Advanced native debugging](advanced-native-debugging.md#verification-on-windows-x64)

The unsigned Windows x64 portable archive was freshly extracted and exercised over MCP for package operations, native build and run, and advanced LLDB inspection. A clean per-user installation passed the same Xrepo and LLDB smoke tests. Uninstall restored the user PATH and removed the installed application, shortcut, and registrations. The packaging command validated portable state isolation. Portable inventory checks found no package repositories, compilation databases, or package cache directories.

| Package | Bytes | SHA-256 |
| --- | ---: | --- |
| Portable ZIP | 143,796,189 | `9ed26101e145e5161e9b555fa08d8141b0ced01ed7aa28ff3b8ed0d7793a9952` |
| Installer | 157,729,519 | `c256968be5b160222ddd82429e418a326536e1774c4dea1ed170846c07bd6b40` |

### Phase 10 screenshot matrix

The captures use the headless desktop and actual Xmake, clangd, and clang-scan-deps fixtures. The active install capture holds the real Xmake install hook until the two frames are rendered. The failure capture uses a local recipe that deliberately fails its install hook.

| State | Light | Dark |
| --- | --- | --- |
| Browse | [Light](../screenshots/xrepo/xrepo-browse-light.png) | [Dark](../screenshots/xrepo/xrepo-browse-dark.png) |
| Search and catalog filters | [Light](../screenshots/xrepo/xrepo-search-light.png) | [Dark](../screenshots/xrepo/xrepo-search-dark.png) |
| Package details | [Light](../screenshots/xrepo/xrepo-details-light.png) | [Dark](../screenshots/xrepo/xrepo-details-dark.png) |
| Version selection | [Light](../screenshots/xrepo/xrepo-versions-light.png) | [Dark](../screenshots/xrepo/xrepo-versions-dark.png) |
| Dynamic recipe options | [Light](../screenshots/xrepo/xrepo-configuration-light.png) | [Dark](../screenshots/xrepo/xrepo-configuration-dark.png) |
| Consuming targets | [Light](../screenshots/xrepo/xrepo-targets-light.png) | [Dark](../screenshots/xrepo/xrepo-targets-dark.png) |
| Project-change preview | [Light](../screenshots/xrepo/xrepo-preview-light.png) | [Dark](../screenshots/xrepo/xrepo-preview-dark.png) |
| Active installation | [Light](../screenshots/xrepo/xrepo-installing-light.png) | [Dark](../screenshots/xrepo/xrepo-installing-dark.png) |
| Successful installation | [Light](../screenshots/xrepo/xrepo-success-light.png) | [Dark](../screenshots/xrepo/xrepo-success-dark.png) |
| Installation failure | [Light](../screenshots/xrepo/xrepo-failure-light.png) | [Dark](../screenshots/xrepo/xrepo-failure-dark.png) |
| Installed bindings and files | [Light](../screenshots/xrepo/xrepo-installed-light.png) | [Dark](../screenshots/xrepo/xrepo-installed-dark.png) |
| Updates | [Light](../screenshots/xrepo/xrepo-updates-light.png) | [Dark](../screenshots/xrepo/xrepo-updates-dark.png) |
| Dependency graph | [Light](../screenshots/xrepo/xrepo-dependency-graph-light.png) | [Dark](../screenshots/xrepo/xrepo-dependency-graph-dark.png) |
| Package sources | [Light](../screenshots/xrepo/xrepo-sources-light.png) | [Dark](../screenshots/xrepo/xrepo-sources-dark.png) |
| Project Explorer package nodes | [Light](../screenshots/xrepo/xrepo-explorer-light.png) | [Dark](../screenshots/xrepo/xrepo-explorer-dark.png) |
| Package-provided module nodes | [Light](../screenshots/xrepo/xrepo-package-modules-light.png) | [Dark](../screenshots/xrepo/xrepo-package-modules-dark.png) |
| clangd completion from an installed header | [Light](../screenshots/xrepo/xrepo-clangd-completion-light.png) | [Dark](../screenshots/xrepo/xrepo-clangd-completion-dark.png) |
| Contextual import completion | [Light](../screenshots/xrepo/xrepo-import-completion-light.png) | [Dark](../screenshots/xrepo/xrepo-import-completion-dark.png) |

To reproduce the matrix, set `PITSTOP_TEST_XREPO_SHOTS` to an output directory and configure `PITSTOP_CLANGD` and `PITSTOP_CLANG_SCAN_DEPS` alongside the reference Xmake and LLVM-MinGW paths. Run `just test XrepoPackageTests 1`.

### Performance observations

The probe writes wall-clock durations to `durations.json`. Set `PITSTOP_XREPO_PROBE_CATALOG_SIZE=2500` when supplying a Pitstop executable to repeat the catalog measurement. On a Windows x64 machine with a Ryzen 9 3900X, the portable build took 1.29 seconds to find a real fixture in a repository containing 2,500 additional synthetic catalog entries. A query paging to the last synthetic entry took 0.66 seconds. Both measurements include child-process launch, source enumeration, filtering, and MCP transport. The synthetic entries only exercise local filename discovery. In the same run, Xmake project metadata and graph queries took 1.76 seconds and 0.80 seconds. MCP restore of the already installed fixture took 0.87 seconds. Switching to the named-module workspace and waiting for compiler-backed ownership took 7.26 seconds. Downloads and first-time builds have separate durations and vary by package.

## MCP and remaining scope

`native_packages` reads bounded declarations, installed target bindings, local catalog matches and source availability. The tool omits private repository paths and URLs. `native_package_restore` uses the existing authorization boundary because restoration can execute trusted package recipes. It supports restoring declared dependencies and requesting an Xmake upgrade with the existing constraints.

Pitstop supports automatic edits to the saved root script and its own intact package and repository blocks. Use the Lua editor for included targets, conditional declarations, custom repositories with unsupported path syntax, and hand-written package changes. Xmake can resolve branches, commits, and release strings that have no reliable numeric ordering. The Updates view shows those versions and marks the recommendation as unknown when it cannot compare them. Cache inspection is available on Windows x64. Global cache deletion remains an external Xrepo operation.

The official index's coverage depends on upstream metadata. Repository revision and refresh history have limited coverage. Verification uses isolated local sources on Windows x64. Remote authentication workflows and other native profiles remain unverified.

The package views share the workspace model, trust checks, Xmake's process gate and child-process ownership. Native package records live in `Pitstop.ProjectSystem`. Xmake-specific resolver metadata, configuration options, repositories, and Lua edits stay in `Pitstop.Xmake`. Future CMake, Conan, and vcpkg providers can supply installed bindings and module evidence through the same workspace and target contracts while retaining their own resolution, versions and configuration models.
