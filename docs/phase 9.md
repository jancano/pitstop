# Pitstop — Phase 9: Integrated Native Debugging

## 1. Context and mission

Pitstop is an independent, open-source, modules-first C and C++ IDE derived from Passenger.

Previous milestones established:

- Independent application identity and distribution.
- Native-first project creation.
- Declarative project templates.
- Extensible language-standard catalog.
- Provider-neutral native project-system architecture.
- First-class Xmake integration.
- clangd language intelligence.
- P1689 module indexing.
- Module Explorer.
- Interactive module dependency graph.
- Contextual import completion.
- Native Build and Run.
- Native run configurations.
- Compiler and linker diagnostics.
- MCP integration.
- Consolidated Pitstop project and namespace identity.
- Preserved general-purpose IDE infrastructure.

Phase 7.5 consolidated the inherited codebase while preserving valuable general-purpose IDE capabilities.

Phase 8 established the native debugger foundation and investigated the actual behavior of LLVM's official lldb-dap adapter.

The objective of Phase 9 is to deliver a fully integrated native debugging experience using that verified foundation.

Pitstop remains implemented in C#, .NET and Avalonia.

Do not reintroduce managed-development functionality into the native product.

---

## 2. Establish the actual Phase 8 baseline

Before making changes, read:

- AGENTS.md.
- CLAUDE.md.
- docs/architecture/codebase-consolidation.md.
- docs/architecture/native-first-ide.md.
- docs/architecture/native-debugger-foundation.md.
- Native project-system architecture.
- Native Build and Run architecture.
- Module Intelligence architecture.
- Phase 8 implementation report.
- Phase 8 capability matrix.
- Captured DAP transcripts.
- Native debugging fixtures.
- Existing debugger implementation and tests.

Inspect the actual working tree, including any unpublished local changes.

Preserve existing user changes.

Determine:

- The exact validated LLDB distribution and version.
- The supported compiler and debugger combination.
- The verified DAP capabilities.
- The chosen Xmake launch strategy.
- The verified console and terminal behavior.
- The established process-ownership policy.
- The limitations of expression evaluation.
- The verified libc++ formatter behavior.
- The available module-context evidence.
- The remaining managed verification dependencies.

Do not assume that every capability proposed during Phase 8 was successfully validated.

Phase 8's actual findings take precedence over theoretical LLDB capabilities and illustrative architecture proposals.

If a required debugging capability remains blocked, document the blocker and address it before claiming the corresponding integration is complete.

---

## 3. Objective and user experience

A user must be able to:

1. Open or create a native C or C++ project.
2. Select an executable target.
3. Select a Debug configuration.
4. Set a breakpoint in a source file, module interface or partition.
5. Press F5 or select Debug.
6. Build the target through its project provider.
7. Launch the executable through LLDB.
8. Stop at the breakpoint.
9. Inspect threads, stack frames, arguments and local variables.
10. Evaluate supported expressions.
11. Inspect standard-library containers.
12. Step through code.
13. Continue execution.
14. Stop or restart the session.

All of this must happen inside Pitstop.

The debugger should feel like an integrated professional IDE feature rather than a wrapper around an external command-line debugger.

---

## 4. Architectural requirements

Reuse the verified native debugger foundation from Phase 8.

Reuse existing Pitstop components wherever suitable:

- Pitstop.Dap.
- Native debugger session infrastructure.
- Debugger tool windows.
- Breakpoint storage.
- Breakpoint rendering.
- Variable trees.
- Stack-frame presentation.
- Thread presentation.
- Watches.
- Debug console.
- Navigation.
- Run configurations.
- Build orchestration.
- Terminal.
- Process ownership.
- Workspace trust.
- Background execution.
- Cancellation.
- Problems infrastructure.

Do not implement a second debugger UI.

Do not implement another DAP transport.

Do not implement a custom native debugging engine.

Use the official lldb-dap adapter.

Keep adapter-specific behavior inside the native debugging implementation.

The application UI should consume a coherent debugger session model.

The native debugger must depend on provider-neutral launch information rather than assuming that every native project uses Xmake.

Preserve the future architectural path for CMake.

Do not implement CMake in this phase.

---

## 5. Native debugger session model

Implement a robust native session lifecycle.

Represent states such as:

- Discovering adapter.
- Preparing launch.
- Building.
- Initializing.
- Configuring.
- Launching.
- Running.
- Paused.
- Resuming.
- Stopping.
- Disconnecting.
- Exited.
- Failed.

Use the existing architecture to determine the exact state representation.

Do not create redundant state machines.

Ensure that:

- State transitions are deterministic.
- Invalid commands are rejected.
- The UI reflects the current session state.
- Requests can be canceled.
- Obsolete responses cannot update newer sessions.
- Breakpoint and variable responses are associated with the correct session.
- Session teardown is bounded.
- The application remains responsive.
- Debugger failures do not corrupt workspace state.

