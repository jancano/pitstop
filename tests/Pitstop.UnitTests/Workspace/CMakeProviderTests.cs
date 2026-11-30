using System.Text.Json;
using Pitstop.CMake;
using Pitstop.Core;
using Xunit;

namespace Pitstop.UnitTests.Workspace;

public sealed class CMakeProviderTests
{
    [Fact]
    public async Task Serializes_operations_for_one_build_tree_and_allows_an_independent_tree()
    {
        string path = Path.Combine(Path.GetTempPath(), "pitstop-cmake-gate", Guid.NewGuid().ToString("N"));
        using IDisposable first = await CMakeBuildTrees.EnterAsync(path, CancellationToken.None);
        using IDisposable other = await CMakeBuildTrees.EnterAsync(path + "-independent", CancellationToken.None);
        using CancellationTokenSource stop = new();
        Task<IDisposable> waiting = CMakeBuildTrees.EnterAsync(path, stop.Token);
        Assert.False(waiting.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        first.Dispose();
        using IDisposable next = await CMakeBuildTrees.EnterAsync(path, CancellationToken.None);
    }

    [Fact]
    public void Uses_native_argument_quoting_without_shell_expansion()
    {
        Assert.Equal(
            [@"C:\SDK with spaces\clang++.exe", "-DNAME=quoted value", @"C:\tree\source.cpp", "", @"@obj\source.cpp.obj.modmap"],
            CMakeCompilation.Split(""" "C:\SDK with spaces\clang++.exe" "-DNAME=quoted value" C:\tree\source.cpp "" @obj\source.cpp.obj.modmap """));
        Assert.Empty(CMakeCompilation.Split(""" "unfinished """));
    }

    [Fact]
    public void Preserves_other_file_api_clients_and_rejects_unrelated_or_escaped_replies()
    {
        string root = PathNames.Canonical(Directory.CreateTempSubdirectory("pitstop-cmake-api-").FullName);
        string build = Path.Combine(root, "build");
        string other = Path.Combine(build, ".cmake", "api", "v1", "query", "client-other");
        string reply = Path.Combine(build, ".cmake", "api", "v1", "reply");
        try
        {
            Directory.CreateDirectory(other);
            Directory.CreateDirectory(reply);
            string kept = Path.Combine(other, "codemodel-v2");
            File.WriteAllText(kept, "another client");
            string operation = CMakeFileApi.WriteQuery(build);
            Assert.Equal("another client", File.ReadAllText(kept));
            CMakeProfile profile = new(build);
            CMakeInstallation installation = new(new("cmake", "4.3.1"), new("ninja", "1.13.2"));
            string index = Path.Combine(reply, "index-new.json");
            WriteIndex("older-configure");
            Assert.Contains("this configure operation", Assert.Throws<CMakeException>(() =>
                CMakeFileApi.Read(root, profile, installation, operation, CancellationToken.None)).Message, StringComparison.Ordinal);
            WriteIndex(operation);
            Assert.Contains("invalid filename", Assert.Throws<CMakeException>(() =>
                CMakeFileApi.Read(root, profile, installation, operation, CancellationToken.None)).Message, StringComparison.Ordinal);

            void WriteIndex(string id) => File.WriteAllText(index, JsonSerializer.Serialize(new
            {
                cmake = new { generator = new { name = "Ninja", multiConfig = false } },
                reply = new Dictionary<string, object>
                {
                    ["client-pitstop"] = new Dictionary<string, object>
                    {
                        ["query.json"] = new
                        {
                            client = new { operation = id },
                            responses = new[] { new { kind = "codemodel", version = new { major = 2 }, jsonFile = "../outside.json" } },
                        },
                    },
                },
            }));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Refuses_untrusted_configuration_and_leaves_an_incompatible_cache_intact()
    {
        string root = PathNames.Canonical(Directory.CreateTempSubdirectory("pitstop-cmake-trust-").FullName);
        string build = Path.Combine(root, "build");
        string cache = Path.Combine(build, "CMakeCache.txt");
        const string original = "CMAKE_GENERATOR:INTERNAL=Other Generator\n";
        using IDisposable ask = WorkspaceTrust.Ask(root);
        try
        {
            Directory.CreateDirectory(build);
            File.WriteAllText(Path.Combine(root, "CMakeLists.txt"), "message(FATAL_ERROR \"must not run\")\n");
            File.WriteAllText(cache, original);
            CMakeService service = new();
            await Assert.ThrowsAsync<UntrustedFolderException>(() => service.ConfigureAsync(root, new(build), Path.Combine(root, "state"), CancellationToken.None));
            WorkspaceTrust.Trust(root);
            CMakeException refusal = await Assert.ThrowsAsync<CMakeException>(() =>
                service.ConfigureAsync(root, new(build), Path.Combine(root, "state"), CancellationToken.None));
            Assert.Contains("different CMAKE_GENERATOR", refusal.Message, StringComparison.Ordinal);
            Assert.Equal(original, File.ReadAllText(cache));
            Assert.False(Directory.Exists(Path.Combine(build, ".cmake")));
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            Directory.Delete(root, recursive: true);
        }
    }
}
