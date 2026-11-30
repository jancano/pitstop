using System.Text.Json;
using Pitstop.Core;

namespace Pitstop.App.Agents;

internal sealed class CodexSession : IAgentSession
{
    private const int MaxEntries = 400;
    private const int MaxEntryLength = 32_768;
    private readonly Lock gate = new();
    private readonly AgentLaunch launch;
    private readonly List<AgentEntry> entries = [];
    private readonly Dictionary<string, AgentApproval> approvals = new(StringComparer.Ordinal);
    private readonly TaskCompletionSource<string> generated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CodexTransport connection = null!;
    private string? thread;
    private string? activeTurn;
    private string? finishedTurn;
    private TaskCompletionSource? turnStarted;
    private string state = "Connecting";
    private bool sending;
    private int disposed;

    private CodexSession(AgentLaunch launch) => this.launch = launch;

    public event EventHandler? Changed;

    public static async Task<CodexSession> OpenAsync(string executable, AgentLaunch launch, string[] configuration, CancellationToken cancel)
    {
        CodexSession session = new(launch);
        session.connection = await CodexTransport.OpenAsync(executable, launch.Workspace, configuration, session.Receive, cancel, launch.Environment).ConfigureAwait(false);
        try
        {
            JsonElement account = await session.connection.RequestAsync("account/read", new { refreshToken = false }, cancel).ConfigureAwait(false);
            if (JsonMembers.Object(account, "account") is null && JsonMembers.Bool(account, "requiresOpenaiAuth") == true)
            {
                throw new IOException("Codex needs authentication. Run codex login with the installed provider, then reconnect.");
            }
            string sandbox = launch.Permission == AgentPermission.ReadOnly ? "read-only" : "workspace-write";
            string approvalPolicy = launch.Ephemeral ? "never" : "on-request";
            object request = launch.Thread is { } known ? new
            {
                threadId = known, cwd = launch.Workspace, launch.Model, sandbox, approvalPolicy, approvalsReviewer = "user", excludeTurns = false,
            } : new
            {
                cwd = launch.Workspace, launch.Model, sandbox, approvalPolicy, approvalsReviewer = "user", launch.Ephemeral,
            };
            JsonElement opened = await session.connection.RequestAsync(launch.Thread is null ? "thread/start" : "thread/resume", Wire(request), cancel).ConfigureAwait(false);
            JsonElement result = JsonMembers.Object(opened, "thread") ?? throw new IOException("Codex returned no thread identity.");
            string id = JsonMembers.Text(result, "id") ?? throw new IOException("Codex returned no thread identity.");
            string? cwd = JsonMembers.Text(opened, "cwd") ?? JsonMembers.Text(result, "cwd");
            if (cwd is null || !PathNames.Same(PathNames.Canonical(cwd), launch.Workspace) || launch.Thread is { } wanted && wanted != id
                || JsonMembers.Text(JsonMembers.Value(opened, "sandbox"), "type") != (launch.Permission == AgentPermission.ReadOnly ? "readOnly" : "workspaceWrite")
                || JsonMembers.Text(opened, "approvalPolicy") != approvalPolicy)
            {
                throw new IOException("Codex did not confirm the selected workspace and permission policy.");
            }
            lock (session.gate)
            {
                session.thread = id;
                session.state = "Ready";
                foreach (JsonElement turn in JsonMembers.Items(result, "turns").TakeLast(40))
                {
                    foreach (JsonElement item in JsonMembers.Items(turn, "items").TakeLast(60))
                    {
                        session.ReadItem(item, completed: true, history: true);
                    }
                }
            }
            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public AgentView View()
    {
        lock (gate)
        {
            return new(entries.ToArray(), approvals.Values.ToArray(), thread, activeTurn is not null || sending, state);
        }
    }

    public Task SendAsync(string prompt, CancellationToken cancel, AgentTurnOptions? options = null) => SendCoreAsync(prompt, schema: null, cancel, options);

    private async Task SendCoreAsync(string prompt, object? schema, CancellationToken cancel, AgentTurnOptions? options = null)
    {
        if (!launch.Ephemeral)
        {
            WorkspaceTrust.Check(launch.Workspace);
        }
        if (prompt.Length is 0 or > 65_536)
        {
            throw new ArgumentException("Enter instructions of up to 65,536 characters.", nameof(prompt));
        }
        string threadId;
        lock (gate)
        {
            if (disposed != 0 || thread is null || activeTurn is not null || sending || state == "Disconnected")
            {
                throw new IOException("Wait for the current Codex turn or reconnect the task.");
            }
            threadId = thread;
            sending = true;
            turnStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            state = "Starting turn";
            Append("You", prompt);
        }
        Notify();
        try
        {
            JsonElement result = await connection.RequestAsync("turn/start", Wire(new
            {
                threadId, model = options?.Model, effort = options is null ? launch.Effort : options.Effort,
                input = new[] { new { type = "text", text = prompt, text_elements = Array.Empty<object>() } }, outputSchema = schema,
            }), cancel).ConfigureAwait(false);
            lock (gate)
            {
                string? id = JsonMembers.Text(JsonMembers.Object(result, "turn"), "id");
                if (id is not null && id != finishedTurn)
                {
                    activeTurn = id;
                    state = "Running";
                }
            }
        }
        finally
        {
            lock (gate)
            {
                sending = false;
                if (state == "Starting turn")
                {
                    state = "Ready";
                    turnStarted?.TrySetResult();
                }
            }
            Notify();
        }
    }

    internal async Task<string> GenerateAsync(string prompt, CancellationToken cancel)
    {
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        budget.CancelAfter(TimeSpan.FromSeconds(80));
        try
        {
            await SendCoreAsync(prompt, new { type = "object", properties = new { message = new { type = "string" } },
                required = new[] { "message" }, additionalProperties = false }, budget.Token).ConfigureAwait(false);
            string output = await generated.Task.WaitAsync(budget.Token).ConfigureAwait(false);
            using JsonDocument parsed = JsonDocument.Parse(output);
            string? message = JsonMembers.Text(parsed.RootElement, "message")?.Trim();
            if (message is not { Length: > 0 and <= 4096 })
            {
                throw new IOException("Codex returned an invalid commit message.");
            }
            return message;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new IOException("Codex commit message generation timed out.");
        }
        catch (JsonException)
        {
            throw new IOException("Codex did not return the requested structured commit message.");
        }
    }

    public async Task InterruptAsync(CancellationToken cancel)
    {
        TaskCompletionSource? started;
        lock (gate)
        {
            started = turnStarted;
        }
        if (started is null)
        {
            return;
        }
        try
        {
            // Acknowledging turn/start can precede Codex making the turn interruptible.
            await started.Task.WaitAsync(TimeSpan.FromSeconds(15), cancel).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new IOException("Codex has not started the turn yet.");
        }
        string? threadId;
        string? turnId;
        lock (gate)
        {
            if (!ReferenceEquals(started, turnStarted) || disposed != 0)
            {
                return;
            }
            (threadId, turnId) = (thread, activeTurn);
        }
        if (threadId is not null && turnId is not null)
        {
            await connection.RequestAsync("turn/interrupt", new { threadId, turnId }, cancel).ConfigureAwait(false);
        }
    }

    public async Task DecideAsync(JsonElement id, bool allow, CancellationToken cancel)
    {
        WorkspaceTrust.Check(launch.Workspace);
        lock (gate)
        {
            if (!approvals.Remove(id.GetRawText()))
            {
                throw new IOException("This approval request has expired.");
            }
        }
        try
        {
            await connection.RespondAsync(id, new { decision = allow ? "accept" : "decline" }, cancel).ConfigureAwait(false);
        }
        finally
        {
            Notify();
        }
    }

    private void Receive(string method, JsonElement data, JsonElement? id)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }
        if (id is { } request)
        {
            ReceiveRequest(method, data, request);
            return;
        }
        lock (gate)
        {
            if (method == "pitstop/disconnected")
            {
                state = "Disconnected";
                activeTurn = null;
                turnStarted?.TrySetResult();
                sending = false;
                approvals.Clear();
                Append("Error", JsonMembers.Text(data, "message") ?? state);
                generated.TrySetException(new IOException("Codex disconnected during generation."));
            }
            else if (thread is null || JsonMembers.Text(data, "threadId") != thread)
            {
                return;
            }
            else
            {
                switch (method)
                {
                    case "turn/started":
                        activeTurn = JsonMembers.Text(JsonMembers.Object(data, "turn"), "id");
                        turnStarted?.TrySetResult();
                        state = "Running";
                        break;
                    case "turn/completed":
                        JsonElement? turn = JsonMembers.Object(data, "turn");
                        finishedTurn = JsonMembers.Text(turn, "id");
                        activeTurn = null;
                        turnStarted?.TrySetResult();
                        approvals.Clear();
                        string outcome = JsonMembers.Text(turn, "status") ?? "unknown";
                        state = outcome switch { "completed" => "Ready for review", "interrupted" => "Interrupted", _ => "Turn failed" };
                        if (launch.Ephemeral && outcome == "completed" && entries.LastOrDefault(entry => entry.Kind == "Codex") is { } response)
                        {
                            generated.TrySetResult(response.Text);
                        }
                        else if (launch.Ephemeral)
                        {
                            generated.TrySetException(new IOException($"Codex generation ended with state {outcome}."));
                        }
                        break;
                    case "item/agentMessage/delta":
                        AddDelta("Codex", data);
                        break;
                    case "item/commandExecution/outputDelta":
                        AddDelta("Command output", data);
                        break;
                    case "item/started":
                    case "item/completed":
                        if (JsonMembers.Object(data, "item") is { } item)
                        {
                            ReadItem(item, method == "item/completed", history: false);
                        }
                        break;
                    case "turn/plan/updated":
                        Append("Plan", string.Join('\n', JsonMembers.Items(data, "plan").Take(30).Select(step =>
                            $"{JsonMembers.Text(step, "status")} · {JsonMembers.Text(step, "step")}")));
                        break;
                    case "serverRequest/resolved":
                        if (JsonMembers.Value(data, "requestId") is { } resolved)
                        {
                            approvals.Remove(resolved.GetRawText());
                        }
                        break;
                    case "error":
                        Append("Error", JsonMembers.Text(JsonMembers.Object(data, "error"), "message") ?? "Codex reported an error.");
                        break;
                    default:
                        return;
                }
            }
        }
        Notify();
    }

