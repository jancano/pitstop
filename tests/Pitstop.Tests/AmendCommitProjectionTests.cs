using System.Security.Cryptography;
using Pitstop.App.Agents;
using Pitstop.Core;
using Pitstop.Text;
using Pitstop.Vcs;

namespace Pitstop.Tests;

public sealed class AmendCommitProjectionTests : IDisposable
{
    private readonly string root = PathNames.Canonical(TestFolders.Create("amend-projection-"));

    public void Dispose() => TestFolders.Delete(root);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Projects_the_actual_replacement_commit(bool staged, bool messageOnly)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        using IDisposable ask = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        string edit = Path.Combine(root, "edit.txt");
        string unrelated = Path.Combine(root, "unrelated.txt");
        string reverted = Path.Combine(root, "reverted.txt");
        const string baseText = "parent text\nspacer\nlast\n";
        const string headText = "previous commit text\nspacer\nlast\n";
        const string diskText = "selected edit\nspacer\nunselected hunk\n";
        try
        {
            File.WriteAllText(edit, baseText);
            File.WriteAllText(reverted, "parent version\n");
            File.WriteAllText(unrelated, "unrelated baseline\n");
            File.WriteAllText(Path.Combine(root, ".env"), "SYNTHETIC_SECRET_DO_NOT_SEND\n");
            await TestGit.InitAsync(root);
            string parent = (await TestGit.RunAsync(root, "rev-parse", "HEAD")).Trim();
            File.WriteAllText(edit, headText);
            File.WriteAllText(reverted, "changed by previous commit\n");
            File.WriteAllText(Path.Combine(root, "retained.txt"), "retained content\n");
            await TestGit.RunAsync(root, "mv", ".env", "renamed.txt");
            await TestGit.RunAsync(root, "add", "-A");
            await TestGit.RunAsync(root, "commit", "-qm", "Previous commit");
            string head = (await TestGit.RunAsync(root, "rev-parse", "HEAD")).Trim();
            File.WriteAllText(reverted, "parent version\n");
            File.WriteAllText(edit, "staged edit\nspacer\nlast\n");
            File.WriteAllText(unrelated, "excluded from checked amend\n");
            string[] toStage = staged ? ["reverted.txt", "edit.txt"] : messageOnly ? ["unrelated.txt", "edit.txt"] : ["unrelated.txt"];
            await TestGit.RunAsync(root, ["add", "--", .. toStage]);
            File.WriteAllText(edit, diskText);
            Git git = Assert.IsType<Git>((await Git.OpenAsync(root)).Tree);
            string index = Path.Combine(git.GitDir, "index");
            byte[] originalIndex = SHA256.HashData(File.ReadAllBytes(index));
            FileDiff diff = FileDiff.Compare(headText, TextSnapshot.From(diskText));
            Dictionary<string, PartialCommit> partial = new();
            FileChange[] checkedFiles = [];
            if (!staged && !messageOnly)
            {
                partial[edit] = new(diff, [diff.Hunks[0]]);
                checkedFiles = [new(edit, ChangeKind.Modified), new(reverted, ChangeKind.Modified)];
            }
            CommitProjection projection = await git.ProjectAmendAsync(checkedFiles, staged, partial, Excludes, 20_000, cancel);
            Assert.Equal(head, projection.Head);
            Assert.Equal(originalIndex, SHA256.HashData(File.ReadAllBytes(index)));
            Assert.Equal(diskText, File.ReadAllText(edit));
            Assert.Equal(head, (await TestGit.RunAsync(root, "rev-parse", "HEAD")).Trim());
            Assert.Equal(2, projection.Excluded);
            Assert.DoesNotContain("SYNTHETIC_SECRET", projection.Context, StringComparison.Ordinal);
            Assert.DoesNotContain("renamed.txt", projection.Context, StringComparison.Ordinal);
            Assert.DoesNotContain("unselected hunk", projection.Context, StringComparison.Ordinal);
            Assert.DoesNotContain("excluded from checked amend", projection.Context, StringComparison.Ordinal);
            Assert.Contains("+retained content", projection.Context, StringComparison.Ordinal);
            Assert.Contains("-parent text", projection.Context, StringComparison.Ordinal);
            Assert.Contains(messageOnly ? "+previous commit text" : staged ? "+staged edit" : "+selected edit", projection.Context, StringComparison.Ordinal);
            Assert.Equal(messageOnly, projection.Context.Contains("reverted.txt", StringComparison.Ordinal));

            if (staged)
            {
                File.WriteAllText(edit, "next staged edit\nspacer\nlast\n");
                await TestGit.RunAsync(root, "add", "--", "edit.txt");
                Assert.NotEqual(projection.Digest, (await git.ProjectAmendAsync([], true, partial, Excludes, 20_000, cancel)).Digest);
                File.WriteAllText(edit, "staged edit\nspacer\nlast\n");
                await TestGit.RunAsync(root, "add", "--", "edit.txt");
                File.WriteAllText(edit, diskText);
            }
            GitResult amended = staged ? await git.CommitIndexAsync("Replacement", amend: true)
                : await git.CommitAsync([.. checkedFiles.Select(file => file.Path)], "Replacement", amend: true, partial: partial);
            Assert.True(amended.Succeeded, amended.Message);
            string actual = await TestGit.RunAsync(root, "diff", "--no-renames", "--unified=0", parent, "HEAD", "--",
                "edit.txt", "retained.txt", "reverted.txt", "unrelated.txt");
            string[] actualEdits = [.. actual.Split('\n').Where(IsTextChange).Order(StringComparer.Ordinal)];
            string[] projectedEdits = [.. projection.Context.Split('\n').Where(IsTextChange).Order(StringComparer.Ordinal)];
            Assert.Equal(actualEdits, projectedEdits);

            static bool Excludes(string path) => CommitMessages.Excludes(path, new());
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
        }
    }

    [Fact]
    public async Task Initial_commit_amend_compares_to_the_empty_tree()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        using IDisposable ask = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "first.txt"), "initial source\n");
            await TestGit.InitAsync(root);
            Git git = Assert.IsType<Git>((await Git.OpenAsync(root)).Tree);
            CommitProjection preview = await git.ProjectAmendAsync([], false, new Dictionary<string, PartialCommit>(), _ => false, 1000, cancel);
            Assert.Contains("+initial source", preview.Context, StringComparison.Ordinal);
            Assert.DoesNotContain("-initial source", preview.Context, StringComparison.Ordinal);
            Assert.True((await git.CommitAsync([], "New subject", amend: true)).Succeeded);
            string actual = await TestGit.RunAsync(root, "show", "--format=", "--root", "HEAD");
            Assert.Contains("+initial source", actual, StringComparison.Ordinal);
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
        }
    }

    [Fact]
    public async Task Merge_message_amend_preserves_both_parents_and_describes_the_first_parent_difference()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        using IDisposable ask = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "first.txt"), "common source\n");
            await TestGit.InitAsync(root);
            await TestGit.RunAsync(root, "switch", "-qc", "feature");
            File.WriteAllText(Path.Combine(root, "feature.txt"), "feature result\n");
            await TestGit.RunAsync(root, "add", "feature.txt");
            await TestGit.RunAsync(root, "commit", "-qm", "Feature");
            await TestGit.RunAsync(root, "switch", "-q", "main");
            File.WriteAllText(Path.Combine(root, "main.txt"), "main-only result\n");
            await TestGit.RunAsync(root, "add", "main.txt");
            await TestGit.RunAsync(root, "commit", "-qm", "Main");
            await TestGit.RunAsync(root, "merge", "--no-ff", "-qm", "Merge feature", "feature");
            string parents = await TestGit.RunAsync(root, "show", "-s", "--format=%P", "HEAD");
            Git git = Assert.IsType<Git>((await Git.OpenAsync(root)).Tree);
            CommitProjection context = await git.ProjectAmendAsync([], false, new Dictionary<string, PartialCommit>(), _ => false, 1000, cancel);
            Assert.Contains("+feature result", context.Context, StringComparison.Ordinal);
            Assert.DoesNotContain("main-only result", context.Context, StringComparison.Ordinal);
            Assert.True((await git.CommitAsync([], "Review merge", amend: true)).Succeeded);
            Assert.Equal(parents, await TestGit.RunAsync(root, "show", "-s", "--format=%P", "HEAD"));
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
        }
    }

    [Fact]
    public async Task Empty_amend_has_no_file_changes_to_send()
    {
        using IDisposable ask = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "first.txt"), "original\n");
            await TestGit.InitAsync(root);
            await TestGit.RunAsync(root, "commit", "--allow-empty", "-qm", "Empty change");
            Git git = Assert.IsType<Git>((await Git.OpenAsync(root)).Tree);
            CommitProjection context = await git.ProjectAmendAsync([], false, new Dictionary<string, PartialCommit>(),
                _ => false, 1000, TestContext.Current.CancellationToken);
            Assert.Empty(context.Context);
            Assert.Equal(0, context.Excluded);
            Assert.Equal("Empty change", await git.MessageAsync(context.Head));
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
        }
    }

    private static bool IsTextChange(string line) =>
        line.Length > 1 && line[0] is '+' or '-' && line[1] != line[0];
}