Do not assume that every DAP stop suspends all threads.

Represent the actual state reported by the adapter.

---

## 6. LLDB settings and tool discovery

Integrate Phase 8 debugger discovery into the existing native toolchain settings.

Support:

- Automatic lldb-dap discovery.
- Explicit debugger executable selection.
- Existing environment-variable overrides.
- Debugger version display.
- Validation.
- Missing-tool diagnostics.
- Capability information.
- Toolchain compatibility information.

Preserve the discovery precedence established in Phase 8.

Show an actionable error if the debugger is unavailable.

Do not silently replace the user's debugger or compiler.

Do not automatically download tools.

Do not require proprietary debugger components or installed VS Code extensions.

The compiler, language server and debugger may originate from different compatible distributions if validated during Phase 8.

---

## 7. Debug launch integration

Integrate native debugging with the existing run-configuration system.

Support, according to verified capabilities:

- Executable target selection.
- Build before Debug.
- Active build configuration.
- Program arguments.
- Environment variables.
- Working directory.
- Runtime library search paths.
- Console selection.
- Source mappings.
- Stop on entry.
- Adapter-specific options where justified.

Use the native launch-plan contract established in Phase 8.

Do not duplicate existing run configuration data unnecessarily.

Preserve Xmake's evaluated runtime configuration wherever the verified launch strategy supports it.

Do not assume that direct executable launching reproduces arbitrary Xmake run hooks.

Apply the chosen Phase 8 strategy.

For unsupported custom run behavior:

- Detect it where reliable metadata is available.
- Explain the limitation.
- Offer a supported explicit debug configuration where appropriate.
- Do not silently ignore behavior that could materially change program execution.

Never execute the application twice.

Never execute run hooks twice.

Do not invoke individual compiler commands instead of the native project provider.

Xmake remains authoritative for builds.

---

## 8. Build before Debug

Integrate debugging with the existing native build system.

When Build before Debug is enabled:

1. Resolve the selected executable target.
2. Capture the active project configuration.
3. Execute the build through the provider.
4. Wait for successful completion.
5. Resolve the resulting executable and launch environment.
6. Start the debugger.

If compilation fails:

- Do not launch the debugger.
- Display actual compiler and linker diagnostics.
- Preserve source navigation.
- Present the failure through the existing Build and Problems infrastructure.

If compilation is canceled, do not launch the debugger.

Prevent races between:

- Build.
- Configuration changes.
- Workspace evaluation.
- Debug launch.
- Clean and Rebuild.
- Workspace closure.

Do not silently switch the active build configuration to Debug.

Warn when the selected artifact lacks suitable debug information or uses optimization settings that limit inspection.

Preserve the user's configuration unless an explicit change is requested.

---

## 9. Main toolbar and debugger commands

Integrate native debugging into the existing toolbar, menus and keyboard shortcuts.

Support, where verified:

- Debug.
- Attach to Process.
- Continue.
- Pause.
- Stop.
- Restart.
- Step Into.
- Step Over.
- Step Out.
- Run to Cursor.
- Toggle Breakpoint.
- Enable or Disable Breakpoint.
- Remove Breakpoint.

Preserve existing Pitstop keymap conventions.

Ensure command availability follows actual session state and adapter capabilities.

Examples:

- Step commands are disabled while the debuggee is running.
- Pause is available only when supported and appropriate.
- Continue is available when the selected execution context can resume.
- Debug requires a suitable executable target.
- Library targets are not launched directly as executables.
- Unsupported operations have clear explanations.

Do not leave managed debugger commands active in the native product.

Do not expose unsupported native commands merely because inherited UI controls already exist.

---

## 10. Breakpoint management

Reuse the existing breakpoint infrastructure.

Implement native source breakpoints for:

- C source files.
- C++ source files.
- Headers where meaningful.
- Primary module interfaces.
- Exported interface partitions.
- Internal partitions.
- Implementation units.
- Generated sources where supported.

Breakpoint semantics must not depend exclusively on file extensions.

Support:

- Persistent breakpoints.
- Enabling and disabling.
- Removal.
- Breakpoint verification.
- Pending breakpoints.
- Unresolved breakpoints.
- Relocated breakpoints.
- Conditional breakpoints.
- Hit-count conditions where verified.
- Logpoints where verified.
- Function breakpoints where verified.

Preserve the original requested location separately from the location resolved by LLDB.

Do not silently move the user's stored breakpoint because the debugger resolved it to another executable line.

Display verification failures and adapter messages.

Synchronize breakpoint changes with the active session.

Handle breakpoints added, edited or removed while debugging according to actual adapter capabilities.

