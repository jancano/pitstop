using Pitstop.Core;
using Pitstop.Modules;
using Pitstop.NativeDebug;
using Pitstop.Xmake;

namespace Pitstop.App.Settings;

public sealed partial record NativeToolPaths
{
    internal ManagedNativeToolchain? Download { get; init; }
    public string? Compiler { get; init; }
    public string? Xmake { get; init; }
    public string? Xrepo { get; init; }
    public string? CMake { get; init; }
    public string? Ninja { get; init; }
    public string? LlvmBin { get; init; }
    public string? Clang { get; init; }
    public string? Clangd { get; init; }
    public string? ScanDeps { get; init; }
    public string? Format { get; init; }
    public string? Tidy { get; init; }
    public string? LldbDap { get; init; }

    internal string? XmakeExecutable => Xmake ?? Environment.GetEnvironmentVariable(XmakeService.ExecutableVariable)
        ?? ManagedNativeToolchain.Current?.XmakeExecutable;

    internal string? LlvmDirectory => LlvmBin ?? Environment.GetEnvironmentVariable(Pitstop.Cpp.Clangd.LlvmBinVariable)
        ?? ManagedNativeToolchain.Current?.LlvmBin;

    internal NativeToolPaths WithDownloadDefaults(ManagedNativeToolchain download) => this with
    {
        Download = download,
        Compiler = Compiler ?? download.CompilerExecutable,
        Xmake = Xmake ?? download.XmakeExecutable,
        LlvmBin = LlvmBin ?? (download.Definition.IsLlvm ? download.LlvmBin : null),
    };

    internal static string Tool(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    internal static NativeToolPaths FromCompiler(string compiler)
    {
        string? directory = Path.GetDirectoryName(compiler);
        return new() { Compiler = compiler, LlvmBin = Sibling("clangd") is not null ? directory : null, Clang = Sibling("clang") };

        string? Sibling(string name) => directory is not null && Path.Combine(directory, Tool(name)) is { } path && File.Exists(path) ? path : null;
    }

    internal NativeToolPaths PreferProfileTools()
    {
        if (LlvmBin is not { } bin || !Path.IsPathFullyQualified(bin))
        {
            return this;
        }
        return this with
        {
            Clangd = Clangd ?? Sibling("clangd"),
            ScanDeps = ScanDeps ?? Sibling("clang-scan-deps"),
            LldbDap = LldbDap ?? Sibling("lldb-dap"),
        };

        string? Sibling(string name)
        {
            string path = Path.Combine(bin, Tool(name));
            return File.Exists(path) ? path : null;
        }
    }

    internal static IEnumerable<string> InstalledCompilers(string? llvm)
    {
        List<string> directories = [.. Programs.PathFolders().Where(Path.IsPathFullyQualified)];
        if (llvm is not null && Path.IsPathFullyQualified(llvm))
        {
            directories.Insert(0, llvm);
        }
        if (OperatingSystem.IsWindows())
        {
            directories.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LLVM", "bin"));
            string drive = Path.GetPathRoot(Environment.SystemDirectory)!;
            foreach (string variant in new[] { "ucrt64", "mingw64", "clang64" })
            {
                directories.Add(Path.Combine(drive, "msys64", variant, "bin"));
            }
            string host = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
                == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
            string[] programs = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)];
            foreach (string root in programs.Where(Path.IsPathFullyQualified).Distinct(PathNames.Comparer))
            {
                foreach (string release in Subdirectories(Path.Combine(root, "Microsoft Visual Studio")))
                {
                    foreach (string edition in Subdirectories(release))
                    {
                        string msvc = Path.Combine(edition, "VC", "Tools", "MSVC");
                        directories.AddRange(Subdirectories(msvc).Select(version => Path.Combine(version, "bin", host == "arm64" ? "Hostarm64" : "Hostx64", host)));
                    }
                }
            }
        }
        string[] names = OperatingSystem.IsWindows() ? ["clang++", "g++", "cl"] : ["clang++", "g++"];
        return directories.Distinct(PathNames.Comparer)
            .SelectMany(directory => names.Select(name => Path.Combine(directory, Tool(name))))
            .Where(File.Exists).Take(32);

