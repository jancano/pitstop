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
        using ProjectionContext context = new(maxCharacters) { Truncated = changes.Count > 64 };
        context.Mark(head);
        context.Mark(staged ? "index" : "working tree");
        foreach (FileChange change in changes.OrderBy(file => file.Path, PathNames.Comparer).Take(64))
        {
            cancel.ThrowIfCancellationRequested();
            WorkspaceTrust.Check(Root);
            string path = change.Path;
            string previous = change.From ?? path;
            if (!IsInside(path) || !IsInside(previous) || !PathNames.Same(PathNames.Canonical(path), path))
            {
                context.Excluded++;
                continue;
            }
            string name = Relative(path);
            string from = Relative(previous);
            context.Mark(name);
            context.Mark(from);
            if (exclude(name) || exclude(from))
            {
                context.Excluded++;
                continue;
            }
            string label = $"\n{change.Kind} {name}{(change.From is null ? "" : $" (from {from})")}\n";
            context.Mark(label);
            context.Append(label);
            if (change.Submodule != SubmoduleChange.None || change.Mode is { Before: "120000" } or { After: "120000" })
            {
                context.Append("[Submodule or link change]\n");
                continue;
            }
            (string? before, string beforeIdentity) = await BlobAsync(head.Length == 0 ? null : $"{head}:{from}", cancel);
            (string? after, string afterIdentity) = staged ? await BlobAsync(":" + name, cancel) : await CommitDiskAsync(path, cancel);
            context.Mark(beforeIdentity);
            context.Mark(afterIdentity);
            if (partial.TryGetValue(path, out PartialCommit? selected))
            {
                if (before is null || after is null || NormalizeLines(before) != NormalizeLines(selected.Diff.Head)
                    || NormalizeLines(after) != NormalizeLines(selected.Diff.Text.ToString()))
                {
                    throw new IOException($"{Path.GetFileName(path)} changed since its hunks were selected. Review the diff again.");
                }
                after = selected.Content();
                context.Mark(after);
            }
            if (context.Full)
            {
                context.Truncated = true;
                continue;
            }
            if (change.Mode is { } mode)
            {
                context.Append($"Mode {mode.Before} → {mode.After}\n");
            }
            context.Diff(before, after);
        }
        return context.Finish(head);
    }

    private sealed class ProjectionContext(int maxCharacters) : IDisposable
    {
        private readonly StringBuilder text = new();
        private readonly IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly int budget = Math.Clamp(maxCharacters, 1000, 48_000);
        internal int Excluded { get; set; }
        internal bool Truncated { get; set; }
        internal bool Full => text.Length >= budget;

        internal void Mark(string value)
        {
            digest.AppendData(Encoding.UTF8.GetBytes(value));
            digest.AppendData([0]);
        }

        internal void Append(string value)
        {
            if (value.Length > budget - text.Length)
            {
                Truncated = true;
            }
            text.Append(value.AsSpan(0, Math.Min(value.Length, budget - text.Length)));
        }

        internal void Diff(string? before, string? after)
        {
            if (before is null || after is null)
            {
                Append("[Binary, large or unavailable content]\n");
                Truncated = true;
                return;
            }
            string[] oldLines = NormalizeLines(before).Split('\n');
            string[] newLines = NormalizeLines(after).Split('\n');
            foreach (DiffHunk hunk in LineDiff.Hunks(oldLines, newLines))
            {
                Append($"@@ -{hunk.OldStart + 1},{hunk.OldCount} +{hunk.NewStart + 1},{hunk.NewCount} @@\n");
                AppendLines(oldLines, hunk.OldStart, hunk.OldCount, '-');
                AppendLines(newLines, hunk.NewStart, hunk.NewCount, '+');
                if (Full)
                {
                    break;
                }
            }
        }

        private void AppendLines(string[] lines, int start, int count, char prefix)
        {
            for (int line = start; line < start + count && text.Length < budget; line++)
            {
                Append(prefix + lines[line] + "\n");
            }
            Truncated |= Full;
        }

        internal CommitProjection Finish(string head) => new(head, Convert.ToHexString(digest.GetHashAndReset()), text.ToString(), Excluded, Truncated);

        public void Dispose() => digest.Dispose();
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
        return (await BlobTextAsync(objectId, cancel), objectId);
    }

    private async Task<string?> BlobTextAsync(string objectId, CancellationToken cancel)
    {
        GitResult measure = await RunAsync(Root, ["cat-file", "-s", objectId], cancel: cancel);
        if (!measure.Succeeded || !long.TryParse(measure.Output.Trim(), System.Globalization.CultureInfo.InvariantCulture, out long length) || length > MostCommitFile)
        {
            return null;
        }
        (GitResult read, byte[]? bytes) = await RunAsync(Root, ["cat-file", "blob", objectId],
            stream => Streams.BoundedAsync(stream, MostCommitFile, cancel), cancel: cancel);
        return read.Succeeded && bytes is not null ? FileText.FromBytes(bytes)?.Text : null;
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
