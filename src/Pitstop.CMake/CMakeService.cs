using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pitstop.Core;
using Pitstop.ProjectSystem;

namespace Pitstop.CMake;

public sealed partial class CMakeService(string? cmakeExecutable = null, string? ninjaExecutable = null)
{
    public const string ProjectFile = "CMakeLists.txt";
    public const string CMakeVariable = "PITSTOP_CMAKE";
    public const string NinjaVariable = "PITSTOP_NINJA";
    private static readonly TimeSpan ProbeLimit = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ConfigureLimit = TimeSpan.FromMinutes(5);

    public static bool IsWorkspace(string folder) => File.Exists(Path.Combine(folder, ProjectFile));
    public string FindCMake() => Executable(cmakeExecutable, CMakeVariable, "cmake", VisualStudioCMake);
    public string FindNinja() => Executable(ninjaExecutable, NinjaVariable, "ninja", null);

    public async Task<CMakeInstallation> DiscoverAsync(string scratch, CancellationToken cancel)
    {
        string cmake = FindCMake();
        string ninja = FindNinja();
        Task<ChildResult> capabilities = AskAsync(cmake, ["-E", "capabilities"], scratch, ProbeLimit, cancel);
        Task<ChildResult> ninjaVersion = AskAsync(ninja, ["--version"], scratch, ProbeLimit, cancel);
        await Task.WhenAll(capabilities, ninjaVersion).ConfigureAwait(false);
        using JsonDocument data = JsonDocument.Parse((await capabilities.ConfigureAwait(false)).Output);
        JsonElement? version = JsonMembers.Object(data.RootElement, "version");
        string? cmakeVersion = JsonMembers.Text(version, "string");
        if (!Version.TryParse(cmakeVersion?.Split('-', 2)[0], out Version? release) || release < new Version(3, 28)
            || !JsonMembers.Items(data.RootElement, "generators").Any(item => JsonMembers.Text(item, "name") == "Ninja"))
        {
            throw new CMakeException("The CMake executable must be version 3.28 or newer and support Ninja.");
        }
        string ninjaRelease = (await ninjaVersion.ConfigureAwait(false)).Output.Trim();
        Match numeric = VersionPrefix().Match(ninjaRelease);
        if (!numeric.Success || !Version.TryParse(numeric.Value, out Version? ninjaNumber) || ninjaNumber < new Version(1, 11))
        {
            throw new CMakeException("The Ninja executable must be version 1.11 or newer.");
        }
        return new(new(cmake, cmakeVersion!), new(ninja, ninjaRelease));
    }

    public async Task<ImmutableArray<CMakePreset>> ListPresetsAsync(string root, CMakeInstallation installation, bool build, CancellationToken cancel)
    {
        WorkspaceTrust.Check(root);
        if (!File.Exists(Path.Combine(root, "CMakePresets.json")) && !File.Exists(Path.Combine(root, "CMakeUserPresets.json")))
        {
            return [];
        }
        ChildResult result = await AskAsync(installation.CMake.Path,
            [build ? "--list-presets=build" : "--list-presets=configure"], root, ProbeLimit, cancel).ConfigureAwait(false);
        return [.. result.Output.Split('\n').Select(line => PresetLine().Match(line.TrimEnd('\r')))
            .Where(match => match.Success).Select(match => new CMakePreset(match.Groups[1].Value, match.Groups[2].Success ? match.Groups[2].Value : null))];
    }

