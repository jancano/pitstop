using System.Buffers.Binary;
using System.Text.Json;
using Pitstop.Core;
using Pitstop.Dap;
using Pitstop.NativeDebug;
using Pitstop.ProjectSystem;

namespace Pitstop.NativeDebugProbe;

internal sealed partial class DebugProbe
{
    private async Task PrepareInspectionAsync(NativeDebugSession session, NativeLaunchPlan plan, bool twoStops = false)
    {
        string file = Path.Combine(plan.Workspace.Root, "main.cpp");
        DapSourceBreakpoint[] points = twoStops ? [new(Line(file, "before-memory-write")), new(Line(file, "after-memory-write"))]
            : [new(Line(file, "before-memory-write"))];
        await session.LaunchAsync(plan with { Arguments = ["advanced-inspection"], BuildBeforeDebug = false }, async (adapter, token) =>
        {
            SetBreakpointsResponse result = await adapter.RequestAsync<SetBreakpointsResponse>(DapCommands.SetBreakpoints,
                new SetBreakpointsArguments(new DapSource { Path = file }, points), token);
            Require(result.Breakpoints.Count == points.Length && result.Breakpoints.All(point => point.Verified),
                "The advanced inspection fixture breakpoints did not verify.");
        }, cancel: cancel);
    }

    private async Task MemoryChangeAsync(NativeLaunchPlan plan)
    {
        await using NativeDebugSession session = await StartRuntimeAsync("memory-change", plan);
        await PrepareInspectionAsync(session, plan, twoStops: true);
        (StoppedEvent stopped, DapStackFrame frame) = await StopAsync(session, "main.cpp");
        EvaluateResponse address = await session.RequestAsync<EvaluateResponse>(DapCommands.Evaluate,
            new EvaluateArguments("(unsigned long long)&sample", frame.Id, EvaluateContexts.Watch), cancel);
        Require(NativeMemoryPage.TryAddress(address.Result, out ulong pointer), "The fixture address did not evaluate to an integer.");
        string reference = $"0x{pointer:X}";
        NativeMemoryPage before = await ReadAsync(0, 4);
        Require(before.Bytes.Length == 4 && BinaryPrimitives.ReadUInt32LittleEndian(before.Bytes.AsSpan()) == 0x01020304,
            "The first stop did not expose the initialized fixture bytes.");
        NativeMemoryPage offset = await ReadAsync(1, 2);
        Require(offset.Address == pointer + 1 && offset.Bytes.AsSpan().SequenceEqual(before.Bytes.AsSpan(1, 2)),
            "LLDB did not read the requested interior offset.");
        await session.RequestAsync<ContinueResponse>(DapCommands.Continue, new ThreadArguments(stopped.ThreadId!.Value), cancel);
        (stopped, _) = await StopAsync(session, "main.cpp");
        NativeMemoryPage after = await ReadAsync(0, 4);
        Require(after.Bytes.Length == 4 && BinaryPrimitives.ReadUInt32LittleEndian(after.Bytes.AsSpan()) == 0x11223344
            && after.Compare(before).Changed == 4, "The second stop did not expose the four controlled byte changes.");
        await session.RequestAsync<ContinueResponse>(DapCommands.Continue, new ThreadArguments(stopped.ThreadId!.Value), cancel);
        await UntilExitAsync(session, 0);

        async Task<NativeMemoryPage> ReadAsync(int offset, int count) => NativeMemoryPage.Decode(
            await session.RequestAsync<ReadMemoryResponse>(DapCommands.ReadMemory, new ReadMemoryArguments(reference, count, offset), cancel), count);
    }