    private void ReceiveRequest(string method, JsonElement data, JsonElement id)
    {
        string? kind = method switch
        {
            "item/commandExecution/requestApproval" => "Command execution",
            "item/fileChange/requestApproval" => "File change",
            _ => null,
        };
        lock (gate)
        {
            if (kind is not null && !launch.Ephemeral && thread is not null && JsonMembers.Text(data, "threadId") == thread
                && JsonMembers.Text(data, "turnId") == activeTurn && approvals.Count < 16)
            {
                string? item = JsonMembers.Text(data, "itemId");
                string description = JsonMembers.Text(data, "command")
                    ?? entries.LastOrDefault(entry => entry.Item == item && entry.Kind == "Provider file changes")?.Text
                    ?? "Review the provider's request.";
                approvals[id.GetRawText()] = new(id, kind, Bound(description), JsonMembers.Text(data, "cwd") ?? JsonMembers.Text(data, "grantRoot"),
                    JsonMembers.Text(data, "reason"));
            }
            else
            {
                // Unheld because provider requests can arrive while the UI has nothing to wait for.
                _ = BackgroundWork.Unheld(async () =>
                {
                    using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
                    try
                    {
                        if (kind is null)
                        {
                            await connection.UnsupportedAsync(id, deadline.Token).ConfigureAwait(false);
                        }
                        else
                        {
                            await connection.RespondAsync(id, new { decision = "decline" }, deadline.Token).ConfigureAwait(false);
                        }
                    }
                    catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
                });
                return;
            }
        }
        Notify();
    }