Do not assume that setBreakpoints updates only one breakpoint. Respect DAP's source-specific replacement semantics.

Preserve existing breakpoint state across IDE restarts.

---

## 11. Breakpoints tool window

Adapt the existing Breakpoints tool window for native applications.

Display appropriate information:

- Source file.
- Requested line.
- Verified line where different.
- Enabled state.
- Verification state.
- Condition.
- Hit condition.
- Log message.
- Adapter-provided explanation.
- Confirmed language-module context.
- Target context where unambiguous.

Allow users to:

- Navigate to source.
- Enable or disable.
- Edit conditions.
- Edit supported hit conditions.
- Edit supported log messages.
- Remove individual breakpoints.
- Manage multiple breakpoints.

Do not preserve obsolete managed exception-breakpoint selectors that are incompatible with native debugging.

Use capability-driven controls for native exception breakpoints where verified.

---

## 12. Call Stack and thread integration

Reuse the existing stack-frame and thread presentation infrastructure.

Display:

- Threads.
- Thread names where available.
- Thread identifiers.
- Stopped or running state where known.
- Selected thread.
- Stack frames.
- Function names.
- Source locations.
- Module context where confirmed.
- Binary image information where available.
- External and unavailable source frames.

Support:

- Thread selection.
- Stack-frame selection.
- Source navigation.
- Refresh after stops.
- Lazy loading or pagination where appropriate.

Handle large stacks without blocking the UI.

Preserve adapter-reported frame names and types.

Do not assume managed method naming conventions.

Do not fabricate source paths, thread states or frame locations.

Handle library code, unavailable source files, generated sources and optimized frames gracefully.

Source navigation must respect actual source mappings and canonical path handling.

---

## 13. Variables and scopes

Integrate native DAP scopes and variables with the existing debugger variable tree.

Support:

- Local variables.
- Arguments.
- Globals where provided.
- Static variables where provided.
- Nested scopes.
- Structures.
- Classes.
- Enumerations.
- Arrays.
- Pointers.
- References.
- Nested values.
- Standard-library containers.
- Smart pointers.

Use adapter-provided:

- Variable references.
- Type information.
- Value summaries.
- Named and indexed variable counts.
- Evaluate names.
- Memory references where appropriate.
- Presentation hints.

Expand children lazily.

Use pagination when advertised and verified.

Avoid loading enormous object trees automatically.

Preserve selection and expansion state across compatible debugger stops where safe.

Invalidate frame-dependent data when:

- The selected frame changes.
- The selected thread changes.
- The debuggee resumes.
- The session ends.
- A new stop generation begins.

Do not display obsolete values as current values.

Where supported and verified, allow explicit user-initiated variable modification.

Do not implement arbitrary memory mutation through ordinary variable controls.

---

## 14. STL visualization

Use the verified LLDB formatters from Phase 8.

Support the standard-library types that were actually validated.

Relevant types may include:

- std::string.
- std::string_view.
- std::vector.
- std::array.
- std::map.
- std::unordered_map.
- std::optional.
- std::variant.
- std::tuple.
- std::unique_ptr.
- std::shared_ptr.

Display adapter-provided summaries and synthetic children naturally.

Where available, present:

- Container size.
- Indexed children.
- Key-value pairs.
- Optional engagement.
- Variant alternatives.
- Smart-pointer pointees.
- Null values.
- Nested containers.

Do not reconstruct STL internals using hard-coded libc++ or libstdc++ memory layouts.

Do not invent container sizes or children.

Do not assume that every formatter works on every platform or library version.

Fall back to the adapter's raw representation where a formatter is unavailable.

Handle optimized-out, inaccessible and invalid values clearly.

Do not automatically execute arbitrary project-provided Python formatters.

---

## 15. Watches and expression evaluation

Adapt the inherited Watches infrastructure for C and C++.

Support:

- Adding expressions.
- Editing expressions.
- Removing expressions.
- Persistent watch expressions where appropriate.
- Evaluation in the selected stack frame.
- Refresh after relevant stops.
- Error reporting.
- Expanded results.
- Explicit evaluation through the Debug Console.

Distinguish DAP evaluation contexts where relevant:

- Watch.
- Hover.
- REPL.
- Clipboard.
- Variables.

Use the actual Phase 8 evaluation findings.

C++ expression evaluation can execute code and change program state.

Automatically evaluated watches, hover inspection and inline values must use a conservative policy.

Do not assume that an arbitrary expression or method call is side-effect free.

Use adapter-supported restrictions where verified.

Require explicit user action for evaluations that may execute code in the debuggee.

If side-effect-free evaluation cannot be reliably guaranteed, limit automatic evaluation to safe supported cases or adapter-provided variable data.

