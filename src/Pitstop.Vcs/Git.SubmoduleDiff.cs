using Pitstop.Core;

namespace Pitstop.Vcs;

/// <summary>Commit IDs recorded for a submodule before and after a change.</summary>
public sealed record SubmodulePointers(string? Before, string? After);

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
        if (Directory.Exists(path) && PathNames.Same(PathNames.Canonical(path), path)
            && (await OpenAsync(path)).Tree is { } child && PathNames.Same(child.Root, path)
            && await child.CommitOfAsync("HEAD") is { } current && IsWorktreeCommit(current))
        {
            return new(before, current);
        }
        GitResult staged = await RunAsync(Root, ["ls-files", "--stage", "-z", "--", relative]);
        string? after = staged.Succeeded
            && staged.Output.Split('\t', 2)[0].Split(' ') is ["160000", var index, "0"] && IsWorktreeCommit(index) ? index : null;
        return new(before, after);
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
