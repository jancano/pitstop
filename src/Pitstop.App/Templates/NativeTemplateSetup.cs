using System.Collections.Immutable;
using Pitstop.App.Settings;
using Pitstop.App.State;
using Pitstop.Core;
using Pitstop.CMake;
using Pitstop.Cpp;
using Pitstop.Templates;
using Pitstop.Xmake;
using NativeCatalog = Pitstop.Templates.TemplateCatalog;

namespace Pitstop.App.Templates;

public sealed record NativeTemplateSetup(NativeCatalog Catalog, TemplateEnvironment Environment, string Toolchain)
{
    internal TemplateEnvironment? CMakeEnvironment { get; init; }
    internal string CMakeToolchain { get; init; } = "Check CMake and Ninja in Native Toolchains.";

    internal TemplateEnvironment EnvironmentFor(TemplateManifest manifest) => manifest.BuildSystem == CMakeWorkspace.Id
        ? CMakeEnvironment ?? Environment with { VerifiedStandards = ImmutableHashSet<string>.Empty, Capabilities = ImmutableHashSet<string>.Empty }
        : Environment;

    public static Task<NativeTemplateSetup> LoadAsync(CancellationToken cancel) =>
        LoadAsync(new NativeToolPaths(), _ => true, cancel);

    internal static async Task<NativeTemplateSetup> LoadAsync(NativeToolPaths tools, Func<string, bool> allowed, CancellationToken cancel)
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, "native-templates");
        NativeCatalog catalog = NativeCatalog.Discover([Path.Combine(bundled, "xmake"), Path.Combine(bundled, "cmake"),
            Path.Combine(StateStore.DefaultRoot, "templates")], cancel);
        using FileStream data = File.OpenRead(Path.Combine(bundled, "catalogs", "language-standards.json"));
        LanguageStandards standards = LanguageStandards.Read(data);
        TemplateEnvironment pending = new(standards, ImmutableHashSet<string>.Empty, ImmutableHashSet<string>.Empty, ImmutableHashSet<string>.Empty);
        Task<(TemplateEnvironment Environment, string Status)> cmake = DiscoverCMakeAsync();
        NativeTemplateSetup xmakeSetup = await DiscoverXmakeAsync().ConfigureAwait(false);
        (TemplateEnvironment environment, string status) = await cmake.ConfigureAwait(false);
        return xmakeSetup with { CMakeEnvironment = environment, CMakeToolchain = status };

        async Task<NativeTemplateSetup> DiscoverXmakeAsync()
        {
            try
            {
                string scratch = Path.GetTempPath();
                string? xmakePath = NativeToolPaths.Find("xmake", tools.XmakeExecutable);
                string? llvmBin = tools.LlvmDirectory;
                string? configured = tools.Clangd ?? System.Environment.GetEnvironmentVariable(Clangd.ExecutableVariable);
                string? stock = OperatingSystem.IsWindows()
                    ? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles), "LLVM", "bin") : null;
                string? clangdPath = NativeToolPaths.Find("clangd", configured ?? (llvmBin is null ? null : Path.Combine(llvmBin, NativeToolPaths.Tool("clangd"))), stock);
                Guard(xmakePath);
                Guard(clangdPath);
                XmakeInstallation xmake = await new XmakeService(xmakePath).DiscoverAsync(scratch, cancel).ConfigureAwait(false);
                ClangdInstallation llvm = await Clangd.DiscoverAsync(scratch, clangdPath, llvmBin, cancel).ConfigureAwait(false);
                string? clang = tools.Clang is null ? llvm.Clang : NativeToolPaths.Find("clang", tools.Clang);
                Guard(clang);
                if (!OperatingSystem.IsWindows() || xmake.Version != new Version(3, 1, 2) || llvm.Version != new Version(23, 1, 6)
                    || clang is null || !llvm.Modules)
                {
                    return new(catalog, pending, "Template capabilities are unknown. Select Xmake 3.1.2 and LLVM-MinGW 23.1.6 on Windows x64.");
                }
                ChildResult compiler = await ChildProcesses.RunAsync(ChildProcesses.Command(clang, ["--version"], scratch),
                    limit: TimeSpan.FromSeconds(10), cancel: cancel).ConfigureAwait(false);
                if (!compiler.Succeeded || !compiler.Output.Contains("clang version 23.1.6 ", StringComparison.Ordinal)
                    || !compiler.Output.Contains("Target: x86_64-w64-windows-gnu", StringComparison.Ordinal))
                {
                    return new(catalog, pending, "The clang beside clangd did not identify itself as the Windows x64 LLVM-MinGW 23.1.6 compiler.");
                }
                ImmutableHashSet<string>.Builder supported = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
                foreach (LanguageStandard standard in standards.Entries.Where(item => item.Language is "c" or "cpp"))
                {
                    string language = standard.Language == "c" ? "c" : "c++";
                    ChildResult probe = await ChildProcesses.RunAsync(ChildProcesses.Command(clang,
                        ["-x", language, $"-std={standard.Id}", "-Werror", "-fsyntax-only", "-"], scratch),
                        "int main(void) { return 0; }\n", limit: TimeSpan.FromSeconds(10), cancel: cancel).ConfigureAwait(false);
                    if (probe.Succeeded)
                    {
                        supported.Add(standard.Id);
                    }
                }
                string sdk = Path.GetDirectoryName(Path.GetDirectoryName(clang))!;
                ImmutableHashSet<string> features = ImmutableHashSet.Create(StringComparer.Ordinal, "cpp.modules");
                if (File.Exists(Path.Combine(sdk, "share", "libc++", "v1", "std.cppm")))
                {
                    features = features.Add("cpp.std-module");
                }
                return new(catalog, new(standards, supported.ToImmutable(), features, ImmutableHashSet.Create("llvm-mingw")),
                    "Xmake 3.1.2 · LLVM-MinGW 23.1.6 · Windows x64");
            }
            catch (Exception error) when (error is XmakeException or IOException or ClangdException or TimeoutException)
            {
                return new(catalog, pending, error.Message);
            }
        }

        async Task<(TemplateEnvironment, string)> DiscoverCMakeAsync()
        {
            try
            {
                string directory = Path.GetTempPath();
                CMakeService service = new(tools.CMake, tools.Ninja);
                string cmakePath = service.FindCMake();
                string ninjaPath = service.FindNinja();
                Guard(cmakePath);
                Guard(ninjaPath);
                CMakeInstallation installation = await new CMakeService(cmakePath, ninjaPath).DiscoverAsync(directory, cancel).ConfigureAwait(false);
                string? clang = tools.Clang ?? (tools.LlvmDirectory is { } bin ? Path.Combine(bin, NativeToolPaths.Tool("clang")) : null);
                if (clang is null || !Path.IsPathFullyQualified(clang) || !File.Exists(clang))
                {
                    return (pending, "Select the LLVM-MinGW profile to enable CMake language templates.");
                }
                Guard(clang);
                ChildResult compiler = await ChildProcesses.RunAsync(ChildProcesses.Command(clang, ["--version"], directory),
                    limit: TimeSpan.FromSeconds(10), cancel: cancel).ConfigureAwait(false);
                if (!OperatingSystem.IsWindows() || !compiler.Succeeded
                    || !compiler.Output.Contains("clang version 23.1.6 ", StringComparison.Ordinal)
                    || !compiler.Output.Contains("Target: x86_64-w64-windows-gnu", StringComparison.Ordinal))
                {
                    return (pending, "CMake templates require the verified Windows x64 LLVM-MinGW 23.1.6 profile.");
                }
                bool latestLanguage = Version.Parse(installation.CMake.Version.Split('-', 2)[0]) >= new Version(4, 3);
                ImmutableHashSet<string> supported = ImmutableHashSet.Create(StringComparer.Ordinal, "c17", "c++17", "c++23");
                if (latestLanguage)
                {
                    supported = supported.Add("c++26");
                }
                return (new(standards, supported, ImmutableHashSet.Create("cpp.modules"), ImmutableHashSet.Create("llvm-mingw")),
                    $"CMake {installation.CMake.Version} · Ninja {installation.Ninja.Version} · LLVM-MinGW 23.1.6");
            }
            catch (Exception error) when (error is CMakeException or IOException or UnauthorizedAccessException or TimeoutException)
            {
                return (pending, error.Message);
            }
        }

        void Guard(string? tool)
        {
            if (tool is not null && !allowed(PathNames.Canonical(tool)))
            {
                throw new IOException("Trust the current workspace before probing tools it contains.");
            }
        }
    }
}
