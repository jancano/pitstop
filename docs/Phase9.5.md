# Pitstop — Phase 9.5: Advanced Native Debugging

## 1. Context and mission

Pitstop is an independent, open-source, modules-first C and C++ IDE.

Previous milestones established native project creation, declarative templates, provider-neutral project systems, Xmake integration, clangd language intelligence, P1689 module intelligence, native Build and Run, and an integrated LLDB debugger.

Phase 8 validated the native debugging foundation.

Phase 9 integrated the everyday native debugging experience into Pitstop.

Phase 9.5 extends that foundation with advanced native inspection and low-level debugging capabilities.

The objective is to make Pitstop suitable for systems programming, native libraries, performance-sensitive applications, game development and complex C++ debugging.

Pitstop remains implemented in C#, .NET and Avalonia.

Continue using the official open-source lldb-dap adapter and the existing Pitstop.Dap infrastructure.

Do not implement another native debugging engine.

## 2. Establish the actual baseline

Before making changes, read:

- AGENTS.md.
- CLAUDE.md.
- docs/architecture/native-debugger-foundation.md.
- docs/architecture/native-debugging.md.
- Phase 8 and Phase 9 implementation reports.
- Actual DAP capability matrices.
- Native debugging fixtures.
- Module Intelligence architecture.
- Codebase consolidation documentation.

Inspect the actual working tree and existing implementation.

Preserve all existing user changes.

Determine:

- The verified LLDB distribution and version.
- The current compiler and standard-library combination.
- Implemented debugger session semantics.
- Verified native debugging capabilities.
- Actual adapter limitations.
- Existing debugger UI and reusable controls.
- Existing memory, profiling and visualization infrastructure.
- Existing variable and expression-evaluation behavior.
- Existing process-ownership guarantees.

Do not assume that every capability discussed in previous prompts has been implemented.

Phase 8 and Phase 9 verified findings take precedence over illustrative architecture proposals.

Establish the build and regression baseline.

## 3. Scope and priorities

Implement the following primary capabilities:

- Memory Viewer.
- Memory interpretation.
- Pointer navigation.
- Memory comparison.
- Register inspection.
- Disassembly.
- Instruction-level stepping.
- Instruction breakpoints.
- Data breakpoints and watchpoints.
- Advanced native variable presentation.
- Loaded binary images and libraries.
- Improved multithreaded inspection.

Investigate and implement where reliable:

- Explicit memory editing.
- Type layout inspection.
- Register modification.
- Advanced STL presentation.
- Core dump inspection.
- Native exception information.
- Coroutine inspection.

Optional capabilities must not block the completion of the primary advanced-debugging experience.

Do not advertise capabilities that are merely investigated or advertised by the adapter.

## 4. Architectural requirements

Reuse the existing native debugger session model.

Reuse:

- Pitstop.Dap.
- Pitstop.NativeDebug where present.
- Existing debugger tool windows.
- Existing variable trees.
- Existing breakpoint infrastructure.
- Existing editor controls.
- Existing source navigation.
- Existing docking system.
- Existing settings.
- Existing process ownership.
- Existing workspace trust.
- Existing MCP infrastructure.
- Existing headless testing infrastructure.

Extend existing components rather than creating a parallel advanced debugger.

Keep adapter-specific extensions isolated.

Use provider-neutral native launch and session information.

Preserve the future architectural path for CMake.

Avoid unnecessary new assemblies and abstractions.

Introduce dedicated memory, register, disassembly and type-inspection models where justified by actual requirements.

Keep reusable models independent of Avalonia wherever practical.

## 5. Extend DAP capabilities

Inspect and extend the current protocol implementation only where necessary.

Investigate the actual adapter support for:

- supportsReadMemoryRequest.
- supportsWriteMemoryRequest.
- supportsDisassembleRequest.
- supportsInstructionBreakpoints.
- supportsSteppingGranularity.
- supportsDataBreakpoints.
- supportsDataBreakpointBytes.
- supportsModulesRequest.
- supportsSetVariable.
- supportsSetExpression.
- supportsSingleThreadExecutionRequests.
- supportsInvalidatedEvent and related client capabilities.
- Memory events where supported.

Support the relevant DAP requests and events:

- readMemory.
- writeMemory.
- disassemble.
- dataBreakpointInfo.
- setDataBreakpoints.
- setInstructionBreakpoints.
- modules.
- scopes.
- variables.
- evaluate.
- setVariable.
- setExpression.
- memory.
- invalidated.
- breakpoint.

