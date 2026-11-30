using System.Text;
using System.Net;
using System.Text.Json;
using System.Diagnostics;
using Pitstop.App.Agents;
using Pitstop.Core;
using Pitstop.Tests.Debugging.Helpers;

namespace Pitstop.Tests;

public sealed class AgentProtocolTests : IDisposable
{
    [IdentifierHome]
    internal const string RealCodex = "PITSTOP_VERIFY_CODEX";
    private readonly string scratch = PathNames.Canonical(TestFolders.Create("agent-protocol-"));

    public void Dispose() => TestFolders.Delete(scratch);

    [Fact]
    public async Task Protocol_streams_approvals_interrupts_resumes_and_generates_without_network()
    {
        string executable = FixtureExecutable(scratch);
        string folder = Path.Combine(scratch, "source");
        Directory.CreateDirectory(folder);
        using IDisposable ask = WorkspaceTrust.Ask(folder);
        WorkspaceTrust.Trust(folder);
        CancellationToken cancel = TestContext.Current.CancellationToken;
        CodexProvider provider = new();
        try
        {
            AgentAvailability capability = await provider.DiscoverAsync(executable, cancel);
            Assert.True(capability.CanConnect, capability.Problem);
            Assert.Contains("protocol-fixture", capability.Models);
            Assert.Equal(new[] { "low", "high", "max" }, capability.Efforts["protocol-fixture"]);
            Assert.Equal("protocol-fixture", capability.DefaultModel);
            Assert.Equal("low", capability.DefaultEfforts["protocol-fixture"]);
            string thread;
            await using (IAgentSession agent = await provider.ConnectAsync(new(folder, executable, null, AgentPermission.WorkspaceWrite), cancel))
            {
                thread = Assert.IsType<string>(agent.View().Thread);
                await agent.SendAsync("report transport options", cancel, new("protocol-fixture", "high"));
                Assert.Contains((await StateAsync(agent, view => !view.Running && view.Entries.Any(entry => entry.Text == "protocol-fixture/high"), cancel)).Entries,
                    entry => entry.Kind == "Codex" && entry.Text == "protocol-fixture/high");
                await agent.SendAsync("hold for approval", cancel);
                AgentApproval approval = Assert.Single((await StateAsync(agent, view => view.Approvals.Count != 0, cancel)).Approvals);
                await agent.DecideAsync(approval.Id, false, cancel);
                AgentView denied = await StateAsync(agent, view => !view.Running && view.Entries.Any(entry => entry.Text == "Decision decline"), cancel);
                Assert.Empty(denied.Approvals);
                await Assert.ThrowsAsync<IOException>(() => agent.DecideAsync(approval.Id, true, cancel));
                await agent.SendAsync("interrupt me", cancel);
                Stopwatch interrupt = Stopwatch.StartNew();
                await agent.InterruptAsync(cancel);
                Assert.Equal("Interrupted", (await StateAsync(agent, view => view.State == "Interrupted", cancel)).State);
                double interruptSeconds = interrupt.Elapsed.TotalSeconds;
                await agent.SendAsync("exercise transcript limits", cancel);
                AgentView bounded = await StateAsync(agent, view => view.State == "Ready for review", cancel);
                Assert.InRange(bounded.Entries.Count, 390, 400);
                Assert.InRange(Assert.Single(bounded.Entries, entry => entry.Kind == "Command output").Text.Length, 30_000, 32_768);
                Assert.Contains(bounded.Entries, entry => entry.Kind == "Codex" && entry.Text == "Fixture output complete");
                if (Environment.GetEnvironmentVariable(AgentNativeWorktreeTests.TimingFolder) is { Length: > 0 } timings)
                {
                    Directory.CreateDirectory(timings);
                    await File.WriteAllTextAsync(Path.Combine(timings, "codex-fixture-limits.json"),
                        JsonSerializer.Serialize(new { interruptSeconds, retainedEntries = bounded.Entries.Count,
                            retainedCommandCharacters = bounded.Entries.Single(entry => entry.Kind == "Command output").Text.Length }), cancel);
                }
            }
            await using (IAgentSession resumed = await provider.ConnectAsync(new(folder, executable, null, AgentPermission.WorkspaceWrite, thread), cancel))
            {
                Assert.Equal(thread, resumed.View().Thread);
                Assert.Contains(resumed.View().Entries, entry => entry.Text == "Resumed conversation");
            }
            Assert.Equal("Describe the selected change", await provider.GenerateCommitMessageAsync(executable, null, "Only this fixture diff", cancel));
            Assert.Equal("A random subject", CommitMessages.ValidateRandom(Encoding.UTF8.GetBytes("A random subject\n")));
            Assert.Throws<IOException>(() => CommitMessages.ValidateRandom([0, 0]));
        }
        finally
        {
            WorkspaceTrust.TakeBack(folder);
        }
    }

