using System.ComponentModel;
using System.Text.Json;
using Pitstop.Core;

namespace Pitstop.App.Agents;

internal static class AgentOptions
{
    internal static readonly string[] ClaudeEfforts = ["low", "medium", "high"];
    internal static readonly string[] ClaudeModels = ["sonnet", "opus", "haiku"];

    internal static bool ValidModel(string? model) => model is null || model is { Length: > 0 and <= 160 }
        && char.IsAsciiLetterOrDigit(model[0]) && model.All(character => char.IsAsciiLetterOrDigit(character) || ".-_:/@[]".Contains(character));
}

internal sealed class ClaudeProvider : IAgentProvider, ICommitMessageGenerator
{
    private static readonly string[] AttachedContextOnly = ["--print", "--output-format", "json", "--safe-mode", "--setting-sources", "",
        "--strict-mcp-config", "--mcp-config", """{"mcpServers":{}}""", "--tools", "", "--disallowedTools", "*",
        "--no-chrome", "--disable-slash-commands", "--permission-mode", "dontAsk", "--settings", """{"disableAllHooks":true}"""];

    public string Id => AgentProfile.Claude.Id;

    public async Task<AgentAvailability> DiscoverAsync(string? configured, CancellationToken cancel)
    {
        string? executable = Executable(configured);
        if (executable is null)
        {
            return new(null, null, "Unavailable", [], "Set the Claude Code executable in AI Agents settings or add claude to PATH.");
        }
        try
        {
            ChildResult version = await ChildProcesses.RunAsync(ChildProcesses.Command(executable, ["--version"], Path.GetTempPath()),
                limit: TimeSpan.FromSeconds(8), cancel: cancel, mostOutput: 4096).ConfigureAwait(false);
            if (!version.Succeeded || !version.Output.Contains("(Claude Code)", StringComparison.Ordinal))
            {
                return new(executable, null, "Unavailable", [], "The executable did not identify itself as Claude Code.");
            }
            return new(executable, version.Output.Trim(), "Sign in with Claude Code", AgentOptions.ClaudeModels, null);
        }
        catch (Exception issue) when (issue is IOException or TimeoutException or UnauthorizedAccessException or Win32Exception)
        {
            return new(executable, null, "Unavailable", [], "Claude Code could not be started.");
        }
    }

    public Task<IAgentSession> ConnectAsync(AgentLaunch launch, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        WorkspaceTrust.Check(launch.Workspace);
        if (launch.Permission != AgentPermission.ReadOnly || launch.McpConfiguration is not null || launch.SessionDirectory is null)
        {
            throw new IOException("Claude Code uses attached context in an isolated session.");
        }
        string program = Executable(launch.Executable) ?? throw new IOException("Claude Code could not be found. Set its executable in AI Agents settings.");
        string directory = PathNames.Canonical(launch.SessionDirectory);
        if (PathNames.Within(program, launch.Workspace) || PathNames.Within(directory, launch.Workspace))
        {
            throw new IOException("The Claude executable and its session folder must be outside the workspace.");
        }
        Directory.CreateDirectory(directory);
        return Task.FromResult<IAgentSession>(new ClaudeSession(program, directory, launch));
    }

    private static string? Executable(string? configured)
    {
        string? path = string.IsNullOrWhiteSpace(configured) ? Programs.Command("claude") : configured;
        return path is not null && Path.IsPathFullyQualified(path) && File.Exists(path) ? PathNames.Canonical(path) : null;
    }