Implement only protocol fields supported by the selected protocol and adapter versions.

Do not confuse client capabilities with adapter capabilities.

Preserve backwards compatibility with existing protocol behavior.

Treat memoryReference and instructionPointerReference as adapter-provided opaque identifiers.

Do not assume every memory reference is a directly parseable integer address.

Use adapter-supported address conversion only where verified.

Capture actual protocol results using reproducible native probes.

Maintain a capability matrix distinguishing:

- Advertised.
- Verified.
- Implemented.
- Currently available.
- Unsupported.
- Failed.
- Unverified.

## 6. Advanced session-state correctness

Every advanced debugger operation must respect the current debug session, process, thread, frame and stop generation.

Invalidate stale state when:

- Execution resumes.
- The selected thread changes.
- The selected frame changes.
- A new stop occurs.
- The debuggee exits.
- The adapter disconnects.
- The workspace closes.
- Trust is revoked.
- A new session replaces the previous session.

Do not display stale memory, registers or variables as current live values.

Saved snapshots may remain visible when explicitly marked as historical.

Reject obsolete asynchronous responses.

Cancel unnecessary requests.

Avoid requesting process memory or registers continuously while the debuggee is running.

Respect actual stopped-thread and process state.

Do not assume that stopping one thread always suspends the entire process.

## 7. Memory Viewer

Implement an integrated Memory Viewer tool window.

Allow opening it from:

- Variables.
- Watches.
- Pointer values.
- Register values.
- Stack frames where applicable.
- Disassembly.
- Explicit memory-reference or address navigation.

### Presentation

Provide:

- Address column.
- Hexadecimal byte representation.
- ASCII representation.
- Configurable bytes per row.
- Selection.
- Keyboard navigation.
- Copy operations.
- Address navigation.
- Offset navigation.
- Navigation history.
- Refresh.
- Clear indication of unreadable memory.
- Current session and stop context.

Use virtualized rendering for large memory regions.

Read bounded pages on demand.

Do not fetch the entire address space.

Use cancellation and request coalescing.

Handle partial memory reads and unreadableBytes correctly.

Do not replace unreadable bytes with fabricated zero values.

Handle invalid addresses, address arithmetic overflow and inaccessible memory.

Preserve the target's pointer width.

### Memory interpretation

Provide a Data Inspector for selected bytes.

Support appropriate interpretations:

- Signed and unsigned 8-bit integers.
- Signed and unsigned 16-bit integers.
- Signed and unsigned 32-bit integers.
- Signed and unsigned 64-bit integers.
- Float32.
- Float64.
- Hexadecimal.
- Binary.
- ASCII.
- UTF-8 where appropriate.
- Target-width pointers.

Support little-endian and big-endian interpretation.

Default to the verified target architecture's byte order where known.

Represent insufficient bytes or unavailable bytes as unavailable.

Do not fabricate values.

### Pointer navigation

Support following pointer values when the adapter supplies a usable reference or the address representation has been validated.

Preserve navigation history.

Handle null pointers and invalid pointers gracefully.

Do not dereference arbitrary values automatically.

## 8. Memory snapshots and change detection

Implement bounded memory snapshots.

Allow the user to capture a selected memory range while stopped.

Support comparison with a later read of the same range.

Display:

- Unchanged bytes.
- Modified bytes.
- Newly readable bytes.
- Newly unreadable bytes.

Clearly distinguish current memory from historical snapshots.

Do not imply that the observed memory belonged to the same object across allocation, deallocation or process restart.

Track the owning debug session and memory region.

Do not reuse raw addresses across unrelated processes.

Use bounded snapshot storage.

Do not implement full-process memory dumps or time-travel debugging.

## 9. Explicit memory editing

Investigate writeMemory using the actual validated adapter.

Implement only if it behaves reliably.

Memory editing must be an explicitly initiated operation.

Default the Memory Viewer to read-only.

When editing is supported, provide:

- Explicit edit mode.
- Selected target range.
- Proposed bytes.
- Original bytes where readable.
- Confirmation of the write.
- Adapter-reported result.
- Refresh after writing.
- Partial-write reporting.

Use allowPartial only when explicitly appropriate.

Do not assume a requested write completed successfully.

Never automatically write memory to synchronize a UI representation.

Do not perform writes against obsolete session references.

Require an additional clear authorization boundary for attached processes.

Do not expose automatic memory writes through passive watches, hovers or visualizations.

If writeMemory is unsupported or unreliable, preserve the read-only viewer and document the limitation.

