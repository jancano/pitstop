using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pitstop.Core;

namespace Pitstop.CMake;

internal static partial class CMakeCompilation
{
    private const int MaxCommands = 50_000;
    private const int MaxCommandLength = 32_768;
    private const int MaxMapBytes = 64 * 1024;

    public static CMakeWorkspace Prepare(CMakeWorkspace workspace, string state, string operation, CancellationToken cancel)
    {
        string build = workspace.Profile.BuildDirectory;
        string database = CMakeFileApi.Within(Path.Combine(build, "compile_commands.json"), build);
        if (!File.Exists(database))
        {
            return workspace with { CompilationDatabases = null, CompilationKey = null, AwaitingModuleMapsOnly = false,
                CompilationDatabaseProblem = "This CMake configuration did not produce compile_commands.json." };
        }
        using JsonDocument document = CMakeFileApi.ReadJson(database);
        if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() > MaxCommands)
        {
            throw new CMakeException("The CMake compilation database exceeds the limit or is invalid.");
        }
        Dictionary<string, string> sources = new(PathNames.Comparer);
        foreach (CMakeSource source in workspace.Targets.SelectMany(target => target.Sources))
        {
            if (PathNames.Within(source.Path, workspace.Root) || source.Generated && PathNames.Within(source.Path, build))
            {
                string canonical = PathNames.Canonical(source.Path);
                if (PathNames.Within(canonical, workspace.Root) || source.Generated && PathNames.Within(canonical, build))
                {
                    sources.TryAdd(source.Path, canonical);
                }
            }
        }
        HashSet<string> compilers = new(workspace.Compilers.Where(compiler => compiler.Id == "Clang" && Path.IsPathFullyQualified(compiler.Path))
            .Select(compiler => Path.GetFullPath(compiler.Path)), PathNames.Comparer);
        List<Command> commands = [];
        int skipped = 0;
        int pending = 0;
        foreach (JsonElement row in document.RootElement.EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            if (ReadRow(row, workspace.Root, build, sources, compilers, ref pending) is { } command)
            {
                commands.Add(command);
            }
            else
            {
                skipped++;
            }
        }
        string? problem = (skipped, pending) switch
        {
            (0, 0) => null,
            (0, _) => $"{pending} CMake compilation command(s) are awaiting module maps from a build.",
            (_, 0) => $"{skipped} CMake compilation commands could not be replayed safely.",
            _ => $"{skipped} CMake compilation commands could not be replayed safely. {pending} command(s) are awaiting module maps from a build.",
        };
        if (commands.Count == 0)
        {
            return workspace with { CompilationDatabases = null, CompilationKey = null, AwaitingModuleMapsOnly = false,
                CompilationDatabaseProblem = problem ?? "There are no CMake commands for the supported Clang toolchain." };
        }
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(commands);
        string key = Fingerprint(data, commands);
        if (key == workspace.CompilationKey && workspace.CompilationDatabaseProblem == problem
            && workspace.CompilationDatabases is { } existing && File.Exists(existing.Semantic))
        {
            return workspace;
        }
        string folder = Path.Combine(state, operation);
        Directory.CreateDirectory(folder);
        string semantic = Path.Combine(folder, "compile_commands.json");
        AtomicFile.Write(semantic, data);
        return workspace with
        {
            CompilationDatabases = new(database, semantic) { EvaluatedBindings = semantic },
            CompilationDatabaseProblem = problem,
            CompilationKey = key,
            AwaitingModuleMapsOnly = skipped == 0 && pending != 0,
        };
    }

    private static string Fingerprint(byte[] rows, List<Command> commands)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(rows);
        const string moduleOutput = "-fmodule-output=";
        const string moduleBinding = "-fmodule-file=";
        IEnumerable<string> modules = commands.SelectMany(command => command.arguments).Select(argument =>
        {
            if (argument.StartsWith(moduleOutput, StringComparison.Ordinal))
            {
                return argument[moduleOutput.Length..];
            }
            int equals = argument.StartsWith(moduleBinding, StringComparison.Ordinal) ? argument.IndexOf('=', moduleBinding.Length) : -1;
            return equals >= 0 ? argument[(equals + 1)..] : null;
        }).OfType<string>();
        foreach (string path in modules.Distinct(PathNames.Comparer))
        {
            FileStamp? file = FileStamp.Of(path);
            hash.AppendData(BitConverter.GetBytes(file?.Length ?? -1));
            hash.AppendData(BitConverter.GetBytes(file?.Written.Ticks ?? -1));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static Command? ReadRow(JsonElement row, string root, string build, IReadOnlyDictionary<string, string> sources,
        HashSet<string> compilers, ref int pending)
    {
        if (JsonMembers.Text(row, "directory") is not { } directory || !Path.IsPathFullyQualified(directory)
            || JsonMembers.Text(row, "file") is not { } file || JsonMembers.Text(row, "output") is not { } result
            || JsonMembers.Text(row, "command") is not { Length: > 0 and <= MaxCommandLength } command)
        {
            return null;
        }
        directory = Path.GetFullPath(directory);
        if (!PathNames.Within(directory, build) || !PathNames.Within(PathNames.Canonical(directory), build))
        {
            return null;
        }
        string output = Path.GetFullPath(result, directory);
        if (!PathNames.Within(output, build) || !PathNames.Within(PathNames.Canonical(output), build))
        {
            return null;
        }
        string[] args = Split(command);
        if (args.Length < 4 || !Path.IsPathFullyQualified(args[0]))
        {
            return null;
        }
        string compiler = Path.GetFullPath(args[0]);
        string driver = PathNames.Canonical(compiler);
        if (PathNames.Within(driver, build) || PathNames.Within(driver, root))
        {
            return null;
        }
        if (!compilers.Contains(compiler))
        {
            if (!OperatingSystem.IsWindows() || !compilers.Contains(driver))
            {
                return null;
            }
            // Match the evaluated compiler when Ninja wrote its Windows 8.3 alias.
            compiler = driver;
        }
        string? sdk = Path.GetDirectoryName(Path.GetDirectoryName(driver));
        string inputFile = Path.GetFullPath(file, directory);
        if (!sources.TryGetValue(inputFile, out string? source))
        {
            if (sdk is null || !IsStandardModule(inputFile, output, sdk, build, args))
            {
                return null;
            }
            source = PathNames.Canonical(inputFile);
        }
        List<string> accepted = [compiler];
        bool compile = false;
        bool matched = false;
        bool wroteOutput = false;
        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "-c" && !compile)
            {
                compile = true;
                accepted.Add(arg);
            }
            else if (arg == "-o" && !wroteOutput && ++i < args.Length && PathNames.Same(Path.GetFullPath(args[i], directory), output))
            {
                wroteOutput = true;
                accepted.AddRange(["-o", output]);
            }
            else if (arg.StartsWith('@'))
            {
                if (!ReadMap(arg[1..], directory, output, build, accepted, ref pending))
                {
                    return null;
                }
            }
            else if (arg == "-Xclang" && i + 1 < args.Length && args[i + 1] is
                ("-gcodeview" or "--dependent-lib=msvcrt" or "--dependent-lib=msvcrtd" or "--dependent-lib=libcmt" or "--dependent-lib=libcmtd"))
            {
                // CMake's Windows Clang driver forwards these debug and linker directives. Semantic replay needs neither.
                i++;
            }
            else if (arg is "-fomit-frame-pointer" or "-fno-omit-frame-pointer" or "-foptimize-sibling-calls" or "-fno-optimize-sibling-calls"
                or "-ffunction-sections" or "-fno-function-sections" or "-fdata-sections" or "-fno-data-sections")
            {
                continue;
            }
            else if (arg is "-I" or "-D" or "-U" or "-isystem" or "-iquote" or "-idirafter" or "-include" or "-imacros" or "--sysroot" or "-target" or "-x")
            {
                if (++i >= args.Length || args[i].Length == 0 || args[i].StartsWith('@') || args[i].StartsWith('-')
                    || arg == "-x" && args[i] is not ("c" or "c++" or "c++-module"))
                {
                    return null;
                }
                if (arg is "-I" or "-isystem" or "-iquote" or "-idirafter" or "-include" or "-imacros" or "--sysroot"
                    && !ApprovedPath(args[i], directory, root, build, sdk))
                {
                    return null;
                }
                accepted.AddRange([arg, args[i]]);
            }
            else if (SafeFlag().IsMatch(arg) || arg is "-ffreestanding" or "-fno-builtin" or "-fno-stack-protector"
                or "-mno-red-zone" or "-mno-sse" or "-mno-sse2" or "-mno-mmx" or "-mgeneral-regs-only" or "-mcmodel=kernel" or "-mretpoline")
            {
                string? path = arg.StartsWith("-I", StringComparison.Ordinal) ? arg[2..]
                    : arg.StartsWith("--sysroot=", StringComparison.Ordinal) ? arg["--sysroot=".Length..] : null;
                if (path is not null && !ApprovedPath(path, directory, root, build, sdk))
                {
                    return null;
                }
                accepted.Add(arg);
            }
            else if (!matched && !arg.StartsWith('-') && PathNames.Same(Path.GetFullPath(arg, directory), Path.GetFullPath(file, directory)))
            {
                matched = true;
                accepted.Add(source);
            }
            else
            {
                return null;
            }
        }
        return compile && matched && wroteOutput ? new(directory, source, output, [.. accepted]) : null;
    }

    private static bool IsStandardModule(string source, string output, string sdk, string build, string[] arguments)
    {
        string name = Path.GetFileName(source);
        if (name is not ("std.cppm" or "std.compat.cppm"))
        {
            return false;
        }
        string installed = Path.Combine(sdk, "share", "libc++", "v1", name);
        if (!PathNames.Same(source, installed) || !PathNames.Same(source, PathNames.Canonical(installed)) || !File.Exists(installed))
        {
            return false;
        }
        return new[] { "23", "26" }.Any(standard => (arguments.Contains("-std=c++" + standard, StringComparer.Ordinal)
            || arguments.Contains("-std=gnu++" + standard, StringComparer.Ordinal))
            && PathNames.IsUnder(output, Path.Combine(build, "CMakeFiles", "__cmake_cxx_std_" + standard + ".dir")));
    }

    private static bool ApprovedPath(string path, string directory, string root, string build, string? sdk)
    {
        string full = Path.GetFullPath(path, directory);
        if (!Inside(full))
        {
            return false;
        }
        return Inside(PathNames.Canonical(full));

        bool Inside(string candidate) => PathNames.Within(candidate, root) || PathNames.Within(candidate, build)
            || sdk is not null && Path.GetDirectoryName(sdk) is not null && PathNames.Within(candidate, sdk);
    }

    private static bool ReadMap(string argument, string directory, string output, string build, List<string> accepted, ref int pending)
    {
        string map = Path.GetFullPath(argument, directory);
        if (!PathNames.Same(map, output + ".modmap") || !PathNames.Within(PathNames.Canonical(map), build))
        {
            return false;
        }
        if (!File.Exists(map))
        {
            pending++;
            return true;
        }
        using FileStream input = File.OpenRead(map);
        if (input.Length > MaxMapBytes)
        {
            return false;
        }
        byte[] bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        string[] flags = Split(Encoding.UTF8.GetString(bytes));
        for (int i = 0; i < flags.Length; i++)
        {
            string flag = flags[i];
            if (flag == "-x" && i + 1 < flags.Length && flags[i + 1] == "c++-module")
            {
                accepted.AddRange([flag, flags[++i]]);
                continue;
            }
            const string filePrefix = "-fmodule-file=";
            const string outputPrefix = "-fmodule-output=";
            int start = flag.StartsWith(filePrefix, StringComparison.Ordinal) ? flag.IndexOf('=', filePrefix.Length) + 1
                : flag.StartsWith(outputPrefix, StringComparison.Ordinal) ? outputPrefix.Length : 0;
            if (start == 0 || start >= flag.Length || !flag.EndsWith(".pcm", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            string bmi = Path.GetFullPath(flag[start..], directory);
            if (!PathNames.Within(bmi, build) || !PathNames.Within(PathNames.Canonical(bmi), build))
            {
                return false;
            }
            accepted.Add(flag[..start] + bmi);
        }
        return true;
    }

    // CMake's Ninja compilation database on Windows uses the native argv quoting rules.
    internal static string[] Split(string command)
    {
        List<string> args = [];
        StringBuilder value = new();
        bool quoted = false;
        bool started = false;
        for (int i = 0; i < command.Length;)
        {
            char c = command[i];
            if (!quoted && char.IsWhiteSpace(c))
            {
                if (started)
                {
                    args.Add(value.ToString());
                    value.Clear();
                    started = false;
                }
                i++;
                continue;
            }
            started = true;
            int slashes = 0;
            while (i < command.Length && command[i] == '\\')
            {
                slashes++;
                i++;
            }
            if (i < command.Length && command[i] == '"')
            {
                value.Append('\\', slashes / 2);
                i++;
                if (slashes % 2 != 0 || quoted && i < command.Length && command[i] == '"')
                {
                    value.Append('"');
                    i += slashes % 2 == 0 ? 1 : 0;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (slashes != 0)
            {
                value.Append('\\', slashes);
            }
            else
            {
                value.Append(c);
                i++;
            }
        }
        if (quoted)
        {
            return [];
        }
        if (started)
        {
            args.Add(value.ToString());
        }
        return [.. args];
    }

    [GeneratedRegex(@"^(?:-[DUI].+|-O[0-3szg]|-g(?:[0-3]|codeview|line-tables-only)?|-W(?![alp],)[\w=+.-]+|-(?:std|stdlib|march|mtune|mcpu|mabi|fvisibility|fmacro-prefix-map|ffile-prefix-map|fdebug-prefix-map|mwindows-crt)=.+|--(?:target|sysroot)=.+|-m(?:32|64|sse[234]?|avx2?)|-(?:f|fno-)(?:exceptions|rtti|ms-extensions|ms-compatibility|threadsafe-statics|char8_t|signed-char|unsigned-char|PIC|pic|declspec|delayed-template-parsing)|-DNDEBUG|-pthread|-pedantic(?:-errors)?|-Qunused-arguments)$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeFlag();

    private sealed record Command(string directory, string file, string output, string[] arguments);
}