Preserve actionable expression errors without disrupting the debugging session.

---

## 16. Debugger integration with the editor

Adapt the existing editor debugger presentation.

Implement:

- Breakpoint gutter.
- Verified and unresolved breakpoint states.
- Current execution location.
- Selected stack-frame location.
- Source navigation on debugger stops.
- Source navigation on frame selection.
- Variable hover where safely supported.
- Inline values where reliable.
- Contextual breakpoint commands.
- Run to Cursor where verified.

Inline values must be based on actual current debugger data.

Do not evaluate arbitrary expressions merely to populate editor decorations.

Do not infer values from source text.

Avoid unnecessary debugger requests for files or frames that are no longer active.

Clear execution markers, inline values and debugger hover content when execution resumes or the session ends.

Do not lose unsaved editor buffers.

Do not silently overwrite source files to match debug information.

If source contents differ from the compiled artifact, provide a meaningful warning where evidence supports it.

Preserve existing clangd and Module Intelligence behavior while debugging.

Do not restart clangd merely because a debug session starts or stops.

---

## 17. Module-aware debugging

Modules-first remains Pitstop's defining product philosophy.

Integrate native debugging with the existing Pitstop.Modules workspace where confirmed metadata is available.

Distinguish:

- C++ named language modules.
- Module interface partitions.
- Internal partitions.
- Implementation units.
- Xmake targets.
- Executable images.
- Shared libraries.
- DAP loaded binary modules.

Do not confuse C++ language modules with DAP loaded modules.

### Stack-frame context

Where the module index can confirm ownership, display the corresponding language-module name beside the stack frame.

Support navigation from a stack frame to the relevant Module Explorer entry.

Preserve uncertainty when:

- A source belongs to several targets.
- The module index is incomplete.
- Implementation-unit ownership is unknown.
- Debug information references generated sources.
- A source path cannot be mapped reliably.
- The indexed configuration differs from the debugged artifact.

Do not invent ownership based on filenames or imported module names.

### Breakpoint context

Where meaningful, associate source breakpoints with confirmed language modules and partitions.

Allow module context to improve breakpoint navigation and presentation.

Do not change breakpoint semantics.

The debugger still operates on the actual source and binary information supplied by LLDB.

### Session context

Capture the relevant target, configuration and module-workspace identity at launch.

Do not associate stack frames from an old build configuration with a newer unrelated module snapshot.

Retain ambiguity and stale-state information where necessary.

---

## 18. Debug Console and terminal

Integrate the console strategy validated in Phase 8.

Distinguish:

- Adapter protocol transport.
- Adapter diagnostics.
- Debugger console.
- Debuggee standard output.
- Debuggee standard error.
- Debuggee standard input.
- Terminal interaction.

Reuse the existing terminal and process infrastructure.

Support verified behavior for:

- Internal console.
- Integrated terminal.
- External terminal where supported.
- Interactive input.
- Standard output.
- Standard error.
- Unicode.
- Exit codes.
- Interrupt handling.
- DAP runInTerminal reverse requests.

Do not offer unsupported console modes.

Do not mix DAP protocol messages with program output.

Avoid blocking the UI when a debuggee waits for input.

Present debugger expression results separately from ordinary program output where appropriate.

Respect the security boundary for debugger commands that execute code or alter process state.

---

## 19. Attach to Process

Implement native Attach to Process using the validated Phase 8 behavior.

Reuse the existing process-selection UI where suitable.

Display appropriate process information:

- Process ID.
- Executable name.
- Executable path where accessible.
- Architecture where available.
- Relevant ownership information.
- Attach availability where discoverable.

Allow searching and filtering.

Refresh process information safely.

Require explicit user selection.

Handle:

- Processes that exit before attachment.
- Permission errors.
- Unsupported architectures.
- Missing debug information.
- Invalid process identifiers.
- Adapter attach failures.

An attached process must not become an owned launched debuggee merely because Pitstop attached to it.

Disconnecting must preserve an attached process by default.

Termination of an attached process requires a distinct explicit user action and verified adapter support.

Do not automatically attach to arbitrary running processes.

---

## 20. Process ownership and cleanup

Preserve the Phase 8 ownership policy.

Distinguish:

- Adapter processes.
- Owned launched debuggees.
- Owned terminal-launched processes.
- Owned descendants.
- User-attached processes.
- Unrelated external processes.

Implement and verify:

- Stop.
- Restart.
- Disconnect.
- Terminate where supported.
- Debuggee exit.
- Adapter exit.
- Adapter crash.
- Debuggee crash.
- Workspace closure.
- Workspace switching.
- Trust revocation.
- IDE shutdown.
- Cancellation.

Stop must not leave owned child processes running.

Restart must terminate the previous owned debug session before launching a replacement.