## 10. Register Viewer

Implement an integrated Registers tool window.

Use the adapter's actual register scopes and values.

Support architecture-specific register groups where available:

- General-purpose registers.
- Instruction pointer.
- Stack pointer.
- Frame pointer.
- Flags.
- Floating-point registers.
- SIMD registers.
- Other adapter-reported register groups.

Do not hard-code the entire model around x86-64.

Prepare for ARM64 and other supported target architectures.

Display:

- Register name.
- Value.
- Width where known.
- Type or format where known.
- Selected thread.
- Selected frame where applicable.
- Change indicators.

Compare values between appropriate stopped contexts.

Do not compare unrelated thread contexts as if they represented the same register state.

Support hexadecimal, decimal and other appropriate representations where reliable.

Provide navigation to memory from registers containing usable addresses.

Support navigation from the instruction pointer to Disassembly.

Register modification is optional and must require explicit user action.

Use verified adapter-supported mechanisms only.

## 11. Disassembly

Implement a virtualized Disassembly tool window using the actual adapter's disassemble request.

Display:

- Instruction address.
- Instruction bytes where available.
- Mnemonic and operands.
- Function or symbol name where available.
- Source location where available.
- Current instruction pointer.
- Instruction breakpoint state.

Support:

- Navigation to the current instruction.
- Navigation to a selected stack frame.
- Navigation to an explicit instruction reference.
- Forward and backward browsing.
- Lazy loading.
- Copying instructions.
- Navigation to source.
- Navigation to Memory Viewer.
- Instruction breakpoints.

Use adapter-reported instruction boundaries.

Do not infer instruction sizes by assuming a fixed instruction width.

Handle variable-length x86 instructions correctly.

Support other architectures without redesigning the model.

If the adapter provides instruction text as an opaque formatted string, preserve it rather than introducing an unreliable assembly parser.

Investigate Intel and AT&T syntax selection where supported.

Do not advertise syntax modes that cannot be applied reliably.

### Mixed source and assembly

When the adapter provides reliable source mappings, interleave source lines with instructions.

Do not fabricate source associations.

Clearly display unavailable source locations.

Handle optimized builds, inlined functions, generated files and external library instructions.

## 12. Instruction-level execution control

Integrate instruction stepping into the existing debugger toolbar and commands.

Support, where verified:

- Instruction Step Into.
- Instruction Step Over.
- Other supported instruction-level stepping operations.
- Continue.
- Run to Instruction where implementable through verified mechanisms.

Use DAP stepping granularity rather than attempting to simulate instruction execution in Pitstop.

Respect adapter capabilities.

Preserve normal source-level stepping.

Clearly distinguish source stepping from instruction stepping.

Do not change the selected stepping mode unexpectedly.

Invalidate debugger inspection state when execution resumes.

Verify actual instruction-pointer changes using real native fixtures.

## 13. Instruction breakpoints

Support instruction breakpoints through the existing Breakpoints infrastructure.

Allow adding and removing them from Disassembly.

Display:

- Instruction reference.
- Resolved address where available.
- Enabled state.
- Verification state.
- Condition where supported.
- Hit condition where supported.
- Adapter messages.

Respect replacement semantics of setInstructionBreakpoints.

Maintain the complete active breakpoint collection.

Raw runtime addresses may change due to ASLR, relocation and rebuilt binaries.

Treat address-based breakpoints as session-specific unless a reliable persistent representation has been established.

Do not persist an arbitrary absolute address across process launches and present it as a valid breakpoint.

## 14. Data breakpoints and watchpoints

Implement native data breakpoints using dataBreakpointInfo and setDataBreakpoints.

Allow creating a watchpoint from:

- A variable.
- A struct or class member.
- A supported pointer target.
- A memory selection where address-based data breakpoints are verified.

Display access modes supplied by the adapter.

These may include:

- Read.
- Write.
- Read/write access.

Do not offer access modes unsupported by the actual adapter.

Represent:

- Data breakpoint identity.
- Original variable or expression.
- Memory range where known.
- Access mode.
- Enabled state.
- Verification state.
- Condition where supported.
- Hit condition where supported.
- Adapter messages.

Respect the replacement semantics of setDataBreakpoints.

Respect the lifetime and persistence properties of adapter-provided data IDs.

A data ID is not necessarily valid after the debuggee resumes or a new session begins.

Do not reuse obsolete data IDs blindly.

Handle hardware watchpoint restrictions, including:

