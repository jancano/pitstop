# Advanced native debugging

Pitstop's Debug window uses the same LLDB session for source debugging and memory inspection. The verified development profile is Windows x64 with Xmake 3.1.2, LLVM-MinGW LLDB and lldb-dap 23.1.6, and libc++. [Native debugging](native-debugging.md) · [Phase 8 capability matrix](native-debugger-foundation.md#capability-matrix)

## Inspect memory and registers

1. Open a trusted Xmake workspace and stop a native debug session.
2. On the **Memory** tab, enter a memory reference and an optional signed byte offset. Leave the reference empty to read from the selected frame's instruction pointer. Choose **Read Memory**. The selected frame's menu also offers **View Instruction Memory**. A pointer row with a usable address offers **View Pointed-to Memory**.
3. The read returns up to 256 bytes. The view shows the address, hexadecimal bytes and ASCII. `??` marks a byte that could not be read. Use **Previous Page** or **Next Page** to move by 256 bytes. Select text and use your normal copy shortcut to copy it.
4. Enter the zero-based **Byte index** to interpret data starting at a specific byte. Integer and floating-point interpretations appear when enough bytes were read. Use **Big endian** to change the interpretation. On a launched x64 target, **Follow Pointer** reads the decoded little-endian pointer on request. **Back** goes to the previous successful location.
5. Choose **Save Snapshot** to keep one page for comparison within the session. Later reads mark each byte in the overlapping range and summarize which bytes changed or changed readability. The comparison uses addresses. An allocation at the same address can hold a different object.
6. On the **Debugger** tab, expand **Registers** in the Variables tree, then open an adapter-reported register group. The tree shows values for the selected frame. A register can show its previous value when the same thread and top-frame function were inspected at consecutive stops. The register names, groups and values come from LLDB.

## Disassembly, breakpoints and loaded images

Open **Disassembly** while the program is stopped and choose **Read Instructions**, or choose **View Disassembly** in the selected frame's menu. The tab uses the selected frame's instruction pointer by default. Enter an explicit reference to start elsewhere. **Previous Page** and **Next Page** move by instruction count. The arrow marks the selected frame's instruction pointer. The instruction menu can copy the row, open readable source, or read its bytes in the Memory tab.

**Instruction Step Over** steps the stopped thread by one instruction using DAP instruction granularity. The existing Debugger toolbar keeps source stepping. Use **Set Instruction Breakpoint** on an instruction row. The breakpoint appears in the shared **Breakpoints** window, where it can be disabled or removed. Filled and hollow marks in Disassembly report the verification state of the request. Absolute instruction breakpoints last for their session.

In Variables, choose **Set Data Breakpoint** on a variable or member to ask LLDB to watch writes. Pitstop offers the action when LLDB can locate the value and offers a write watchpoint. The Breakpoints window shows the session's watchpoints. A verified watchpoint watches a runtime address within that process. Remove it when the object goes out of scope or when you no longer need it. LLDB reports rejection when it cannot install a watchpoint.

Choose **Read Loaded Images** to refresh the paused process's executable and shared-library list. LLDB supplies the image path, load address or range, symbol status and version when available. This list follows the debug process. The Module Explorer continues to show compiler-confirmed C++ language modules.

## MCP

The authorized native debugger tools share the desktop session and its breakpoints. Request `state` and pass its `sessionId` and `stop` to the advanced operations. Read operations return bounded lists. Instruction memory starts at the selected frame's instruction pointer.

| Tool | Advanced operations |
| --- | --- |
| `native_debug_inspect` | `disassemble`, `instruction_memory`, `loaded_images`, `instruction_breakpoints`, `data_breakpoints`. Register groups are available through `scopes` and `variables`. |
| `native_debug_control` | `instruction_step_over`, `set_instruction_breakpoint`, `remove_instruction_breakpoint`, `set_data_breakpoint`, `remove_data_breakpoint`. Breakpoint changes take an `instructionReference` or a `variableName` from the selected stopped context. |

## Session and protocol

The controller passes adapter-provided instruction references through to DAP. The response address follows DAP's numeric address syntax. The decoder validates its range and base64 data, and missing bytes remain absent from the model. The Memory tab sends a request when the user navigates or reads. The same stop-generation token used by the debugger cancels pending reads when the context changes. The controller also checks session identity, stopped state and workspace trust before returning data. The view clears live bytes on context changes and clears the snapshot and address history when the active session changes or ends. [Debug Adapter Protocol schema](https://github.com/microsoft/debug-adapter-protocol/blob/main/debugAdapterProtocol.json)

Register groups are fetched on expansion through the existing Variables tree and its bounded native paging. The memory snapshot lives in the view for the session. There is no persisted memory data. Memory and register editing are currently unavailable.

## Capability evidence