Disconnect must not terminate attached external processes by default.

Never terminate unrelated processes based on executable names.

Do not automatically relaunch user applications after adapter crashes.

Prevent late events from completed sessions from affecting current debugger state.

Use bounded shutdown and actionable failure reporting.

---

## 21. Capability-driven UI

The debugger must distinguish between:

- Adapter-advertised capabilities.
- Capabilities verified on the current reference profile.
- Capabilities implemented by Pitstop.
- Capabilities currently available in the active session.

Do not expose a feature merely because the adapter advertises it.

Respect limitations discovered in Phase 8.

For optional unsupported behavior:

- Disable or hide the corresponding action appropriately.
- Provide useful explanations.
- Avoid generic unsupported-operation failures.
- Preserve the underlying protocol infrastructure for future work.

Advanced Memory Viewer, register inspection, disassembly, data breakpoints and instruction-level debugging may remain for Phase 9.5.

Do not expand the scope unnecessarily.

---

## 22. Native debugger MCP integration

Pitstop's agent integration is an important product capability.

Adapt the existing MCP debugger operation architecture to use the same native debug session model as the UI.

Implement suitable operations for:

- Discovering debugger availability.
- Starting a native debug session.
- Setting and removing breakpoints.
- Inspecting breakpoint verification.
- Waiting for a debugger stop.
- Inspecting threads.
- Inspecting stack frames.
- Selecting a thread or frame.
- Inspecting variables.
- Inspecting scopes.
- Continuing.
- Pausing.
- Stepping.
- Stopping.
- Inspecting confirmed language-module context.

Expose explicit expression evaluation only with appropriate execution semantics.

Do not classify execution or mutation operations as read-only.

Respect workspace trust, process ownership and existing MCP permission boundaries.

Do not implement a separate debugger engine for agents.

The UI and MCP must observe the same session state.

An MCP operation must not silently replace an active user debug session.

Validate MCP through an actual client connection, not only direct method calls.

Document the operation schemas and actual limitations.

---

## 23. Remove remaining obsolete managed debugger dependencies where safe

Inspect the final Phase 7.5 architecture and remaining managed verification components.

The native product must not require the CoreCLR debugger.

Remove managed debugger dependencies from shared runtime paths where the verified native implementation makes them unnecessary.

Do not reintroduce:

- Managed debugger engines.
- CoreCLR interop.
- Managed debugger runtime helpers.
- Managed expression evaluators.
- Managed Hot Reload.
- Managed assembly decompilation.

Preserve generic DAP infrastructure and retained test coverage.

If legacy source-verification projects remain necessary:

- Keep them isolated from native product execution.
- Keep them excluded from native distributions.
- Document the concrete dependency.
- Avoid creating new production dependencies on them.

Do not turn Phase 9 into another repository-wide pruning exercise.

Do not remove protected general-purpose IDE functionality.

---

## 24. Workspace trust and debugger security

Preserve all existing trust boundaries.

Do not launch workspace-controlled executables or scripts before trust is established.

Control debugger startup configuration according to Phase 8 findings.

Prevent unintended execution through:

- LLDB initialization files.
- Workspace-controlled Python scripts.
- Custom formatters.
- Project-provided debugger commands.
- Launch commands.
- Attach commands.
- Uncontrolled adapter extensions.

Use the verified safe startup strategy.

Explicitly authorized debugger configuration may be supported where the existing architecture permits it.

Do not expose debugger execution capabilities through passive editor features.

Do not expose secrets through logs, exception messages, transcripts or MCP responses unnecessarily.

Respect workspace trust revocation during an active debugging session.

---

## 25. Failure handling

Provide actionable diagnostics for:

- Missing LLDB installation.
- Adapter initialization failure.
- Incompatible debugger.
- Missing runtime libraries.
- Build failure.
- Invalid launch configuration.
- Missing executable.
- Missing debug information.
- Unsupported executable format.
- Invalid source mappings.
- Breakpoint verification failure.
- Attach permission failure.
- Adapter timeout.
- Adapter crash.
- Debuggee crash.
- Unsupported expression.
- Terminal failure.
- Process cleanup failure.

Distinguish build failures, launch failures, debugger failures and debuggee runtime failures.

Do not report legitimate optimized-out variables as IDE errors.

Do not swallow unexpected exceptions.

Do not show raw protocol payloads containing potentially sensitive data in ordinary notifications.

Preserve useful sanitized diagnostic logs.

---

## 26. Performance and responsiveness

Native debugging must remain responsive.

Avoid:

- Eager expansion of every variable.
- Fetching every stack frame unnecessarily.
- Repeated requests for unchanged breakpoint state.
- Unbounded concurrent debugger requests.
- Polling when protocol events are available.
- Blocking the UI thread on adapter communication.
- Repeated evaluation of expensive expressions.