- Limited watchpoint slots.
- Supported memory sizes.
- Alignment restrictions.
- Unsupported access modes.
- Unavailable addresses.

Do not report a watchpoint as active when the adapter has rejected it.

Navigate to the actual stopping instruction or source location when a watchpoint is triggered.

Verify watchpoints using real fixtures that perform controlled memory modifications.

## 15. Type Inspector and object layout

Investigate reliable access to C and C++ type-layout information through LLDB and available compiler metadata.

Where verified, implement a Type Inspector displaying:

- Type name.
- Size.
- Alignment.
- Member names.
- Member types.
- Member offsets.
- Member sizes.
- Padding.
- Array layout.
- Base classes.
- Union members.
- Bitfield layout.
- ABI-specific information where reliable.

Use actual compiler or debugger-provided information.

Do not calculate object layout from C++ source using assumptions about ABI rules.

Do not assume that source-level module ownership determines object layout.

Do not invent vtable or virtual-base offsets.

When layout data is incomplete, represent the missing information explicitly.

If standard DAP does not expose sufficient type-layout metadata, investigate:

- Documented LLDB DAP extensions.
- LLDB type metadata.
- Structured debugger queries.
- Other verified compiler-provided information.

Do not introduce fragile parsing of arbitrary human-readable debugger output without a concrete, tested justification.

Do not automatically execute user code to calculate layout information.

If reliable type-layout inspection cannot be implemented within the existing adapter boundary, document the limitation and defer the unsupported portions.

Type Inspector is an optional capability and must not block Memory Viewer, Registers or Disassembly.

## 16. Advanced STL visualization

Extend the existing variable presentation using the actual verified LLDB formatters.

Investigate:

- std::string.
- std::string_view.
- std::vector.
- std::array.
- std::deque.
- std::list.
- std::map.
- std::unordered_map.
- std::set.
- std::unordered_set.
- std::optional.
- std::variant.
- std::tuple.
- std::pair.
- std::span.
- std::unique_ptr.
- std::shared_ptr.
- Nested containers.

Improve:

- Lazy child expansion.
- Pagination.
- Container summaries.
- Indexed elements.
- Key-value presentation.
- Null-pointer presentation.
- Optimized-out values.
- Unavailable values.
- Large strings.
- Unicode presentation.
- Nested value inspection.

Provide a raw representation when synthetic formatters are unavailable.

Do not hard-code libc++ or libstdc++ internal memory layouts.

Do not invent elements, sizes or pointer values.

Do not silently execute arbitrary member functions to obtain display summaries.

Do not introduce uncontrolled project-provided formatter execution.

Record formatter compatibility separately for each verified standard-library profile.

## 17. Loaded binary images

Implement a Loaded Images or Binary Modules tool window using verified adapter metadata.

Display where available:

- Executable and shared-library names.
- Binary paths.
- Load addresses.
- Address ranges.
- Symbol status.
- Debug information status.
- Architecture.
- Binary format.
- Version or build identity.

Handle dynamic library loading and unloading.

Use adapter events or explicit refresh where supported.

Allow navigation to source or disassembly when appropriate.

Distinguish clearly between:

- DAP loaded binary modules.
- Executables and shared libraries.
- Xmake targets.
- C++ named language modules.
- C++ module partitions.

Do not merge binary images into the existing C++ Module Explorer.

Do not invent symbol-loading status.

Investigate explicit symbol-loading and source-mapping workflows where supported.

Do not automatically download symbols from external services.

## 18. Advanced multithreaded inspection

Improve the existing Threads and Call Stack experience.

Support where reliable:

- Thread names.
- Thread identifiers.
- Stopped and running state.
- Stop reasons.
- Selected thread.
- Per-thread stack frames.
- Per-thread register inspection.
- Relevant module context.
- Source navigation.

Do not assume that all threads are stopped.

Respect the adapter's actual single-thread execution capabilities.

Do not offer thread freezing, suspension or independent stepping unless verified.

Investigate a compact multi-thread stack overview where it can reuse existing presentation.

Do not infer deadlocks merely from thread stack traces.

Do not claim race detection.

ThreadSanitizer and broader concurrency analysis belong to a later milestone.

## 19. Native exceptions and crash inspection

Investigate adapter-reported native exception and stop information.

Support meaningful presentation of:

- C++ exceptions.
- Signals where applicable.
- Access violations.
- Illegal instructions.
- Breakpoint stops.
- Watchpoint stops.
- Debugger-reported process crashes.

Use actual adapter data.

