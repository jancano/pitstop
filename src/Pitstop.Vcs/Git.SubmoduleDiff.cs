using System.Text;
using Pitstop.Core;

namespace Pitstop.Vcs;

/// <summary>Commit IDs recorded for a submodule before and after a change.</summary>
public sealed record SubmodulePointers(string? Before, string? After);

public sealed record SubmoduleCommit(string Hash, string Subject, bool Before);

public sealed record SubmoduleHistory(IReadOnlyList<SubmoduleCommit> Commits, bool Truncated);

public sealed partial class Git
{
    /// <summary>The parent repository's recorded pointer and the submodule's current checkout, or its staged pointer if it is not checked out.</summary>
    public async Task<SubmodulePointers> WorkingSubmoduleAsync(FileChange change)
    {
        string path = change.Path;
        if (!PathNames.IsUnder(path, Root) || !change.Submodule.HasFlag(SubmoduleChange.Submodule))
        {
            return new(null, null);
        }
        string relative = Literal(Relative(path));
        GitResult recorded = await RunAsync(Root, ["ls-tree", "-z", "--full-tree", "HEAD", "--", relative], answers: [128]);
        string? before = recorded.Succeeded
            && recorded.Output.Split('\t', 2)[0].Split(' ') is ["160000", "commit", var id] && IsWorktreeCommit(id) ? id : null;
        if (change.Kind == ChangeKind.Deleted)
        {
            return new(before, null);
        }
        if (await OpenSubmoduleAsync(path) is { } child
            && await child.CommitOfAsync("HEAD") is { } current && IsWorktreeCommit(current))
        {
            return new(before, current);
        }
        GitResult staged = await RunAsync(Root, ["ls-files", "--stage", "-z", "--", relative]);
        string? after = staged.Succeeded
            && staged.Output.Split('\t', 2)[0].Split(' ') is ["160000", var index, "0"] && IsWorktreeCommit(index) ? index : null;
        return new(before, after);
    }

    /// <summary>Commits on either side of the change, available only when both objects exist in the local submodule.</summary>
    public async Task<SubmoduleHistory?> SubmoduleHistoryAsync(string path, SubmodulePointers pointers)
    {
        const int shown = 20;
        if (pointers is not { Before: { } before, After: { } after } || before == after
            || !IsWorktreeCommit(before) || !IsWorktreeCommit(after) || await OpenSubmoduleAsync(path) is not { } child)
        {
            return null;
        }
        (GitResult result, byte[]? bytes) = await RunAsync(child.Root,
            ["log", "--left-right", "--no-notes", "--no-show-signature", "--no-decorate", "--no-patch", "--no-color", "--encoding=UTF-8",
                $"--max-count={shown + 1}", "--format=%m%x09%H%x09%s", "--end-of-options", $"{before}...{after}", "--"],
            stream => Streams.BoundedAsync(stream, 64 * 1024, CancellationToken.None),
            environment: new Dictionary<string, string> { [GitVariables.NoLazyFetch] = "1", [GitVariables.AllowProtocol] = string.Empty }, answers: [128]);
        if (!result.Succeeded || bytes is null)
        {
            return null;
        }
        string[] lines = Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        List<SubmoduleCommit> commits = [];
        foreach (string line in lines.Take(shown))
        {
            if (line.TrimEnd('\r').Split('\t', 3) is [var side, var hash, var subject] && (side is "<" or ">") && IsWorktreeCommit(hash))
            {
                commits.Add(new(hash, subject, side == "<"));
            }
        }
        return new(commits, lines.Length > shown);
    }

    private async Task<Git?> OpenSubmoduleAsync(string path)
    {
        if (!PathNames.IsUnder(path, Root) || !Directory.Exists(path) || !PathNames.Same(PathNames.Canonical(path), path))
        {
            return null;
        }
        Git? child = (await OpenAsync(path)).Tree;
        return child is not null && PathNames.Same(child.Root, path) ? child : null;
    }

    private List<FileChange> RawCommitChanges(string output)
    {
        DiskNames names = new(Root);
        List<FileChange> changes = [];
        string[] fields = output.Split('\0');
        for (int i = 0; i + 1 < fields.Length && fields[i].Length > 0; i++)
        {
            if (fields[i].Split(' ') is not [[':', ..] beforeMode, var afterMode, var before, var after, [var status, ..]])
            {
                break;
            }
            string path = names.Full(fields[++i]);
            FileChange change = status switch
            {
                'R' or 'C' when i + 1 < fields.Length => new(names.Full(fields[++i]), ChangeKind.Renamed, path),
                'A' => new(path, ChangeKind.Added),
                'D' => new(path, ChangeKind.Deleted),
                _ => new(path, ChangeKind.Modified),
            };
            if (beforeMode == ":160000" || afterMode == "160000")
            {
                change = change with
                {
                    Submodule = SubmoduleChange.Submodule | SubmoduleChange.Commit,
                    Pointers = new(beforeMode == ":160000" && IsWorktreeCommit(before) ? before : null,
                        afterMode == "160000" && IsWorktreeCommit(after) ? after : null),
                };
            }
            changes.Add(change);
        }
        return changes;
    }
}
