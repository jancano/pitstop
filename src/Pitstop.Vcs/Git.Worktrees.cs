using Pitstop.Core;

namespace Pitstop.Vcs;

public sealed record GitWorktree(string Path, string? Head, string? Branch, bool IsPrimary, bool Detached,
    bool Locked, string? LockReason, bool Prunable, string? PruneReason, bool Bare)
{
    public bool Exists => Directory.Exists(Path);
}

public sealed record GitWorktreeSet(string CommonDirectory, IReadOnlyList<GitWorktree> Worktrees);

public sealed partial class Git
{
    // Git arbitrates with other processes. Within this process a discovery and its dependent mutation stay together.
    private static readonly SemaphoreSlim WorktreeWrites = new(1);

    public async Task<GitWorktreeSet> WorktreesAsync(CancellationToken cancel = default)
    {
        WorkspaceTrust.Check(Root);
        GitResult common = await RunAsync(Root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], cancel: cancel);
        GitResult list = await RunAsync(Root, ["worktree", "list", "--porcelain", "-z"], cancel: cancel);
        if (!common.Succeeded || !list.Succeeded)
        {
            throw new IOException(!common.Succeeded ? common.Message : list.Message);
        }
        string directory = common.Output.TrimEnd('\r', '\n');
        if (!Path.IsPathFullyQualified(directory))
        {
            throw new IOException("Git did not return an absolute common directory.");
        }
        return new(PathNames.Canonical(directory), ReadWorktrees(list.Output));
    }

    internal static IReadOnlyList<GitWorktree> ReadWorktrees(string output)
    {
        List<GitWorktree> worktrees = [];
        string? path = null;
        string? head = null;
        string? branch = null;
        string? locked = null;
        string? prunable = null;
        bool detached = false;
        bool bare = false;
        foreach (string field in output.Split('\0'))
        {
            if (field.Length == 0)
            {
                if (path is not null)
                {
                    worktrees.Add(new(path, head, branch, worktrees.Count == 0, detached,
                        locked is not null, locked, prunable is not null, prunable, bare));
                }
                (path, head, branch, locked, prunable, detached, bare) = (null, null, null, null, null, false, false);
                continue;
            }
            int split = field.IndexOf(' ');
            string key = split < 0 ? field : field[..split];
            string value = split < 0 ? "" : field[(split + 1)..];
            switch (key)
            {
                case "worktree" when Path.IsPathFullyQualified(value): path = PathNames.Canonical(value); break;
                case "HEAD" when IsWorktreeCommit(value) && value.Any(character => character != '0'): head = value; break;
                case "branch" when value.StartsWith("refs/heads/", StringComparison.Ordinal): branch = value[11..]; break;
                case "detached": detached = true; break;
                case "bare": bare = true; break;
                case "locked": locked = value; break;
                case "prunable": prunable = value; break;
            }
        }
        return worktrees;
    }

    public async Task<GitWorktree> AddWorktreeAsync(string destination, string revision, string? branch,
        bool checkoutExistingBranch, CancellationToken cancel = default)
    {
        await WorktreeWrites.WaitAsync(cancel);
        try
        {
            GitWorktreeSet set = await WorktreesAsync(cancel);
            string path = NewWorktreePath(destination, set);
            if (string.IsNullOrWhiteSpace(revision) || revision.StartsWith('-') || revision.Any(char.IsControl))
            {
                throw new ArgumentException("Choose a committed branch, tag or revision.", nameof(revision));
            }
            string reference = checkoutExistingBranch ? "refs/heads/" + revision : revision;
            GitResult resolved = await RunAsync(Root, ["rev-parse", "--verify", "--end-of-options", reference + "^{commit}"], cancel: cancel);
            string commit = resolved.Output.Trim();
            if (!resolved.Succeeded || !IsWorktreeCommit(commit))
            {
                throw new IOException("Git could not resolve the selected starting commit.");
            }
            if (branch is not null && (branch.StartsWith('-') || checkoutExistingBranch
                || (await RunAsync(Root, ["check-ref-format", "--branch", branch], cancel: cancel)) is not { Succeeded: true } check
                || check.Output.TrimEnd('\r', '\n') != branch))
            {
                throw new IOException("Choose a valid new branch name according to Git.");
            }
            WorkspaceTrust.Check(Root);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            NewWorktreePath(path, set);
            string[] args = branch is not null ? ["worktree", "add", "-b", branch, "--", path, commit]
                : checkoutExistingBranch ? ["worktree", "add", "--no-guess-remote", "--", path, revision]
                : ["worktree", "add", "--detach", "--", path, commit];
            await WorktreeCommandAsync(args, cancel);
            GitWorktree created = (await WorktreesAsync(cancel)).Worktrees.Single(tree => PathNames.Same(tree.Path, path));
            if (created.Head != commit)
            {
                throw new IOException("The selected branch moved during checkout. Review the worktree Git created before using it.");
            }
            return created;
        }
        finally
        {
            WorktreeWrites.Release();
        }
    }

    public async Task SetWorktreeLockAsync(string path, bool locked, string? reason, CancellationToken cancel = default)
    {
        await WorktreeWrites.WaitAsync(cancel);
        try
        {
            GitWorktree worktree = await LinkedWorktreeAsync(path, cancel);
            if (!worktree.Exists || worktree.Locked == locked)
            {
                throw new IOException("Refresh the worktree list before changing its lock.");
            }
            string[] arguments = locked && !string.IsNullOrWhiteSpace(reason)
                ? ["worktree", "lock", "--reason", reason, "--", worktree.Path]
                : ["worktree", locked ? "lock" : "unlock", "--", worktree.Path];
            await WorktreeCommandAsync(arguments, cancel);
        }
        finally
        {
            WorktreeWrites.Release();
        }
    }

    public async Task RemoveWorktreeAsync(string path, Func<string, Task<string?>> whyBusy, CancellationToken cancel = default)
    {
        await WorktreeWrites.WaitAsync(cancel);
        try
        {
            GitWorktree tree = await LinkedWorktreeAsync(path, cancel);
            if (!tree.Exists || tree.Locked || PathNames.Same(Root, tree.Path))
            {
                throw new IOException("Close or unlock the linked worktree before removing it. Missing worktrees need Git recovery.");
            }
            WorkspaceTrust.Check(tree.Path);
            GitResult status = await RunAsync(tree.Path, ["status", "--porcelain=v2", "-z", "--untracked-files=all", "--ignored=matching"], cancel: cancel);
            if (!status.Succeeded || status.Output.Length > 0)
            {
                throw new IOException("The worktree could not be confirmed clean of staged, unstaged, untracked and ignored files.");
            }
            if (await whyBusy(tree.Path) is { } refusal)
            {
                throw new IOException(refusal);
            }
            WorkspaceTrust.Check(tree.Path);
            await WorktreeCommandAsync(["worktree", "remove", "--", tree.Path], cancel);
        }
        finally
        {
            WorktreeWrites.Release();
        }
    }

    public async Task RepairWorktreeAsync(string destination, CancellationToken cancel = default)
    {
        await WorktreeWrites.WaitAsync(cancel);
        try
        {
            GitWorktreeSet set = await WorktreesAsync(cancel);
            string path = PathNames.Canonical(destination);
            WorkspaceTrust.Check(path);
            string marker = Path.Combine(path, ".git");
            if (!File.Exists(marker) || new FileInfo(marker).Length > 8192 || !PathNames.Same(marker, PathNames.Canonical(marker)))
            {
                throw new IOException("Choose the moved folder of a linked worktree.");
            }
            string link = (await File.ReadAllTextAsync(marker, cancel)).TrimEnd('\r', '\n');
            if (!link.StartsWith("gitdir: ", StringComparison.Ordinal) || !PathNames.IsUnder(PathNames.Canonical(Path.GetFullPath(link[8..], path)),
                Path.Combine(set.CommonDirectory, "worktrees")))
            {
                throw new IOException("The worktree's Git link does not belong to this repository.");
            }
            await WorktreeCommandAsync(["worktree", "repair", "--", path], cancel);
        }
        finally
        {
            WorktreeWrites.Release();
        }
    }

    private async Task<GitWorktree> LinkedWorktreeAsync(string path, CancellationToken cancel) =>
        (await WorktreesAsync(cancel)).Worktrees.FirstOrDefault(tree => !tree.IsPrimary && !tree.Bare && PathNames.Same(tree.Path, path))
        ?? throw new IOException("Choose an existing linked worktree in this repository.");

    private async Task WorktreeCommandAsync(string[] arguments, CancellationToken cancel)
    {
        WorkspaceTrust.Check(Root);
        GitResult result = await RunAsync(Root, arguments, cancel: cancel);
        if (!result.Succeeded)
        {
            throw new IOException(result.Message);
        }
    }

    private static string NewWorktreePath(string destination, GitWorktreeSet set)
    {
        if (!Path.IsPathFullyQualified(destination))
        {
            throw new IOException("Enter an absolute worktree path.");
        }
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (!PathNames.Same(path, PathNames.Canonical(path)) || File.Exists(path) || Directory.Exists(path)
            || PathNames.Within(path, set.CommonDirectory) || set.Worktrees.Any(tree => PathNames.Within(path, tree.Path) || PathNames.Within(tree.Path, path)))
        {
            throw new IOException("Choose an unused folder outside every worktree and the Git metadata.");
        }
        return path;
    }

    private static bool IsWorktreeCommit(string value) => value.Length is 40 or 64 && value.All(char.IsAsciiHexDigit);
}