    public async Task<string> GenerateCommitMessageAsync(string? executable, string? model, string prompt, CancellationToken cancel)
    {
        if (!AgentOptions.ValidModel(model) || prompt.Length is 0 or > 65_536)
        {
            throw new ArgumentException("Enter a valid Claude model and commit message prompt.");
        }
        string program = Executable(executable) ?? throw new IOException("Claude Code could not be found. Set its executable in AI Agents settings.");
        string directory = Directory.CreateTempSubdirectory("pitstop-commit-").FullName;
        try
        {
            string[] args = [.. AttachedContextOnly, "--no-session-persistence", "--json-schema", CommitMessages.OutputSchema.GetRawText(),
                .. model is null ? [] : new[] { "--model", model }];
            ChildResult result = await ChildProcesses.RunAsync(
                ChildProcesses.WithoutLoggedArguments(ChildProcesses.Command(program, args, directory), "Claude Code commit message"),
                prompt, TimeSpan.FromSeconds(80), cancel, answers: [1, 2], mostOutput: 32_768).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                throw new IOException("Claude Code could not generate a commit message. Check the CLI, sign-in and selected model.");
            }
            using JsonDocument document = JsonDocument.Parse(result.Output);
            JsonElement response = document.RootElement;
            if (JsonMembers.Bool(response, "is_error") == true)
            {
                throw new IOException("Claude Code reported a generation error. Check sign-in and the selected model.");
            }
            return CommitMessages.ReadGenerated(JsonMembers.Object(response, "structured_output"), "Claude Code");
        }
        catch (JsonException)
        {
            throw new IOException("Claude Code did not return the requested structured commit message.");
        }
        catch (TimeoutException)
        {
            throw new IOException("Claude Code commit message generation timed out.");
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

    private sealed class ClaudeSession(string program, string directory, AgentLaunch launch) : IAgentSession
    {
        private readonly Lock gate = new();
        private readonly List<AgentEntry> entries = [];
        private string? thread = launch.Thread;
        private string state = "Ready";
        private CancellationTokenSource? interruption;
        private Task? running;
        private bool disposed;

        public event EventHandler? Changed;

        public AgentView View()
        {
            lock (gate)
            {
                return new(entries.ToArray(), [], thread, interruption is not null, state);
            }
        }

        public Task SendAsync(string prompt, CancellationToken cancel, AgentTurnOptions? options = null)
        {
            WorkspaceTrust.Check(launch.Workspace);
            cancel.ThrowIfCancellationRequested();
            AgentTurnOptions settings = options ?? new(launch.Model, launch.Effort);
            if (prompt.Length is 0 or > 65_536 || !AgentOptions.ValidModel(settings.Model)
                || settings.Effort is not null && !AgentOptions.ClaudeEfforts.Contains(settings.Effort))
            {
                throw new ArgumentException("Enter a valid Claude model, effort and message.");
            }
            lock (gate)
            {
                if (disposed || interruption is not null)
                {
                    throw new IOException("Wait for the current Claude Code turn.");
                }
                CancellationTokenSource turn = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                interruption = turn;
                state = "Running";
                Add("You", prompt);
                // A provider reply can outlive interaction and screenshot waits. The session owns the turn.
                running = BackgroundWork.Unheld(() => RunAsync(prompt, settings, turn));
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        private async Task RunAsync(string prompt, AgentTurnOptions options, CancellationTokenSource turn)
        {
            string outcome = "Turn failed";
            try
            {
                List<string> args = [.. AttachedContextOnly];
                if (thread is { } known && Guid.TryParse(known, out Guid key))
                {
                    args.Add($"--resume={key:D}");
                }
                if (options.Model is { } model)
                {
                    args.AddRange(["--model", model]);
                }
                if (options.Effort is { } effort)
                {
                    args.AddRange(["--effort", effort]);
                }
                ChildResult result = await ChildProcesses.RunAsync(
                    ChildProcesses.WithoutLoggedArguments(ChildProcesses.Command(program, args, directory), "Claude Code turn"),
                    prompt, TimeSpan.FromMinutes(5), turn.Token, answers: [1, 2], mostOutput: 200_000).ConfigureAwait(false);
                using JsonDocument document = JsonDocument.Parse(result.Output);
                JsonElement response = document.RootElement;
                if (!result.Succeeded || JsonMembers.Bool(response, "is_error") == true || JsonMembers.Text(response, "result") is not { Length: > 0 } text
                    || !Guid.TryParse(JsonMembers.Text(response, "session_id"), out Guid session)
                    || thread is { } expected && !string.Equals(expected, session.ToString("D"), StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("Claude Code did not return a valid reply.");
                }
                lock (gate)
                {
                    thread = session.ToString("D");
                    Add("Claude Code", text);
                    outcome = "Ready for review";
                }
            }
            catch (OperationCanceledException) when (turn.IsCancellationRequested)
            {
                outcome = "Interrupted";
            }
            catch (Exception issue) when (issue is IOException or TimeoutException or UnauthorizedAccessException or Win32Exception or JsonException)
            {
                lock (gate)
                {
                    Add("Error", issue is TimeoutException ? "Claude Code timed out." :
                        "Claude Code could not complete this turn. Check that the CLI is current, signed in and can use this model and effort.");
                }
            }
            finally
            {
                lock (gate)
                {
                    state = outcome;
                    interruption = null;
                }
                turn.Dispose();
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        private void Add(string kind, string text)
        {
            if (entries.Count == 120)
            {
                entries.RemoveAt(0);
            }
            entries.Add(new(kind, text.Length <= 32_768 ? text : text[..32_750] + "\n… truncated"));
        }

        public Task InterruptAsync(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            lock (gate)
            {
                interruption?.Cancel();
            }
            return Task.CompletedTask;
        }

        public Task DecideAsync(JsonElement id, bool allow, CancellationToken cancel) =>
            Task.FromException(new IOException("There are no tool approvals in this Claude Code session."));

        public async ValueTask DisposeAsync()
        {
            Task? pending;
            lock (gate)
            {
                disposed = true;
                interruption?.Cancel();
                pending = running;
            }
            if (pending is not null)
            {
                await pending.ConfigureAwait(false);
            }
        }
    }
}