Do not confuse Windows exception mechanisms with C++ language exceptions.

Provide relevant navigation to:

- Call Stack.
- Registers.
- Disassembly.
- Variables.
- Memory Viewer.

Do not automatically modify memory or continue execution after a crash.

Investigate exception breakpoint filters where supported.

Keep unsupported exception controls unavailable.

## 20. Core dumps and post-mortem debugging

Investigate the available LLDB and lldb-dap support for loading core files or other compatible crash artifacts.

Treat this as optional exploratory work.

Verify:

- Supported file formats.
- Required executable or symbol information.
- Available stack traces.
- Available registers.
- Available memory.
- Available variable information.
- Source mappings.
- Session lifecycle.

A post-mortem session must not expose live execution controls such as Continue or Step.

Memory writes must not be offered for read-only dump inspection.

Do not assume that Windows minidumps are supported by the validated LLVM distribution.

Do not claim post-mortem support without successful real verification.

Defer implementation if the reference platform lacks reliable support.

## 21. Module-aware advanced debugging

Preserve Pitstop.Modules as the authoritative source of confirmed C++ language-module context.

Where evidence supports it, associate:

- Disassembled source locations.
- Stack frames.
- Source breakpoints.
- Instruction breakpoints with known source associations.
- Type definitions.
- Symbol navigation.

with:

- Named modules.
- Partitions.
- Owning targets.
- Active compilation contexts.

Do not infer module ownership from binary symbol names alone.

Do not assume that every source file has confirmed module ownership.

Preserve ambiguity and unavailable information.

Do not change the semantics of the existing P1689 module index.

Do not represent a language-module dependency as a runtime binary loading relationship.

## 22. Integration with existing debugger UI

Reuse the existing debugger tool-window framework.

Introduce appropriate tools:

- Memory.
- Registers.
- Disassembly.
- Loaded Images.
- Type Inspector where verified.

Extend the existing Breakpoints tool window to support:

- Source breakpoints.
- Function breakpoints where implemented.
- Instruction breakpoints.
- Data breakpoints.

Add contextual actions where supported:

- Inspect Memory.
- Copy Address.
- Follow Pointer.
- Open in Disassembly.
- Inspect Type Layout.
- Break on Read.
- Break on Write.
- Break on Access.

Use capability-driven availability.

Preserve existing Pitstop visual conventions.

Provide useful default docking layouts without discarding the user's custom window arrangement.

Use theme tokens.

Preserve keyboard navigation and accessibility.

Do not redesign the entire debugger UI.

## 23. MCP integration

Extend the existing native debugger MCP architecture using the same session model as the UI.

Consider verified operations for:

- Reading a bounded memory range.
- Inspecting registers.
- Reading disassembly.
- Inspecting loaded binary images.
- Inspecting available type-layout information.
- Inspecting active data breakpoints.
- Inspecting active instruction breakpoints.

Read-only operations must remain bounded.

Require an active valid debugger context.

Do not permit arbitrary unrestricted address-space dumps.

Do not expose unnecessary memory contents, credentials or secrets through diagnostic logs.

Execution-changing operations must be explicitly classified.

Potential mutation operations include:

- Creating or removing data breakpoints.
- Creating or removing instruction breakpoints.
- Instruction stepping.
- Writing memory.
- Modifying registers.

Only expose mutation operations when the existing permission architecture provides an appropriate explicit authorization boundary.

Do not disguise mutation as read-only inspection.

Do not expose unrestricted LLDB command execution as a general MCP inspection operation.

Do not create a separate debugger session for MCP.

Verify the implemented operations through an actual MCP connection.

## 24. Security and process ownership

Preserve all existing workspace-trust guarantees.

Do not weaken the Phase 8 and Phase 9 debugger security model.

Never automatically execute:

- Project-provided debugger scripts.
- Untrusted Python formatters.
- Arbitrary LLDB initialization commands.
- Uncontrolled project extensions.

Treat debugger output and metadata as untrusted input.

Memory and register modification must always be explicit.

Preserve distinctions between owned launched processes and attached external processes.

Do not terminate attached processes by default.

Do not terminate unrelated processes.

Use bounded requests, cancellation and process cleanup.

Reject operations targeting obsolete sessions.

Do not expose sensitive memory contents through ordinary telemetry.

Do not persist raw memory contents or debugger transcripts unnecessarily.

## 25. Performance requirements

Advanced debugging must remain responsive.

Use:

