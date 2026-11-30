using System.Security.Cryptography;
using System.Text;
using Pitstop.Core;
using Pitstop.Text;

namespace Pitstop.Vcs;

public sealed partial class Git
{
    private readonly record struct CommitEntry(string Mode, string Object)
    {
        internal bool Special => Mode is "120000" or "160000";
    }

    private sealed record CommitDelta(CommitEntry? Before, CommitEntry? After);
    private sealed record SelectedFile(FileChange Change, bool OldName);

    /// <summary>Describes the replacement commit against its first parent, with the index or the checked changes laid over HEAD.</summary>
    public async Task<CommitProjection> ProjectAmendAsync(IReadOnlyList<FileChange> changes, bool staged,
        IReadOnlyDictionary<string, PartialCommit> partial, Func<string, bool> exclude, int maxCharacters, CancellationToken cancel = default)
    {
        WorkspaceTrust.Check(Root);
        GitResult result = await RunAsync(Root, ["rev-parse", "--verify", "HEAD"], answers: [NotThere], cancel: cancel);
        string head = result.Output.Trim();
        if (!result.Succeeded || !IsWorktreeCommit(head))
        {
            throw new IOException("There is no commit to amend.");
        }
        // Read the stored parent rather than treating a shallow boundary as a root commit.
        string header = await AmendReadAsync(["cat-file", "commit", head], cancel);
        string? parent = header.Split('\n', 3) is [_, { } line, ..] && line.StartsWith("parent ", StringComparison.Ordinal) ? line[7..] : null;
        if (parent is not null && !IsWorktreeCommit(parent))
        {
            throw new IOException("The commit to amend has an invalid first parent.");
        }

        HashSet<string> linkedExclusions = new(StringComparer.Ordinal);
        string[] raw = ["--raw", "-r", "-z", "--no-abbrev", "--no-ext-diff", "--ignore-submodules=none", "-M", "-l1000"];
        Dictionary<string, CommitDelta> original = await AmendChangesAsync(
            ["diff-tree", "--no-commit-id", .. raw, .. parent is null ? new[] { "--root", head } : [parent, head]], linkedExclusions, exclude, cancel);
        Dictionary<string, CommitDelta> index = staged
            ? await AmendChangesAsync(["diff-index", "--cached", "--ita-invisible-in-index", .. raw, head], linkedExclusions, exclude, cancel)
            : new(StringComparer.Ordinal);
        Dictionary<string, SelectedFile> selected = new(StringComparer.Ordinal);
        if (!staged)
        {
            foreach (FileChange change in changes)
            {
                if (!IsInside(change.Path) || change.From is { } source && !IsInside(source))
                {
                    throw new IOException("A selected change is outside the worktree.");
                }
                string path = Relative(change.Path);
                selected[path] = new(change, OldName: false);
                if (change.From is { } from)
                {
                    string previous = Relative(from);
                    selected.TryAdd(previous, new(change, OldName: true));
                    if (exclude(previous) || exclude(path))
                    {
                        linkedExclusions.Add(previous);
                        linkedExclusions.Add(path);
                    }
                }
            }
        }

        using ProjectionContext context = new(maxCharacters);
        context.Mark(head);
        context.Mark(parent ?? "root");
        context.Mark(staged ? "amend index" : "amend checked changes");
        string[] names = [.. original.Keys.Union(index.Keys).Union(selected.Keys).Order(StringComparer.Ordinal)];
        context.Truncated = names.Length > 64;
        foreach (string name in names.Take(64))
        {
            cancel.ThrowIfCancellationRequested();
            WorkspaceTrust.Check(Root);
            context.Mark(name);
            if (exclude(name) || linkedExclusions.Contains(name))
            {
                context.Excluded++;
                continue;
            }
            CommitDelta? committed = original.GetValueOrDefault(name);
            CommitDelta? stagedChange = index.GetValueOrDefault(name);
            SelectedFile? working = selected.GetValueOrDefault(name);
            CommitEntry? atHead = committed is not null ? committed.After : stagedChange?.Before;
            if (committed is null && working is not null)
            {
                atHead = await AmendTreeEntryAsync(head, name, cancel);
            }
            CommitEntry? before = committed is not null ? committed.Before : atHead;
            CommitEntry? after = stagedChange is null ? atHead : stagedChange.After;
            string? workingText = null;
            if (working is not null)
            {
                string path = working.OldName ? working.Change.From! : working.Change.Path;
                FileInfo file = new(path);
                if (!PathNames.Same(PathNames.Canonical(path), path))
                {
                    context.Excluded++;
                    continue;
                }
                FileChange change = working.Change;
                string mode = (working.OldName ? null : change.Mode?.After) ?? atHead?.Mode ?? "100644";
                if (!working.OldName && change.Submodule != SubmoduleChange.None)
                {
                    after = Directory.Exists(path) ? new("160000", "working submodule") : null;
                }
                else if (file.Exists && (file.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    after = new("120000", file.LinkTarget ?? "working link");
                }
                else if (file.Exists)
                {
                    partial.TryGetValue(path, out PartialCommit? selection);
                    string? selectedHead = selection is null ? null : (await BlobAsync($"{head}:{Relative(selection.From ?? path)}", cancel)).Text;
                    (workingText, string identity) = await AmendDiskAsync(file, head.Length, selection, selectedHead, cancel);
                    after = new(mode, identity);
                }
                else
                {
                    if (partial.ContainsKey(path))
                    {
                        throw ChangedHunks(path);
                    }
                    after = null;
                }
            }
            context.Mark(before?.Object ?? "absent");
            context.Mark(after?.Object ?? "absent");
            context.Mark(before?.Mode ?? "");
            context.Mark(after?.Mode ?? "");
            if (before == after)
            {
                continue;
            }
            context.Append($"\n{(before is null ? ChangeKind.Added : after is null ? ChangeKind.Deleted : ChangeKind.Modified)} {name}\n");
            if (before is { } oldEntry && after is { } newEntry && oldEntry.Mode != newEntry.Mode)
            {
                context.Append($"Mode {oldEntry.Mode} → {newEntry.Mode}\n");
            }
            if (before?.Special == true || after?.Special == true)
            {
                context.Append("[Submodule or link change]\n");
            }
            else if (!context.Full)
            {
                string? oldText = before is { } old ? await BlobTextAsync(old.Object, cancel) : "";
                string? newText = after is not { } next ? "" : working is not null ? workingText : await BlobTextAsync(next.Object, cancel);
                context.Diff(oldText, newText);
                if (oldText is not null && newText is not null && NormalizeLines(oldText) == NormalizeLines(newText) && before?.Object != after?.Object)
                {
                    context.Append("[Content changed without a textual diff]\n");
                }
            }
        }
        return context.Finish(head);
    }

    private async Task<Dictionary<string, CommitDelta>> AmendChangesAsync(string[] arguments, HashSet<string> linkedExclusions,
        Func<string, bool> exclude, CancellationToken cancel)
    {
        string[] fields = (await AmendReadAsync(arguments, cancel)).Split('\0');
        Dictionary<string, CommitDelta> changes = new(StringComparer.Ordinal);
        for (int i = 0; i + 1 < fields.Length; i++)
        {
            if (fields[i].Split(' ') is not [{ Length: 7 } beforeMode, { Length: 6 } afterMode, { } beforeId, { } afterId, [char kind, ..]]
                || beforeMode[0] != ':' || !IsWorktreeCommit(beforeId) || !IsWorktreeCommit(afterId) || kind is not ('A' or 'D' or 'M' or 'R' or 'T'))
            {
                throw new IOException("Git did not provide a complete file comparison for the amend preview.");
            }
            string path = fields[++i];
            CommitEntry? before = beforeMode[1..] == "000000" ? null : new(beforeMode[1..], beforeId);
            CommitEntry? after = afterMode == "000000" ? null : new(afterMode, afterId);
            if (kind == 'R')
            {
                string renamed = fields[++i];
                if (exclude(path) || exclude(renamed) || linkedExclusions.Contains(path) || linkedExclusions.Contains(renamed))
                {
                    linkedExclusions.Add(path);
                    linkedExclusions.Add(renamed);
                }
                changes[path] = new(before, null);
                changes[renamed] = new(null, after);
            }
            else
            {
                changes[path] = new(before, after);
            }
        }
        return changes;
    }

    private async Task<CommitEntry?> AmendTreeEntryAsync(string head, string path, CancellationToken cancel)
    {
        string entry = await AmendReadAsync(["ls-tree", "-z", "--full-tree", head, "--", Literal(path)], cancel);
        return entry.Split('\t', 2)[0].Split(' ') is [{ Length: 6 } mode, _, { } id] && IsWorktreeCommit(id) ? new(mode, id) : null;
    }

    private async Task<string> AmendReadAsync(string[] arguments, CancellationToken cancel)
    {
        (GitResult result, byte[]? bytes) = await RunAsync(Root, arguments, stream => Streams.BoundedAsync(stream, 2 * 1024 * 1024, cancel), cancel: cancel);
        if (!result.Succeeded || bytes is null)
        {
            throw new IOException("Git could not read the amend comparison. Check that the first parent is available and the comparison fits the preview limit.");
        }
        return Encoding.UTF8.GetString(bytes);
    }

    private static async Task<(string? Text, string Object)> AmendDiskAsync(FileInfo file, int hashLength,
        PartialCommit? selected, string? head, CancellationToken cancel)
    {
        if (file.Length > MostCommitFile && selected is null)
        {
            return (null, FormattableString.Invariant($"large:{file.Length}:{file.LastWriteTimeUtc.Ticks}"));
        }
        await using Stream input = FileText.OpenRead(file.FullName);
        byte[]? bytes = await Streams.BoundedAsync(input, MostCommitFile, cancel);
        FileText? disk = bytes is null ? null : FileText.FromBytes(bytes);
        if (selected is not null)
        {
            if (disk is null || head is null || NormalizeLines(head) != NormalizeLines(selected.Diff.Head)
                || NormalizeLines(disk.Text) != NormalizeLines(selected.Diff.Text.ToString()))
            {
                throw ChangedHunks(file.FullName);
            }
            string chosen = selected.Content();
            bytes = FileText.Encoded(chosen, disk.Encoding, disk.HasBom, disk.CrBreaks);
            disk = disk with { Text = chosen };
        }
        if (bytes is null)
        {
            throw new IOException($"{file.Name} changed while preparing the amend comparison.");
        }
        using IncrementalHash hash = IncrementalHash.CreateHash(hashLength == 64 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1);
        hash.AppendData(Encoding.ASCII.GetBytes(FormattableString.Invariant($"blob {bytes.Length}\0")));
        hash.AppendData(bytes);
        return (disk?.Text, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static IOException ChangedHunks(string path) =>
        new($"{Path.GetFileName(path)} changed since its hunks were selected. Review the diff again.");
}