Measure representative behavior for:

- Debugger startup.
- Time from launch to first breakpoint.
- Time from stop to variable presentation.
- Stack-frame selection.
- Expansion of large STL containers.
- Stepping responsiveness.
- Session shutdown.

Record actual observations using the validated reference toolchain.

Do not invent performance targets or claim improvements without measurements.

---

## 27. Deterministic testing

Add deterministic unit and integration tests using the existing fake-adapter infrastructure where appropriate.

Cover:

- Session state transitions.
- Capability negotiation.
- Launch configuration.
- Build-before-debug sequencing.
- Failed and canceled builds.
- Breakpoint synchronization.
- Breakpoint verification.
- Relocated breakpoints.
- Breakpoint persistence.
- Thread selection.
- Stack-frame selection.
- Scope and variable loading.
- Lazy expansion.
- Variable pagination where supported.
- Watch evaluation.
- Expression errors.
- Stale response rejection.
- Adapter failure.
- Adapter shutdown.
- Debuggee exit.
- Attach and detach semantics.
- Process ownership.
- Cancellation.
- Trust revocation.
- Workspace switching.
- Source mapping.
- Module-context association.
- Unsupported capability handling.
- MCP interaction with the active session.

Use protocol events and observable state transitions for synchronization.

Do not use arbitrary fixed sleeps to hide lifecycle races.

---

## 28. Real native integration tests

Use the actual verified LLDB distribution and Xmake fixtures from Phase 8.

Validate the complete IDE debugging flow.

At minimum, cover:

### Basic debugging

- Opening a native workspace.
- Selecting an executable target.
- Setting a breakpoint through the editor.
- Build before Debug.
- Reaching the breakpoint.
- Inspecting stack frames.
- Inspecting arguments and local variables.
- Evaluating supported expressions.
- Stepping.
- Continuing.
- Stopping.

### Modern C++ debugging

- C++23.
- C++26.
- Named modules.
- Exported interface partitions.
- Internal partitions.
- Separate implementation units.
- Cross-target module dependencies.
- import std.
- Classes and structures.
- Templates.
- Pointers and references.
- Basic libc++ container visualization.

### Runtime behavior

- Multithreaded execution.
- Interactive input where supported.
- Standard output and error.
- Nonzero exit codes.
- Adapter and debuggee shutdown.
- Owned child-process cleanup.
- Restart.
- Attach and detach.
- Shared libraries where verified.

### Regression behavior

- User-owned compilation databases remain unchanged.
- Unsaved editor buffers remain intact.
- Module Intelligence remains operational.
- clangd remains operational.
- Native Build and Run remain operational.
- Configuration isolation remains intact.
- Workspace trust remains intact.

Native tests must provide explicit skip reasons when required tools are unavailable.

A skipped test is not a verified capability.

Use actual debugger results rather than mock values for native acceptance tests.

---

## 29. Preserve existing functionality

Rerun relevant regression coverage for:

- Native project creation.
- Declarative templates.
- Native toolchain settings.
- Xmake workspace evaluation.
- clangd.
- Module Explorer.
- Module dependency graphs.
- Contextual import completion.
- Native Build and Run.
- Problems.
- Terminal.
- Git.
- LSP.
- DAP.
- MCP.
- Workspace trust.
- Process ownership.
- Generic editor functionality.

Preserve the general-purpose features protected during Phase 7.5, including:

- Discord Rich Presence.
- HTTP Client.
- OpenAPI.
- Docker and Docker Compose.
- Container Explorer.
- OpenTelemetry.
- BDD and Gherkin.
- Web language services.
- File previews.
- Generic updates.

Do not remove or weaken these features to simplify debugger integration.

Run locked restore, complete solution build and applicable regression suites.

Report passed, failed, skipped and timed-out tests separately.

---

## 30. Visual verification

Capture and inspect real light and dark screenshots of:

- Native debugger startup.
- Source breakpoint.
- Verified breakpoint.
- Unresolved breakpoint.
- Debugger toolbar.
- Paused execution in a module partition.
- Call Stack.
- Thread selection.
- Variables.
- Expanded STL container.
- Watches.
- Debug Console.
- Conditional breakpoint dialog.
- Native Attach to Process.
- Native debugger settings.
- Missing-debugger diagnostics.
- Module-aware debugger context.

Follow existing screenshot and theme conventions.

Use actual debug sessions and verified data where practical.

Clearly identify deterministic fake-adapter screenshots.

Do not fabricate debugger values or present mock sessions as real LLDB results.

Preserve existing theme tokens, accessibility and keyboard-navigation conventions.

---

## 31. Packaging verification

Build clean native distributions using the existing packaging infrastructure.

