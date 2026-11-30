using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Pitstop.App.Run;
using Pitstop.Core;
using Pitstop.Xmake;

namespace Pitstop.App.Mcp;

internal sealed class TaskAgentScope(Guid task, ProjectSession session, string root, bool canExecute)
{
    internal const string BridgeArgument = "--mcp-task";
    [IdentifierHome]
    internal const string SocketVariable = "PITSTOP_TASK_MCP_SOCKET";
    [IdentifierHome]
    internal const string KeyVariable = "PITSTOP_TASK_MCP_KEY";

    private static readonly HashSet<string> Reads = new(StringComparer.Ordinal)
    {
        McpTools.ModuleWorkspace, McpTools.ModuleSemantics, McpTools.ModuleRenamePlan, McpTools.CppPerformance,
        McpTools.NativeProject, McpTools.NativePackages, McpTools.NativeDebugInspect, McpTools.Diagnostics,
        McpTools.Definition, McpTools.Usages, McpTools.Outline, McpTools.EditorText, McpTools.SymbolInfo,
        McpTools.VcsStatus, McpTools.Output, "cpp_inspections", "cpp_refactoring_plan",
    };
    private static readonly HashSet<string> Execution = new(StringComparer.Ordinal)
    {
        McpTools.Build, McpTools.Run, McpTools.NativeDebugControl, McpTools.NativeProjectConfigure,
    };
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
    internal Guid TaskId { get; } = task;
    internal ProjectSession Session { get; } = session;
    internal string Root { get; } = root;
    internal string Key => Convert.ToHexString(key);

    internal bool Includes(string tool) => Reads.Contains(tool) || canExecute && Execution.Contains(tool);

    internal string? Refusal(MainWindow window, string tool, IDictionary<string, JsonElement>? arguments)
    {
        if (WorkspaceRefusal(window) is { } workspace)
        {
            return workspace;
        }
        if (!Includes(tool))
        {
            return "This tool is outside the task's permission policy.";
        }
        if (Execution.Contains(tool) && Session.Native is not { IsNative: true })
        {
            return "Task execution tools require an open native project.";
        }
        if (tool is McpTools.Build or McpTools.Run or McpTools.NativeDebugControl
            && Session.NativeWorkspace is XmakeWorkspace xmake
            && (!Within(xmake.Configuration.BuildDirectory) || xmake.Targets.Any(target => target.Output is { } output && !Within(output))))
        {
            return "Use a build directory and target outputs inside this Xmake worktree for task execution.";
        }
        if (tool == McpTools.Build && arguments?.Any(pair => pair.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.False)) == true)
        {
            return "A task can build its native workspace. Publishing and exporting use the IDE's own actions.";
        }
        if (tool == McpTools.Run)
        {
            string? configuration = arguments is not null && arguments.TryGetValue("configuration", out JsonElement choice)
                && choice.ValueKind == JsonValueKind.String ? choice.GetString() : null;
            RunConfiguration? selected = configuration is null ? window.Configuration : window.Configurations.FirstOrDefault(item => item.Name == configuration);
            if (selected is not ({ IsCMake: true } or { IsXmake: true })
                || arguments?.Any(pair => pair.Key is not ("configuration" or "arguments" or "waitSeconds")
                    && pair.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.False)) == true)
            {
                return "Select a native target configuration for this task's Run operation.";
            }
        }
        if (arguments is not null)
        {
            foreach (string name in new[] { "file", "path", "workingDirectory", "source" })
            {
                if (arguments.TryGetValue(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { Length: > 0 } path && !Within(path))
                {
                    return "The requested path is outside the task's worktree.";
                }
            }
            if (tool == McpTools.NativeDebugControl && arguments.TryGetValue("operation", out JsonElement operation)
                && operation.ValueKind == JsonValueKind.String && operation.GetString() is "attach" or "evaluate" or "execute")
            {
                return "Use the task's IDE window to attach or evaluate in the debugger.";
            }
            if (!canExecute && (tool == McpTools.CppPerformance || tool == "cpp_inspections")
                && arguments.TryGetValue("analyze", out JsonElement analyze) && analyze.ValueKind == JsonValueKind.True)
            {
                return "This task can inspect existing findings. Run analysis in its IDE window first.";
            }
        }
        return null;

        bool Within(string path)
        {
            try
            {
                return PathNames.Within(PathNames.Canonical(Path.GetFullPath(path, Root)), Root);
            }
            catch (Exception issue) when (issue is ArgumentException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    internal string? WorkspaceRefusal(MainWindow window) =>
        !ReferenceEquals(window.Session, Session) || Session.IsEnded || !Session.Trusted || !WorkspaceTrust.Trusts(Root)
        || Session.Folder is not { } current || !PathNames.Same(current, Root) ? "The task's trusted workspace is no longer open." : null;

    internal async Task<bool> AuthenticateAsync(Stream stream, CancellationToken cancel)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        byte[] receipt = new byte[key.Length];
        await stream.ReadExactlyAsync(receipt, deadline.Token).ConfigureAwait(false);
        return CryptographicOperations.FixedTimeEquals(receipt, key);
    }

    internal static string Configuration()
    {
        string binary = JsonSerializer.Serialize(Product.Program);
        return $"mcp_servers.pitstop={{command={binary},args=[\"{BridgeArgument}\"],env_vars=[\"{SocketVariable}\",\"{KeyVariable}\"],required=true}}";
    }

    internal static async Task<int> BridgeAsync()
    {
        string? endpoint = Environment.GetEnvironmentVariable(SocketVariable);
        string? hex = Environment.GetEnvironmentVariable(KeyVariable);
        if (endpoint is null || !Path.IsPathFullyQualified(endpoint) || hex is not { Length: 64 } || !hex.All(char.IsAsciiHexDigit))
        {
            return 2;
        }
        try
        {
            using Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            using CancellationTokenSource connect = new(TimeSpan.FromSeconds(10));
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), connect.Token).ConfigureAwait(false);
            await using NetworkStream stream = new(socket, ownsSocket: false);
            await stream.WriteAsync(Convert.FromHexString(hex), connect.Token).ConfigureAwait(false);
            using CancellationTokenSource stop = new();
            using Stream input = Console.OpenStandardInput();
            using Stream output = Console.OpenStandardOutput();
            Task incoming = stream.CopyToAsync(output, stop.Token);
            Task outgoing = input.CopyToAsync(stream, stop.Token);
            await Task.WhenAny(incoming, outgoing).ConfigureAwait(false);
            stop.Cancel();
            socket.Shutdown(SocketShutdown.Both);
            return 0;
        }
        catch (Exception issue) when (issue is IOException or SocketException or OperationCanceledException or ArgumentException)
        {
            return 2;
        }
    }
}