    private void ReadItem(JsonElement item, bool completed, bool history)
    {
        string? kind = JsonMembers.Text(item, "type");
        string? id = JsonMembers.Text(item, "id");
        switch (kind)
        {
            case "agentMessage" when completed:
                SetEntry("Codex", JsonMembers.Text(item, "text") ?? "", id);
                break;
            case "userMessage" when history:
                Append("You", string.Join('\n', JsonMembers.Items(item, "content").Select(part => JsonMembers.Text(part, "text")).OfType<string>()), id);
                break;
            case "commandExecution":
                string command = JsonMembers.Text(item, "command") ?? "Command";
                string? exit = JsonMembers.Number(item, "exitCode")?.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string status = JsonMembers.Text(item, "status") ?? (completed ? "completed" : "running");
                SetEntry("Provider command", $"{command}\n{status}{(exit is null ? "" : $" · exit {exit}")}", id);
                break;
            case "fileChange":
                SetEntry("Provider file changes", string.Join('\n', JsonMembers.Items(item, "changes").Take(40).Select(change => JsonMembers.Text(change, "path"))), id);
                break;
            case "mcpToolCall":
                SetEntry("MCP", $"{JsonMembers.Text(item, "server")} · {JsonMembers.Text(item, "tool")} · {JsonMembers.Text(item, "status")}", id);
                break;
            case "plan" when completed:
                SetEntry("Plan", JsonMembers.Text(item, "text") ?? "", id);
                break;
        }
    }

    private void AddDelta(string kind, JsonElement data)
    {
        if (JsonMembers.Text(data, "delta") is { } delta)
        {
            string? item = JsonMembers.Text(data, "itemId");
            int found = entries.FindLastIndex(entry => entry.Kind == kind && entry.Item == item);
            if (found >= 0)
            {
                if (entries[found].Text.Length < MaxEntryLength)
                {
                    entries[found] = entries[found] with { Text = Bound(entries[found].Text + delta) };
                }
            }
            else
            {
                Append(kind, delta, item);
            }
        }
    }

    private void SetEntry(string kind, string text, string? item)
    {
        int found = item is null ? -1 : entries.FindLastIndex(entry => entry.Kind == kind && entry.Item == item);
        if (found >= 0)
        {
            entries[found] = new(kind, Bound(text), item);
        }
        else
        {
            Append(kind, text, item);
        }
    }

    private void Append(string kind, string text, string? item = null)
    {
        if (entries.Count == MaxEntries)
        {
            entries.RemoveAt(0);
        }
        entries.Add(new(kind, Bound(text), item));
    }

    private static string Bound(string text) => text.Length <= MaxEntryLength ? text : text[..(MaxEntryLength - 14)] + "\n… truncated";
    private void Notify() => Changed?.Invoke(this, EventArgs.Empty);
    private static JsonElement Wire(object input) => JsonSerializer.SerializeToElement(input, new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    });

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0)
        {
            lock (gate)
            {
                turnStarted?.TrySetResult();
            }
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }
}