    [Fact]
    public async Task Claude_ships_only_prompt_context_and_preserves_provider_sessions()
    {
        string executable = FixtureExecutable(scratch, claude: true);
        string workspace = Directory.CreateDirectory(Path.Combine(scratch, "worktree")).FullName;
        using IDisposable ask = WorkspaceTrust.Ask(workspace);
        WorkspaceTrust.Trust(workspace);
        CancellationToken cancel = TestContext.Current.CancellationToken;
        ClaudeProvider provider = new();
        AgentLaunch launch = new(workspace, executable, "sonnet", AgentPermission.ReadOnly, SessionDirectory: Path.Combine(scratch, "claude"));
        try
        {
            Assert.True((await provider.DiscoverAsync(executable, cancel)).CanConnect);
            await Assert.ThrowsAsync<IOException>(() => provider.ConnectAsync(launch with { Permission = AgentPermission.WorkspaceWrite }, cancel));
            string thread;
            await using (IAgentSession agent = await provider.ConnectAsync(launch, cancel))
            {
                await agent.SendAsync("review the attached code", cancel, new("sonnet", "high"));
                AgentView reply = await StateAsync(agent, view => !view.Running && view.State == "Ready for review", cancel);
                Assert.Contains(reply.Entries, entry => entry.Kind == "Claude Code" && entry.Text == "sonnet/high: review the attached code");
                thread = Assert.IsType<string>(reply.Thread);
                await agent.SendAsync("interrupt Claude", cancel);
                await agent.InterruptAsync(cancel);
                Assert.Equal("Interrupted", (await StateAsync(agent, view => !view.Running, cancel)).State);
            }
            await using IAgentSession resumed = await provider.ConnectAsync(launch with { Thread = thread }, cancel);
            await resumed.SendAsync("second turn", cancel, new("opus", "low"));
            AgentView second = await StateAsync(resumed, view => !view.Running && view.State == "Ready for review", cancel);
            Assert.Equal(thread, second.Thread);
            Assert.Contains(second.Entries, entry => entry.Text == "opus/low: second turn");
            ICommitMessageGenerator generator = provider;
            Assert.Equal("Describe the selected change with haiku",
                await generator.GenerateCommitMessageAsync(executable, "haiku", "Review the supplied diff", cancel));
            await Assert.ThrowsAsync<IOException>(() => generator.GenerateCommitMessageAsync(executable, "haiku", "fixture invalid result", cancel));
            Assert.Empty(Directory.EnumerateFileSystemEntries(workspace));
        }
        finally
        {
            WorkspaceTrust.TakeBack(workspace);
        }
    }

