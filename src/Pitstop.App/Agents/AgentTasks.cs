using System.Text.Json;
using Pitstop.App.Mcp;
using Pitstop.Core;

namespace Pitstop.App.Agents;

internal sealed record AgentTask(Guid Id, string Title, string Repository, string Workspace, string? Branch, string? BaseCommit,
    string Provider, string? Model, AgentPermission Permission, bool UseMcp, DateTimeOffset Created, DateTimeOffset Updated)
{
    public string? Thread { get; init; }
    public string? Effort { get; init; }
    public bool Archived { get; init; }
    public string State { get; init; } = "Created";
    public IReadOnlyList<AgentReviewComment> Comments { get; init; } = [];
    public AgentVerification? Verification { get; init; }
}

internal sealed record AgentReviewComment(Guid Id, string File, int Line, string Digest, string Text, bool Resolved = false)
{
    public int? EndLine { get; init; }
    public string Location => EndLine is int end && end != Line ? $"{File}:{Line}–{end}" : $"{File}:{Line}";
}
internal sealed record AgentVerification(DateTimeOffset When, bool Succeeded, string Identity, string Label);

internal sealed record AgentDraftAttachment(string Label, string Text);
internal sealed class AgentDraft
{
    internal string? Text { get; set; }
    internal AgentTurnOptions? Options { get; set; }
    internal List<AgentDraftAttachment> Attachments { get; } = [];
}

internal sealed class AgentTasks
{
    private static readonly Dictionary<string, AgentTasks> Stores = new(PathNames.Comparer);
    private const int MaxTasks = 120;
    private readonly Dictionary<Guid, AgentTask> tasks = [];
    private readonly Dictionary<Guid, Runtime> runtime = [];
    private readonly Dictionary<Guid, AgentDraft> drafts = [];
    private readonly string file;
    private readonly string stateRoot;

    private AgentTasks(string root)
    {
        stateRoot = root;
        file = Path.Combine(root, "agent-tasks.json");
        try
        {
            if (File.Exists(file) && new FileInfo(file).Length <= 2 * 1024 * 1024)
            {
                foreach (AgentTask task in (JsonSerializer.Deserialize<AgentTask[]>(File.ReadAllBytes(file)) ?? []).Take(MaxTasks))
                {
                    if (task.Id != Guid.Empty && !string.IsNullOrEmpty(task.Repository) && Path.IsPathFullyQualified(task.Workspace))
                    {
                        tasks.TryAdd(task.Id, task is { Archived: false, Thread: not null, State: "Starting agent" or "Ready" }
                            ? task with { State = "Ready to resume" } : task);
                    }
                }
            }
        }
        catch (Exception issue) when (issue is IOException or UnauthorizedAccessException or JsonException)
        {
            IdeErrors.Write("Pitstop could not read its agent task metadata.");
        }
    }

    public event EventHandler? Changed;

    public static AgentTasks At(string root)
    {
        UiThread.Check();
        root = PathNames.Canonical(root);
        if (!Stores.TryGetValue(root, out AgentTasks? store))
        {
            Stores.Add(root, store = new(root));
        }
        return store;
    }

    public IReadOnlyList<AgentTask> For(string? repository) => repository is null ? [] :
        [.. tasks.Values.Where(task => PathNames.Same(task.Repository, repository)).OrderBy(task => task.Archived).ThenByDescending(task => task.Updated)];

    public AgentTask? Get(Guid id) => tasks.GetValueOrDefault(id);
    public IAgentSession? Session(Guid id) => runtime.GetValueOrDefault(id)?.Connection;
    public bool Connected(Guid id) => runtime.ContainsKey(id);

    internal AgentDraft Draft(Guid id)
    {
        if (!drafts.TryGetValue(id, out AgentDraft? draft))
        {
            drafts.Add(id, draft = new());
        }
        return draft;
    }

    public void Add(AgentTask task)
    {
        if (tasks.Count >= MaxTasks)
        {
            throw new IOException("Remove archived task metadata before creating more tasks.");
        }
        Save(task);
    }

    public void Save(AgentTask task)
    {
        tasks[task.Id] = task with { Updated = DateTimeOffset.UtcNow };
        Keep();
    }

    public void RemoveArchived(Guid id)
    {
        if (tasks.TryGetValue(id, out AgentTask? task) && task.Archived && !runtime.ContainsKey(id))
        {
            tasks.Remove(id);
            drafts.Remove(id);
            Keep();
        }
    }

