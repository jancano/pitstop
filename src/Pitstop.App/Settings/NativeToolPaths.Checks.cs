using System.Text.Json;
using System.Text.RegularExpressions;
using Pitstop.Core;
using Pitstop.CMake;
using Pitstop.Cpp;
using Pitstop.Modules;
using Pitstop.NativeDebug;
using Pitstop.Xmake;

namespace Pitstop.App.Settings;

internal sealed record NativeToolCheck(string? Path, string Message, bool Failed = false, string? Detail = null);

public sealed partial record NativeToolPaths
{
    internal async Task<IReadOnlyDictionary<string, NativeToolCheck>> InspectAsync(Func<string, bool> allowed, CancellationToken cancel)
    {
        Dictionary<string, NativeToolCheck> results = new(StringComparer.Ordinal);
        string scratch = Directory.CreateTempSubdirectory("pitstop-native-tools-").FullName;
        try
        {
            string? bin = LlvmDirectory;
            CMakeService cmake = new(CMake, Ninja);
            await Check(nameof(CMake), cmake.FindCMake, program => Banner(program, ["--version"])).ConfigureAwait(false);
            await Check(nameof(Ninja), cmake.FindNinja, program => Banner(program, ["--version"])).ConfigureAwait(false);
            string? xmake = await Check(nameof(Xmake), () => Resolve("xmake", XmakeExecutable), async program =>
            {
                XmakeInstallation installation = await new XmakeService(program).DiscoverAsync(scratch, cancel).ConfigureAwait(false);
                return installation.BuildVersion;
            }).ConfigureAwait(false);
            await Check(nameof(Xrepo), () =>
            {
                string? beside = xmake is null ? null : Path.GetDirectoryName(xmake);
                string? program = Resolve("xrepo", Xrepo, beside);
                string? batch = beside is null ? null : Path.Combine(beside, "xrepo.bat");
                return program ?? (OperatingSystem.IsWindows() && File.Exists(batch) ? batch : null);
            }, async program =>
            {
                if (OperatingSystem.IsWindows() && Path.GetExtension(program).Equals(".bat", StringComparison.OrdinalIgnoreCase))
                {
                    string launcher = Checked(Resolve("xmake", Path.Combine(Path.GetDirectoryName(program)!, "xmake.exe")), allowed);
                    return await Banner(launcher, ["lua", "private.xrepo", "--version"]).ConfigureAwait(false);
                }
                return await Banner(program, ["--version"]).ConfigureAwait(false);
            }).ConfigureAwait(false);

            string? stock = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LLVM", "bin") : null;
            string? clangd = await Check(nameof(Clangd), () => Resolve("clangd", Clangd
                ?? Environment.GetEnvironmentVariable(Pitstop.Cpp.Clangd.ExecutableVariable)
                ?? (bin is not null ? Path.Combine(bin, Tool("clangd")) : null), stock), async program =>
            {
                ClangdInstallation installation = await Pitstop.Cpp.Clangd.DiscoverAsync(scratch, program, bin, cancel).ConfigureAwait(false);
                return installation.Modules ? $"{installation.Version} · Module flag available" : installation.Version.ToString();
            }).ConfigureAwait(false);
            if (bin is null && clangd is not null)
            {
                bin = Path.GetDirectoryName(clangd);
            }
            await Check(nameof(Compiler), BuildCompiler, async program =>
                await CompilerVersionAsync(program, allowed, cancel).ConfigureAwait(false) ?? "Found").ConfigureAwait(false);
            await Check(nameof(Clang), () => Resolve("clang", Clang, bin), program => Banner(program, ["--version"])).ConfigureAwait(false);
            await Check(nameof(ScanDeps), () => Resolve("clang-scan-deps", ScanDeps
                ?? Environment.GetEnvironmentVariable(ModuleScanner.ExecutableVariable), bin), async program =>
            {
                string database = Path.Combine(scratch, "compile_commands.json");
                AtomicFile.Write(database, "[]"u8);
                ChildResult scan = await RunToolAsync(program, ["-format=p1689", "-j", "1", $"-compilation-database={database}"],
                    scratch, TimeSpan.FromSeconds(10), cancel).ConfigureAwait(false);
                if (scan.Succeeded)
                {
                    using JsonDocument format = JsonDocument.Parse(scan.Output);
                    if (JsonMembers.Value(format.RootElement, "rules") is { ValueKind: JsonValueKind.Array })
                    {
                        return "P1689 probe succeeded";
                    }
                }
                throw new IOException("P1689 probe failed");
            }).ConfigureAwait(false);
            await Check(nameof(Format), () => Resolve("clang-format", Format, bin), program => Banner(program, ["--version"])).ConfigureAwait(false);
            await Check(nameof(Tidy), () => Resolve("clang-tidy", Tidy, bin), program => Banner(program, ["--version"])).ConfigureAwait(false);
            await Check(nameof(LldbDap), () => Resolve("lldb-dap", LldbDap ?? Environment.GetEnvironmentVariable(LldbDiscovery.AdapterVariable), bin)
                ?? (stock is null ? null : Existing(Path.Combine(stock, Tool("lldb-dap")))), async program =>
            {
                LldbInstallation installation = await LldbDiscovery.DiscoverAsync(program, bin, cancel, allowed).ConfigureAwait(false);
                return $"LLDB {installation.LldbVersion}";
            }).ConfigureAwait(false);
            results[nameof(LlvmBin)] = bin switch
            {
                null => new(null, "Not found", Failed: true),
                _ when !Path.IsPathFullyQualified(bin) => new(null, "Use an absolute folder path", Failed: true),
                _ when !Directory.Exists(bin) => new(null, "Folder not found", Failed: true),
                _ => new(bin, "Found", Detail: LlvmComponents(bin)),
            };
            return results;
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }

        async Task<string?> Check(string name, Func<string?> resolve, Func<string, Task<string>> inspect)
        {
            cancel.ThrowIfCancellationRequested();
            string? path = null;
            try
            {
                path = Checked(resolve(), allowed);
                string message = await inspect(path).ConfigureAwait(false);
                results[name] = new(path, FirstLine(message), Detail: message);
            }
            catch (Exception error) when (error is CMakeException || ToolFailure(error))
            {
                string message = error is NativeDebugException { Failure: NativeDebugFailure.MissingRuntime }
                    ? "LLDB runtime DLLs are missing" : FirstLine(error.Message);
                results[name] = new(path, message, Failed: true, Detail: error.Message);
            }
            return path;
        }

        async Task<string> Banner(string program, string[] args)
        {
            ChildResult result = await RunToolAsync(program, args, scratch, TimeSpan.FromSeconds(10), cancel).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                throw new IOException("Version check failed. " + FirstLine(string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error));
            }
            Match version = Regex.Match(result.Output, @"\b(?:version|xrepo)\s+(\d+(?:\.\d+){1,2})",
                RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
            return version.Success ? version.Groups[1].Value : "Found";
        }
    }

