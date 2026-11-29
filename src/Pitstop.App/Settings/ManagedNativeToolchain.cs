using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Pitstop.Core;
using Pitstop.Cpp;
using Pitstop.Modules;
using Pitstop.NativeDebug;
using Pitstop.Xmake;

namespace Pitstop.App.Settings;

/// <summary>A verified Windows toolchain installed beside the IDE, with its own compiler and Xmake.</summary>
internal sealed record ManagedNativeToolchain(string Folder)
{
    internal const string ReferenceId = "pitstop-managed";
    private const long MostUnpacked = 1024L * 1024 * 1024;
    internal const string LlvmRootVariable = "PITSTOP_LLVM_ROOT";
    internal const string GccRootVariable = "PITSTOP_GCC_ROOT";
    private static readonly HttpClient Http = OutboundHttp.Client(Timeout.InfiniteTimeSpan, most: 1024);
    private static readonly Asset XmakeAsset = new("Xmake and Xrepo",
        new Uri("https://github.com/xmake-io/xmake/releases/download/v3.1.2/xmake-v3.1.2.win64.zip"),
        6_182_245, "be1c5fd5abec08ac14004daca7bfb1ec6e1f2f2dea94877de8f44dc6e0aed1b1");
    internal static IReadOnlyList<Release> Releases { get; } =
    [
        Llvm("23.1.6", "20261117", 191_082_415, "4d002e330a0f703625aa5ccbc37e96f8f824413e163bfc7336774aabd2c3a412", ReferenceId),
        Llvm("22.1.8", "20260616", 187_504_083, "b9b68a4d276e16fa25802aaba458e4638f64b3884c290aaccdc2d87083b6ca35"),
        Gcc("16.2.0", "r2", 273_613_326, "d5dbafc4a170e762ca6143151ec918fb9e2c72736fb14cd704abebc6bdd5276a"),
        Gcc("15.3.0", "r1", 267_618_143, "ae31de2d5c1da830422b2b65384e3ad17f59c4daa8f11d9234e67090c32734e2"),
    ];
    private static Release Reference => Releases[0];

    internal static bool Available => OperatingSystem.IsWindows() && RuntimeInformation.OSArchitecture == Architecture.X64;
    internal static string InstallFolder => FolderFor(AppContext.BaseDirectory);
    internal static ManagedNativeToolchain? Current => Available ? Find(InstallFolder) : null;
    internal Release Definition { get; init; } = Reference;

    internal string LlvmRoot => Path.Combine(Folder, Definition.ArchiveRoot);
    internal string LlvmBin => Path.Combine(LlvmRoot, "bin");
    internal string CompilerExecutable => Path.Combine(LlvmBin, Definition.IsLlvm ? "clang++.exe" : "g++.exe");
    internal string XmakeBin => Path.Combine(Folder, "xmake");
    internal string XmakeExecutable => Path.Combine(XmakeBin, "xmake.exe");
    internal string Launchers => Path.Combine(Folder, "launchers");

    internal static string FolderFor(string programs)
    {
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(programs));
        if (Path.GetFileName(folder).Equals("current", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(folder) is { } parent && File.Exists(Path.Combine(folder, "sq.version"))
            && File.Exists(Path.Combine(parent, "Update.exe")))
        {
            folder = parent;
        }
        return Path.Combine(folder, "toolchains");
    }

    internal static Release? ReleaseFor(string? id) => id is null ? null : Releases.FirstOrDefault(release => release.Id == id);

    internal static ManagedNativeToolchain? Installed(string? id) => Available && ReleaseFor(id) is { } release
        ? Find(InstallFolder, release) : null;

    internal static ManagedNativeToolchain? Find(string folder) => Find(folder, Reference);

    internal static ManagedNativeToolchain? Find(string folder, Release release)
    {
        ManagedNativeToolchain candidate = new(Path.Combine(folder, release.DirectoryName)) { Definition = release };
        return candidate.Complete && File.Exists(Path.Combine(candidate.Launchers, "xrepo.cmd")) ? candidate : null;
    }

    private bool Complete => File.Exists(XmakeExecutable) && File.Exists(Path.Combine(XmakeBin, "xrepo.bat"))
        && File.Exists(Path.Combine(XmakeBin, "LICENSE.md"))
        && (Definition.IsLlvm
            ? File.Exists(Path.Combine(LlvmRoot, "LICENSE.TXT")) && File.Exists(Path.Combine(LlvmRoot, "share", "libc++", "v1", "std.cppm"))
                && LlvmPrograms.All(tool => File.Exists(Path.Combine(LlvmBin, tool + ".exe")))
            : File.Exists(CompilerExecutable) && File.Exists(Path.Combine(LlvmBin, "gcc.exe")) && File.Exists(Path.Combine(LlvmBin, "gdb.exe")));

