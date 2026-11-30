using System.Security.Cryptography;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Pitstop.App;
using Pitstop.App.Agents;
using Pitstop.App.Settings;
using Pitstop.App.ToolWindows;
using Pitstop.Core;
using Pitstop.Text;
using Pitstop.Vcs;

namespace Pitstop.Tests;

public sealed class AgentWorktreeTests : IDisposable
{
    private readonly string scratch = PathNames.Canonical(TestFolders.Create("agent-worktrees-"));

    public void Dispose() => TestFolders.Delete(scratch);

    [Fact]
    public async Task Discovers_external_worktrees_and_keeps_the_primary_index_and_branch_intact()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string primary = Directory.CreateDirectory(Path.Combine(scratch, "primary")).FullName;
        string linked = Path.Combine(scratch, "linked space");
        string manual = Path.Combine(scratch, "manually created");
        string path = Path.Combine(primary, "main.cpp");
        await File.WriteAllTextAsync(path, "int main() { return 0; }\n", TestContext.Current.CancellationToken);
        await TestGit.InitAsync(primary);
        using IDisposable ask = WorkspaceTrust.Ask(scratch);
        WorkspaceTrust.Trust(scratch);
        try
        {
            Git git = Assert.IsType<Git>((await Git.OpenAsync(primary)).Tree);
            string original = (await TestGit.RunAsync(primary, "rev-parse", "HEAD")).Trim();
            File.WriteAllText(path, "int main() { return 1; }\n");
            await TestGit.RunAsync(primary, "add", "main.cpp");
            File.WriteAllText(path, "int main() { return 2; }\n");
            string staged = (await TestGit.RunAsync(primary, "rev-parse", ":main.cpp")).Trim();
            File.WriteAllText(Path.Combine(primary, ".env"), "LOCAL_ONLY=not copied\n");

            GitWorktree tree = await git.AddWorktreeAsync(linked, "HEAD", "agent/review", false, cancel);
            Assert.Equal(original, tree.Head);
            Assert.Equal("agent/review", tree.Branch);
            Assert.Equal("int main() { return 0; }", File.ReadAllText(Path.Combine(linked, "main.cpp")).TrimEnd());
            Assert.False(File.Exists(Path.Combine(linked, ".env")));
            await TestGit.RunAsync(primary, "worktree", "add", "--detach", manual, original);
            Git other = Assert.IsType<Git>((await Git.OpenAsync(linked)).Tree);
            GitWorktreeSet set = await other.WorktreesAsync(cancel);
            Assert.Equal(3, set.Worktrees.Count);
            Assert.True(PathNames.Same(Path.Combine(primary, ".git"), set.CommonDirectory));
            Assert.Contains(set.Worktrees, item => item.Detached && PathNames.Same(item.Path, manual));
            Assert.Single(set.Worktrees, item => item.IsPrimary && PathNames.Same(item.Path, primary));
            await Assert.ThrowsAsync<IOException>(() => git.AddWorktreeAsync(Path.Combine(scratch, "existing branch"), "agent/review", null, true, cancel));
            await Assert.ThrowsAsync<IOException>(() => git.AddWorktreeAsync(Path.Combine(primary, "nested"), "HEAD", "agent/nested", false, cancel));
            await git.SetWorktreeLockAsync(linked, true, "review in progress", cancel);
            Assert.Equal("review in progress", (await git.WorktreesAsync(cancel)).Worktrees.Single(item => PathNames.Same(item.Path, linked)).LockReason);
            await Assert.ThrowsAsync<IOException>(() => git.RemoveWorktreeAsync(linked, _ => Task.FromResult<string?>(null), cancel));
            await git.SetWorktreeLockAsync(linked, false, null, cancel);
            string untracked = Path.Combine(linked, "do not remove.txt");
            File.WriteAllText(untracked, "local data");
            await Assert.ThrowsAsync<IOException>(() => git.RemoveWorktreeAsync(linked, _ => Task.FromResult<string?>(null), cancel));
            Assert.Equal("local data", File.ReadAllText(untracked));
            File.Delete(untracked);
            string linkedSource = Path.Combine(linked, "main.cpp");
            File.AppendAllText(linkedSource, "// Committed in the linked checkout.\n");
            await TestGit.RunAsync(linked, "-c", "commit.gpgsign=false", "commit", "-qam", "Reviewed change");
            FileChange committed = Assert.Single(await other.CommittedWorktreeChangesAsync(original, cancel));
            Assert.True(PathNames.Same(linkedSource, committed.Path));
            Assert.Empty((await other.StatusAsync()).Changes);
            await Assert.ThrowsAsync<IOException>(() => git.RemoveWorktreeAsync(linked, _ => Task.FromResult<string?>("The workspace is open."), cancel));
            await git.RemoveWorktreeAsync(linked, _ => Task.FromResult<string?>(null), cancel);
            Assert.False(Directory.Exists(linked));
            Assert.Contains("agent/review", await TestGit.RunAsync(primary, "branch", "--list"), StringComparison.Ordinal);
            string moved = Path.Combine(scratch, "moved manually");
            Directory.Move(manual, moved);
            Assert.Contains((await git.WorktreesAsync(cancel)).Worktrees, item => PathNames.Same(item.Path, manual) && !item.Exists);
            await git.RepairWorktreeAsync(moved, cancel);
            Assert.Contains((await git.WorktreesAsync(cancel)).Worktrees, item => PathNames.Same(item.Path, moved) && item.Exists);
            Assert.Equal("main", (await TestGit.RunAsync(primary, "branch", "--show-current")).Trim());
            Assert.Equal(staged, (await TestGit.RunAsync(primary, "rev-parse", ":main.cpp")).Trim());
            Assert.Equal("int main() { return 2; }", File.ReadAllText(path).TrimEnd());
        }
        finally
        {
            WorkspaceTrust.TakeBack(scratch);
        }
    }

    [Fact]
    public async Task Commit_context_projects_index_and_partial_selection_and_excludes_sensitive_files()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string folder = Directory.CreateDirectory(Path.Combine(scratch, "projection")).FullName;
        string file = Path.Combine(folder, "main.cpp");
        const string before = "int first = 0;\nint middle = 0;\nint last = 0;\n";
        const string indexVersion = "int first = 31;\nint middle = 0;\nint last = 0;\n";
        const string disk = "int first = 41;\nint middle = 0;\nint last = 42;\n";
        File.WriteAllText(file, before);
        await TestGit.InitAsync(folder);
        using IDisposable ask = WorkspaceTrust.Ask(folder);
        WorkspaceTrust.Trust(folder);
        try
        {
            File.WriteAllText(file, indexVersion);
            await TestGit.RunAsync(folder, "add", "main.cpp");
            File.WriteAllText(file, disk);
            string secret = Path.Combine(folder, ".env");
            File.WriteAllText(secret, "LOCAL_SECRET=offlimits\n");
            Git git = Assert.IsType<Git>((await Git.OpenAsync(folder)).Tree);
            byte[] originalIndex = SHA256.HashData(File.ReadAllBytes(Path.Combine(git.GitDir, "index")));
            string head = (await TestGit.RunAsync(folder, "rev-parse", "HEAD")).Trim();
            FileDiff diff = FileDiff.Compare(before, TextSnapshot.From(disk));
            PartialCommit partial = new(diff, [diff.Hunks[0]]);
            Dictionary<string, PartialCommit> chosen = new() { [file] = partial };
            FileChange modified = new(file, ChangeKind.Modified);
            CommitProjection projection = await git.ProjectCommitAsync([modified, new(secret, ChangeKind.Unversioned)], false, chosen,
                path => CommitMessages.Excludes(path, new()), 20_000, cancel);
            Assert.Equal(1, projection.Excluded);
            Assert.Contains("int first = 41", projection.Context, StringComparison.Ordinal);
            Assert.DoesNotContain("42", projection.Context, StringComparison.Ordinal);
            Assert.DoesNotContain("offlimits", projection.Context, StringComparison.Ordinal);
            Assert.DoesNotContain(".env", projection.Context, StringComparison.Ordinal);
            CommitProjection stored = await git.ProjectCommitAsync([modified], true, new Dictionary<string, PartialCommit>(), _ => false, 20_000, cancel);
            Assert.Contains("int first = 31", stored.Context, StringComparison.Ordinal);
            Assert.DoesNotContain("41", stored.Context, StringComparison.Ordinal);
            Assert.Equal(head, projection.Head);
            Assert.Equal(originalIndex, SHA256.HashData(File.ReadAllBytes(Path.Combine(git.GitDir, "index"))));
            Assert.Equal(disk, File.ReadAllText(file));
            File.AppendAllText(file, "// changed after review\n");
            await Assert.ThrowsAsync<IOException>(() => git.ProjectCommitAsync([modified], false, chosen, _ => false, 20_000, cancel));
            File.AppendAllText(file, string.Concat(Enumerable.Repeat("// This source change is longer than the message budget.\n", 320)));
            CommitProjection bounded = await git.ProjectCommitAsync([modified], false, new Dictionary<string, PartialCommit>(), _ => false, 1000, cancel);
            Assert.True(bounded.Truncated);
            Assert.Equal(1000, bounded.Context.Length);
            Assert.Equal(originalIndex, SHA256.HashData(File.ReadAllBytes(Path.Combine(git.GitDir, "index"))));
        }
        finally
        {
            WorkspaceTrust.TakeBack(folder);
        }
    }

    [AvaloniaFact]
    public void Creates_and_archives_a_task_in_a_real_worktree_from_the_desktop()
    {
        string root = Directory.CreateDirectory(Path.Combine(scratch, "desktop")).FullName;
        string state = Directory.CreateDirectory(Path.Combine(scratch, "state")).FullName;
        File.WriteAllText(Path.Combine(root, "main.cpp"), "int main() { return 0; }\n");
        TestGit.Init(root);
        using IDisposable ask = WorkspaceTrust.Ask(scratch);
        WorkspaceTrust.Trust(root);
        MainWindow window = new() { StateFolder = state, Width = 1550, Height = 880, StartsLanguageServer = false };
        window.Show();
        try
        {
            Ui.Await(window.OpenFolder(root), "open the worktree manager fixture");
            Ui.WaitFor(() => window.Vcs.Repository is not null, "the Git repository");
            Assert.True(window.Perform(AppActions.GitWorktrees));
            Window manager = Assert.Single(window.OwnedWindows, dialog => dialog.Title == "Git Worktrees");
            Ui.WaitFor(() => manager.GetVisualDescendants().OfType<ListBox>().Any(list => list.Items.Count == 1), "its primary worktree");
            ModuleSemanticIntegrationTests.Capture(manager, "agent-worktrees");
            manager.Close();
            window.ShowToolWindow(ToolWindowIds.AgentWorkspace);
            Ui.WaitFor(() => window.GetVisualDescendants().OfType<ListBox>().Any(list => list.Name == "AgentTasks"), "the docked Agent Workspace");
            Ui.ClickButton(window, "New Task…");
            Window creation = Assert.Single(window.OwnedWindows, dialog => dialog.Title == "New Agent Task");
            Assert.Single(creation.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "AgentTaskTitle").Text = "Review native source";
            Assert.Single(creation.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "AgentTaskInstructions").Text = "Inspect the fixture.";
            ModuleSemanticIntegrationTests.Capture(creation, "agent-new-task");
            ComboBox environment = Assert.Single(creation.GetVisualDescendants().OfType<ComboBox>(), box => box.Name == "AgentTaskEnvironment");
            environment.SelectedIndex = 2;
            ModuleSemanticIntegrationTests.Capture(creation, "agent-select-worktree");
            environment.SelectedIndex = 1;
            Ui.ClickButton(creation, "Create Task");
            ListBox tasks = Assert.Single(window.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "AgentTasks");
            Ui.WaitFor(() => tasks.SelectedItem is AgentTask, "the created task");
            AgentTask task = Assert.IsType<AgentTask>(tasks.SelectedItem);
            Assert.Equal("Review native source", task.Title);
            Assert.True(File.Exists(Path.Combine(task.Workspace, ".git")));
            Assert.StartsWith("agent/", task.Branch);
            Assert.False(WorkspaceTrust.Trusts(task.Workspace));
            Assert.Equal("Inspect the fixture.", Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "AgentPrompt").Text);
            ModuleSemanticIntegrationTests.Capture(window, "agent-workspace");
            Ui.ClickButton(window, "Archive");
            Assert.True(Assert.IsType<AgentTask>(tasks.SelectedItem).Archived);
            Assert.True(Directory.Exists(task.Workspace));
            Assert.Contains(task.Id.ToString(), File.ReadAllText(Path.Combine(state, "agent-tasks.json")), StringComparison.OrdinalIgnoreCase);
            ModuleSemanticIntegrationTests.Capture(window, "agent-archived");
            SettingsDialog settings = window.ShowSettings();
            settings.Page = SettingsDialog.AiAgentsPage;
            ModuleSemanticIntegrationTests.Capture(settings, "agent-settings");
            TextBox executable = Assert.Single(settings.GetVisualDescendants().OfType<TextBox>(), box => box.PlaceholderText == "Find on PATH");
            if (Environment.GetEnvironmentVariable(AgentProtocolTests.RealCodex) is { } installed && File.Exists(installed))
            {
                executable.Text = installed;
                Ui.ClickButton(settings, "Check Codex");
                Ui.WaitFor(() => settings.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains("ChatGPT account connected", StringComparison.Ordinal) == true),
                    "the discovered live Codex installation", TimeSpan.FromSeconds(25));
                ModuleSemanticIntegrationTests.Capture(settings, "agent-codex-discovery-live");
            }
            if (Programs.Command("python") is not null)
            {
                executable.Text = AgentProtocolTests.FixtureExecutable(scratch, signedIn: false);
                Ui.ClickButton(settings, "Check Codex");
                Ui.WaitFor(() => settings.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains("Authentication required", StringComparison.Ordinal) == true),
                    "the signed-out protocol fixture status", TimeSpan.FromSeconds(25));
                ModuleSemanticIntegrationTests.Capture(settings, "agent-fixture-authentication-required");
            }
            settings.Page = SettingsDialog.CommitMessagesPage;
            ModuleSemanticIntegrationTests.Capture(settings, "commit-message-settings");
            settings.Close();
            window.ShowToolWindow(ToolWindowIds.Commit);
            ModuleSemanticIntegrationTests.Capture(window, "commit-message-actions");
            if (Environment.GetEnvironmentVariable("PITSTOP_VERIFY_WHATTHECOMMIT") == "1")
            {
                CommitView commit = Assert.IsType<CommitView>(window.DockHost[ToolWindowIds.Commit].Content);
                commit.Message = "Previous editable message";
                Ui.ClickButton(window, "Random");
                Ui.WaitFor(() => commit.Message != "Previous editable message", "a message from the real plain-text service", TimeSpan.FromSeconds(18));
                ModuleSemanticIntegrationTests.Capture(window, "commit-message-random-live");
                Ui.ClickButton(window, "Restore Previous");
                Assert.Equal("Previous editable message", commit.Message);
            }
            WorkspaceTrust.Trust(task.Workspace);
            try
            {
                Ui.Await(window.Vcs.Repository!.RemoveWorktreeAsync(task.Workspace, _ => Task.FromResult<string?>(null),
                    TestContext.Current.CancellationToken), "remove the task fixture's clean linked worktree");
                Ui.ClickButton(window, "Restore Task");
                Ui.WaitFor(() => window.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains("Worktree unavailable", StringComparison.Ordinal) == true),
                    "the unavailable archived worktree");
                ModuleSemanticIntegrationTests.Capture(window, "agent-worktree-missing");
            }
            finally
            {
                WorkspaceTrust.TakeBack(task.Workspace);
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(root);
        }
    }

    [AvaloniaFact]
    public void Reviews_a_real_Git_change_and_supervises_a_fixture_session_in_the_desktop()
    {
        string executable = AgentProtocolTests.FixtureExecutable(scratch);
        string root = Directory.CreateDirectory(Path.Combine(scratch, "review")).FullName;
        string state = Directory.CreateDirectory(Path.Combine(scratch, "state")).FullName;
        string file = Path.Combine(root, "main.cpp");
        File.WriteAllText(file, "int main() {\n    return 0;\n}\n");
        TestGit.Init(root);
        using IDisposable ask = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        MainWindow window = new() { StateFolder = state, Width = 1550, Height = 880, StartsLanguageServer = false };
        window.Show();
        try
        {
            Ui.Await(window.OpenFolder(root), "open the review fixture");
            Ui.WaitFor(() => window.Vcs.Repository is not null, "Git for the review fixture");
            Assert.Null(window.OpenFile(file));
            Git git = window.Vcs.Repository!;
            string common = Ui.Await(git.WorktreesAsync(TestContext.Current.CancellationToken), "read the fixture's worktrees").CommonDirectory;
            string head = TestGit.Run(root, "rev-parse", "HEAD").Trim();
            File.WriteAllText(file, "int main() {\n    return 1;\n}\n");
            DateTimeOffset now = DateTimeOffset.UtcNow;
            AgentTask task = new(Guid.NewGuid(), "Review a return value", common, root, "main", head, "codex", "protocol-fixture", AgentPermission.WorkspaceWrite, false, now, now);
            AgentTasks store = AgentTasks.At(state);
            store.Add(task);
            window.ApplySettings(window.Settings with { Agents = window.Settings.Agents with { CodexExecutable = executable } });
            window.ShowToolWindow(ToolWindowIds.AgentWorkspace);
            Ui.WaitFor(() => window.GetVisualDescendants().OfType<ListBox>().Any(list => list.SelectedItem is AgentTask row && row.Id == task.Id), "select the review task");
            TextBox draft = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), control => control.Name == "AgentPrompt");
            draft.Text = "hold for approval";
            Ui.ClickButton(window, "Send");
            Ui.WaitFor(() => window.GetVisualDescendants().OfType<Button>().Any(button => button.Content is "Deny" && button.IsEnabled), "the fixture command approval");
            ModuleSemanticIntegrationTests.Capture(window, "agent-fixture-approval");
            Ui.ClickButton(window, "Deny");
            Ui.WaitFor(() => store.Session(task.Id)?.View().State == "Ready for review", "the fixture to receive the decline");
            draft.Text = "report a short plan";
            Ui.ClickButton(window, "Send");
            Ui.WaitFor(() => window.GetVisualDescendants().OfType<ListBox>().Any(list => list.Name == "AgentConversation"
                && list.Items.OfType<AgentEntry>().Any(item => item.Kind == "Plan")), "the rendered fixture plan");
            ModuleSemanticIntegrationTests.Capture(window, "agent-fixture-plan");
            draft.Text = "interrupt me";
            Ui.Click(Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.Content is "Send"), settle: false);
            Ui.PumpUntil(() => store.Session(task.Id)?.View().Entries.Any(item => item.Text == "Fixture response is still streaming") == true,
                "the raw streaming delta from the fixture");
            Stopwatch rendering = Stopwatch.StartNew();
            Ui.WaitFor(() => window.GetVisualDescendants().OfType<ListBox>().Any(list => list.Name == "AgentConversation"
                && list.Items.OfType<AgentEntry>().Any(item => item.Text == "Fixture response is still streaming")), "the rendered streaming delta");
            if (Environment.GetEnvironmentVariable(AgentNativeWorktreeTests.TimingFolder) is { Length: > 0 } timings)
            {
                Directory.CreateDirectory(timings);
                File.WriteAllText(Path.Combine(timings, "codex-fixture-render.json"),
                    JsonSerializer.Serialize(new { secondsFromModelDeltaToView = rendering.Elapsed.TotalSeconds }));
            }
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(), button => button.Content is "Interrupt" && button.IsEnabled);
            ModuleSemanticIntegrationTests.Capture(window, "agent-fixture-streaming");
            Ui.ClickButton(window, "Interrupt");
            Ui.WaitFor(() => store.Session(task.Id)?.View().State == "Interrupted", "the fixture to stop its turn");
            ModuleSemanticIntegrationTests.Capture(window, "agent-fixture-interrupted");
            Ui.ClickButton(window, "Review Changes…");
            Window review = Assert.Single(window.OwnedWindows, child => child.Title == "Review Agent Changes");
            ListBox files = Assert.Single(review.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "AgentReviewFiles");
            Ui.WaitFor(() => files.Items.Count == 1, "the real Git change in task review");
            files.SelectedIndex = 0;
            ModuleSemanticIntegrationTests.Capture(review, "agent-review");
            Ui.ClickButton(review, "Comment on Line…");
            Window comment = Assert.Single(review.OwnedWindows, child => child.Title == "New Review Comment");
            Assert.Single(comment.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "ReviewEndLine").Text = "2";
            Assert.Single(comment.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "ReviewComment").Text = "Explain why this program now returns 1.";
            ModuleSemanticIntegrationTests.Capture(comment, "agent-review-range-comment");
            Ui.ClickButton(comment, "Add Comment");
            ListBox notes = Assert.Single(review.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "AgentReviewComments");
            Ui.WaitFor(() => notes.Items.Count == 1, "the recorded range comment");
            Assert.Equal(2, Assert.Single(store.Get(task.Id)!.Comments).EndLine);
            notes.SelectedIndex = 0;
            ModuleSemanticIntegrationTests.Capture(review, "agent-review-comment");
            Ui.ClickButton(review, "Use Comment as Feedback");
            Assert.Contains("main.cpp:1–2", draft.Text, StringComparison.Ordinal);
            Assert.Contains("Explain why", draft.Text, StringComparison.Ordinal);
            window.ShowToolWindow(ToolWindowIds.Commit);
            CommitView commit = Assert.IsType<CommitView>(window.DockHost[ToolWindowIds.Commit].Content);
            Ui.WaitFor(() => commit.Rows.OfType<CommitRow>().Any(row => row.Change.Path == file), "the commit selection from Git");
            Assert.Single(commit.Rows.OfType<CommitRow>(), row => row.Change.Path == file).IsChosen = true;
            commit.Message = "Previous draft";
            Window preview = OpenGenerationPreview();
            TextBox context = Assert.Single(preview.GetVisualDescendants().OfType<TextBox>());
            Assert.Contains("+    return 1;", context.Text, StringComparison.Ordinal);
            ModuleSemanticIntegrationTests.Capture(preview, "commit-message-send-preview");
            Ui.ClickButton(preview, "Send Context");
            Ui.WaitFor(() => commit.Message == "Describe the selected change", "the generated message in the editable field");
            ModuleSemanticIntegrationTests.Capture(window, "commit-message-generated-fixture");
            Ui.ClickButton(window, "Restore Previous");
            Assert.Equal("Previous draft", commit.Message);

            window.ApplySettings(window.Settings with { CommitMessages = window.Settings.CommitMessages with { Instructions = "fixture defer result" } });
            preview = OpenGenerationPreview();
            SendWithoutWaiting(preview);
            Ui.PumpUntil(() => HasStatus("Waiting for Codex…"), "the pending fixture generation", TimeSpan.FromSeconds(15));
            commit.Message = "User edits during generation";
            Ui.WaitFor(() => HasStatus("selection or message changed"), "rejection of the stale generation", TimeSpan.FromSeconds(20));
            Assert.Equal("User edits during generation", commit.Message);
            ModuleSemanticIntegrationTests.Capture(window, "commit-message-stale-fixture");

            preview = OpenGenerationPreview();
            SendWithoutWaiting(preview);
            Ui.PumpUntil(() => HasStatus("Waiting for Codex…"), "generation to be cancelable", TimeSpan.FromSeconds(15));
            Ui.ClickButton(window, "Cancel");
            Assert.Equal("User edits during generation", commit.Message);
            Assert.True(HasStatus("Generation canceled."));
            ModuleSemanticIntegrationTests.Capture(window, "commit-message-canceled-fixture");

            window.ApplySettings(window.Settings with { CommitMessages = window.Settings.CommitMessages with { Instructions = "fixture invalid result" } });
            preview = OpenGenerationPreview();
            Ui.ClickButton(preview, "Send Context");
            Ui.WaitFor(() => HasStatus("Codex did not return the requested structured commit message."), "a rejected malformed message", TimeSpan.FromSeconds(20));
            Assert.Equal("User edits during generation", commit.Message);
            ModuleSemanticIntegrationTests.Capture(window, "commit-message-failed-fixture");

            Ui.ClickButton(window, "Stop Session");
            window.ApplySettings(window.Settings with { Agents = window.Settings.Agents with { CodexExecutable = Path.Combine(scratch, "absent-provider.exe") } });
            Ui.ClickButton(window, "Resume Session");
            Ui.WaitFor(() => HasStatus("Codex CLI could not be found"), "the unavailable provider state", TimeSpan.FromSeconds(15));
            ModuleSemanticIntegrationTests.Capture(window, "agent-provider-unavailable");

            bool HasStatus(string text) => window.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.Text?.Contains(text, StringComparison.Ordinal) == true);

            static void SendWithoutWaiting(Window preview) =>
                Ui.Click(Assert.Single(preview.GetVisualDescendants().OfType<Button>(), button => button.Content is "Send Context"), settle: false);

            Window OpenGenerationPreview()
            {
                Ui.ClickButton(window, "Generate with AI");
                Ui.WaitFor(() => window.OwnedWindows.Any(child => child.Title == "Generate Commit Message with Codex"), "the exact outgoing commit context");
                return Assert.Single(window.OwnedWindows, child => child.Title == "Generate Commit Message with Codex");
            }
        }
        finally
        {
            AgentTasks store = AgentTasks.At(state);
            Ui.Await(Task.WhenAll(store.For(Path.Combine(root, ".git")).Select(task => store.StopAsync(task.Id, "Test ended"))), "stop the fixture session");
            window.Close();
            WorkspaceTrust.TakeBack(root);
        }
    }
}
