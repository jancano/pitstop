using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Pitstop.App.CSharp;

namespace Pitstop.UnitTests.Lsp;

public sealed class CppReferenceIndexTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("pitstop-cppreference-").FullName;
    private static readonly (string, string) Symbol = ("<utility>", "std::move");
    private const string SampleText = "The newly indexed documentation for std::move.";

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public async Task A_new_index_reaches_the_next_lookup_and_survives_an_offline_restart()
    {
        byte[] archive = UpdatedIndex();
        using HttpClient online = Client(Manifest(archive, CppReferenceIndex.Bundled.Version.Minor + 1), archive);
        CppReferenceIndex index = new(folder, online);
        Assert.Same(CppReferenceIndex.Bundled, index.Current);

        Assert.True(await index.RefreshAsync(TestContext.Current.CancellationToken));
        Assert.Equal(SampleText, index.Current.Articles[Symbol].Summary);

        using HttpClient offline = new(new Answer(_ => throw new HttpRequestException("Offline fixture")));
        CppReferenceIndex reopened = new(folder, offline);
        Assert.False(await reopened.RefreshAsync(TestContext.Current.CancellationToken));
        Assert.Equal(index.Current.Version, reopened.Current.Version);
        Assert.Equal(SampleText, reopened.Current.Articles[Symbol].Summary);
    }

    [Theory]
    [InlineData("bad hash")]
    [InlineData("wrong article")]
    [InlineData("malformed manifest")]
    [InlineData("missing index")]
    [InlineData("oversized index")]
    public async Task A_failed_download_preserves_the_last_valid_index(string failure)
    {
        byte[] archive = UpdatedIndex();
        int revision = CppReferenceIndex.Bundled.Version.Minor;
        using HttpClient valid = Client(Manifest(archive, revision + 1), archive);
        Assert.True(await new CppReferenceIndex(folder, valid).RefreshAsync(TestContext.Current.CancellationToken));
        string path = Path.Combine(folder, CppReferenceIndex.CacheFile);
        byte[] before = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        byte[] wrongArticle = failure == "wrong article" ? UpdatedIndex("cpp/../escape") : archive;
        byte[] metadata = failure == "malformed manifest" ? "{"u8.ToArray() : Manifest(wrongArticle, revision + 2);
        byte[]? body = failure switch
        {
            "bad hash" => "different archive"u8.ToArray(),
            "oversized index" => new byte[CppReferenceIndex.MostIndex + 1],
            "missing index" => null,
            _ => wrongArticle,
        };
        using HttpClient invalid = Client(metadata, body);
        CppReferenceIndex reopened = new(folder, invalid);

        Assert.False(await reopened.RefreshAsync(TestContext.Current.CancellationToken));
        Assert.Equal(SampleText, reopened.Current.Articles[Symbol].Summary);
        Assert.Equal(before, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_feed_at_the_local_version_only_requires_a_manifest_request()
    {
        CppReferenceIndex.Snapshot bundled = CppReferenceIndex.Bundled;
        byte[] manifest = Manifest(UpdatedIndex(), bundled.Version.Minor);
        using HttpClient http = new(new Answer(uri =>
        {
            Assert.Equal(CppReferenceIndex.ManifestFile, Path.GetFileName(uri.AbsolutePath));
            return Ok(manifest);
        }));
        CppReferenceIndex index = new(folder, http);

        Assert.True(await index.RefreshAsync(TestContext.Current.CancellationToken));
        Assert.Same(bundled, index.Current);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
    }

    [Fact]
    public async Task A_corrupt_cache_and_unavailable_feed_leave_the_bundled_lookup_available()
    {
        await File.WriteAllTextAsync(Path.Combine(folder, CppReferenceIndex.CacheFile), "truncated", TestContext.Current.CancellationToken);
        using HttpClient http = new(new Answer(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        CppReferenceIndex index = new(folder, http);

        Assert.False(await index.RefreshAsync(TestContext.Current.CancellationToken));
        Assert.Same(CppReferenceIndex.Bundled, index.Current);
        Assert.Equal("cpp/utility/move", index.Current.Articles[Symbol].Path);
    }

    private static byte[] UpdatedIndex(string article = "cpp/utility/move")
    {
        using MemoryStream compressed = new();
        using (GZipStream gzip = new(compressed, CompressionLevel.Fastest, leaveOpen: true))
        using (StreamWriter rows = new(gzip))
        {
            foreach (KeyValuePair<(string Header, string Symbol), (string Path, string Summary)> entry in CppReferenceIndex.Bundled.Articles)
            {
                (string path, string summary) = entry.Key == Symbol ? (article, SampleText) : entry.Value;
                rows.WriteLine($"{entry.Key.Header}\t{entry.Key.Symbol}\t{path}\t{summary}");
            }
        }
        return compressed.ToArray();
    }

    private static byte[] Manifest(byte[] archive, int revision) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        tag = "v" + DateOnly.FromDayNumber(CppReferenceIndex.Bundled.Version.Major).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture),
        revision,
        index_sha256 = Convert.ToHexStringLower(SHA256.HashData(archive)),
        entries = CppReferenceIndex.Bundled.Articles.Count,
        summaries = CppReferenceIndex.Bundled.Articles.Values.Count(entry => entry.Summary.Length != 0),
    });

    private static HttpClient Client(byte[] manifest, byte[]? index) => new(new Answer(uri => Path.GetFileName(uri.AbsolutePath) switch
    {
        CppReferenceIndex.ManifestFile => Ok(manifest),
        CppReferenceIndex.IndexFile => index is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Ok(index),
        _ => throw new InvalidOperationException("Unexpected documentation request"),
    }));

    private static HttpResponseMessage Ok(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private sealed class Answer(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("raw.githubusercontent.com", request.RequestUri?.Host);
            return Task.FromResult(answer(request.RequestUri!));
        }
    }
}