- Virtualized memory rendering.
- Bounded memory pages.
- Lazy register group loading where appropriate.
- Lazy variable expansion.
- Bounded disassembly requests.
- Request cancellation.
- Request coalescing.
- Stop-generation-aware caching.
- Asynchronous protocol communication.

Avoid:

- Reading entire address spaces.
- Unbounded disassembly.
- Eager expansion of large STL containers.
- Repeated identical debugger requests.
- Polling when adapter events are available.
- Blocking the UI thread.
- Automatically evaluating expensive or potentially side-effecting expressions.

Measure actual behavior for:

- Opening Memory Viewer.
- Scrolling through memory.
- Comparing memory snapshots.
- Expanding large containers.
- Loading registers.
- Browsing disassembly.
- Instruction stepping.
- Data breakpoint stops.

Record machine, toolchain, fixture, methodology and measured results.

Do not invent performance improvements or arbitrary benchmarks.

## 26. Deterministic tests

Add deterministic tests covering:

- DAP capability negotiation.
- Memory-reference handling.
- Partial memory reads.
- Unreadable memory.
- Address arithmetic.
- Integer interpretation.
- Floating-point interpretation.
- Target endianness.
- Pointer-width handling.
- Memory selection.
- Snapshot comparison.
- Memory-write failure.
- Partial memory writes where supported.
- Register grouping.
- Register change detection.
- Stale register results.
- Disassembly paging.
- Variable-length instruction handling.
- Source mappings.
- Instruction breakpoint synchronization.
- Data breakpoint synchronization.
- Data ID lifetime.
- Watchpoint rejection.
- Capability-driven UI.
- Stop-generation invalidation.
- Cancellation.
- Adapter failure.
- Process ownership.
- Workspace trust.
- MCP permissions.

Use fake adapters for deterministic lifecycle and error scenarios.

Do not use fixed sleeps to hide races.

## 27. Real native fixtures

Extend existing native debugging fixtures.

Include deterministic scenarios involving:

- Byte buffers with known contents.
- Integer and floating-point values.
- Aligned structs.
- Struct padding.
- Arrays.
- Pointers.
- References.
- Null pointers.
- Heap allocations.
- Stack allocations.
- Controlled memory modification.
- Data watchpoints.
- Register inspection.
- Instruction stepping.
- Dynamically loaded libraries.
- C++ exceptions.
- Multiple threads.
- STL containers.
- Named modules.
- Interface partitions.
- Internal partitions.
- Separate implementation units.
- Cross-target module dependencies.
- import std.

Use C++23 and C++26 where appropriate.

Test Debug builds and representative optimized builds.

Do not require optimized builds to expose variables that have legitimately been optimized out.

Verify actual values against known fixture behavior.

## 28. Real native integration tests

Validate the primary user-facing workflows through the actual IDE and LLDB adapter.

Cover:

1. Start a native debug session.
2. Stop at a source breakpoint.
3. Open Memory Viewer from a variable.
4. Inspect known fixture bytes.
5. Interpret those bytes correctly.
6. Follow a valid pointer.
7. Capture a memory snapshot.
8. Resume and stop after a controlled modification.
9. Compare the memory range.
10. Inspect current registers.
11. Open Disassembly at the instruction pointer.
12. Perform verified instruction stepping.
13. Set and reach an instruction breakpoint.
14. Set and reach a data breakpoint where supported.
15. Inspect a loaded shared library where supported.
16. Inspect expanded native container values.
17. Switch threads and frames.
18. Verify stale inspection data is invalidated.
19. Stop the session.
20. Verify process cleanup.

Test optional mutation capabilities separately.

Use disposable fixtures for memory and register modification.

Do not mutate unrelated processes or real user applications during tests.

Native tests must provide explicit skip reasons when the required tools are unavailable.

A skipped test does not establish support.

## 29. Preserve existing functionality

Rerun relevant regression coverage for:

- Native debugger launch.
- Source breakpoints.
- Stepping.
- Variables.
- Watches.
- Attach and detach.
- Process ownership.
- Native project creation.
- Declarative templates.
- Native toolchain settings.
- Xmake.
- clangd.
- Module Intelligence.
- Native Build and Run.
- Compiler diagnostics.
- Terminal.
- Git.
- DAP.
- LSP.
- MCP.
- Workspace trust.

Preserve the general-purpose features protected during Phase 7.5.

In particular, do not remove:

- Discord Rich Presence.
- HTTP Client.
- OpenAPI.
- Docker and Compose.
- Container Explorer.
- OpenTelemetry.
- BDD and Gherkin.
- Auxiliary language services.
- Generic file previews.
- Generic update infrastructure.

