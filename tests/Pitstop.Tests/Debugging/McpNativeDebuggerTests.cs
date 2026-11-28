using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using Pitstop.App;
using Pitstop.App.Debugging;
using Pitstop.App.Mcp;
using Pitstop.App.Run;
using Pitstop.Core;
using Pitstop.Dap;

namespace Pitstop.Tests.Debugging;

public sealed class McpNativeDebuggerTests : McpRig
{
    [AvaloniaFact]
    public void An_attached_MCP_client_controls_and_inspects_the_same_real_LLDB_session()
    {
        string root = NativeDebuggerIdeTests.Configure("native-debug");
        using IDisposable asked = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        MainWindow window = AgentsWindow(root, languageServer: false);
        McpClient client = Await(Waiting.Apart(() => Start(["--mcp-attach", ProcessId])), "attach the native debugger MCP client");
        try
        {
            WaitFor(() => window.Session.Xmake?.Snapshot is not null, "the native workspace to evaluate");
            Assert.True(window.SelectConfiguration("Xmake: debug-fixture"));
            int line = File.ReadLines(Path.Combine(root, "main.cpp")).TakeWhile(text => !text.Contains("// locals-stop", StringComparison.Ordinal)).Count() + 1;
            Task<JsonElement> setting = Waiting.Apart(() => Call(client, McpTools.NativeDebugControl, new()
            {
                ["operation"] = "set_breakpoint", ["path"] = "main.cpp", ["line"] = line, ["condition"] = "seed == 11",
            }));
            Window permission = Question(window, "permission to change debugger state");
            Assert.Contains($"Allow {McpTools.NativeDebugControl}?", Texts(permission));
            Press(permission, AgentToolDialog.AllowForSession);
            Assert.Equal("set", Await(setting, "set a real conditional source breakpoint").GetProperty("status").GetString());
            JsonElement started = Control("start");
            Assert.True(started.TryGetProperty("sessionId", out _), started.ToString());
            WaitFor(() => window.Session.Debug.Stop is { }, "the real conditional breakpoint in the UI");
            WaitFor(() => window.BottomPanel.Debug.Tree.Rows.Any(row => row.Name == "seed"), "the stopped frame values");
            JsonElement state = Inspect("state");
            Assert.Equal("Paused", state.GetProperty("state").GetString());
            Assert.Equal(window.Session.Debug.Stop!.Thread, state.GetProperty("stoppedThread").GetInt32());
            JsonElement frames = Inspect("frames").GetProperty("frames");
            Assert.Contains(frames.EnumerateArray(), frame =>
                frame.EnumerateObject().Any(property => property.Name.Equals("name", StringComparison.OrdinalIgnoreCase)
                    && property.Value.GetString()?.Contains("inspect", StringComparison.Ordinal) == true));
            JsonElement evaluated = Control("evaluate", new() { ["expression"] = "seed + 2" });
            Assert.Equal("13", evaluated.GetProperty("value").GetString());
            Assert.Contains("sessionId", Inspect("disassemble").GetProperty("status").GetString(), StringComparison.Ordinal);
            Dictionary<string, object?> context = new()
            {
                ["sessionId"] = state.GetProperty("sessionId").GetString(),
                ["stop"] = state.GetProperty("stop").GetInt32(),
                ["limit"] = 4,
            };
            JsonElement instructions = Inspect("disassemble", context).GetProperty("instructions");
            Assert.Equal(4, instructions.GetArrayLength());
            Assert.Equal(8, Inspect("instruction_memory", context).GetProperty("bytes").GetString()?.Length);
            Assert.NotEmpty(Inspect("loaded_images", context).GetProperty("images").EnumerateArray());
            Assert.Contains("Registers", Inspect("scopes").ToString(), StringComparison.Ordinal);
            Dictionary<string, object?> point = new(context);
            point.Remove("limit");
            point["instructionReference"] = instructions[1].GetProperty("address").GetString();
            Assert.Equal("verified", Control("set_instruction_breakpoint", point).GetProperty("status").GetString());
            Assert.Single(Inspect("instruction_breakpoints", context).GetProperty("breakpoints").EnumerateArray());
            Assert.Equal("removed", Control("remove_instruction_breakpoint", point).GetProperty("status").GetString());
            point.Remove("instructionReference");
            point["variableName"] = "seed";
            Assert.Equal("verified", Control("set_data_breakpoint", point).GetProperty("status").GetString());
            Assert.Single(Inspect("data_breakpoints", context).GetProperty("breakpoints").EnumerateArray());
            Assert.Equal("removed", Control("remove_data_breakpoint", point).GetProperty("status").GetString());
            Assert.Empty(Inspect("data_breakpoints", context).GetProperty("breakpoints").EnumerateArray());
            JsonElement resisted = Control("start");
            Assert.Contains("active native debug session", resisted.GetProperty("status").GetString(), StringComparison.Ordinal);
            Assert.Equal(state.GetProperty("sessionId").GetString(), Inspect("state").GetProperty("sessionId").GetString());
            int previousStop = window.Session.Debug.Session!.Stops;
            point.Remove("variableName");
            Control("instruction_step_over", point);
            WaitFor(() => window.Session.Debug.Session is { State: DebugState.Paused } session &&
                session.Stops > previousStop && window.Session.Debug.Stop is not null, "an instruction step stops through the shared session");
            Assert.Contains("current", Inspect("disassemble", context).GetProperty("status").GetString(), StringComparison.Ordinal);
            JsonElement stopped = Control("stop");
            Assert.Equal("Ended", stopped.GetProperty("state").GetString());
            Assert.False(window.Session.Debug.IsDebugging);

            RunConfiguration advanced = new()
            {
                Name = "Advanced inspection", Kind = RunKind.Xmake, XmakeTarget = "debug-fixture", Arguments = "advanced-inspection",
            };
            window.SetConfigurations([advanced], advanced.Name);
            int write = File.ReadLines(Path.Combine(root, "main.cpp")).TakeWhile(text => !text.Contains("// before-memory-write", StringComparison.Ordinal)).Count() + 1;
            Assert.Equal("set", Control("set_breakpoint", new() { ["path"] = "main.cpp", ["line"] = write }).GetProperty("status").GetString());
            Assert.True(Control("start").TryGetProperty("sessionId", out _));
            WaitFor(() => window.BottomPanel.Debug.Tree.Rows.Any(row => row.Name == "sample"), "the watchpoint fixture's local");
            JsonElement writing = Inspect("state");
            Dictionary<string, object?> watchpoint = new()
            {
                ["sessionId"] = writing.GetProperty("sessionId").GetString(),
                ["stop"] = writing.GetProperty("stop").GetInt32(),
                ["variableName"] = "sample",
            };
            Assert.Equal("verified", Control("set_data_breakpoint", watchpoint).GetProperty("status").GetString());
            Control("continue");
            WaitFor(() => window.Session.Debug.Session is { State: DebugState.Paused, StopReason: StopReasons.DataBreakpoint } &&
                window.BottomPanel.Debug.Tree.Rows.Any(row => row is { Name: "sample", Value: "287454020" }), "the real write watchpoint and changed value");
            watchpoint["stop"] = Inspect("state").GetProperty("stop").GetInt32();
            Assert.Equal("removed", Control("remove_data_breakpoint", watchpoint).GetProperty("status").GetString());
            Assert.Equal("Ended", Control("stop").GetProperty("state").GetString());
            Assert.Empty(window.Session.Debug.Breakpoints.Data);
            Assert.Empty(window.Session.Debug.Breakpoints.NativeInstructions);
        }
        finally
        {
            Gone(client);
            window.Close();
            WorkspaceTrust.TakeBack(root);
        }

        JsonElement Control(string operation, Dictionary<string, object?>? arguments = null) =>
            Unasked(window, client, McpTools.NativeDebugControl, Arguments(operation, arguments));

        JsonElement Inspect(string operation, Dictionary<string, object?>? arguments = null) =>
            Unasked(window, client, McpTools.NativeDebugInspect, Arguments(operation, arguments));

        static Dictionary<string, object?> Arguments(string operation, Dictionary<string, object?>? arguments)
        {
            arguments ??= [];
            arguments["operation"] = operation;
            return arguments;
        }
    }
}