    public async Task<CMakeWorkspace> ConfigureAsync(string root, CMakeProfile profile, string state, CancellationToken cancel,
        Action<string>? output = null)
    {
        WorkspaceTrust.Check(root);
        root = PathNames.Canonical(root);
        if (!IsWorkspace(root))
        {
            throw new CMakeException($"The source folder does not contain {ProjectFile}.");
        }
        profile = profile with { BuildDirectory = PathNames.Canonical(profile.BuildDirectory) };
        if (PathNames.Within(root, profile.BuildDirectory))
        {
            throw new CMakeException("Select a build directory outside the source directory or in a dedicated subfolder.");
        }
        ValidateProfile(profile);
        Directory.CreateDirectory(state);
        CMakeInstallation installation = await DiscoverAsync(state, cancel).ConfigureAwait(false);
        using IDisposable gate = await CMakeBuildTrees.EnterAsync(profile.BuildDirectory, cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        WorkspaceTrust.Check(root);
        EnsureCompatibleCache(root, profile);
        if (profile.BuildPreset is { } buildPreset)
        {
            CheckBuildPreset(root, profile, buildPreset);
        }
        string operation = CMakeFileApi.WriteQuery(profile.BuildDirectory);
        Stopwatch elapsed = Stopwatch.StartNew();
        await AskAsync(installation.CMake.Path, ConfigureArguments(root, profile, installation),
            root, ConfigureLimit, cancel, output).ConfigureAwait(false);
        TimeSpan configureTime = elapsed.Elapsed;
        cancel.ThrowIfCancellationRequested();
        WorkspaceTrust.Check(root);
        try
        {
            elapsed.Restart();
            CMakeWorkspace snapshot = CMakeFileApi.Read(root, profile, installation, operation, cancel);
            if (profile.ConfigurePreset is not null && CMakePresetBindings.Read(root) is { } presets)
            {
                snapshot = snapshot with { Inputs = [.. snapshot.Inputs.Concat(presets.Inputs).Distinct(PathNames.Comparer)] };
            }
            TimeSpan replyTime = elapsed.Elapsed;
            snapshot = await ReadCompilerTargetAsync(snapshot, state, cancel).ConfigureAwait(false);
            elapsed.Restart();
            CMakeWorkspace compiled = CMakeCompilation.Prepare(snapshot, state, operation, cancel);
            return compiled with { EvaluationTimes = new(configureTime, replyTime, elapsed.Elapsed) };
        }
        catch (Exception error) when (error is JsonException or IOException or ArgumentException or InvalidOperationException)
        {
            throw new CMakeException($"Could not read the evaluated CMake project. {error.Message}");
        }
    }

    private static async Task<CMakeWorkspace> ReadCompilerTargetAsync(CMakeWorkspace snapshot, string scratch, CancellationToken cancel)
    {
        CMakeCompiler? cpp = snapshot.Compilers.FirstOrDefault(compiler => compiler.Language == "CXX" && compiler.Id == "Clang");
        if (cpp is null || !Path.IsPathFullyQualified(cpp.Path))
        {
            return snapshot;
        }
        string resolved = PathNames.Canonical(cpp.Path);
        string executable = OperatingSystem.IsWindows() ? "clang++.exe" : "clang++";
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_LLVM_BIN");
        string? approved = snapshot.Profile.CppCompiler ?? (Path.IsPathFullyQualified(llvm ?? "") ? Path.Combine(llvm!, executable) : Programs.OnPath(executable));
        if (approved is null || !PathNames.Same(resolved, PathNames.Canonical(approved)) || PathNames.Within(resolved, snapshot.Root)
            || PathNames.Within(resolved, snapshot.BuildDirectory))
        {
            return snapshot;
        }
        try
        {
            WorkspaceTrust.Check(snapshot.Root);
            ChildResult identity = await AskAsync(resolved, ["--no-default-config", "--version"], scratch, ProbeLimit, cancel).ConfigureAwait(false);
            string? target = identity.Output.Split('\n').FirstOrDefault(line => line.StartsWith("Target: ", StringComparison.Ordinal))?[8..].Trim();
            if (target is "x86_64-w64-windows-gnu" or "x86_64-w64-mingw32")
            {
                return snapshot with
                {
                    Compilers = snapshot.Compilers.Replace(cpp, cpp with { Target = target }),
                    Configuration = snapshot.Configuration with { Platform = "mingw", Architecture = "x86_64" },
                };
            }
        }
        catch (CMakeException)
        {
            // The compiler check contributes optional target evidence. CMake already evaluated this workspace.
        }
        return snapshot;
    }

    public static CMakeWorkspace RefreshCompilation(CMakeWorkspace snapshot, string state, string operation, CancellationToken cancel)
    {
        WorkspaceTrust.Check(snapshot.Root);
        if (operation.Length != 32 || operation.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new ArgumentException("Invalid CMake analysis generation.", nameof(operation));
        }
        return CMakeCompilation.Prepare(snapshot, state, operation, cancel);
    }

    internal static string[] ConfigureArguments(string root, CMakeProfile profile, CMakeInstallation installation)
    {
        List<string> arguments = ["-S", root, "-B", profile.BuildDirectory];
        if (profile.ConfigurePreset is { } preset)
        {
            arguments.AddRange(["--preset", preset]);
        }
        else
        {
            arguments.AddRange(["-G", "Ninja", $"-DCMAKE_MAKE_PROGRAM:FILEPATH={installation.Ninja.Path}",
                $"-DCMAKE_BUILD_TYPE:STRING={profile.BuildType}"]);
            AddPath("CMAKE_C_COMPILER", profile.CCompiler);
            AddPath("CMAKE_CXX_COMPILER", profile.CppCompiler);
            AddPath("CMAKE_TOOLCHAIN_FILE", profile.ToolchainFile);
        }
        arguments.Add("-DCMAKE_EXPORT_COMPILE_COMMANDS:BOOL=ON");
        return [.. arguments];

        void AddPath(string variable, string? path)
        {
            if (path is not null)
            {
                arguments.Add($"-D{variable}:FILEPATH={path}");
            }
        }
    }

    public static ProcessStartInfo Build(CMakeWorkspace model, CMakeBuildKind kind, IReadOnlyList<string> targets)
    {
        WorkspaceTrust.Check(model.Root);
        if (!File.Exists(Path.Combine(model.Profile.BuildDirectory, "CMakeCache.txt")))
        {
            throw new CMakeException("The CMake build tree is missing. Configure the project again.");
        }
        if (targets.Any(name => name.StartsWith('-') || !model.Targets.Any(target => target.Name == name)))
        {
            throw new CMakeException("Choose a target from the active CMake configuration.");
        }
        List<string> words = ["--build"];
        if (kind != CMakeBuildKind.Clean && model.Profile.BuildPreset is { } preset)
        {
            CheckBuildPreset(model.Root, model.Profile, preset);
            words.AddRange(["--preset", preset]);
        }
        else
        {
            words.Add(model.Profile.BuildDirectory);
        }
        if (kind == CMakeBuildKind.Clean)
        {
            if (targets.Count != 0)
            {
                throw new CMakeException("CMake Clean is available for the complete build tree.");
            }
            words.AddRange(["--target", "clean"]);
        }
        else
        {
            if (kind == CMakeBuildKind.Rebuild)
            {
                words.Add("--clean-first");
            }
            if (targets.Count != 0)
            {
                words.Add("--target");
                words.AddRange(targets);
            }
        }
        return ChildProcesses.Command(model.Installation.CMake.Path, words, model.Root);
    }

    private static void CheckBuildPreset(string root, CMakeProfile profile, string preset)
    {
        if (preset.StartsWith('-') || profile.ConfigurePreset is not { } configure
            || !CMakePresetBindings.Matches(root, configure, preset, profile.BuildDirectory))
        {
            throw new CMakeException("This build preset cannot be associated with the approved CMake build directory.");
        }
    }

    public static NativeLaunchPlan Launch(CMakeWorkspace model, string target, NativeLaunchOptions? options = null)
    {
        WorkspaceTrust.Check(model.Root);
        options ??= new();
        if (model.Targets.SingleOrDefault(candidate => candidate.Name == target) is not { Kind: "EXECUTABLE", Output: { } output } selected)
        {
            throw new CMakeException("Choose an executable from the active CMake configuration.");
        }
        string executable = CMakeFileApi.Within(output, model.Profile.BuildDirectory);
        string directory = options.WorkingDirectory is { Length: > 0 } working ? Path.GetFullPath(working, model.Root) : model.Root;
        if (!Directory.Exists(directory))
        {
            throw new CMakeException("The run working directory does not exist.");
        }
        ImmutableArray<string> paths = [.. Dependencies(model, selected).Where(candidate => candidate.Kind == "SHARED_LIBRARY" && candidate.Output is not null)
            .Select(candidate => Path.GetDirectoryName(candidate.Output!)!).Where(path => PathNames.Within(path, model.BuildDirectory))
            .Select(path => CMakeFileApi.Within(path, model.BuildDirectory))
            .Append(Path.GetDirectoryName(executable)!)
            .Concat(model.Compilers.Where(compiler => Path.IsPathFullyQualified(compiler.Path))
                .Select(compiler => Path.GetDirectoryName(compiler.Path)).OfType<string>())
            .Distinct(PathNames.Comparer)];
        ImmutableDictionary<string, string>.Builder variables = ImmutableDictionary.CreateBuilder<string, string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (options.Environment is { } provided)
        {
            variables.AddRange(provided);
        }
        if (OperatingSystem.IsWindows())
        {
            string environmentPath = variables.TryGetValue("PATH", out string? value) ? value : Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string path in paths.Reverse())
            {
                environmentPath = Programs.FirstOnPath(environmentPath, path);
            }
            variables["PATH"] = environmentPath;
        }
        return new(model, target, executable, directory, options.Arguments.IsDefault ? [] : options.Arguments,
            variables.ToImmutable(), paths, options.Console, options.BuildBeforeDebug,
            options.StopOnEntry, options.SourceMaps.IsDefault ? [] : options.SourceMaps);
    }