Verify:

- Windows portable distribution.
- Windows installer.
- Native debugger discovery.
- Explicit debugger executable selection.
- Application startup.
- Native debugging from a packaged build.
- Process cleanup.
- State isolation.

Inspect the actual packaged contents.

Do not bundle obsolete managed debugger executables.

Do not automatically bundle an external LLDB distribution unless its licensing, size, runtime dependencies and distribution strategy have been explicitly reviewed.

Document whether the user must install LLDB separately.

Preserve all required license and third-party notices.

Do not claim native debugging support on Linux or macOS without actual validation.

---

## 32. Documentation

Create or update:

docs/architecture/native-debugging.md

Document:

- Actual debugger architecture.
- Phase 8 foundation reuse.
- Supported debugger distributions.
- Required toolchain configuration.
- Native project-provider integration.
- Build-before-debug behavior.
- Xmake runtime semantics.
- Launch and attach.
- DAP capabilities.
- Session lifecycle.
- Breakpoint behavior.
- Thread behavior.
- Variables.
- STL visualization.
- Expression evaluation.
- Console and terminal behavior.
- Module-aware debugging.
- Source mappings.
- Process ownership.
- Workspace trust.
- MCP operations.
- Performance observations.
- Test results.
- Packaging verification.
- Known limitations.

Update README.md, AGENTS.md, CLAUDE.md, toolchain documentation, quick-start documentation and the roadmap.

Provide a practical native debugging tutorial using a real Xmake project with modules.

Document the actual supported capabilities, not merely the intended capabilities.

Clearly distinguish implemented, verified, partially supported and future functionality.

---

## 33. Recommended implementation sequence

### Phase 9A — Architecture and session integration

- Read Phase 8 findings.
- Inspect the consolidated codebase.
- Adapt the preserved debugger session model.
- Integrate LLDB discovery and capabilities.
- Establish provider-neutral launch integration.

### Phase 9B — Native launch and lifecycle

- Integrate Build before Debug.
- Add native Debug commands.
- Implement launch and session lifecycle.
- Integrate Stop and Restart.
- Verify process ownership.

### Phase 9C — Breakpoints and stepping

- Integrate editor breakpoints.
- Synchronize breakpoint state.
- Implement debugger toolbar.
- Implement Continue, Pause and stepping.
- Integrate source navigation.

### Phase 9D — Stack, threads and variables

- Integrate Call Stack.
- Integrate thread selection.
- Integrate scopes and variables.
- Implement lazy variable expansion.
- Integrate validated STL summaries.

### Phase 9E — Watches, console and editor intelligence

- Integrate watches.
- Integrate explicit expression evaluation.
- Implement supported hover and inline values.
- Integrate the verified console strategy.

### Phase 9F — Module context and Attach

- Integrate confirmed language-module information.
- Add module-aware navigation.
- Integrate native Attach to Process.
- Verify detach semantics.

### Phase 9G — MCP integration

- Connect MCP operations to the active native session.
- Verify real client interaction.
- Validate execution and permission boundaries.

### Phase 9H — Stabilization

- Execute native integration tests.
- Execute applicable regression suites.
- Capture and inspect screenshots.
- Validate packaged distributions.
- Document actual capabilities and limitations.
- Prepare the Phase 9.5 follow-up plan.

Complete each subphase using coherent, reviewable commits.

Keep the solution buildable throughout the implementation.

Do not accumulate one enormous unreviewable diff.

---

## 34. Constraints and non-goals

- Use the official open-source lldb-dap adapter.
- Reuse existing Pitstop.Dap infrastructure.
- Reuse the existing debugger UI.
- Reuse the verified Phase 8 foundation.
- No proprietary debugger dependencies.
- No dependency on VS Code extensions.
- No custom native debugging engine.
- No LLVM modifications in this phase.
- No CMake provider implementation.
- No Xrepo package-manager implementation.
- No native test-runner implementation.
- No native profiling backend implementation.
- No remote-debugging implementation.
- No native container-debugging implementation.
- No full Memory Viewer implementation yet.
- No advanced register or disassembly UI yet.
- No automatic toolchain installation.
- No arbitrary project debugger-script execution.
- No reintroduction of obsolete managed debugger backends.
- Do not regress protected general-purpose IDE features.
- Do not remove Discord Rich Presence.
- Do not regress native project creation.
- Do not regress Xmake.
- Do not regress clangd.
- Do not regress Module Intelligence.
- Do not regress native Build and Run.
- Do not weaken workspace trust.
- Do not weaken process ownership.
- Do not terminate unrelated processes.
- Do not terminate attached processes by default.
- Do not overwrite user-owned compilation databases.
- Do not discard unsaved editor buffers.
- Do not discard existing user changes.
- Do not fabricate debugger data.
- Do not fabricate module ownership.
- Do not claim unsupported capabilities.
- Keep the IDE responsive.
- Keep the solution buildable.
- Preserve licensing and attribution.
- Do not publish releases or tags without explicit approval.