Do not reintroduce obsolete managed debugging implementations.

Run locked restore and the complete solution build.

Run applicable unit, headless integration and real native test suites.

Report passed, failed, skipped and timed-out tests separately.

## 30. Visual verification

Capture and inspect real light and dark screenshots of:

- Memory Viewer.
- Memory Data Inspector.
- Pointer navigation.
- Memory comparison.
- Registers.
- Disassembly.
- Mixed source and assembly where supported.
- Instruction breakpoints.
- Data breakpoints.
- Expanded STL containers.
- Loaded Images.
- Type Inspector where implemented.
- Multithreaded inspection.
- Native exception or crash presentation where verified.
- Unsupported capability states.

Use actual LLDB sessions and verified fixture data.

Clearly distinguish deterministic fake-adapter screenshots.

Do not fabricate memory contents, register values, instructions or object layouts.

Follow existing screenshot and theme conventions.

## 31. Packaging verification

Build clean native distributions using the existing packaging infrastructure.

Verify:

- Application startup.
- LLDB discovery.
- Native debugging.
- Memory Viewer.
- Registers.
- Disassembly.
- Supported advanced breakpoint operations.
- State persistence.
- Process cleanup.

Verify the Windows portable distribution.

Verify the installer, distinguishing successful package creation from actual installation.

Do not bundle external debugger components without reviewing licensing and distribution requirements.

Do not claim Linux or macOS support unless actually verified.

## 32. Documentation

Create or update:

docs/architecture/advanced-native-debugging.md

Document:

- Actual debugger architecture.
- Supported adapter capabilities.
- Memory-reference semantics.
- Memory Viewer.
- Memory interpretation.
- Pointer navigation.
- Memory snapshots.
- Explicit memory editing.
- Registers.
- Disassembly.
- Instruction stepping.
- Instruction breakpoints.
- Data breakpoints.
- Type Inspector.
- STL visualization.
- Loaded binary images.
- Multithreaded inspection.
- Native exception behavior.
- Core dump findings.
- Module-aware integration.
- Security.
- Process ownership.
- MCP operations.
- Performance measurements.
- Reproduction instructions.
- Test results.
- Packaging verification.
- Known limitations.

Clearly distinguish mandatory, implemented, verified, optional, unsupported and deferred capabilities.

Update the debugger capability matrix and user-facing debugging documentation.

## 33. Implementation sequence

### Phase 9.5A — Capability validation

- Inspect Phase 9.
- Probe advanced DAP capabilities.
- Establish actual platform support.
- Define advanced session-state requirements.

### Phase 9.5B — Memory inspection

- Implement bounded memory reading.
- Implement Memory Viewer.
- Implement byte interpretation.
- Implement pointer navigation.
- Implement memory snapshots and comparison.
- Investigate explicit memory editing.

### Phase 9.5C — Registers and Disassembly

- Implement register inspection.
- Implement disassembly.
- Implement source associations.
- Implement instruction stepping.
- Implement instruction breakpoints.

### Phase 9.5D — Watchpoints

- Implement dataBreakpointInfo.
- Implement setDataBreakpoints.
- Integrate contextual variable actions.
- Verify hardware limitations and actual stops.

### Phase 9.5E — Native inspection enhancements

- Improve STL presentation.
- Implement Loaded Images.
- Improve multithreaded inspection.
- Investigate Type Inspector.
- Investigate native exceptions and post-mortem debugging.

### Phase 9.5F — MCP and stabilization

- Integrate verified advanced operations into MCP.
- Run actual native tests.
- Run regression suites.
- Inspect screenshots.
- Validate packaging.
- Document limitations and follow-up work.

Complete each subphase using coherent, reviewable commits.

Keep the solution buildable throughout.

## 34. Constraints and non-goals

- Use official open-source lldb-dap.
- Reuse existing Pitstop.Dap and native debugger infrastructure.
- No proprietary debugger components.
- No dependency on VS Code extensions.
- No custom native debugger engine.
- No LLVM modifications unless a separate future decision explicitly approves them.
- No custom disassembler.
- No hard-coded STL memory layouts.
- No fabricated object layouts.
- No time-travel debugging.
- No full-process memory dumping.
- No unrestricted address-space inspection through MCP.
- No automatic memory or register modification.
- No uncontrolled LLDB command execution.
- No remote debugging implementation.
- No native container debugging implementation.
- No sanitizer integration.
- No native profiling backend.
- No Xrepo package-manager implementation.
- No CMake provider implementation.
- No unrelated feature development.
- Do not regress existing debugging.
- Do not regress existing native project functionality.
- Do not regress Module Intelligence.
- Do not remove protected general-purpose IDE capabilities.
- Do not weaken workspace trust.
- Do not weaken process ownership.
- Do not terminate unrelated processes.
- Do not discard unsaved editor buffers.
- Do not overwrite user-owned compilation databases.
- Do not discard existing user changes.
- Preserve licensing and attribution.
- Keep the IDE responsive.
- Keep the complete solution buildable.
- Do not publish releases or tags without explicit approval.