    private async Task InstructionStopAsync(NativeLaunchPlan plan)
    {
        await using NativeDebugSession session = await StartRuntimeAsync("instruction-step-and-breakpoint", plan);
        await PrepareInspectionAsync(session, plan);
        (StoppedEvent stopped, DapStackFrame frame) = await StopAsync(session, "main.cpp");
        JsonElement body = await session.RequestAsync<JsonElement>(DapCommands.Disassemble,
            new { memoryReference = frame.InstructionPointerReference, instructionCount = 3 }, cancel);
        IReadOnlyList<JsonElement> instructions = JsonMembers.Items(body, "instructions");
        Require(instructions.Count == 3, "LLDB did not return three instructions at the fixture stop.");
        string? second = JsonMembers.Text(instructions[1], "address");
        string? third = JsonMembers.Text(instructions[2], "address");
        Require(second is { Length: > 0 } && third is { Length: > 0 }, "LLDB did not return instruction addresses.");
        await session.RequestAsync<JsonElement>(DapCommands.Next, new { threadId = stopped.ThreadId!.Value, granularity = "instruction" }, cancel);
        (stopped, frame) = await StopAsync(session);
        Require(stopped.Reason == StopReasons.Step && SameAddress(frame.InstructionPointerReference, second),
            "Instruction step did not reach the next disassembled instruction.");

        SetBreakpointsResponse reply = await session.RequestAsync<SetBreakpointsResponse>(DapCommands.SetInstructionBreakpoints,
            new { breakpoints = new[] { new { instructionReference = third } } }, cancel);
        Require(reply.Breakpoints is [{ Verified: true }], "The disassembled instruction did not accept a breakpoint.");
        await session.RequestAsync<ContinueResponse>(DapCommands.Continue, new ThreadArguments(stopped.ThreadId!.Value), cancel);
        (stopped, frame) = await StopAsync(session);
        Require(SameAddress(frame.InstructionPointerReference, third) && stopped.Reason is StopReasons.Breakpoint or StopReasons.InstructionBreakpoint,
            "The instruction breakpoint did not stop at the requested address.");
    }

    private async Task DataBreakpointAsync(NativeLaunchPlan plan)
    {
        await using NativeDebugSession session = await StartRuntimeAsync("data-breakpoint", plan);
        await PrepareInspectionAsync(session, plan);
        (StoppedEvent stopped, DapStackFrame frame) = await StopAsync(session, "main.cpp");
        ScopesResponse scopes = await session.RequestAsync<ScopesResponse>(DapCommands.Scopes, new ScopesArguments(frame.Id), cancel);
        DapScope locals = scopes.Scopes.Single(scope => scope.Name == "Locals");
        DataBreakpointInfoResponse info = await session.RequestAsync<DataBreakpointInfoResponse>(DapCommands.DataBreakpointInfo,
            new DataBreakpointInfoArguments("sample", locals.VariablesReference, frame.Id), cancel);
        Require(info.DataId is { Length: > 0 }, "The adapter supplied no watchpoint identity for the fixture local.");
        SetDataBreakpointsResponse reply = await session.RequestAsync<SetDataBreakpointsResponse>(DapCommands.SetDataBreakpoints,
            new SetDataBreakpointsArguments([new(info.DataId!, "write")]), cancel);
        Require(reply.Breakpoints is [{ Verified: true }], "The adapter could not install a write watchpoint.");
        await session.RequestAsync<ContinueResponse>(DapCommands.Continue, new ThreadArguments(stopped.ThreadId!.Value), cancel);
        (stopped, frame) = await StopAsync(session, "main.cpp");
        Require(stopped.Reason == StopReasons.DataBreakpoint, "The stopped event did not identify a data breakpoint.");
        EvaluateResponse changed = await session.RequestAsync<EvaluateResponse>(DapCommands.Evaluate,
            new EvaluateArguments("sample", frame.Id, EvaluateContexts.Watch), cancel);
        Require(changed.Result == "287454020", "The watchpoint did not stop after the controlled write.");
    }

    private static bool SameAddress(string? first, string? second) =>
        NativeMemoryPage.TryAddress(first, out ulong left) && NativeMemoryPage.TryAddress(second, out ulong right) && left == right;
}