    private static IEnumerable<CMakeTarget> Dependencies(CMakeWorkspace workspace, CMakeTarget target)
    {
        Dictionary<string, CMakeTarget> known = workspace.Targets.ToDictionary(item => item.Id, StringComparer.Ordinal);
        HashSet<string> seen = new(StringComparer.Ordinal) { target.Id };
        Queue<string> pending = new(target.DependencyIds);
        while (pending.TryDequeue(out string? id))
        {
            if (seen.Add(id) && known.TryGetValue(id, out CMakeTarget? next))
            {
                yield return next;
                foreach (string dependency in next.DependencyIds)
                {
                    pending.Enqueue(dependency);
                }
            }
        }
    }

    private static void ValidateProfile(CMakeProfile profile)
    {
        foreach (string path in new[] { profile.CCompiler, profile.CppCompiler, profile.ToolchainFile }.OfType<string>())
        {
            if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            {
                throw new CMakeException("A configured compiler or toolchain file does not exist at its absolute path.");
            }
        }
        if (profile.ConfigurePreset is { } preset && (string.IsNullOrWhiteSpace(preset) || preset.StartsWith('-')))
        {
            throw new CMakeException("Choose a valid CMake configure preset.");
        }
    }

    private static void EnsureCompatibleCache(string root, CMakeProfile profile)
    {
        string path = CMakeFileApi.Within(Path.Combine(profile.BuildDirectory, "CMakeCache.txt"), profile.BuildDirectory);
        if (!File.Exists(path))
        {
            return;
        }
        using FileStream input = File.OpenRead(path);
        if (input.Length > 2 * 1024 * 1024)
        {
            throw new CMakeException("The existing CMake cache exceeds the validation limit. Choose a new build directory.");
        }
        using StreamReader reader = new(input);
        Dictionary<string, string> expected = new(StringComparer.Ordinal)
        {
            ["CMAKE_GENERATOR"] = "Ninja",
            ["CMAKE_HOME_DIRECTORY"] = root,
        };
        if (profile.CCompiler is { } c)
        {
            expected.Add("CMAKE_C_COMPILER", c);
        }
        if (profile.CppCompiler is { } cpp)
        {
            expected.Add("CMAKE_CXX_COMPILER", cpp);
        }
        if (profile.ToolchainFile is { } toolchain)
        {
            expected.Add("CMAKE_TOOLCHAIN_FILE", toolchain);
        }
        while (reader.ReadLine() is { } line)
        {
            int type = line.IndexOf(':');
            int value = line.IndexOf('=');
            if (type <= 0 || value <= type || !expected.TryGetValue(line[..type], out string? wanted))
            {
                continue;
            }
            string actual = line[(value + 1)..];
            bool same = Path.IsPathFullyQualified(wanted) && Path.IsPathFullyQualified(actual)
                ? PathNames.Same(Path.GetFullPath(wanted), Path.GetFullPath(actual)) : actual == wanted;
            if (!same)
            {
                throw new CMakeException($"The existing build tree uses a different {line[..type]}. Choose a new build directory.");
            }
        }
    }