    [Fact]
    public async Task Opt_in_real_Codex_streams_two_sessions_and_resumes_a_verified_thread()
    {
        string? executable = Environment.GetEnvironmentVariable(RealCodex);
        Assert.SkipWhen(executable is null || !File.Exists(executable), $"Set {RealCodex} to an authenticated installed Codex executable to run live synthetic prompts.");
        string first = Directory.CreateDirectory(Path.Combine(scratch, "first")).FullName;
        string second = Directory.CreateDirectory(Path.Combine(scratch, "second")).FullName;
        using IDisposable ask = WorkspaceTrust.Ask(scratch);
        WorkspaceTrust.Trust(scratch);
        CancellationToken cancel = TestContext.Current.CancellationToken;
        try
        {
            CodexProvider provider = new();
            AgentAvailability discovery = await provider.DiscoverAsync(executable, cancel);
            Assert.True(discovery.CanConnect, discovery.Problem);
            string thread;
            await using (IAgentSession left = await provider.ConnectAsync(new(first, executable, null, AgentPermission.ReadOnly), cancel))
            await using (IAgentSession right = await provider.ConnectAsync(new(second, executable, null, AgentPermission.ReadOnly), cancel))
            {
                thread = Assert.IsType<string>(left.View().Thread);
                Assert.NotEqual(thread, right.View().Thread);
                await Task.WhenAll(left.SendAsync("Reply with only PITSTOP-ALPHA. Use no tools.", cancel), right.SendAsync("Reply with only PITSTOP-BETA. Use no tools.", cancel));
                AgentView[] turns = await Task.WhenAll(StateAsync(left, view => !view.Running && view.State is "Ready for review" or "Turn failed", cancel),
                    StateAsync(right, view => !view.Running && view.State is "Ready for review" or "Turn failed", cancel));
                Assert.Contains(turns[0].Entries, entry => entry.Kind == "Codex" && entry.Text.Contains("PITSTOP-ALPHA", StringComparison.Ordinal));
                Assert.Contains(turns[1].Entries, entry => entry.Kind == "Codex" && entry.Text.Contains("PITSTOP-BETA", StringComparison.Ordinal));
            }
            await using IAgentSession resumed = await provider.ConnectAsync(new(first, executable, null, AgentPermission.ReadOnly, thread), cancel);
            Assert.Equal(thread, resumed.View().Thread);
            Assert.Contains(resumed.View().Entries, entry => entry.Kind == "Codex" && entry.Text.Contains("PITSTOP-ALPHA", StringComparison.Ordinal));
            string message = await provider.GenerateCommitMessageAsync(executable, null,
                "Write a short Git commit subject for this synthetic selected diff only: -return 0; +return 1;", cancel);
            Assert.InRange(message.Length, 3, 250);
        }
        finally
        {
            WorkspaceTrust.TakeBack(scratch);
        }
    }

    [Fact]
    public async Task Random_message_uses_a_context_free_get_and_rejects_unexpected_responses()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        using HttpClient client = new(new RandomResponse(HttpStatusCode.OK, "text/plain", "  A fixture subject\n"));
        Assert.Equal("A fixture subject", await CommitMessages.RandomAsync(client, cancel));
        using HttpClient denied = new(new RandomResponse(HttpStatusCode.ServiceUnavailable, "text/plain", "Unavailable"));
        await Assert.ThrowsAsync<IOException>(() => CommitMessages.RandomAsync(denied, cancel));
        using HttpClient html = new(new RandomResponse(HttpStatusCode.OK, "text/html", "<html>unexpected</html>"));
        await Assert.ThrowsAsync<IOException>(() => CommitMessages.RandomAsync(html, cancel));
        using HttpClient large = new(new RandomResponse(HttpStatusCode.OK, "text/plain", new string('x', 5000)));
        await Assert.ThrowsAsync<IOException>(() => CommitMessages.RandomAsync(large, cancel));
    }

    private sealed class RandomResponse(HttpStatusCode status, string type, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(new Uri("https://whatthecommit.com/index.txt"), request.RequestUri);
            Assert.Null(request.Content);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, type) });
        }
    }

    internal static string FixtureExecutable(string directory, bool signedIn = true, bool claude = false)
    {
        string? python = Programs.Command("python");
        Assert.SkipWhen(python is null, "The local protocol fixture requires Python.");
        string fixture = Path.Combine(Debuggees.Root, "tests", "fixtures", "agent-workspace", "codex-app-server.py");
        string name = claude ? "fixture-claude" : signedIn ? "fixture-codex" : "fixture-codex-signed-out";
        string argument = claude ? " --fixture-claude" : signedIn ? "" : " --fixture-signed-out";
        string executable = Path.Combine(directory, OperatingSystem.IsWindows() ? name + ".cmd" : name);
        string body = OperatingSystem.IsWindows() ? $"@echo off\r\n\"{python}\" -u \"{fixture}\"{argument} %*\r\n"
            : $"#!/bin/sh\nexec \"{python}\" -u \"{fixture}\"{argument} \"$@\"\n";
        File.WriteAllText(executable, body);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return executable;
    }

    private static async Task<AgentView> StateAsync(IAgentSession agent, Func<AgentView, bool> condition, CancellationToken cancel)
    {
        TaskCompletionSource<AgentView> available = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.Changed += Changed;
        try
        {
            Changed(null, EventArgs.Empty);
            return await available.Task.WaitAsync(TimeSpan.FromSeconds(110), cancel);
        }
        finally
        {
            agent.Changed -= Changed;
        }

        void Changed(object? sender, EventArgs args)
        {
            AgentView state = agent.View();
            if (condition(state))
            {
                available.TrySetResult(state);
            }
        }
    }
}
