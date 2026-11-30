using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Pitstop.App;
using Pitstop.App.Agents;
using Pitstop.App.Mcp;
using Pitstop.App.Run;
using Pitstop.CMake;
using Pitstop.Core;
using Pitstop.ProjectSystem;
using Pitstop.Tests.Debugging.Helpers;
using Pitstop.Vcs;
using Pitstop.Xmake;

namespace Pitstop.Tests;

public sealed class AgentNativeWorktreeTests : McpRig
{
    [IdentifierHome]
    internal const string TimingFolder = "PITSTOP_TEST_AGENT_TIMINGS";

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Linked_native_projects_build_and_run_independently_and_scope_real_mcp(bool cmake)
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        string? xmake = Environment.GetEnvironmentVariable(XmakeService.ExecutableVariable);
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clang-scan-deps.exe")),
            "Requires Windows x64 and PITSTOP_TEST_LLVM_MINGW pointing to LLVM-MinGW with clang-scan-deps.");
        Assert.SkipWhen(!cmake && (xmake is null || !File.Exists(xmake)), "Set PITSTOP_XMAKE to the reference Xmake executable.");
        if (cmake)
        {
            try
            {
                Ui.Await(new CMakeService().DiscoverAsync(OwnState, Cancel), "discover real CMake and Ninja", AgentLimit);
            }
            catch (CMakeException unavailable)
            {
                Assert.Skip(unavailable.Message);
            }
        }

        string parent = PathNames.Canonical(TestFolders.Create(cmake ? "agent-cmake-" : "agent-xmake-"));
        DeleteAtEnd(parent);
        string primary = Directory.CreateDirectory(Path.Combine(parent, "primary")).FullName;
        string example = Path.Combine(Debuggees.Root, "examples", cmake ? "cmake-modules" : "hello-modules");
        foreach (string file in Directory.EnumerateFiles(example, "*", SearchOption.AllDirectories))
        {
            string destination = Path.Combine(primary, Path.GetRelativePath(example, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        TestGit.Init(primary);
        using IDisposable ask = WorkspaceTrust.Ask(parent);
        WorkspaceTrust.Trust(parent);
        try
        {
            Git git = Assert.IsType<Git>(Ui.Await(Git.OpenAsync(primary), "open the primary repository", AgentLimit).Tree);
            Stopwatch elapsed = Stopwatch.StartNew();
            string first = Ui.Await(git.AddWorktreeAsync(Path.Combine(parent, "alpha"), "HEAD", "agent/alpha", false, Cancel), "create alpha", AgentLimit).Path;
            string second = Ui.Await(git.AddWorktreeAsync(Path.Combine(parent, "beta"), "HEAD", "agent/beta", false, Cancel), "create beta", AgentLimit).Path;
            double worktreeSeconds = elapsed.Elapsed.TotalSeconds;
            Edit(first, "worktree-alpha");
            Edit(second, "worktree-beta");
            string provider = cmake ? "cmake" : "xmake";
            string target = cmake ? "cmake_demo" : "hello-modules";
            string module = cmake ? "demo.arithmetic" : "greetings";
            string[] windows = [first, second];
            elapsed.Restart();
            if (!cmake)
            {
                foreach (string root in windows)
                {
                    ProcessStartInfo configure = ChildProcesses.Command(xmake!,
                        ["f", "-m", "debug", "-p", "mingw", "--toolchain=llvm", $"--mingw={llvm}", $"--sdk={llvm}", "--require=no", "-y"], root);
                    configure.Environment["XMAKE_STATS"] = "false";
                    ChildResult result = Ui.Await(ChildProcesses.RunAsync(configure, limit: AgentLimit, cancel: Cancel), "configure the Xmake worktree", AgentLimit);
                    Assert.True(result.Succeeded, result.Output + result.Error);
                }
            }
            MainWindow alpha = AgentsWindow(first, languageServer: false);
            MainWindow beta = AgentsWindow(second, languageServer: false);
            TaskAgentScope alphaScope = new(Guid.NewGuid(), alpha.Session, first, canExecute: false);
            TaskAgentScope betaScope = new(Guid.NewGuid(), beta.Session, second, canExecute: true);
            using AgentSocket alphaSocket = AgentSocket.Open(alpha, alphaScope);
            using AgentSocket betaSocket = AgentSocket.Open(beta, betaScope);
            McpClient left = Attach(first, alphaSocket, alphaScope);
            McpClient right = Attach(second, betaSocket, betaScope);
            try
            {
                INativeWorkspace leftWorkspace = Prepare(alpha, first);
                INativeWorkspace rightWorkspace = Prepare(beta, second);
                double configurationSeconds = elapsed.Elapsed.TotalSeconds;
                Assert.NotEqual(leftWorkspace.CompilationDatabases!.Authoritative, rightWorkspace.CompilationDatabases!.Authoritative);
                Assert.NotEqual(leftWorkspace.CompilationDatabases.Semantic, rightWorkspace.CompilationDatabases.Semantic);
                Assert.Equal(provider, Unasked(alpha, left, McpTools.NativeProject).GetProperty("provider").GetString());
                Assert.Equal(provider, Unasked(beta, right, McpTools.NativeProject).GetProperty("provider").GetString());
                IList<McpClientTool> readTools = Await(Waiting.Apart(async () => await left.ListToolsAsync(cancellationToken: Cancel)), "read scoped MCP tools");
                IList<McpClientTool> writeTools = Await(Waiting.Apart(async () => await right.ListToolsAsync(cancellationToken: Cancel)), "read execution MCP tools");
                Assert.DoesNotContain(readTools, tool => tool.Name == McpTools.Build);
                Assert.Contains(writeTools, tool => tool.Name == McpTools.Build);
                Assert.DoesNotContain(writeTools, tool => tool.Name == McpTools.Edit);
                CallToolResult refusal = UnaskedResult(alpha, left, McpTools.EditorText, new() { ["path"] = Path.Combine(second, "main.cpp") });
                Assert.Contains("outside the task's worktree", Text(refusal), StringComparison.OrdinalIgnoreCase);
                Assert.Contains("worktree-alpha", Text(UnaskedResult(alpha, left, McpTools.EditorText, new() { ["path"] = "main.cpp" })), StringComparison.Ordinal);
                Assert.Contains("worktree-beta", Text(UnaskedResult(beta, right, McpTools.EditorText, new() { ["path"] = "main.cpp" })), StringComparison.Ordinal);

                elapsed.Restart();
                SelectTarget(alpha, leftWorkspace);
                SelectTarget(beta, rightWorkspace);
                Task<JsonElement> rightBuild = Waiting.Apart(() => Call(right, McpTools.Build));
                Window approval = Question(beta, "authorization for the scoped MCP build");
                Assert.Contains("Allow build?", Texts(approval));
                Task<BuildOutcome> leftBuild = alpha.BuildAsync(Cancel);
                Ui.Click(Assert.Single(approval.GetVisualDescendants().OfType<Button>(), button => button.Content is AgentToolDialog.AllowOnce), settle: false);
                BuildOutcome leftResult = Ui.Await(leftBuild, "the Alpha worktree build", AgentLimit);
                Assert.True(leftResult.Succeeded, string.Join('\n', leftResult.Output));
                JsonElement rightResult = Await(rightBuild, "the Beta worktree build through MCP");
                Assert.True(rightResult.GetProperty("succeeded").GetBoolean(), rightResult.ToString());
                VerifyRun(alpha, "worktree-alpha");
                VerifyRun(beta, "worktree-beta");
                double buildRunSeconds = elapsed.Elapsed.TotalSeconds;
                Assert.NotEqual(leftWorkspace.Targets.Single(item => item.Name == target).Output, rightWorkspace.Targets.Single(item => item.Name == target).Output);
                WaitFor(() => alpha.Session.Modules?.Snapshot?.Named(module).Any() == true && beta.Session.Modules?.Snapshot?.Named(module).Any() == true,
                    "both independent P1689 snapshots", AgentLimit);
                JsonElement moduleResult = Unasked(alpha, left, McpTools.ModuleWorkspace, new() { ["name"] = module });
                Assert.NotEmpty(moduleResult.GetProperty("modules").EnumerateArray());
                JsonElement refactorings = Unasked(alpha, left, "cpp_refactoring_plan", new() { ["catalog"] = true });
                Assert.Contains(refactorings.GetProperty("operations").EnumerateArray(),
                    operation => operation.GetProperty("id").GetString() == "cpp.extract-variable");
                CallToolResult foreignPlan = UnaskedResult(alpha, left, "cpp_refactoring_plan", new()
                {
                    ["file"] = Path.GetRelativePath(first, Path.Combine(second, "main.cpp")),
                });
                Assert.Contains("outside the task's worktree", Text(foreignPlan), StringComparison.Ordinal);
                string alphaOutline = Text(UnaskedResult(alpha, left, McpTools.Outline, new() { ["path"] = "main.cpp" }));
                string betaOutline = Text(UnaskedResult(beta, right, McpTools.Outline, new() { ["path"] = "main.cpp" }));
                Assert.True(alphaOutline.Contains("WorktreeAlpha", StringComparison.Ordinal), alphaOutline);
                Assert.DoesNotContain("WorktreeBeta", alphaOutline, StringComparison.Ordinal);
                Assert.True(betaOutline.Contains("WorktreeBeta", StringComparison.Ordinal), betaOutline);
                Assert.DoesNotContain("WorktreeAlpha", betaOutline, StringComparison.Ordinal);
                ModuleSemanticIntegrationTests.Capture(alpha, $"agent-native-{provider}-alpha");
                ModuleSemanticIntegrationTests.Capture(beta, $"agent-native-{provider}-beta");
                if (cmake && Environment.GetEnvironmentVariable(AgentProtocolTests.RealCodex) is { } codex && File.Exists(codex))
                {
                    VerifyLiveAgent(alpha, beta, first, second, leftWorkspace, codex);
                }
                Assert.DoesNotContain("worktree-", File.ReadAllText(Path.Combine(primary, "main.cpp")), StringComparison.Ordinal);
                WorkspaceTrust.TakeBack(parent);
                CallToolResult revoked = UnaskedResult(alpha, left, McpTools.NativeProject);
                Assert.Contains("trusted workspace is no longer open", Text(revoked), StringComparison.Ordinal);
                if (Environment.GetEnvironmentVariable(TimingFolder) is { Length: > 0 } timings)
                {
                    Directory.CreateDirectory(timings);
                    File.WriteAllText(Path.Combine(timings, $"agent-{provider}.json"),
                        JsonSerializer.Serialize(new { worktreeSeconds, configurationSeconds, buildRunSeconds }));
                }
            }
            finally
            {
                Gone(left);
                Gone(right);
                alpha.Close();
                beta.Close();
            }

            INativeWorkspace Prepare(MainWindow window, string root)
            {
                if (cmake)
                {
                    Assert.True(window.Perform(AppActions.ConfigureCMake));
                    Window dialog = Assert.Single(window.OwnedWindows, child => child.Title == "Configure CMake Project");
                    TextBox Field(string name) => Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(), box => box.Name == name);
                    Field("CMakeBuildDirectory").Text = Path.Combine(root, "agent-build");
                    Field("CMakeCCompiler").Text = Path.Combine(llvm!, "bin", "clang.exe");
                    Field("CMakeCppCompiler").Text = Path.Combine(llvm!, "bin", "clang++.exe");
                    Ui.ClickButton(dialog, "Configure");
                }
                WaitFor(() => window.Session.NativeWorkspace is not null || window.Session.NativeProjectProblem is not null,
                    $"evaluate the {provider} worktree", AgentLimit);
                Assert.Null(window.Session.NativeProjectProblem);
                return Assert.IsAssignableFrom<INativeWorkspace>(window.Session.NativeWorkspace);
            }

            void SelectTarget(MainWindow window, INativeWorkspace workspace)
            {
                Assert.True(PathNames.Within(workspace.Targets.Single(item => item.Name == target).Output!, workspace.Root));
                Assert.True(window.Session.Configurations.Select(window.Configurations.Single(item =>
                    (cmake ? item.CMakeTarget : item.XmakeTarget) == target).Name));
            }

            static void VerifyRun(MainWindow window, string expected)
            {
                Assert.Null(Ui.Await(window.RunAsync(), $"run {expected}", AgentLimit));
                Assert.Equal(0, Ui.Await(window.RunEnd, $"exit {expected}", AgentLimit));
                Assert.Contains(expected, window.BottomPanel.Run.Document.Snapshot.ToString(), StringComparison.Ordinal);
            }

            void VerifyLiveAgent(MainWindow window, MainWindow other, string worktree, string otherWorktree, INativeWorkspace workspace, string executable)
            {
                AgentTasks store = AgentTasks.At(window.StateFolder);
                DateTimeOffset now = DateTimeOffset.UtcNow;
                string common = Ui.Await(git.WorktreesAsync(Cancel), "read the real common Git directory", AgentLimit).CommonDirectory;
                AgentTask task = new(Guid.NewGuid(), "Inspect the CMake module project", common,
                    worktree, "agent/alpha", null, "codex", null, AgentPermission.ReadOnly, true, now, now);
                AgentTask sibling = new(Guid.NewGuid(), "Inspect the second CMake checkout", common,
                    otherWorktree, "agent/beta", null, "codex", null, AgentPermission.ReadOnly, true, now, now);
                window.ApplySettings(window.Settings with { Agents = window.Settings.Agents with { CodexExecutable = executable } });
                store.Add(task);
                window.ShowToolWindow(ToolWindowIds.AgentWorkspace);
                WaitFor(() => AgentWorktreeTests.Chat(window).Selected?.Id == task.Id,
                    "the live Codex task in Agent Workspace");
                Assert.Null(window.OpenFile(Path.Combine(workspace.Root, "main.cpp")));
                window.ShowToolWindow(ToolWindowIds.AgentWorkspace);
                TextBox composer = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "AgentPrompt");
                composer.Text = "Before replying, call the Pitstop MCP tool native_project. Reply with exactly PITSTOP-CMAKE if it reports cmake. Use no other tools.";
                Ui.ClickButton(window, "Send");
                WaitFor(() => store.Session(task.Id)?.View() is { } view && !view.Running
                    && view.State is "Ready for review" or "Turn failed", "Codex's real MCP turn", TimeSpan.FromSeconds(110));
                AgentView completed = store.Session(task.Id)!.View();
                Assert.Contains(completed.Entries, item => item.Kind == "MCP" && item.Text.Contains(McpTools.NativeProject, StringComparison.Ordinal));
                Assert.Contains(completed.Entries, item => item.Kind == "Codex" && item.Text.Contains("PITSTOP-CMAKE", StringComparison.Ordinal));
                ModuleSemanticIntegrationTests.Capture(window, "agent-codex-live-mcp");
                other.ApplySettings(other.Settings with { Agents = other.Settings.Agents with { CodexExecutable = executable } });
                store.Add(sibling);
                other.ShowToolWindow(ToolWindowIds.AgentSessions);
                WaitFor(() => other.GetVisualDescendants().OfType<ListBox>().Any(list => list.Name == "AgentSessionRows" && list.Items.Count == 2),
                    "both worktrees in Agent Sessions");
                ListBox tasks = Assert.Single(other.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "AgentSessionRows");
                Ui.Click(Ui.Row(tasks, Assert.Single(tasks.Items.OfType<AgentTask>(), candidate => candidate.Id == sibling.Id)));
                AgentWorktreeTests.ChooseAction(other, "Session actions", "Connect");
                WaitFor(() => store.Session(sibling.Id)?.View().Thread is not null, "the second real Codex thread");
                Assert.NotEqual(store.Session(task.Id)!.View().Thread, store.Session(sibling.Id)!.View().Thread);
                ModuleSemanticIntegrationTests.Capture(other, "agent-codex-two-active-live");
                AgentWorktreeTests.ChooseAction(other, "Session actions", "Disconnect");
                AgentWorktreeTests.ChooseAction(window, "Session actions", "Disconnect");
                WaitFor(() => !store.Connected(task.Id) && !store.Connected(sibling.Id), "both live Codex processes to stop");
            }
        }
        finally
        {
            WorkspaceTrust.TakeBack(parent);
        }

        McpClient Attach(string root, AgentSocket socket, TaskAgentScope scope) =>
            Await(Waiting.Apart(() => Start([TaskAgentScope.BridgeArgument], root, new()
            {
                [TaskAgentScope.SocketVariable] = socket.Path,
                [TaskAgentScope.KeyVariable] = scope.Key,
            })), "connect the task's dedicated MCP client");

        void Edit(string root, string marker)
        {
            string file = Path.Combine(root, "main.cpp");
            string code = File.ReadAllText(file);
            string modified = cmake ? code.Replace("CMake demo", marker, StringComparison.Ordinal)
                : code.Replace("std::cout <<", $"std::cout << \"{marker} \" <<", StringComparison.Ordinal);
            string type = marker.EndsWith("alpha", StringComparison.Ordinal) ? "WorktreeAlpha" : "WorktreeBeta";
            File.WriteAllText(file, modified + $"\nstruct {type} {{ int marker; }};\n");
        }
    }
}