| Capability | Advertised by LLDB 23.1.6 | Verified on Windows x64 | Pitstop integration |
| --- | --- | --- | --- |
| Memory reads | Yes | Initialized fixture bytes, byte offset and a four-byte change across stops | Memory tab and session-local comparison |
| Register groups | DAP scopes | Register groups returned for a stopped frame | Lazy **Registers** scope in Variables and MCP |
| Disassembly | Yes | Requests return instructions starting at a fixture instruction pointer | Disassembly tab and MCP |
| Instruction stepping and breakpoints | Yes | Step Over reaches the next disassembled instruction. Continuing stops at the third instruction where the breakpoint was set. | Disassembly, shared Breakpoints and MCP |
| Data breakpoints | Yes | A write watchpoint on a fixture local reports a data stop and the changed value | Variables, shared Breakpoints and MCP. Hardware slot limits and other access modes remain uncharacterized. |
| Loaded images | Yes | The image list includes the linked fixture DLL | Loaded Images tab and MCP |
| Memory editing | Yes | Unverified | Unavailable |
| Register editing, type layouts, coroutine stacks and core dumps | Varies by operation | Unverified | Unavailable |

Core dumps are deferred for this Windows profile. Coroutine variables remain ordinary LLDB frame values where available. A logical suspended coroutine stack and exact type-layout offsets need adapter evidence. Pitstop continues to use LLDB's verified libc++ formatters and presents the existing C++ throw stop. The crash and output limitations in the Phase 8 matrix still apply.

## Verification on Windows x64

Locked restore and `just build` passed with zero build warnings or errors. The standalone LLDB probe passed 25 checks. The native debugger suite passed 19 headless cases and five unit cases. The F5 test reads actual fixture memory, register values, disassembly and loaded images. It switches frames and checks that live memory and instructions are cleared. An attached MCP client reads advanced inspection data and sets and removes session breakpoints. It also exercises instruction stepping and reaches a data breakpoint on a controlled write. [Probe results](native-debugger-samples/phase95-results.json) · [Memory trace](native-debugger-samples/phase95-memory-change-dap.json) · [Instruction trace](native-debugger-samples/phase95-instruction-step-and-breakpoint-dap.json) · [Watchpoint trace](native-debugger-samples/phase95-data-breakpoint-dap.json)

The IDE run reached its first source breakpoint in 10.26 s, including the cold build. Displaying frames took 11 ms, displaying locals took 100 ms, and two frame selections took 114 ms. These are single-run observations.

| IDE view | Light | Dark |
| --- | --- | --- |
| Memory and snapshot comparison | [Light](../screenshots/native-debug-memory-light.png) | [Dark](../screenshots/native-debug-memory-dark.png) |
| Expanded register group | [Light](../screenshots/native-debug-registers-light.png) | [Dark](../screenshots/native-debug-registers-dark.png) |
| Disassembly at the selected frame | [Light](../screenshots/native-debug-disassembly-light.png) | [Dark](../screenshots/native-debug-disassembly-dark.png) |

The unsigned Windows x64 installer and portable ZIP built with the native payload. The portable build and a per-user installation passed the advanced debugger MCP smoke against a disposable Hello Modules project. It checks instruction memory, disassembly, register scopes, loaded images and instruction breakpoint binding and removal. The installer check verifies its executable, Start menu entry and registration. Uninstall restores the checked registrations and user PATH.

| Package | Bytes | SHA-256 |
| --- | ---: | --- |
| Portable ZIP | 143,591,574 | `6c73d1aa5e4df532097ac438f76d01af2ced60a7b188e6d1d8ba5a50446dd385` |
| Installer | 157,513,582 | `7b6bc3795e8efe9a8956726405c48e14a33d838c597c6e268d927d2f2e8dd018` |

## Reproduce

```powershell
$env:AVALONIA_TELEMETRY_OPTOUT = '1'
$env:PITSTOP_XMAKE = '<absolute path to xmake.exe>'
$env:PITSTOP_TEST_LLVM_MINGW = '<absolute path to LLVM-MinGW>'
$env:Path = "$(Join-Path $env:PITSTOP_TEST_LLVM_MINGW 'bin');$env:Path"
$env:PITSTOP_TEST_DEBUG_SHOTS = '<existing output directory for screenshots>'
dotnet restore Pitstop.slnx --locked-mode
just build
just test NativeDebug 1
& artifacts/bin/Pitstop.NativeDebugProbe/debug/Pitstop.NativeDebugProbe.exe --trust-fixtures $env:PITSTOP_TEST_LLVM_MINGW artifacts/phase95-evidence
```

The probe builds disposable native fixtures. Its advanced inspection case samples a volatile integer before and after a controlled write, checks a separate offset read, and compares the bytes. Separate probe sessions exercise instruction stepping, instruction breakpoints and a write watchpoint. Request traces record envelope metadata only.

To exercise the advanced operations in a Windows package, use the [packaged native debugger procedure](native-debugging.md#windows-packages) with `--advanced-native-debug`.
