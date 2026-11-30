using Pitstop.Core;
using Pitstop.Dap;
using Pitstop.Editor;
using Pitstop.Modules;
using Pitstop.NativeDebug;
using Pitstop.ProjectSystem;
using Pitstop.Text;

namespace Pitstop.App.Debugging;

public sealed partial class DebugController
{
    internal Task<string?> OpenNativeAsync(string name, LldbInstallation installation, INativeWorkspace workspace,
        ModuleWorkspace? modules, string safeDirectory, NativeLaunchPlan? plan, int? attach, CancellationToken cancel, string? warning = null)
    {
        bool inTerminal = plan?.Console == NativeConsole.IntegratedTerminal;
        return OpenAsync((built, log, output, starting) =>
        {
            if (warning is not null)
            {
                log(warning);
            }
            return DebugSession.StartNativeAsync(installation, workspace, modules, safeDirectory, plan, attach, Breakpoints, built,
                output, starting, cancel, inTerminal ? OpenTerminal : null);
        }, name, launched: attach is null, inTerminal: inTerminal, stopLetsGo: attach is not null, nativeDebug: true);

        async Task<NativeDebugTerminalLaunch> OpenTerminal(RunInTerminalArguments request, CancellationToken stop)
        {
            return await UiThread.InvokeAsync(async () =>
            {
                stop.ThrowIfCancellationRequested();
                Run.TerminalRun run = await (RunInTerminal ?? throw new InvalidOperationException("The integrated terminal is unavailable."))(name, request);
                if (!run.IsRunning)
                {
                    throw new InvalidOperationException("The integrated terminal could not start LLDB's launch helper.");
                }
                System.Diagnostics.Process owned = System.Diagnostics.Process.GetProcessById(run.ProcessId);
                ChildProcesses.HoldFamily(owned);
                if (!ChildProcesses.Leaves(owned.Id))
                {
                    ChildProcesses.Kill(owned);
                    owned.Dispose();
                    throw new InvalidOperationException("Windows did not grant an ownership job for the native debug terminal.");
                }
                return new NativeDebugTerminalLaunch(new(run.Debuggee), async () =>
                {
                    using (owned)
                    {
                        ChildProcesses.Kill(owned);
                        await owned.WaitForExitAsync().ConfigureAwait(false);
                    }
                });
            });
        }
    }

    private static string NativeRequestProblem(DapException error) => error.Command switch
    {
        DapCommands.Attach => "LLDB could not attach. Check the process still exists and your account can debug it.",
        DapCommands.Launch => "LLDB could not launch the target. Check its executable, working directory and runtime libraries.",
        DapCommands.SetBreakpoints => "LLDB could not bind the requested breakpoints.",
        _ => $"LLDB rejected {error.Command}.",
    };

    private readonly Dictionary<string, DapVariable> nativeValues = new(StringComparer.Ordinal);
    private (string Session, int Thread, string Frame)? nativeRegisterContext;
    private int nativeRegisterStop;
    private Dictionary<(string Group, string Register), string> nativeRegisters = [];
    private Dictionary<(string Group, string Register), string> priorNativeRegisters = [];
    internal DapStackFrame? SelectedNativeFrame => Session is { Engine: DebugEngine.Native, State: DebugState.Paused } ? frame : null;
    internal int NativeInspectionGeneration => shown;

    internal async Task<DisassembleResponse> InspectNativeInstructionsAsync(string? reference, int offset, int count, CancellationToken cancel)
    {
        if (Session is not { NativeCapabilities.SupportsDisassembleRequest: true } session ||
            (reference ?? SelectedNativeFrame?.InstructionPointerReference) is not { Length: > 0 } address)
        {
            throw new InvalidOperationException("Select a stopped frame with a disassembly reference.");
        }
        return await InspectNativeAsync(session,
            token => session.DisassembleNativeAsync(address, offset, Math.Clamp(count, 1, 100), token), cancel);
    }