## 35. Acceptance criteria

### Memory

1. The Memory Viewer reads actual debuggee memory on the verified reference profile.
2. Known fixture bytes are presented accurately.
3. Unreadable memory is represented correctly.
4. Memory selection supports correct typed interpretation.
5. Pointer navigation works where supported.
6. Memory snapshots distinguish current and historical values.
7. Memory comparison correctly identifies controlled fixture modifications.
8. Obsolete memory responses cannot update current debugger state.

### Registers and instructions

9. Actual register values are available through the Registers tool.
10. Register context follows the selected thread and frame where applicable.
11. Disassembly uses actual adapter-provided instructions.
12. The current instruction pointer is correctly presented.
13. Verified instruction stepping works.
14. Instruction breakpoints work where validated.
15. Unsupported operations remain unavailable with useful explanations.

### Watchpoints and native inspection

16. Data breakpoints work on the verified profile where supported.
17. Hardware or adapter restrictions are accurately reported.
18. Breakpoint verification states remain accurate.
19. Native STL presentation remains correct and responsive.
20. Loaded binary images are presented where supported.
21. Binary images remain distinct from C++ named modules.
22. Multithreaded inspection preserves context correctness.

### Optional capabilities

23. Memory editing is verified or explicitly unavailable.
24. Register modification is verified or explicitly unavailable.
25. Type-layout inspection is implemented only to the extent supported by actual metadata.
26. Core dump support is verified or explicitly deferred.
27. Coroutine inspection limitations are documented.

### Security and lifecycle

28. Advanced inspection respects session and stop-generation boundaries.
29. Mutation operations require explicit user action.
30. Workspace trust and process ownership remain intact.
31. Adapter and debuggee cleanup remain correct.
32. MCP operations respect execution and mutation permission boundaries.

### Validation

33. Existing native debugging remains operational.
34. Protected general-purpose IDE functionality remains intact.
35. Locked restore passes.
36. The complete solution builds successfully.
37. Applicable regression suites pass.
38. Real native tests validate the implemented advanced features.
39. Light and dark screenshots are captured and inspected.
40. Windows packaging is verified.
41. Documentation accurately describes actual capabilities and limitations.

If a primary capability is unavailable on the reference adapter, identify the concrete blocker and document the impact before declaring the milestone complete.

Do not silently replace actual debugger functionality with simulated UI.

## 36. Final deliverables

Provide:

- Integrated Memory Viewer.
- Data Inspector.
- Pointer navigation.
- Bounded memory snapshots.
- Memory comparison.
- Registers tool.
- Disassembly tool.
- Verified instruction stepping.
- Instruction breakpoint integration.
- Data breakpoint integration.
- Improved native variable presentation.
- Loaded Images tool where supported.
- Type Inspector where reliable.
- Optional mutation capabilities where verified.
- Updated debugger capability matrix.
- Deterministic tests.
- Real native integration tests.
- Actual MCP verification.
- Performance measurements.
- Light and dark screenshots.
- Packaging verification.
- Architecture documentation.
- User-facing advanced debugging documentation.
- Explicit list of unsupported and deferred capabilities.

The final report must distinguish actual implementation and verification from adapter-advertised functionality.

Do not begin Xrepo integration until the Phase 9.5 acceptance criteria have been evaluated.

## 37. Final principle

Pitstop should make low-level native debugging accessible without hiding the realities of C++.

Expose memory, instructions, registers, pointers, types and runtime state accurately.

Use LLDB as the debugging engine.

Use DAP as the communication protocol.

Use Pitstop.Modules for confirmed C++ language-module context.

Reuse Pitstop's existing debugger UI and native project architecture.

Do not fabricate information.

Do not sacrifice reliability for a larger feature list.

Make Pitstop a debugger that experienced C and C++ developers genuinely enjoy using.

**Pitstop — The modules-first C++ IDE.**
