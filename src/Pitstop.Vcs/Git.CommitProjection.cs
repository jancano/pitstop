using System.Security.Cryptography;
using System.Text;
using Pitstop.Core;
using Pitstop.Text;

namespace Pitstop.Vcs;

public sealed record CommitProjection(string Head, string Digest, string Context, int Excluded, bool Truncated);

public sealed partial class Git
{
    private const int MostCommitFile = 192 * 1024;

    public async Task<CommitProjection> ProjectCommitAsync(IReadOnlyList<FileChange> changes, bool staged,
        IReadOnlyDictionary<string, PartialCommit> partial, Func<string, bool> exclude, int maxCharacters, CancellationToken cancel = default)
    {
        WorkspaceTrust.Check(Root);
        GitResult result = await RunAsync(Root, ["rev-parse", "--verify", "HEAD"], answers: [NotThere], cancel: cancel);
        string head = result.Succeeded ? result.Output.Trim() : "";
        StringBuilder text = new();
        int excluded = 0;
        bool truncated = changes.Count > 64;
        int budget = Math.Clamp(maxCharacters, 1000, 48_000);
        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Mark(head);
        Mark(staged ? "index" : "working tree");
        foreach (FileChange change in changes.OrderBy(file => file.Path, PathNames.Comparer).Take(64))
        {
            cancel.ThrowIfCancellationRequested();
            WorkspaceTrust.Check(Root);
            string path = change.Path;
            string previous = change.From ?? path;
            if (!IsInside(path) || !IsInside(previous) || !PathNames.Same(PathNames.Canonical(path), path))
            {
                excluded++;
                continue;
            }
            string name = Relative(path);
            string from = Relative(previous);
            Mark(name);
            Mark(from);
            if (exclude(name) || exclude(from))
            {
                excluded++;
                continue;
            }
            string label = $"\n{change.Kind} {name}{(change.From is null ? "" : $" (from {from})")}\n";
            Mark(label);
            Append(label);
            if (change.Submodule != SubmoduleChange.None || change.Mode is { Before: "120000" } or { After: "120000" })
            {
                Append("[Submodule or link change]\n");
                continue;
            }
            if (text.Length >= budget)
            {
                truncated = true;
            }
            (string? before, string beforeIdentity) = await BlobAsync(head.Length == 0 ? null : $"{head}:{from}", cancel);
            (string? after, string afterIdentity) = staged ? await BlobAsync(":" + name, cancel) : await CommitDiskAsync(path, cancel);
            Mark(beforeIdentity);
            Mark(afterIdentity);
            if (partial.TryGetValue(path, out PartialCommit? selected))
            {
                if (before is null || after is null || NormalizeLines(before) != NormalizeLines(selected.Diff.Head)
                    || NormalizeLines(after) != NormalizeLines(selected.Diff.Text.ToString()))
                {
                    throw new IOException($"{Path.GetFileName(path)} changed since its hunks were selected. Review the diff again.");
                }
                after = selected.Content();
                Mark(after);
            }
            if (text.Length >= budget)
            {
                continue;
            }
            if (before is null || after is null)
            {
                Append("[Binary, large or unavailable content]\n");
                truncated = true;
                continue;
            }
            if (change.Mode is { } mode)
            {
                Append($"Mode {mode.Before} → {mode.After}\n");
            }
            string[] oldLines = NormalizeLines(before).Split('\n');
            string[] newLines = NormalizeLines(after).Split('\n');
            foreach (DiffHunk hunk in LineDiff.Hunks(oldLines, newLines))
            {
                Append($"@@ -{hunk.OldStart + 1},{hunk.OldCount} +{hunk.NewStart + 1},{hunk.NewCount} @@\n");
                AppendLines(oldLines, hunk.OldStart, hunk.OldCount, '-');
                AppendLines(newLines, hunk.NewStart, hunk.NewCount, '+');
                if (text.Length >= budget)
                {
                    break;
                }
            }
        }
        return new(head, Convert.ToHexString(digest.GetHashAndReset()), text.ToString(), excluded, truncated);

        void Mark(string value)
        {
            digest.AppendData(Encoding.UTF8.GetBytes(value));
            digest.AppendData([0]);
        }

        void Append(string value)
        {
            if (value.Length > budget - text.Length)
            {
                truncated = true;
            }
            text.Append(value.AsSpan(0, Math.Min(value.Length, budget - text.Length)));
        }

        void AppendLines(string[] lines, int start, int count, char prefix)
        {
            for (int line = start; line < start + count && text.Length < budget; line++)
            {
                Append(prefix + lines[line] + "\n");
            }
            truncated |= text.Length == budget;
        }
    }

    private async Task<(string? Text, string Identity)> BlobAsync(string? spec, CancellationToken cancel)
    {
        if (spec is null)
        {
            return ("", "absent");
        }
        GitResult hash = await RunAsync(Root, ["rev-parse", "--verify", "--end-of-options", spec], answers: [NotThere], cancel: cancel);
        string objectId = hash.Output.Trim();
        if (!hash.Succeeded || !IsWorktreeCommit(objectId))
        {
            return ("", "absent");
        }
        GitResult measure = await RunAsync(Root, ["cat-file", "-s", objectId], cancel: cancel);
        if (!measure.Succeeded || !long.TryParse(measure.Output.Trim(), System.Globalization.CultureInfo.InvariantCulture, out long length) || length > MostCommitFile)
        {
            return (null, objectId);
        }
        (GitResult read, byte[]? bytes) = await RunAsync(Root, ["cat-file", "blob", objectId],
            stream => Streams.BoundedAsync(stream, MostCommitFile, cancel), cancel: cancel);
        return (read.Succeeded && bytes is not null ? FileText.FromBytes(bytes)?.Text : null, objectId);
    }

    private static async Task<(string? Text, string Identity)> CommitDiskAsync(string path, CancellationToken cancel)
    {
        FileInfo file = new(path);
        if (!file.Exists)
        {
            return ("", "absent");
        }
        if (file.Length > MostCommitFile)
        {
            return (null, FormattableString.Invariant($"{file.Length}:{file.LastWriteTimeUtc.Ticks}"));
        }
        await using Stream input = FileText.OpenRead(path);
        byte[]? bytes = await Streams.BoundedAsync(input, MostCommitFile, cancel);
        return bytes is null ? (null, "changed") : (FileText.FromBytes(bytes)?.Text, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    private static string NormalizeLines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
