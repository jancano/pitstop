using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pitstop.Core;

namespace Pitstop.App.CSharp;

/// <summary>Validated cppreference snapshots kept in the product state folder, with an embedded offline fallback.</summary>
internal sealed partial class CppReferenceIndex(string folder, HttpClient http)
{
    private const int MostManifest = 4096;
    internal const int MostIndex = 1024 * 1024;
    private const int MostExpanded = 6 * 1024 * 1024;
    internal const string ManifestFile = "CppReference.source.json";
    internal const string IndexFile = "CppReference.tsv.gz";
    internal const string CacheFile = "index.cache";
    private static readonly Uri Feed = new("https://raw.githubusercontent.com/jancano/pitstop/main/src/Pitstop.App/CSharp/");
    private static readonly Lazy<Snapshot> Embedded = new(ReadBundled);
    private Snapshot? saved;

    internal static Snapshot Bundled => Embedded.Value;
    internal Snapshot Current => Volatile.Read(ref saved) ?? Bundled;

    internal async Task<bool> RefreshAsync(CancellationToken cancel)
    {
        if (ReadCache() is { } cached && cached.Version > Current.Version)
        {
            Volatile.Write(ref saved, cached);
        }

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            byte[]? metadata = (await OutboundHttp.ReadAsync(http, new Uri(Feed, ManifestFile), MostManifest,
                "The cppreference manifest", "The cppreference feed is unavailable", limit.Token).ConfigureAwait(false)).Bytes;
            if (metadata is null || ParseManifest(metadata) is not { } manifest)
            {
                return false;
            }
            if (manifest.Version <= Current.Version)
            {
                return true;
            }
            byte[]? archive = (await OutboundHttp.ReadAsync(http, new Uri(Feed, IndexFile), MostIndex,
                "The cppreference index", "The cppreference index is unavailable", limit.Token).ConfigureAwait(false)).Bytes;
            if (archive is null || ReadSnapshot(manifest, archive) is not { } candidate || candidate.Articles.Count < Bundled.Articles.Count * 9 / 10)
            {
                return false;
            }
            cancel.ThrowIfCancellationRequested();
            Commit(candidate, metadata, archive, cancel);
            return true;
        }
        catch (Exception error) when (Unreadable(error) || error is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            return false;
        }
    }

    private void Commit(Snapshot candidate, byte[] metadata, byte[] archive, CancellationToken cancel)
    {
        Directory.CreateDirectory(folder);
        // Two desktop processes can share the state folder. Check the disk version again while holding the write lock.
        using FileStream gate = new(Path.Combine(folder, "write.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (ReadCache() is { } other && other.Version >= candidate.Version)
        {
            Volatile.Write(ref saved, other);
            return;
        }
        cancel.ThrowIfCancellationRequested();
        byte[] cache = new byte[sizeof(int) + metadata.Length + archive.Length];
        BinaryPrimitives.WriteInt32LittleEndian(cache, metadata.Length);
        metadata.CopyTo(cache.AsSpan(sizeof(int)));
        archive.CopyTo(cache.AsSpan(sizeof(int) + metadata.Length));
        AtomicFile.Write(Path.Combine(folder, CacheFile), cache);
        Volatile.Write(ref saved, candidate);
    }

    private Snapshot? ReadCache()
    {
        try
        {
            using FileStream file = new(Path.Combine(folder, CacheFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length is <= sizeof(int) or > sizeof(int) + MostManifest + MostIndex
                || Streams.Bounded(file, sizeof(int) + MostManifest + MostIndex) is not { Length: > sizeof(int) } bytes)
            {
                return null;
            }
            int length = BinaryPrimitives.ReadInt32LittleEndian(bytes);
            return length > 0 && length <= MostManifest && bytes.Length > sizeof(int) + length
                && ParseManifest(bytes.AsMemory(sizeof(int), length)) is { } manifest
                ? ReadSnapshot(manifest, bytes[(sizeof(int) + length)..]) : null;
        }
        catch (Exception error) when (Unreadable(error))
        {
            return null;
        }
    }

    private static Snapshot ReadBundled()
    {
        using Stream metadata = typeof(CppReferenceIndex).Assembly.GetManifestResourceStream(ManifestFile)!;
        using Stream index = typeof(CppReferenceIndex).Assembly.GetManifestResourceStream(IndexFile)!;
        return Streams.Bounded(metadata, MostManifest) is { } json && ParseManifest(json) is { } manifest
            && Streams.Bounded(index, MostIndex) is { } archive && ReadSnapshot(manifest, archive) is { } snapshot
            ? snapshot : throw new InvalidDataException("The bundled cppreference index is invalid.");
    }

    private static Manifest? ParseManifest(ReadOnlyMemory<byte> bytes)
    {
        using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
        JsonElement fields = document.RootElement;
        int edition = JsonMembers.Number(fields, "revision") ?? 0;
        int entries = JsonMembers.Number(fields, "entries") ?? 0;
        int summaries = JsonMembers.Number(fields, "summaries") ?? 0;
        if (JsonMembers.Text(fields, "tag") is not { Length: 9 } version || version[0] != 'v'
            || !DateOnly.TryParseExact(version.AsSpan(1), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
            || JsonMembers.Text(fields, "index_sha256") is not { Length: 64 } sha || !sha.All(char.IsAsciiHexDigitLower)
            || edition < 1 || entries is < 1 or > 40_000 || summaries < 1 || summaries > entries)
        {
            return null;
        }
        return new Manifest(new Version(date.DayNumber, edition), sha, entries, summaries);
    }

    private static Snapshot? ReadSnapshot(Manifest manifest, byte[] archive)
    {
        if (archive.Length > MostIndex || Convert.ToHexStringLower(SHA256.HashData(archive)) != manifest.Sha)
        {
            return null;
        }
        using MemoryStream compressed = new(archive, writable: false);
        using GZipStream expanded = new(compressed, CompressionMode.Decompress);
        if (Streams.Bounded(expanded, MostExpanded) is not { } bytes)
        {
            return null;
        }
        using StringReader rows = new(new UTF8Encoding(false, true).GetString(bytes));
        Dictionary<(string Header, string Symbol), (string Path, string Summary)> entries = new(manifest.Entries);
        int summaries = 0;
        while (rows.ReadLine() is { } line)
        {
            if (line.Split('\t', 4) is not [var header, var symbol, var path, var summary] || entries.Count == manifest.Entries
                || !Header().IsMatch(header) || symbol.Length > 300 || !symbol.StartsWith("std::", StringComparison.Ordinal)
                || path.Length > 250 || !Article().IsMatch(path) || summary.Length > 800 || summary.Any(char.IsControl)
                || !entries.TryAdd((header, symbol), (path, summary)))
            {
                return null;
            }
            summaries += summary.Length == 0 ? 0 : 1;
        }
        return entries.Count == manifest.Entries && summaries == manifest.Summaries
            ? new Snapshot(manifest.Version, entries.ToFrozenDictionary()) : null;
    }

    private static bool Unreadable(Exception error) => error is IOException or UnauthorizedAccessException or InvalidDataException
        or JsonException or DecoderFallbackException;

    [GeneratedRegex(@"\A<[a-zA-Z0-9_.]{1,60}>\z")]
    private static partial Regex Header();

    [GeneratedRegex(@"\A(?:cpp|c)/[a-zA-Z0-9_-]+(?:[./][a-zA-Z0-9_-]+)*\z")]
    private static partial Regex Article();

    internal sealed class Snapshot(Version version, FrozenDictionary<(string Header, string Symbol), (string Path, string Summary)> articles)
    {
        internal Version Version { get; } = version;
        internal FrozenDictionary<(string Header, string Symbol), (string Path, string Summary)> Articles { get; } = articles;
        private readonly Lazy<FrozenDictionary<string, string>> headers = new(() => articles.Keys.GroupBy(key => key.Symbol, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).ToFrozenDictionary(group => group.Key, group => group.Single().Header, StringComparer.Ordinal));

        internal string? UniqueHeader(string symbol) => headers.Value.GetValueOrDefault(symbol);
    }
    private sealed record Manifest(Version Version, string Sha, int Entries, int Summaries);
}