    private static readonly string[] LlvmPrograms = ["clang", "clang++", "clangd", "clang-scan-deps", "clang-format", "clang-tidy", "lldb-dap"];

    internal IReadOnlyDictionary<string, string> TerminalVariables(Func<string, string?> inherited)
    {
        Dictionary<string, string> variables = new(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = WithToolsOnPath(inherited("PATH"), Definition.IsLlvm ? inherited(Clangd.LlvmBinVariable) : LlvmBin,
                Parent(inherited(XmakeService.ExecutableVariable))),
        };
        Default(XmakeService.ExecutableVariable, XmakeExecutable);
        if (!Definition.IsLlvm)
        {
            variables[GccRootVariable] = LlvmRoot;
            return variables;
        }
        Default(Clangd.LlvmBinVariable, LlvmBin);
        string llvm = variables.GetValueOrDefault(Clangd.LlvmBinVariable) ?? inherited(Clangd.LlvmBinVariable) ?? LlvmBin;
        if (PathNames.Same(llvm, LlvmBin))
        {
            Default(LlvmRootVariable, LlvmRoot);
            Default(Clangd.ExecutableVariable, Path.Combine(LlvmBin, "clangd.exe"));
            Default(ModuleScanner.ExecutableVariable, Path.Combine(LlvmBin, "clang-scan-deps.exe"));
            Default(LldbDiscovery.AdapterVariable, Path.Combine(LlvmBin, "lldb-dap.exe"));
        }
        return variables;

        void Default(string variable, string value)
        {
            if (string.IsNullOrWhiteSpace(inherited(variable)))
            {
                variables[variable] = value;
            }
        }
        static string? Parent(string? file) => file is not null && Path.IsPathFullyQualified(file) ? Path.GetDirectoryName(file) : null;
    }