    internal async Task<NativeToolCheck> TestBuildAsync(Func<string, bool> allowed, CancellationToken cancel)
    {
        string? compiler = null;
        try
        {
            compiler = Checked(BuildCompiler(), allowed);
            string scratch = Directory.CreateTempSubdirectory("pitstop-toolchain-build-").FullName;
            try
            {
                AtomicFile.Write(Path.Combine(scratch, "main.cpp"),
                    "#include <vector>\nint answer();\nint main() { std::vector<int> results{answer()}; return results.front() == 42 ? 0 : 1; }\n"u8);
                AtomicFile.Write(Path.Combine(scratch, "answer.cpp"), "int answer() { return 42; }\n"u8);
                string output = OperatingSystem.IsWindows() ? "sample.exe" : "sample";
                string driver = Path.GetFileNameWithoutExtension(compiler);
                bool msvc = OperatingSystem.IsWindows() && (driver.Equals("cl", StringComparison.OrdinalIgnoreCase)
                    || driver.Equals("clang-cl", StringComparison.OrdinalIgnoreCase));
                string[] args = msvc ? ["/nologo", "/EHsc", "/std:c++17", "main.cpp", "answer.cpp", $"/Fe:{output}"]
                    : ["-std=c++17", "main.cpp", "answer.cpp", "-o", output];
                Dictionary<string, string> variables = new()
                {
                    ["PATH"] = Programs.FirstOnPath(Environment.GetEnvironmentVariable("PATH") ?? "", Path.GetDirectoryName(compiler)!),
                };
                ChildResult result = await ChildProcesses.RunAsync(ChildProcesses.Command(compiler, args, scratch, variables),
                    limit: TimeSpan.FromSeconds(20), cancel: cancel, mostOutput: 64 * 1024).ConfigureAwait(false);
                if (result.Succeeded && File.Exists(Path.Combine(scratch, output)))
                {
                    return new(compiler, "C++17 sample compiled and linked.");
                }
                string diagnostic = $"{result.Error.Trim()}\n{result.Output.Trim()}".Trim();
                string? errorLine = diagnostic.Split('\n').FirstOrDefault(line =>
                    line.Contains("error", StringComparison.OrdinalIgnoreCase) || line.Contains("undefined reference", StringComparison.OrdinalIgnoreCase));
                string message = diagnostic.Length == 0 ? "Test build did not produce an executable."
                    : $"Test build failed. {FirstLine(errorLine ?? diagnostic)}";
                return new(compiler, message, Failed: true, Detail: diagnostic);
            }
            finally
            {
                Directory.Delete(scratch, recursive: true);
            }
        }
        catch (Exception error) when (ToolFailure(error))
        {
            return new(compiler, FirstLine(error.Message), Failed: true, Detail: error.Message);
        }
    }