        static string[] Subdirectories(string folder)
        {
            try
            {
                return Directory.Exists(folder) ? Directory.EnumerateDirectories(folder).Take(32).ToArray() : [];
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
    }

    internal static string CompilerName(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        return name switch
        {
            "clang" or "clang++" => "Clang",
            "gcc" or "g++" => "GCC",
            "cl" => "MSVC",
            _ => Path.GetFileName(path),
        };
    }

    internal static async Task<string?> CompilerVersionAsync(string path, Func<string, bool> allowed, CancellationToken cancel)
    {
        try
        {
            if (!allowed(PathNames.Canonical(path)))
            {
                return null;
            }
            string kind = CompilerName(path);
            if (kind == "MSVC" && OperatingSystem.IsWindows()
                && System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion is { Length: > 0 } metadata)
            {
                return $"MSVC {metadata}";
            }
            if (kind is not ("Clang" or "GCC"))
            {
                return null;
            }
            ChildResult result = await Read(["--version"]).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                return null;
            }
            System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(result.Output,
                @"\bclang version (\d+\.\d+(?:\.\d+){0,2})\b", System.Text.RegularExpressions.RegexOptions.NonBacktracking);
            if (match.Success)
            {
                return $"Clang {match.Groups[1].Value}";
            }
            if (kind == "GCC")
            {
                result = await Read(["-dumpfullversion"]).ConfigureAwait(false);
                return result.Succeeded && Version.TryParse(result.Output.Trim(), out Version? version) ? $"GCC {version}" : null;
            }
            return null;

            Task<ChildResult> Read(string[] args) => ChildProcesses.RunAsync(ChildProcesses.Command(path, args, Path.GetTempPath()),
                limit: TimeSpan.FromSeconds(3), cancel: cancel, mostOutput: 4096);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    internal IReadOnlyDictionary<string, string>? TerminalVariables(Func<string, string?> inherited)
    {
        ManagedNativeToolchain? managed = Download ?? ManagedNativeToolchain.Current;
        Dictionary<string, string> overrides = new(StringComparer.OrdinalIgnoreCase);
        Add(XmakeService.ExecutableVariable, Xmake);
        Add(Pitstop.Cpp.Clangd.LlvmBinVariable, LlvmBin);
        Add(Pitstop.Cpp.Clangd.ExecutableVariable, Clangd);
        Add(ModuleScanner.ExecutableVariable, ScanDeps);
        Add(LldbDiscovery.AdapterVariable, LldbDap);
        if (LlvmBin is { } bin && Path.IsPathFullyQualified(bin) && Directory.Exists(bin))
        {
            Add(ManagedNativeToolchain.LlvmRootVariable, Directory.GetParent(bin)?.FullName);
        }
        string?[] paths = [Parent(Compiler), LlvmBin, Parent(Xmake), Parent(Xrepo), Parent(CMake), Parent(Ninja)];
        IReadOnlyDictionary<string, string>? defaults = managed?.TerminalVariables(name => overrides.GetValueOrDefault(name) ?? inherited(name));
        if (defaults is null && overrides.Count == 0 && paths.All(path => path is null))
        {
            return null;
        }
        Dictionary<string, string> variables = new(defaults ?? overrides, StringComparer.OrdinalIgnoreCase);
        foreach ((string name, string value) in overrides)
        {
            variables[name] = value;
        }
        string[] existing = (variables.GetValueOrDefault("PATH") ?? inherited("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        variables["PATH"] = string.Join(Path.PathSeparator, paths.OfType<string>()
            .Where(path => Path.IsPathFullyQualified(path) && Directory.Exists(path) && (managed is null || !PathNames.Same(path, managed.XmakeBin)))
            .Concat(existing).Distinct(PathNames.Comparer));
        return variables;

        static string? Parent(string? path) => path is not null && Path.IsPathFullyQualified(path) && File.Exists(path) ? Path.GetDirectoryName(path) : null;
        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value) && Path.IsPathFullyQualified(value))
            {
                overrides[name] = value;
            }
        }
    }

    internal static string? Find(string name, string? explicitPath, params string?[] directories)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return Path.IsPathFullyQualified(explicitPath) && File.Exists(explicitPath) ? PathNames.Canonical(explicitPath)
                : throw new IOException($"Choose the full path of an installed {name} executable. Could not find {explicitPath}.");
        }
        string file = Tool(name);
        return directories.OfType<string>().Where(Path.IsPathFullyQualified).Select(directory => Path.Combine(directory, file))
            .FirstOrDefault(File.Exists) ?? Programs.OnPath(file);
    }
}