    private string WithToolsOnPath(string? path, params string?[] preferred) => string.Join(Path.PathSeparator,
        preferred.OfType<string>().Where(directory => Path.IsPathFullyQualified(directory) && !PathNames.Same(directory, XmakeBin))
            .Concat([Launchers, XmakeBin, LlvmBin])
            .Concat((path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase));

    internal static Task<ManagedNativeToolchain> InstallAsync(Release release, IProgress<string> progress, CancellationToken cancel) =>
        Available ? InstallAsync(InstallFolder, release, release.Assets, Http, progress, cancel)
            : throw new PlatformNotSupportedException("The managed native toolchain is available on Windows x64.");

    internal static Task<ManagedNativeToolchain> InstallAsync(string folder, IReadOnlyList<Asset> assets, HttpClient http,
        IProgress<string> progress, CancellationToken cancel) => InstallAsync(folder, Reference, assets, http, progress, cancel);

    internal static async Task<ManagedNativeToolchain> InstallAsync(string folder, Release release, IReadOnlyList<Asset> assets, HttpClient http,
        IProgress<string> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(folder);
        string lockName = release.Id == ReferenceId ? "install.lock" : release.DirectoryName + ".lock";
        using FileStream installing = new(Path.Combine(folder, lockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (Find(folder, release) is { } existing)
        {
            return existing;
        }

        string destination = Path.Combine(folder, release.DirectoryName);
        if (Directory.Exists(destination) || File.Exists(destination))
        {
            throw new IOException($"The toolchain folder already exists with incomplete contents: {destination}");
        }
        string staging = Path.Combine(folder, $".pitstop-toolchain-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            ManagedNativeToolchain unpacked = new(Path.Combine(staging, release.DirectoryName)) { Definition = release };
            Directory.CreateDirectory(unpacked.Folder);
            foreach (Asset asset in assets)
            {
                string archive = Path.Combine(staging, "download.zip");
                await DownloadAsync(asset, archive, http, progress, cancel).ConfigureAwait(false);
                progress.Report($"Extracting {asset.Name}…");
                using (ZipArchive zip = ZipFile.OpenRead(archive))
                {
                    if (zip.Entries.Count > 20_000 || zip.Entries.Sum(entry => entry.Length) > MostUnpacked
                        || zip.Entries.Any(entry => (entry.ExternalAttributes & 0xF0000000) == 0xA0000000
                            || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0))
                    {
                        throw new InvalidDataException($"The {asset.Name} archive exceeds the allowed size or contains links.");
                    }
                    await zip.ExtractToDirectoryAsync(unpacked.Folder, overwriteFiles: false, cancel).ConfigureAwait(false);
                }
                File.Delete(archive);
            }
            if (!unpacked.Complete)
            {
                throw new InvalidDataException("The archives did not contain all required compiler, debugger and Xmake files.");
            }
            // PowerShell otherwise finds xrepo.ps1 first, which can be blocked by its execution policy.
            Directory.CreateDirectory(unpacked.Launchers);
            AtomicFile.Write(Path.Combine(unpacked.Launchers, "xrepo.cmd"), "@\"%~dp0..\\xmake\\xrepo.bat\" %*\r\n"u8);
            cancel.ThrowIfCancellationRequested();
            Directory.Move(unpacked.Folder, destination);
            return new ManagedNativeToolchain(destination) { Definition = release };
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    private static async Task DownloadAsync(Asset asset, string archive, HttpClient http, IProgress<string> progress, CancellationToken cancel)
    {
        progress.Report($"Downloading {asset.Name}…");
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        using HttpRequestMessage request = OutboundHttp.Request(HttpMethod.Get, asset.Url);
        using HttpResponseMessage answer = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        answer.EnsureSuccessStatusCode();
        if (answer.RequestMessage?.RequestUri is { Scheme: not "https" } || answer.Content.Headers.ContentLength is { } expected && expected != asset.Bytes)
        {
            throw new InvalidDataException($"The {asset.Name} download did not match its expected source or size.");
        }
        await using Stream source = await answer.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        await using FileStream file = new(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        long received = 0;
        long lastReport = 0;
        while (await source.ReadAsync(buffer, limit.Token).ConfigureAwait(false) is var count and > 0)
        {
            received += count;
            if (received > asset.Bytes)
            {
                throw new InvalidDataException($"The {asset.Name} download exceeded its advertised size.");
            }
            hash.AppendData(buffer, 0, count);
            await file.WriteAsync(buffer.AsMemory(0, count), limit.Token).ConfigureAwait(false);
            if (received - lastReport >= 4 * 1024 * 1024)
            {
                progress.Report($"Downloading {asset.Name} · {Sizes.Said(received)} of {Sizes.Said(asset.Bytes)}");
                lastReport = received;
            }
        }
        if (received != asset.Bytes || Convert.ToHexStringLower(hash.GetHashAndReset()) != asset.Sha256)
        {
            throw new InvalidDataException($"The {asset.Name} archive failed the SHA-256 or size check.");
        }
    }

    internal sealed record Asset(string Name, Uri Url, long Bytes, string Sha256);

    internal sealed record Release(string Id, string DirectoryName, string Family, string Version, string ArchiveRoot, Asset Compiler)
    {
        internal bool IsLlvm => Family == "LLVM-MinGW";
        internal string Name => $"{Family} {Version}";
        internal IReadOnlyList<Asset> Assets => [Compiler, XmakeAsset];
        internal long DownloadSize => Compiler.Bytes + XmakeAsset.Bytes;
    }

    private static Release Llvm(string version, string tag, long bytes, string sha256, string? id = null)
    {
        string folder = $"llvm-mingw-{version}-xmake-3.1.2-win-x64";
        string archiveRoot = $"llvm-mingw-{tag}-ucrt-x86_64";
        return new(id ?? folder, folder, "LLVM-MinGW", version, archiveRoot,
            new("LLVM-MinGW", new Uri($"https://github.com/mstorsjo/llvm-mingw/releases/download/{tag}/{archiveRoot}.zip"), bytes, sha256));
    }

    private static Release Gcc(string version, string revision, long bytes, string sha256)
    {
        string folder = $"gcc-{version}-winlibs-{revision}-xmake-3.1.2-win-x64";
        string tag = $"{version}posix-14.0.0-ucrt-{revision}";
        string zip = $"winlibs-x86_64-posix-seh-gcc-{version}-mingw-w64ucrt-14.0.0-{revision}.zip";
        return new(folder, folder, "GCC", version, "mingw64",
            new("WinLibs GCC", new Uri($"https://github.com/brechtsanders/winlibs_mingw/releases/download/{tag}/{zip}"), bytes, sha256));
    }
}