    private static string Executable(string? configured, string variable, string name, Func<string?>? fallback)
    {
        string? named = configured ?? Environment.GetEnvironmentVariable(variable);
        string? found = string.IsNullOrWhiteSpace(named)
            ? Programs.OnPath(name + (OperatingSystem.IsWindows() ? ".exe" : "")) ?? fallback?.Invoke()
            : Path.IsPathFullyQualified(named) && File.Exists(named) ? named : null;
        return found is not null ? PathNames.Canonical(found)
            : throw new CMakeException($"{name} was not found. Set {variable} to an installed executable or add it to PATH.");
    }

    private static string? VisualStudioCMake()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft Visual Studio");
        if (!Directory.Exists(root))
        {
            return null;
        }
        return Directory.EnumerateDirectories(root).OrderDescending(StringComparer.OrdinalIgnoreCase)
            .SelectMany(version => Directory.EnumerateDirectories(version))
            .Select(edition => Path.Combine(edition, "Common7", "IDE", "CommonExtensions", "Microsoft", "CMake", "CMake", "bin", "cmake.exe"))
            .FirstOrDefault(File.Exists);
    }

    private static async Task<ChildResult> AskAsync(string program, string[] arguments, string directory, TimeSpan limit, CancellationToken cancel,
        Action<string>? output = null)
    {
        try
        {
            ProcessStartInfo start = ChildProcesses.WithoutLoggedArguments(ChildProcesses.Command(program, arguments, directory), "CMake tool");
            start.Environment["LC_ALL"] = "C";
            ChildResult result = await ChildProcesses.RunAsync(start, limit: limit, cancel: cancel, mostOutput: 2 * 1024 * 1024).ConfigureAwait(false);
            output?.Invoke(result.Output + result.Error);
            if (!result.Succeeded)
            {
                throw new CMakeException($"CMake command failed with exit code {result.ExitCode}. {result.Error.Trim()}");
            }
            return result;
        }
        catch (Exception problem) when (problem is Win32Exception or ChildOutputException or TimeoutException)
        {
            throw new CMakeException($"Could not complete the CMake command. {problem.Message}");
        }
    }

    [GeneratedRegex(@"^\d+\.\d+(?:\.\d+)?")]
    private static partial Regex VersionPrefix();

    [GeneratedRegex("^\\s+\"([^\"]+)\"(?:\\s+-\\s+(.+))?$")]
    private static partial Regex PresetLine();
}

public sealed record CMakePreset(string Name, string? DisplayName)
{
    public override string ToString() => DisplayName is null ? Name : Name.Length == 0 ? DisplayName : $"{DisplayName} ({Name})";
}
