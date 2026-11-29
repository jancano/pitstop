using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Pitstop.App.Settings;
using Pitstop.Cpp;
using Pitstop.Xmake;

namespace Pitstop.Tests;

public sealed class ManagedNativeToolchainTests
{
    [Fact]
    public void ResolvesPortableAndInstalledFolders()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("pitstop-tools-");
        try
        {
            string current = root.CreateSubdirectory("current").FullName;
            Assert.Equal(Path.Combine(current, "toolchains"), ManagedNativeToolchain.FolderFor(current));
            File.WriteAllText(Path.Combine(current, "sq.version"), "");
            File.WriteAllText(Path.Combine(root.FullName, "Update.exe"), "");
            Assert.Equal(Path.Combine(root.FullName, "toolchains"), ManagedNativeToolchain.FolderFor(current));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublishesOnlyVerifiedCompleteToolchains(bool validDigest)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("pitstop-tools-");
        string folder = Path.Combine(root.FullName, "IDE With Spaces", "toolchains");
        try
        {
            byte[] bytes = Archive();
            string digest = validDigest ? Convert.ToHexStringLower(SHA256.HashData(bytes)) : new string('0', 64);
            ManagedNativeToolchain.Asset asset = new("Test tools", new Uri("https://example.test/tools.zip"), bytes.Length, digest);
            using HttpClient http = new(new ArchiveDownload(bytes));
            using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            Task<ManagedNativeToolchain> installation =
                ManagedNativeToolchain.InstallAsync(folder, [asset], http, new Progress<string>(), lifetime.Token);

            if (validDigest)
            {
                ManagedNativeToolchain installed = await installation;
                Assert.Equal(installed, ManagedNativeToolchain.Find(folder));
                Assert.True(File.Exists(installed.XmakeExecutable));
                Assert.True(File.Exists(Path.Combine(installed.LlvmBin, "clangd.exe")));
                IReadOnlyDictionary<string, string> env = installed.TerminalVariables(_ => null);
                Assert.Equal(installed.XmakeExecutable, env[XmakeService.ExecutableVariable]);
                Assert.Equal(installed.LlvmBin, env[Clangd.LlvmBinVariable]);
                Assert.Equal(installed.LlvmRoot, env[ManagedNativeToolchain.LlvmRootVariable]);
                Assert.Equal([installed.Launchers, installed.XmakeBin, installed.LlvmBin], env["PATH"].Split(Path.PathSeparator));

                string alternate = Path.Combine(root.FullName, "alternate tools");
                Dictionary<string, string> explicitValues = new()
                {
                    ["PATH"] = string.Join(Path.PathSeparator, installed.XmakeBin, root.FullName),
                    [Clangd.LlvmBinVariable] = alternate,
                    [XmakeService.ExecutableVariable] = Path.Combine(alternate, "xmake.exe"),
                };
                env = installed.TerminalVariables(name => explicitValues.GetValueOrDefault(name));
                Assert.Equal([alternate, installed.Launchers, installed.XmakeBin, installed.LlvmBin, root.FullName], env["PATH"].Split(Path.PathSeparator));
                Assert.False(env.ContainsKey(Clangd.LlvmBinVariable));
                Assert.False(env.ContainsKey(XmakeService.ExecutableVariable));
                Assert.False(env.ContainsKey(Clangd.ExecutableVariable));
            }
            else
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => installation);
                Assert.Null(ManagedNativeToolchain.Find(folder));
                Assert.Empty(Directory.EnumerateDirectories(folder));
            }
            Assert.Empty(Directory.EnumerateDirectories(folder, ".pitstop-toolchain-*"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Installs_each_version_in_a_separate_profile()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("pitstop-toolchain-catalog-");
        try
        {
            string destination = Path.Combine(root.FullName, "toolchains");
            CancellationToken cancel = TestContext.Current.CancellationToken;
            List<ManagedNativeToolchain> installed = [];
            foreach (ManagedNativeToolchain.Release release in ManagedNativeToolchain.Releases)
            {
                byte[] bytes = Archive(release);
                ManagedNativeToolchain.Asset asset = new(release.Name, new Uri("https://example.test/tools.zip"), bytes.Length,
                    Convert.ToHexStringLower(SHA256.HashData(bytes)));
                using HttpClient http = new(new ArchiveDownload(bytes));
                installed.Add(await ManagedNativeToolchain.InstallAsync(destination, release, [asset], http, new Progress<string>(), cancel));
            }

            Assert.Equal(4, installed.Select(profile => profile.Folder).Distinct().Count());
            Assert.Equal(installed[0], ManagedNativeToolchain.Find(destination));
            foreach (ManagedNativeToolchain profile in installed)
            {
                Assert.Equal(profile, ManagedNativeToolchain.Find(destination, profile.Definition));
                Assert.True(File.Exists(profile.CompilerExecutable));
                string previousPath = string.Join(Path.PathSeparator, installed.Where(other => other != profile).Select(other => other.LlvmBin));
                IReadOnlyDictionary<string, string> variables = profile.TerminalVariables(name => name == "PATH" ? previousPath : null);
                string[] path = variables["PATH"].Split(Path.PathSeparator);
                Assert.Equal(profile.XmakeExecutable, variables[XmakeService.ExecutableVariable]);
                Assert.True(Array.IndexOf(path, profile.Launchers) < Array.IndexOf(path, profile.XmakeBin));
                Assert.True(Array.IndexOf(path, profile.LlvmBin) < Array.IndexOf(path, installed.First(other => other != profile).LlvmBin));
                string variable = profile.Definition.IsLlvm ? ManagedNativeToolchain.LlvmRootVariable : ManagedNativeToolchain.GccRootVariable;
                Assert.Equal(profile.LlvmRoot, variables[variable]);
                Assert.Equal(profile.Definition.IsLlvm, variables.ContainsKey(Clangd.LlvmBinVariable));
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static byte[] Archive() => Archive(ManagedNativeToolchain.Releases[0]);

    private static byte[] Archive(ManagedNativeToolchain.Release release)
    {
        string compiler = release.ArchiveRoot + "/";
        using MemoryStream bytes = new();
        using (ZipArchive zip = new(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("xmake/xmake.exe");
            zip.CreateEntry("xmake/xrepo.bat");
            zip.CreateEntry("xmake/LICENSE.md");
            if (release.IsLlvm)
            {
                zip.CreateEntry(compiler + "LICENSE.TXT");
                zip.CreateEntry(compiler + "share/libc++/v1/std.cppm");
            }
            string[] tools = release.IsLlvm ? ["clang", "clang++", "clangd", "clang-scan-deps", "clang-format", "clang-tidy", "lldb-dap"]
                : ["gcc", "g++", "gdb"];
            foreach (string tool in tools)
            {
                zip.CreateEntry(compiler + "bin/" + tool + ".exe");
            }
        }
        return bytes.ToArray();
    }

    private sealed class ArchiveDownload(byte[] content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(content) });
    }
}