---

## 35. Acceptance criteria

### Integrated debugging

1. The native debugger is available through Pitstop's existing toolbar and menus.
2. F5 starts a native debug session for a suitable executable target.
3. Build before Debug uses the native project provider.
4. Failed or canceled builds prevent debugger launch.
5. Actual LLDB source breakpoints are verified and reached.
6. The editor displays the current execution location.
7. Step Into, Step Over, Step Out and Continue work on the validated profile.
8. Pause works where verified.
9. Stop and Restart preserve process-ownership guarantees.
10. Debugger commands follow session state and verified capabilities.

### Breakpoints and inspection

11. Persistent native source breakpoints work.
12. Verification and relocation states are accurately presented.
13. Conditional breakpoints work where verified.
14. The Breakpoints tool window is operational.
15. Threads and stack frames are displayed.
16. Frame selection updates source navigation and variable context.
17. Local variables and arguments are inspectable.
18. Native variable trees support lazy expansion.
19. Verified STL types are presented correctly.
20. Watches and explicit expression evaluation work within documented limits.
21. Debugger data becomes invalid when execution resumes.

### Modern C++ and modules

22. A C++23 module-based application can be debugged from the IDE.
23. A C++26 module-based application can be debugged from the IDE.
24. Breakpoints inside interfaces and partitions are verified where supported.
25. Cross-module stepping works on the validated fixtures.
26. import std fixtures can be debugged.
27. Confirmed C++ module context is presented without inventing ownership.
28. Language modules and loaded binary modules remain distinct.

### Lifecycle and security

29. Supported console modes work.
30. Attach and detach are verified.
31. Attached processes are not terminated by default.
32. Owned launched processes and descendants are cleaned up.
33. Adapter failures are actionable.
34. Obsolete session events cannot update current state.
35. Workspace trust and cancellation guarantees remain intact.
36. Unsaved editor buffers remain preserved.
37. User-owned compilation databases remain preserved.

### Agent integration

38. MCP can interact with the actual native debug session.
39. UI and MCP share the same session model.
40. Execution and mutation operations respect their security boundaries.

### Validation and distribution

41. Existing native functionality remains operational.
42. Protected general-purpose functionality remains intact.
43. Locked restore passes.
44. The complete solution builds successfully.
45. Applicable regression suites pass.
46. Real native debugging tests pass on the validated profile.
47. Light and dark screenshots are captured and inspected.
48. The Windows portable distribution can debug a native fixture.
49. Installer verification distinguishes package creation from actual installation.
50. Documentation accurately describes supported capabilities and limitations.

If a core criterion remains blocked, identify it explicitly.

Do not silently downgrade mandatory core debugging requirements.

Do not claim support for optional features that have not been verified.

---

## 36. Final deliverables

Provide:

- Integrated native LLDB debugger.
- Native Debug command and toolbar integration.
- Build-before-debug integration.
- Persistent native breakpoints.
- Breakpoint verification and presentation.
- Native stepping and execution controls.
- Call Stack.
- Threads.
- Native variables and scopes.
- Verified STL presentation.
- Watches.
- Explicit expression evaluation.
- Debug Console.
- Supported terminal integration.
- Native Attach to Process.
- Correct detach and process ownership.
- Module-aware debugger context.
- Native debugger settings.
- Native MCP debugging operations.
- Deterministic tests.
- Real native integration tests.
- Light and dark screenshots.
- Packaging verification.
- Architecture documentation.
- User-facing debugging tutorial.
- Updated capability matrix.
- Phase 9.5 implementation plan.

The final implementation report must distinguish:

- Implemented functionality.
- Verified functionality.
- Partially supported functionality.
- Adapter limitations.
- Platform limitations.
- Remaining managed verification dependencies.
- Unverified capabilities.
- Performance observations.
- Test results.
- Packaging results.
- Follow-up work.

Do not begin Phase 9.5 or Xrepo integration until the Phase 9 acceptance criteria have been evaluated.

---

## 37. Final principle

Pitstop's debugger must feel like a native part of the IDE.

Use LLDB for native debugging.

Use DAP for communication.

Use native project providers for build and launch configuration.

Use Pitstop.Modules for confirmed language-module context.

Reuse the existing editor, debugger UI, terminal, process-management and MCP infrastructure.

Do not build another debugger engine.

Do not sacrifice reliability for an impressive feature list.

Make the everyday native debugging experience exceptional before adding advanced low-level debugging tools.

**Pitstop — The modules-first C++ IDE.**