    internal async Task<ModulesResponse> InspectNativeImagesAsync(int start, int count, CancellationToken cancel)
    {
        if (Session is not { NativeCapabilities.SupportsModulesRequest: true } session)
        {
            throw new InvalidOperationException("This LLDB session does not support loaded image inspection.");
        }
        return await InspectNativeAsync(session,
            token => session.LoadedNativeImagesAsync(Math.Max(0, start), Math.Clamp(count, 1, 100), token), cancel);
    }

    internal Task StepNativeInstructionAsync(bool into)
    {
        if (Session is not { State: DebugState.Paused, NativeCapabilities.SupportsSteppingGranularity: true } session ||
            view.SelectedThread?.Id != session.StoppedThread || !CurrentNativeStop(session, shown))
        {
            throw new InvalidOperationException("Select the stopped thread to step by instruction.");
        }
        return session.StepNativeInstructionAsync(into);
    }

    internal Task<DapBreakpoint?> SetNativeInstructionAsync(string address, bool enabled, CancellationToken cancel)
    {
        if (Session is not { NativeCapabilities.SupportsInstructionBreakpoints: true } session ||
            !NativeMemoryPage.TryAddress(address, out ulong number) || number == 0)
        {
            throw new InvalidOperationException("Choose a valid instruction address in a supported LLDB session.");
        }
        return InspectNativeAsync(session, token => session.SetNativeInstructionAsync($"0x{number:X}", enabled, token), cancel);
    }

    private bool CurrentNativeStop(DebugSession session, int generation) =>
        Session == session && shown == generation && session.State == DebugState.Paused &&
        session.NativeWorkspace is { } workspace && WorkspaceTrust.Trusts(workspace.Root);

    private async Task<T> InspectNativeAsync<T>(DebugSession session, Func<CancellationToken, Task<T>> read, CancellationToken cancel)
    {
        int generation = shown;
        if (!CurrentNativeStop(session, generation))
        {
            throw new InvalidOperationException("Pause the trusted native session before inspecting it.");
        }
        using CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(cancel, stopShown.Token);
        T result = await read(request.Token);
        request.Token.ThrowIfCancellationRequested();
        if (!CurrentNativeStop(session, generation))
        {
            throw new OperationCanceledException(request.Token);
        }
        return result;
    }

    internal async Task<NativeMemoryPage> ReadNativeMemoryAsync(string? reference, long offset, CancellationToken cancel)
    {
        if (Session is not { Engine: DebugEngine.Native, State: DebugState.Paused } session ||
            session.NativeWorkspace is not { } workspace || !WorkspaceTrust.Trusts(workspace.Root) ||
            (reference ?? SelectedNativeFrame?.InstructionPointerReference) is not { Length: > 0 } address)
        {
            throw new InvalidOperationException("Pause the program and select a frame or enter a memory reference.");
        }
        int generation = shown;
        using CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(cancel, stopShown.Token);
        NativeMemoryPage page = await session.ReadNativeMemoryAsync(address, offset, request.Token);
        request.Token.ThrowIfCancellationRequested();
        if (shown != generation || Session != session || session.State != DebugState.Paused || !WorkspaceTrust.Trusts(workspace.Root))
        {
            throw new OperationCanceledException(request.Token);
        }
        return page;
    }

    internal Task SelectNativeThreadAsync(int id) => ChooseThread(id);

    internal async Task<bool> SelectNativeFrameAsync(int id)
    {
        if (view.Frames.FirstOrDefault(candidate => candidate.Id == id) is not { } selected)
        {
            return false;
        }
        view.SelectNativeFrame(selected);
        await ChooseFrame(selected, navigate: true);
        return true;
    }

    public event EventHandler<string>? RevealNativeModule;

    internal string? NativeModuleName(string? source)
    {
        DebugModuleContext? context = Session?.ModuleContext(source);
        return context is { Units.Length: 1, Providers.Length: 1 } ? context.Providers[0].Name : null;
    }

