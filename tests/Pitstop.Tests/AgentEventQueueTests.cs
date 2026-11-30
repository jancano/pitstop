using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Pitstop.App;
using Pitstop.App.Agents;
using Pitstop.Core;

namespace Pitstop.Tests;

public sealed class AgentEventQueueTests : IDisposable
{
    private readonly string scratch = PathNames.Canonical(TestFolders.Create("agent-event-queue-"));

    public void Dispose() => TestFolders.Delete(scratch);

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_blocked_dispatcher_keeps_the_agent_event_queue_bounded(int taskCount)
    {
        string executable = AgentProtocolTests.FixtureExecutable(scratch);
        using IDisposable ask = WorkspaceTrust.Ask(scratch);
        WorkspaceTrust.Trust(scratch);
        CancellationToken cancel = TestContext.Current.CancellationToken;
        AgentTasks store = AgentTasks.At(Path.Combine(scratch, "state"));
        List<MainWindow> windows = [];
        List<AgentTask> tasks = [];
        List<IAgentSession> sessions = [];
        try
        {
            for (int index = 0; index < taskCount; index++)
            {
                string workspace = Directory.CreateDirectory(Path.Combine(scratch, $"workspace-{index}")).FullName;
                MainWindow window = new() { StateFolder = Path.Combine(scratch, "state"), StartsLanguageServer = false };
                windows.Add(window);
                window.Show();
                Ui.Await(window.OpenFolder(workspace), "open the event queue fixture");
                DateTimeOffset now = DateTimeOffset.UtcNow;
                AgentTask task = new(Guid.NewGuid(), $"Queue fixture {index}", workspace, workspace, null, null,
                    "codex", "protocol-fixture", AgentPermission.ReadOnly, false, now, now);
                tasks.Add(task);
                store.Add(task);
                window.ShowToolWindow(ToolWindowIds.AgentWorkspace);
                Ui.WaitFor(() => ViewList(window, "AgentTasks")?.SelectedItem is AgentTask row && row.Id == task.Id, "select the event queue task");
                sessions.Add(Ui.Await(store.ConnectAsync(task, window, new() { CodexExecutable = executable }, cancel), "connect the protocol fixture"));
            }
            Ui.WaitFor(() => windows.All(window => ViewList(window, "AgentConversation") is not null), "the connected conversation panels");
            Assert.Equal((0, 0), PendingCallbacks());

            int notifications = 0;
            foreach (IAgentSession session in sessions)
            {
                session.Changed += Count;
            }
            // 595 protocol notifications and two local notifications per turn. With the dispatcher held,
            // queued callbacks can only accumulate until the sample is taken after all notifications.
            int expected = 597 * taskCount;
            Task sends = Task.WhenAll(sessions.Select(session => session.SendAsync("exercise transcript limits", cancel)));
            try
            {
                Assert.True(Waiting.Until(() => sends.IsCompleted && Volatile.Read(ref notifications) >= expected
                    && PendingCallbacks().Renders >= taskCount, TimeSpan.FromSeconds(15)),
                    $"The burst did not reach the blocked dispatcher. Notifications {Volatile.Read(ref notifications)}, pending {PendingCallbacks()}.");
                Assert.True(sends.IsCompletedSuccessfully, sends.Exception?.ToString());
                Assert.Equal(expected, Volatile.Read(ref notifications));
                (int renders, int lifecycle) = PendingCallbacks();
                Assert.Equal(taskCount, renders);
                Assert.InRange(lifecycle, taskCount, 2 * taskCount);
                Assert.All(sessions, session => Assert.Equal("Ready for review", session.View().State));

                Ui.WaitFor(() => PendingCallbacks() == (0, 0) && windows.All(window => ViewList(window, "AgentConversation")?.Items
                    .OfType<AgentEntry>().Any(entry => entry.Text == "Fixture output complete") == true), "drain the queue and show each completed response");
                if (Environment.GetEnvironmentVariable(AgentNativeWorktreeTests.TimingFolder) is { Length: > 0 } timings)
                {
                    Directory.CreateDirectory(timings);
                    File.WriteAllText(Path.Combine(timings, $"agent-event-queue-{taskCount}.json"),
                        JsonSerializer.Serialize(new { taskCount, notifications, peakRenderCallbacks = renders,
                            peakLifecycleCallbacks = lifecycle, peakTotalCallbacks = renders + lifecycle, remainingCallbacks = 0 }));
                }
            }
            finally
            {
                foreach (IAgentSession session in sessions)
                {
                    session.Changed -= Count;
                }
            }

            void Count(object? sender, EventArgs args) => Interlocked.Increment(ref notifications);
        }
        finally
        {
            Ui.Await(Task.WhenAll(tasks.Select(task => store.StopAsync(task.Id, "Test ended"))), "stop the event queue fixtures");
            foreach (MainWindow window in windows)
            {
                window.Close();
            }
            WorkspaceTrust.TakeBack(scratch);
        }
    }

    private static ListBox? ViewList(MainWindow window, string name) =>
        window.GetVisualDescendants().OfType<ListBox>().SingleOrDefault(list => list.Name == name);

    private static (int Renders, int Lifecycle) PendingCallbacks()
    {
        IReadOnlyList<(string What, long Since)> held = BackgroundWork.Held();
        return (held.Count(hold => hold.What.StartsWith("background work begun at AgentWorkspaceView.cs:", StringComparison.Ordinal)),
            held.Count(hold => hold.What.StartsWith("background work begun at AgentTasks.cs:", StringComparison.Ordinal)));
    }
}
