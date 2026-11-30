using System.ComponentModel;
using System.Text.Json;
using Pitstop.Core;

namespace Pitstop.App.Agents;

internal enum AgentPermission { ReadOnly, WorkspaceWrite }

internal sealed record AgentAvailability(string? Executable, string? Version, string Authentication, IReadOnlyList<string> Models, string? Problem)
{
    public bool CanConnect => Executable is not null && Version is not null && Problem is null;
}

internal sealed record AgentLaunch(string Workspace, string? Executable, string? Model, AgentPermission Permission,
    string? Thread = null, string? McpConfiguration = null, bool Ephemeral = false, IReadOnlyDictionary<string, string>? Environment = null);

internal sealed record AgentEntry(string Kind, string Text, string? Item = null);

internal sealed record AgentApproval(JsonElement Id, string Kind, string Description, string? Folder, string? Reason);

internal sealed record AgentView(IReadOnlyList<AgentEntry> Entries, IReadOnlyList<AgentApproval> Approvals, string? Thread,
    bool Running, string State);

internal interface IAgentProvider
{
    string Id { get; }
    Task<AgentAvailability> DiscoverAsync(string? configured, CancellationToken cancel);
    Task<IAgentSession> ConnectAsync(AgentLaunch launch, CancellationToken cancel);
    Task<string> GenerateCommitMessageAsync(string? executable, string? model, string prompt, CancellationToken cancel);
}

internal interface IAgentSession : IAsyncDisposable
{
    AgentView View();
    event EventHandler? Changed;
    Task SendAsync(string prompt, CancellationToken cancel);
    Task InterruptAsync(CancellationToken cancel);
    Task DecideAsync(JsonElement id, bool allow, CancellationToken cancel);
}

internal sealed class CodexProvider : IAgentProvider
{
    private static readonly string[] Minimal = ["-c", "features.apps=false", "-c", "features.plugins=false", "-c", "mcp_servers={}"];
    private static readonly string[] Sandbox = OperatingSystem.IsWindows() ? ["-c", "windows.sandbox=\"unelevated\""] : [];

    public string Id => "codex";

    public async Task<AgentAvailability> DiscoverAsync(string? configured, CancellationToken cancel)
    {
        string? executable = Executable(configured);
        if (executable is null)
        {
            return new(null, null, "Unavailable", [], "Select the installed Codex executable or put it on PATH.");
        }
        string? version = null;
        try
        {
            string folder = Path.GetTempPath();
            ChildResult result = await ChildProcesses.RunAsync(ChildProcesses.Command(executable, ["--version"], folder),
                limit: TimeSpan.FromSeconds(8), cancel: cancel, mostOutput: 4096).ConfigureAwait(false);
            if (!result.Succeeded || !result.Output.Trim().StartsWith("codex-cli ", StringComparison.Ordinal))
            {
                return new(executable, null, "Unavailable", [], "The executable did not identify itself as Codex CLI.");
            }
            version = result.Output.Trim();
            await using CodexTransport transport = await CodexTransport.OpenAsync(executable, folder, Minimal, (_, _, _) => { }, cancel).ConfigureAwait(false);
            JsonElement account = await transport.RequestAsync("account/read", new { refreshToken = false }, cancel).ConfigureAwait(false);
            string auth = Authentication(account);
            IReadOnlyList<string> names = [];
            try
            {
                JsonElement models = await transport.RequestAsync("model/list", new { limit = 50 }, cancel).ConfigureAwait(false);
                names = [.. JsonMembers.Items(models, "data").Select(model => JsonMembers.Text(model, "model")).OfType<string>().Distinct(StringComparer.Ordinal)];
            }
            catch (IOException) { }
            return new(executable, version, auth, names, null);
        }
        catch (Exception issue) when (issue is IOException or TimeoutException or UnauthorizedAccessException or Win32Exception)
        {
            return new(executable, version, "Unavailable", [], issue.Message);
        }
    }

    public async Task<IAgentSession> ConnectAsync(AgentLaunch launch, CancellationToken cancel)
    {
        if (!launch.Ephemeral)
        {
            WorkspaceTrust.Check(launch.Workspace);
        }
        string program = Executable(launch.Executable) ?? throw new IOException("Codex CLI could not be found.");
        if (PathNames.Within(program, launch.Workspace) && !launch.Ephemeral)
        {
            throw new IOException("Use an installed Codex executable outside the task's source directory.");
        }
        string[] config = launch.McpConfiguration is { } mcp ? [.. Minimal, .. Sandbox, "-c", mcp] : [.. Minimal, .. Sandbox];
        if (launch.Ephemeral)
        {
            config = [.. config, "-c", "features.shell_tool=false", "-c", "features.unified_exec=false", "-c", "web_search=\"disabled\""];
        }
        return await CodexSession.OpenAsync(program, launch, config, cancel).ConfigureAwait(false);
    }

    public async Task<string> GenerateCommitMessageAsync(string? executable, string? model, string prompt, CancellationToken cancel)
    {
        string directory = Directory.CreateTempSubdirectory("pitstop-commit-").FullName;
        try
        {
            await using CodexSession session = (CodexSession)await ConnectAsync(new(directory, executable, model, AgentPermission.ReadOnly,
                Ephemeral: true), cancel).ConfigureAwait(false);
            return await session.GenerateAsync(prompt, cancel).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                Directory.Delete(directory);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static string Authentication(JsonElement account) => JsonMembers.Object(account, "account") is { } present
        ? JsonMembers.Text(present, "type") switch { "chatgpt" => "ChatGPT account connected", "apiKey" => "API configuration available", _ => "Account available" }
        : JsonMembers.Bool(account, "requiresOpenaiAuth") == true ? "Authentication required" : "Provider authentication is unavailable or externally configured";

    private static string? Executable(string? configured)
    {
        string? path = string.IsNullOrWhiteSpace(configured) ? Programs.Command("codex") : configured;
        return path is not null && Path.IsPathFullyQualified(path) && File.Exists(path) ? PathNames.Canonical(path) : null;
    }
}