    internal string? NativeBreakpointContext(string source)
    {
        string? module = NativeModuleName(source);
        if (Session?.NativeWorkspace is { } workspace &&
            workspace.Targets.Where(target => target.SourceFiles.Contains(source, PathNames.Comparer)).Take(2).ToArray() is [var target])
        {
            return module is null ? target.Name : $"{module} · {target.Name}";
        }
        return module;
    }

    private void RevealFrameModule(object? sender, DapStackFrame frame)
    {
        if (frame.Source?.Path is { } source && NativeModuleName(source) is not null)
        {
            RevealNativeModule?.Invoke(this, source);
        }
    }

    private async Task ShowNativeVariablesAsync(DebugSession session, DapStackFrame current, int generation)
    {
        List<VariableNode> rows = [];
        Dictionary<string, DapVariable> values = new(StringComparer.Ordinal);
        HashSet<string> ambiguous = new(StringComparer.Ordinal);
        try
        {
            IReadOnlyList<DapScope> scopes = await session.ScopesAsync(current.Id);
            foreach (DapScope scope in scopes)
            {
                if (!Current())
                {
                    return;
                }
                if (!scope.Expensive && scope.Name is "Locals" or "Arguments")
                {
                    IReadOnlyList<DapVariable> variables = await session.VariablesAsync(scope.VariablesReference);
                    foreach (DapVariable value in variables)
                    {
                        if (!values.TryAdd(value.Name, value))
                        {
                            ambiguous.Add(value.Name);
                        }
                    }
                    rows.AddRange(variables.Select(value =>
                        VariableNode.From(value with { Unsettable = NoNativeMutation }, 0, nativeScopeReference: scope.VariablesReference)));
                    if (variables.Count == VariablesTree.PageSize)
                    {
                        rows.Add(VariablesTree.NextPage(scope.VariablesReference, 0, VariablesTree.PageSize));
                    }
                }
                else if (scope.VariablesReference > 0)
                {
                    rows.Add(new VariableNode(scope.Name, string.Empty, null, scope.VariablesReference, 0, VariableRole.Scope));
                }
            }
        }
        catch (DapException error)
        {
            rows.Add(new VariableNode("Unavailable", NativeRequestProblem(error), null, 0, 0, VariableRole.Error));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (NativeDebugException error)
        {
            rows.Add(new VariableNode("Unavailable", error.Message, null, 0, 0, VariableRole.Error));
        }
        if (!Current())
        {
            return;
        }
        nativeValues.Clear();
        foreach ((string name, DapVariable value) in values)
        {
            if (!ambiguous.Contains(name) && value.PresentationHint?.Lazy != true)
            {
                nativeValues.Add(name, value);
            }
        }
        List<VariableNode> watched = [.. Breakpoints.NativeWatchExpressions.Select(expression => nativeValues.TryGetValue(expression, out DapVariable? value)
            ? new VariableNode(expression, value.Value, value.Type, value.VariablesReference, 0, VariableRole.Watch) { Unsettable = NoNativeMutation }
            : new VariableNode(expression, "Use Evaluate to run an expression explicitly.", null, 0, 0, VariableRole.Watch) { Unsettable = NoNativeMutation })];
        if (lastResult is { } result && result.Stop == generation)
        {
            watched.Add(result.Row);
        }
        await view.Tree.ShowAgain([.. watched, .. rows], Current);
        if (!Current())
        {
            return;
        }
        view.SayMoved(null);
        ShowInlineValues(current, nativeValues.ToDictionary(item => item.Key, item => item.Value.Value, StringComparer.Ordinal));
        LocalsShown();

        bool Current() => generation == shown && Session == session && session.State == DebugState.Paused && frame == current;
    }

    private const string NoNativeMutation = "Native variable mutation has not been verified.";

    private async Task<(DataBreakpointInfoResponse? Info, string? WhyNot)> NativeDataInfoAsync(DebugSession session, VariableNode node,
        CancellationToken cancel = default)
    {
        int reference = node.Parent?.Reference ?? node.NativeScopeReference;
        if (SelectedNativeFrame is not { } selected || reference <= 0 || node.IsNativeRegister || !view.Tree.Rows.Contains(node))
        {
            return (null, "Choose a current native variable or member.");
        }
        try
        {
            DataBreakpointInfoResponse info = await InspectNativeAsync(session,
                token => session.NativeDataInfoAsync(node.Name, reference, selected.Id, token), cancel);
            return info.DataId is null ? (null, info.Description)
                : info.AccessTypes is { } types && !types.Contains("write", StringComparer.Ordinal)
                    ? (null, "LLDB does not offer a write watchpoint for this value.") : (info, null);
        }
        catch (DapException)
        {
            return (null, "LLDB could not locate this value for a watchpoint.");
        }
        catch (Exception error) when (error is InvalidOperationException or NativeDebugException ||
            error is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            return (null, "The stopped context is no longer available.");
        }
    }

    internal async Task<object> SetNativeDataBreakpointAsync(string name, bool enabled, CancellationToken cancel)
    {
        if (Session is not { } session || !CurrentNativeStop(session, shown) || session.DataBreakpointsUnavailable is not null)
        {
            return new { status = "Pause a native session with data breakpoint support." };
        }
        VariableNode[] matches = view.Tree.Rows.Where(node => node.Depth == 0 && node.NativeScopeReference > 0 && node.Name == name).Take(2).ToArray();
        if (matches is not [VariableNode node])
        {
            return new { status = "Choose an unambiguous variable in the selected stopped frame." };
        }
        int generation = shown;
        (DataBreakpointInfoResponse? info, string? reason) = await NativeDataInfoAsync(session, node, cancel);
        cancel.ThrowIfCancellationRequested();
        if (info?.DataId is not { } dataId || !CurrentNativeStop(session, generation))
        {
            return new { status = reason ?? "The stopped context changed." };
        }
        DataBreakpoint? point = Breakpoints.FindData(dataId, session);
        if (enabled && point is null)
        {
            Breakpoints.AddData(dataId, DataLocation(node), session);
            point = Breakpoints.FindData(dataId, session);
        }
        else if (!enabled && point is not null)
        {
            Breakpoints.Remove(point);
        }
        await session.BreakpointsAnswered.WaitAsync(cancel);
        return new { status = !enabled ? "removed" : point?.Status == BreakpointStatus.Bound ? "verified" : "unverified" };
    }

    private async Task EvaluateNativeConsoleAsync(string expression)
    {
        if (Session is not { Engine: DebugEngine.Native, State: DebugState.Paused } session || frame is not { } current)
        {
            return;
        }
        int generation = shown;
        VariableNode result = await Evaluated(session, current, expression, VariableRole.Result);
        if (generation == shown && Session == session && session.State == DebugState.Paused)
        {
            view.Console.Append($"Expression result: {VariableNode.Cut(result.Value)}\n", error: result.Role == VariableRole.Error);
        }
    }

    private void ReplaceNativeWatch(string original, string replacement)
    {
        List<string> watches = Breakpoints.NativeWatchExpressions;
        int index = watches.IndexOf(original);
        if (Session is not { Engine: DebugEngine.Native, State: DebugState.Paused } || index < 0 || watches.Contains(replacement))
        {
            return;
        }
        watches[index] = replacement;
        Breakpoints.NativeWatchesEdited();
        IdeErrors.Observe(ShowVariables());
    }

    private async Task<IReadOnlyList<DapVariable>> NativeMembersAsync(DebugSession session, int reference, int start)
    {
        if (Session != session || session.State != DebugState.Paused)
        {
            return [];
        }
        int generation = shown;
        CancellationToken cancel = stopShown.Token;
        try
        {
            IReadOnlyList<DapVariable> members = await session.NativeVariablePageAsync(reference, start).WaitAsync(cancel);
            if (Session != session || session.State != DebugState.Paused || shown != generation)
            {
                return [];
            }
            VariableNode? owner = view.Tree.Rows.FirstOrDefault(row => row.Reference == reference && row.Parent is { Role: VariableRole.Scope, Name: "Registers" });
            return owner is not null
                ? NativeRegisterValues(session, owner.Name, members)
                : [.. members.Select(value => value with { Unsettable = NoNativeMutation })];
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (NativeDebugException error)
        {
            return [new DapVariable { Name = "Unavailable", Value = error.Message }];
        }
    }

    private IReadOnlyList<DapVariable> NativeRegisterValues(DebugSession session, string group, IReadOnlyList<DapVariable> values)
    {
        if (session.NativeSessionId is not { } id || view.SelectedThread is not { } thread ||
            SelectedNativeFrame is not { } selected || view.Frames.FirstOrDefault() != selected)
        {
            return [.. values.Select(value => value with { Unsettable = NoNativeMutation, IsNativeRegister = true })];
        }
        (string Session, int Thread, string Frame) context = (id, thread.Id, selected.Name);
        if (context != nativeRegisterContext || session.Stops != nativeRegisterStop)
        {
            priorNativeRegisters = context == nativeRegisterContext && session.Stops == nativeRegisterStop + 1 ? nativeRegisters : [];
            nativeRegisters = [];
            nativeRegisterContext = context;
            nativeRegisterStop = session.Stops;
        }
        List<DapVariable> rows = [];
        foreach (DapVariable value in values)
        {
            (string, string) key = (group, value.Name);
            string? changed = priorNativeRegisters.TryGetValue(key, out string? before) && before != value.Value ? before : null;
            nativeRegisters[key] = value.Value;
            rows.Add(value with { Unsettable = NoNativeMutation, IsNativeRegister = true, PreviousRegisterValue = changed });
        }
        return rows;
    }

    private CSharp.DebuggerHover? NativeHover(int offset)
    {
        if (Session is not { State: DebugState.Paused } || frame?.Source?.Path is not { } path
            || editors.Active is not { } file || !PathNames.Same(path, file.Path))
        {
            return null;
        }
        TextSnapshot text = file.Text.Snapshot;
        if (offset < 0 || offset >= text.Length || text.GetLineFromOffset(offset) != Current(path, frame.Line - 1) || !Word(text[offset]))
        {
            return null;
        }
        int start = offset;
        int end = offset + 1;
        while (start > 0 && Word(text[start - 1]))
        {
            --start;
        }
        while (end < text.Length && Word(text[end]))
        {
            ++end;
        }
        string name = text.GetText(start, end - start);
        return nativeValues.TryGetValue(name, out DapVariable? value) ? new CSharp.DebuggerHover($"{name} = {VariableNode.Cut(value.Value)}")
        {
            Gone = stopShown.Token,
        } : null;
    }

    private static bool Word(char character) => char.IsAsciiLetterOrDigit(character) || character == '_';

    private static IReadOnlyList<LineAnnotation> NativeInlineValues(TextSnapshot text, int line, IReadOnlyDictionary<string, string> values)
    {
        if (line < 0 || line >= text.LineCount)
        {
            return [];
        }
        LineSpan span = text.GetLine(line);
        string source = text.GetText(span.Start, span.Length);
        // A stop's variables are a snapshot of the frame. Avoid placing them next to a statement
        // that could be declaring or changing the value at the current instruction.
        if (source.AsSpan().IndexOfAny('=', '{', '(') >= 0 || source.Contains("++", StringComparison.Ordinal)
            || source.Contains("--", StringComparison.Ordinal))
        {
            return [];
        }
        List<string> found = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int at = 0; at < source.Length && found.Count < 4;)
        {
            int start = at++;
            if (!Word(source[start]))
            {
                continue;
            }
            while (at < source.Length && Word(source[at]))
            {
                ++at;
            }
            string token = source[start..at];
            if (values.TryGetValue(token, out string? value) && seen.Add(token))
            {
                found.Add($"{token} = {VariableNode.Cut(value)}");
            }
        }
        return found.Count == 0 ? [] : [new LineAnnotation(line, "At pause · " + string.Join("    ", found), LineAnnotationLook.Muted)];
    }
}