    private string? BuildCompiler() => Compiler is { } configured ? Resolve("C++ compiler", configured)
        : InstalledCompilers(LlvmDirectory).FirstOrDefault();

    private static Task<ChildResult> RunToolAsync(string program, string[] arguments, string folder, TimeSpan limit, CancellationToken cancel) =>
        ChildProcesses.RunAsync(ChildProcesses.Command(program, arguments, folder),
            limit: limit, cancel: cancel, mostOutput: 64 * 1024);

    private static string? Resolve(string name, string? configured, params string?[] folders)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return Find(name, null, folders);
        }
        if (!Path.IsPathFullyQualified(configured))
        {
            throw new IOException("Use an absolute executable path");
        }
        return Existing(configured) ?? throw new IOException("Not found at the configured path");
    }

    private static string? Existing(string path) => File.Exists(path) ? path : null;

    private static string Checked(string? path, Func<string, bool> allowed)
    {
        if (path is null)
        {
            throw new IOException("Not found");
        }
        string canonical = PathNames.Canonical(path);
        return allowed(canonical) ? canonical : throw new IOException("Trust the workspace before probing this tool");
    }

    private static bool ToolFailure(Exception error) => error is IOException or UnauthorizedAccessException or TimeoutException
        or System.ComponentModel.Win32Exception or XmakeException or NativeDebugException or ClangdException or ArgumentException or JsonException;

    private static string FirstLine(string output)
    {
        string plain = Regex.Replace(output, @"\x1b\[[0-?]*[ -/]*[@-~]", "", RegexOptions.NonBacktracking);
        string? line = plain.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return line is null ? "Found" : line.Length <= 150 ? line : line[..147] + "…";
    }

    private static string? LlvmComponents(string bin)
    {
        string? root = Path.GetDirectoryName(bin);
        if (root is null)
        {
            return null;
        }
        string standard = Path.Combine(root, "share", "libc++", "v1", "std.cppm");
        string sdk = Path.Combine(root, "include", "windows.h");
        return string.Join("\n", new[] { Existing(standard), Existing(sdk) }.OfType<string>());
    }
}
