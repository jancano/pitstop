using System.Text.Json;
using System.Text.Json.Serialization;
using Pitstop.Core;
using Pitstop.ProjectSystem;

namespace Pitstop.App.Packages;

internal sealed class NativeCatalogIndex
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private static readonly HttpClient Http = OutboundHttp.Client(TimeSpan.FromSeconds(15), MaxBytes, followsRedirects: false);
    private readonly Dictionary<NativePackageSource, Index> sources = [];

    internal Metadata? Of(NativeCatalogPackage package) =>
        sources.GetValueOrDefault(package.Source)?.Packages.GetValueOrDefault(package.Name);

    internal DateTimeOffset? OfficialGenerated { get; private set; }

    internal static NativeCatalogIndex Read(IEnumerable<NativePackageSource> configured, string? stateFolder, CancellationToken cancel)
    {
        NativeCatalogIndex result = new();
        Index? official = stateFolder is null ? null : TryRead(CacheFile(stateFolder));
        result.OfficialGenerated = official?.Generated;
        foreach (NativePackageSource source in configured)
        {
            cancel.ThrowIfCancellationRequested();
            Index? index = TryRead(Path.Combine(source.Directory, "pitstop-catalog.json")) ?? (IsOfficial(source) ? official : null);
            if (index is not null)
            {
                result.sources[source] = index;
            }
        }
        return result;
    }

    internal static async Task DownloadAsync(string stateFolder, CancellationToken cancel)
    {
        byte[] data = await Http.GetByteArrayAsync("https://packages.xmake.io/data/index.json", cancel).ConfigureAwait(false);
        _ = Parse(data);
        string file = CacheFile(stateFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        cancel.ThrowIfCancellationRequested();
        AtomicFile.Write(file, data);
    }

    private static string CacheFile(string stateFolder) => Path.Combine(stateFolder, "native-packages", "official-index.json");

    private static bool IsOfficial(NativePackageSource source)
    {
        if (source.Name != "xmake-repo" || !Uri.TryCreate(source.Location, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }
        string path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith(".git", StringComparison.Ordinal))
        {
            path = path[..^4];
        }
        return (uri.Host, path) is ("github.com", "/xmake-io/xmake-repo") or ("github.com", "/xmake-mirror/xmake-repo") or
            ("gitlab.com", "/xmake-mirror/xmake-repo") or ("gitee.com", "/xmake-mirror/xmake-repo");
    }

    private static Index? TryRead(string file)
    {
        try
        {
            FileInfo info = new(file);
            if (!info.Exists || info.Length > MaxBytes || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaxBytes)
            {
                return null;
            }
            byte[] bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            return Parse(bytes);
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static Index Parse(byte[] data)
    {
        Document document = JsonSerializer.Deserialize<Document>(data) ?? throw new JsonException("The package index is empty.");
        if (document.Packages is not { Length: > 0 } entries || entries.Length > 25_000)
        {
            throw new JsonException("The package index has an unexpected size.");
        }
        return new(document.Generated, entries.OfType<Metadata>().Where(entry => !string.IsNullOrWhiteSpace(entry.Name)).DistinctBy(entry => entry.Name, StringComparer.Ordinal)
            .ToDictionary(entry => entry.Name, StringComparer.Ordinal));
    }

    private sealed record Document([property: JsonPropertyName("generated_at")] DateTimeOffset? Generated,
        [property: JsonPropertyName("packages")] Metadata?[]? Packages);

    private sealed record Index(DateTimeOffset? Generated, Dictionary<string, Metadata> Packages);

    internal sealed record Metadata([property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("description")] string? Description, [property: JsonPropertyName("kind")] string? Kind,
        [property: JsonPropertyName("platforms")] string[]? Platforms, [property: JsonPropertyName("license")] JsonElement License,
        [property: JsonPropertyName("tags")] string[]? Tags)
    {
        internal IEnumerable<string> Licenses => License.ValueKind switch
        {
            JsonValueKind.String => [License.GetString()!],
            JsonValueKind.Array => License.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!),
            _ => [],
        };
    }
}