    public async Task<IAgentSession> ConnectAsync(AgentTask task, MainWindow window, AgentPreferences preferences, CancellationToken cancel)
    {
        UiThread.Check();
        AgentProfile profile = AgentProfile.Find(task.Provider) ?? throw new IOException("This task uses an unavailable agent provider.");
        if (!profile.WorkspaceTools && (task.Permission != AgentPermission.ReadOnly || task.UseMcp))
        {
            throw new IOException($"{profile.Name} sessions accept attached context and replies. Select Codex for workspace tools.");
        }
        if (runtime.TryGetValue(task.Id, out Runtime? existing) && existing.Connection is { } ready)
        {
            return ready;
        }
        if (runtime.Count >= Math.Clamp(preferences.Concurrency, 1, 8))
        {
            throw new IOException("The active agent limit has been reached. Stop an existing session or change the limit in AI Agents settings.");
        }
        if (runtime.Values.Any(item => PathNames.Same(item.Workspace, task.Workspace)))
        {
            throw new IOException("This worktree already has an active agent session.");
        }
        ProjectSession owner = window.Session;
        if (task.Archived || owner.Folder is not { } folder || !PathNames.Same(folder, task.Workspace) || !owner.Trusted || !window.AgentsAllowed)
        {
            throw new IOException("Open and trust the assigned worktree before starting this task.");
        }
        Runtime starting = new(task.Workspace, window, owner);
        runtime.Add(task.Id, starting);
        window.Closed += Closed;
        owner.TrustChanged += TrustChanged;
        starting.Unsubscribe = () =>
        {
            window.Closed -= Closed;
            owner.TrustChanged -= TrustChanged;
            if (starting.Connection is { } connection)
            {
                connection.Changed -= SessionChanged;
            }
        };
        try
        {
            Save(task with { State = "Starting agent" });
            IReadOnlyDictionary<string, string>? environment = null;
            if (task.UseMcp)
            {
                TaskAgentScope scope = new(task.Id, owner, task.Workspace, task.Permission == AgentPermission.WorkspaceWrite);
                starting.Socket = AgentSocket.Open(window, scope);
                environment = new Dictionary<string, string> { [TaskAgentScope.SocketVariable] = starting.Socket.Path, [TaskAgentScope.KeyVariable] = scope.Key };
            }
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(starting.Stop.Token, cancel);
            IAgentProvider provider = profile.Create();
            AgentLaunch launch = new(task.Workspace, profile.Executable(preferences), task.Model, task.Permission, task.Thread,
                task.UseMcp ? TaskAgentScope.Configuration() : null, Environment: environment, Effort: task.Effort,
                SessionDirectory: profile == AgentProfile.Claude ? Path.Combine(stateRoot, "claude-sessions", task.Id.ToString("N")) : null);
            IAgentSession connection = await BackgroundWork.Run(() => provider.ConnectAsync(launch, stop.Token), stop.Token);
            if (!IsCurrent() || stop.IsCancellationRequested || !runtime.TryGetValue(task.Id, out Runtime? held) || held != starting)
            {
                await connection.DisposeAsync();
                throw new IOException("The assigned workspace changed before the agent connected.");
            }
            starting.Connection = connection;
            connection.Changed += SessionChanged;
            Save(task with { Thread = connection.View().Thread, State = "Ready" });
            return connection;
        }
        catch
        {
            await StopAsync(task.Id, "Connection ended", starting);
            throw;
        }

        bool IsCurrent() => ReferenceEquals(owner, window.Session) && !owner.IsEnded && owner.Trusted && WorkspaceTrust.Trusts(task.Workspace);
        void Closed(object? sender, EventArgs args) => IdeErrors.Observe(StopAsync(task.Id, "Stopped on workspace close", starting));
        void TrustChanged(object? sender, EventArgs args)
        {
            if (!owner.Trusted)
            {
                IdeErrors.Observe(StopAsync(task.Id, "Stopped when workspace trust was revoked", starting));
            }
        }
        void SessionChanged(object? sender, EventArgs args)
        {
            if (sender is not IAgentSession connection)
            {
                return;
            }
            AgentView update = connection.View();
            string state = update.State;
            if (state == "Disconnected")
            {
                UiThread.Post(() => IdeErrors.Observe(StopAsync(task.Id, "Provider disconnected", starting)));
            }
            else if (state is "Ready for review" or "Interrupted" or "Turn failed")
            {
                UiThread.Post(() =>
                {
                    if (runtime.GetValueOrDefault(task.Id) == starting && tasks.TryGetValue(task.Id, out AgentTask? saved)
                        && (saved.State != state || saved.Thread != update.Thread) && connection.View().State == state)
                    {
                        Save(saved with { State = state, Thread = update.Thread ?? saved.Thread });
                    }
                });
            }
        }
    }

    public Task StopAsync(Guid id, string state) => StopAsync(id, state, expected: null);

    private async Task StopAsync(Guid id, string state, Runtime? expected)
    {
        if (!runtime.TryGetValue(id, out Runtime? item) || expected is not null && item != expected)
        {
            return;
        }
        runtime.Remove(id);
        item.Unsubscribe?.Invoke();
        item.Stop.Cancel();
        item.Socket?.Dispose();
        if (item.Connection is { } connection)
        {
            await connection.DisposeAsync();
        }
        if (tasks.TryGetValue(id, out AgentTask? task) && !runtime.ContainsKey(id))
        {
            Save(task with { State = state });
        }
    }

    public static void WorkspaceChanged(MainWindow window, ProjectSession next)
    {
        foreach (AgentTasks store in Stores.Values)
        {
            Guid[] moved = [.. store.runtime.Where(pair => pair.Value.Window == window && pair.Value.Owner != next).Select(pair => pair.Key)];
            foreach (Guid task in moved)
            {
                IdeErrors.Observe(store.StopAsync(task, "Stopped on workspace switch"));
            }
        }
    }

    public static bool UsesWorktree(string path) => Stores.Values.Any(store => store.runtime.Values.Any(item => PathNames.Same(item.Workspace, path)));

    private void Keep()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            AtomicFile.Write(file, JsonSerializer.SerializeToUtf8Bytes(tasks.Values));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            IdeErrors.Write("Pitstop could not write its agent task metadata.");
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class Runtime(string workspace, MainWindow window, ProjectSession owner)
    {
        public string Workspace { get; } = workspace;
        public MainWindow Window { get; } = window;
        public ProjectSession Owner { get; } = owner;
        public CancellationTokenSource Stop { get; } = new();
        public AgentSocket? Socket { get; set; }
        public IAgentSession? Connection { get; set; }
        public Action? Unsubscribe { get; set; }
    }
}
