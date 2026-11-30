using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pitstop.Core;
using Pitstop.ProjectSystem;

namespace Pitstop.Modules;

public sealed partial class ModuleSemanticAnalyzer
{
    private const int MostSourceBytes = 512 * 1024;
    private const int MostPreprocessorOutput = 4 * 1024 * 1024;
    private const int MostAstOutput = 8 * 1024 * 1024;
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(10);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly SemaphoreSlim ClangSlots = new(2);
    private static readonly ConcurrentDictionary<(string Compiler, long Size, long Stamp, long LibraryStamp), bool> CompilerVersions = new();
    private readonly object cacheGate = new();
    private INativeWorkspace? cachedWorkspace;
    private ConcurrentDictionary<(string Source, ModuleContext Context), CachedAst> cachedAsts = new();

    [GeneratedRegex(@"\bclang version 23\.1\.6(?:\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex VerifiedVersion();

    [GeneratedRegex(@"^(?:-[DUI].+|-O[0-3szg]|-g(?:[0-3]|codeview|line-tables-only)?|-W(?![alp],)[\w=+.-]+|-(?:std|stdlib|march|mtune|mcpu|mabi|fvisibility|fmacro-prefix-map|ffile-prefix-map|fdebug-prefix-map|mwindows-crt)=.+|--(?:target|sysroot)=.+|-fmodule-file=[^=]+=.+|-m(?:32|64|sse[234]?|avx2?)|-(?:f|fno-)(?:exceptions|rtti|ms-extensions|ms-compatibility|threadsafe-statics|char8_t|signed-char|unsigned-char|PIC|pic|declspec|delayed-template-parsing))$", RegexOptions.CultureInvariant)]
    private static partial Regex SupportedFlag();

    private static bool ReplayDirectory(INativeWorkspace workspace, string directory)
    {
        string canonical = PathNames.Canonical(directory);
        return PathNames.Within(canonical, workspace.Root)
            || workspace.AnalysisBuildDirectory is { } build && PathNames.Within(directory, build)
                && PathNames.Within(canonical, build);
    }

    public async Task<ModuleSemantics> ScanAsync(ModuleWorkspace graph, CancellationToken cancel)
    {
        WorkspaceTrust.Check(graph.Workspace.Root);
        if (graph.Workspace.CompilationDatabases is not { } databases)
        {
            return new(graph, []);
        }
        try
        {
            ConcurrentDictionary<(string Source, ModuleContext Context), CachedAst> cache;
            lock (cacheGate)
            {
                if (!ReferenceEquals(cachedWorkspace, graph.Workspace))
                {
                    cachedWorkspace = graph.Workspace;
                    cachedAsts = new();
                }
                cache = cachedAsts;
            }
            using JsonDocument database = JsonDocument.Parse(await File.ReadAllTextAsync(databases.EvaluatedBindings, cancel).ConfigureAwait(false));
            ILookup<string, CompilerRow> rows = ReadRows(graph.Workspace.Root, database.RootElement, cancel).ToLookup(row => row.Output, PathNames.Comparer);
            HashSet<int> providers = [.. graph.Providers.Select(provider => provider.Unit.Id)];
            Dictionary<int, ModuleProvider> standardLibrary = graph.Workspace.ProviderId == "cmake" && graph.Workspace.AnalysisBuildDirectory is not null
                ? graph.Providers.Where(provider => provider.Origin == ModuleOrigin.StandardLibrary)
                    .GroupBy(provider => provider.Unit.Id).Where(group => group.Count() == 1)
                    .ToDictionary(group => group.Key, group => group.Single()) : [];
            TranslationUnit[] candidates = [.. graph.Units.Where(unit => providers.Contains(unit.Id) || graph.Imports(unit).Any()
                || Path.GetExtension(unit.Source).ToLowerInvariant() is ".cppm" or ".ixx" or ".mpp" or ".cxxm" or ".ccm")];
            ConcurrentDictionary<string, Lazy<Task<bool>>> versions = new(PathNames.Comparer);
            ConcurrentBag<ModuleUnitSemantics> facts = [];
            int reused = 0;
            await Parallel.ForEachAsync(candidates, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = 2 }, async (unit, stop) =>
            {
                CompilerRow[] matches = [.. rows[unit.Output].Where(row => PathNames.Same(row.Source, unit.Source) && PathNames.Same(row.Compiler, unit.Context.Compiler))];
                if (matches.Length != 1 || !SafeCompiler(matches[0].Compiler, graph.Workspace.Root) || !TryArguments(matches[0], out string[] arguments))
                {
                    facts.Add(Unavailable(unit, "This compilation command cannot be replayed for module analysis."));
                    return;
                }
                CompilerRow command = matches[0];
                bool supported = await versions.GetOrAdd(command.Compiler, compiler => new(() => SupportsAsync(compiler, graph.Workspace.Root, cancel))).Value.ConfigureAwait(false);
                if (!supported)
                {
                    facts.Add(Unavailable(unit, "Source and API analysis requires the verified Clang 23.1.6 profile."));
                    return;
                }
                // The installed LLVM-MinGW driver's configuration supplies libc++. Restore that default after disabling driver configs.
                if (OperatingSystem.IsWindows() && graph.Workspace.ProviderId == "cmake" && graph.Workspace.Configuration.Platform == "mingw"
                    && !standardLibrary.ContainsKey(unit.Id) && !arguments.Any(argument => argument.StartsWith("-stdlib=", StringComparison.Ordinal))
                    && Path.GetDirectoryName(Path.GetDirectoryName(command.Compiler)) is { } sdk
                    && File.Exists(Path.Combine(sdk, "include", "c++", "v1", "__config")))
                {
                    arguments = ["-stdlib=libc++", .. arguments];
                }
                await ClangSlots.WaitAsync(stop).ConfigureAwait(false);
                try
                {
                    facts.Add(standardLibrary.TryGetValue(unit.Id, out ModuleProvider? library)
                        ? await AnalyzeStandardLibraryAsync(library, command, arguments, graph.Workspace, cache,
                            () => Interlocked.Increment(ref reused), stop).ConfigureAwait(false)
                        : await AnalyzeAsync(unit, command, arguments, graph.Workspace.Root, cache,
                            () => Interlocked.Increment(ref reused), stop).ConfigureAwait(false));
                }
                finally
                {
                    ClangSlots.Release();
                }
            }).ConfigureAwait(false);
            WorkspaceTrust.Check(graph.Workspace.Root);
            return new(graph, facts) { ReusedAsts = reused };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        {
            return new(graph, graph.Providers.Select(provider => provider.Unit).DistinctBy(unit => unit.Id)
                .Select(unit => Unavailable(unit, "Could not read the current compiler context for module analysis.")));
        }
    }

    private static async Task<bool> SupportsAsync(string compiler, string root, CancellationToken cancel)
    {
        try
        {
            WorkspaceTrust.Check(root);
            FileInfo tool = new(compiler);
            FileInfo runtime = new(Path.Combine(tool.DirectoryName!, "libclang-cpp.dll"));
            (string Compiler, long Size, long Stamp, long LibraryStamp) key =
                (compiler, tool.Length, tool.LastWriteTimeUtc.Ticks, runtime.LastWriteTimeUtc.Ticks);
            if (CompilerVersions.TryGetValue(key, out bool verified))
            {
                return verified;
            }
            ChildResult result = await ChildProcesses.RunAsync(ClangAnalysisScratch.Command(compiler, ["--no-default-config", "--version"], root, "Clang version"),
                limit: TimeLimit, cancel: cancel, mostOutput: 4096).ConfigureAwait(false);
            verified = result.Succeeded && VerifiedVersion().IsMatch(result.Output);
            if (verified && CompilerVersions.Count < 16)
            {
                CompilerVersions.TryAdd(key, verified);
            }
            return verified;
        }
        catch (Exception error) when (error is IOException or TimeoutException or Win32Exception or ChildOutputException)
        {
            return false;
        }
    }

    private static async Task<ModuleUnitSemantics> AnalyzeAsync(TranslationUnit unit, CompilerRow command, string[] arguments, string root,
        ConcurrentDictionary<(string Source, ModuleContext Context), CachedAst> cache, Action reused, CancellationToken cancel)
    {
        try
        {
            string? source = await ReadSourceAsync(unit.Source, cancel).ConfigureAwait(false);
            if (source is null)
            {
                return Unavailable(unit, "The source is unavailable, too large, or uses an unsupported encoding.");
            }
            ChildResult preprocessed = await RunAsync(["-E"], MostPreprocessorOutput).ConfigureAwait(false);
            if (!preprocessed.Succeeded)
            {
                return Unavailable(unit, "Clang could not preprocess this unit in the current context.");
            }
            (ImmutableArray<ModuleDirective> directives, bool complete) = ClangModuleDirectives.Read(preprocessed.Output, source, unit.Source, command.Directory);
            ModuleDirective[] declarations = [.. directives.Where(directive => directive.Kind == ModuleDirectiveKind.Declaration)];
            if (declarations.Length > 1)
            {
                return Unavailable(unit, "Clang reported several source declarations for this unit.");
            }
            ModuleDirective? declaration = declarations.SingleOrDefault();
            string? name = declaration?.Name;
            ModuleUnitKind kind = declaration is null ? complete ? ModuleUnitKind.Ordinary : ModuleUnitKind.Unknown
                : (declaration.ExportedDeclaration, name!.Contains(':')) switch
                {
                    (true, true) => ModuleUnitKind.InterfacePartition,
                    (true, false) => ModuleUnitKind.PrimaryInterface,
                    (false, true) => ModuleUnitKind.InternalPartition,
                    _ => ModuleUnitKind.Implementation,
                };
            ImmutableArray<ModuleSymbol> symbols = [];
            string? problem = null;
            string digest = Digest(source);
            if (declaration is not null)
            {
                try
                {
                    string? fingerprint = complete && kind != ModuleUnitKind.Implementation
                        && !directives.Any(item => item.Kind is ModuleDirectiveKind.Import or ModuleDirectiveKind.Reexport or ModuleDirectiveKind.HeaderImport or ModuleDirectiveKind.HeaderReexport)
                        && !arguments.Any(arg => arg.StartsWith("-fmodule-file=", StringComparison.Ordinal) || arg is "-include" or "-imacros")
                        ? AstFingerprint(command, arguments, digest, preprocessed.Output) : null;
                    (string Source, ModuleContext Context) key = (unit.Source, unit.Context);
                    if (fingerprint is not null && cache.TryGetValue(key, out CachedAst? saved) && saved.Fingerprint == fingerprint)
                    {
                        symbols = saved.Symbols;
                        reused();
                    }
                    else
                    {
                        ChildResult ast = await RunAsync(["-fsyntax-only", "-Xclang", "-ast-dump=json"], MostAstOutput).ConfigureAwait(false);
                        if (ast.Succeeded)
                        {
                            int afterModule = directives.FirstOrDefault(item => item.Kind == ModuleDirectiveKind.PrivateFragment)?.Range.Start ?? source.Length;
                            symbols = ClangModuleSymbols.Read(ast.Output, source, unit.Source, command.Directory, declaration, afterModule, cancel);
                            if (fingerprint is not null && cache.Count < 512 && symbols.Length <= 200)
                            {
                                cache[key] = new(fingerprint, symbols);
                            }
                        }
                        else
                        {
                            problem = "Clang could not analyze declarations. Check diagnostics and whether the selected build has the required module artifacts.";
                        }
                    }
                }
                catch (Exception error) when (error is JsonException or TimeoutException or ChildOutputException)
                {
                    problem = "The compiler's declaration evidence exceeded an analysis limit or had an unsupported format.";
                }
            }
            if (await ReadSourceAsync(unit.Source, cancel).ConfigureAwait(false) != source)
            {
                return Unavailable(unit, "The source changed during analysis.");
            }
            return new(unit, kind, name, digest, directives, complete, symbols, problem);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or TimeoutException or Win32Exception or ChildOutputException)
        {
            return Unavailable(unit, "Clang could not obtain bounded source evidence for this unit.");
        }

        Task<ChildResult> RunAsync(string[] mode, int mostOutput)
        {
            WorkspaceTrust.Check(root);
            return ChildProcesses.RunAsync(ClangAnalysisScratch.Command(command.Compiler,
                ["--no-default-config", .. arguments, "-fno-implicit-modules", "-fno-implicit-module-maps", .. mode, "--", unit.Source], command.Directory, "Clang module analysis"),
                limit: TimeLimit, cancel: cancel, mostOutput: mostOutput);
        }
    }

    public static string Digest(string source) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));

    private static string? AstFingerprint(CompilerRow command, string[] arguments, string source, string preprocessed)
    {
        FileInfo compiler = new(command.Compiler);
        FileInfo clang = new(Path.Combine(compiler.DirectoryName!, "libclang-cpp.dll"));
        if (!compiler.Exists || !clang.Exists)
        {
            return null;
        }
        return Digest(string.Join('\0', command.Directory, command.Compiler, compiler.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
            compiler.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture),
            clang.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
            clang.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture),
            string.Join('\0', arguments), source, Digest(preprocessed)));
    }

    private sealed record CachedAst(string Fingerprint, ImmutableArray<ModuleSymbol> Symbols);

    private static ModuleUnitSemantics Unavailable(TranslationUnit unit, string problem) => new(unit, ModuleUnitKind.Unknown, null, "", [], false, [], problem);

    private static async Task<string?> ReadSourceAsync(string path, CancellationToken cancel)
    {
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, true);
        if (stream.Length > MostSourceBytes)
        {
            return null;
        }
        byte[] data = new byte[stream.Length];
        await stream.ReadExactlyAsync(data, cancel).ConfigureAwait(false);
        if (stream.ReadByte() != -1 || data.AsSpan().StartsWith(Encoding.UTF8.Preamble) || data.AsSpan().Contains((byte)0))
        {
            return null;
        }
        return Utf8.GetString(data);
    }

    private static bool SafeCompiler(string compiler, string root)
    {
        if (!Path.IsPathFullyQualified(compiler) || Path.GetFileNameWithoutExtension(compiler).ToLowerInvariant() is not ("clang" or "clang++"))
        {
            return false;
        }
        string resolved = PathNames.Canonical(compiler);
        if (PathNames.Within(resolved, root))
        {
            return false;
        }
        string name = Path.GetFileName(compiler);
        string? bin = Environment.GetEnvironmentVariable(ModuleScanner.LlvmBinVariable);
        string? scanner = Environment.GetEnvironmentVariable(ModuleScanner.ExecutableVariable);
        string? scannerBin = Path.IsPathFullyQualified(scanner ?? "") ? Path.GetDirectoryName(scanner) : null;
        return ExpectedIn(bin) || ExpectedIn(scannerBin)
            || Programs.OnPath(name) is { } installed && PathNames.Same(resolved, PathNames.Canonical(installed));

        bool ExpectedIn(string? directory) => directory is not null && Path.IsPathFullyQualified(directory)
            && PathNames.Same(resolved, PathNames.Canonical(Path.Combine(directory, name)));
    }

    internal static bool TryArguments(CompilerRow row, out string[] arguments)
    {
        List<string> flags = [];
        arguments = [];
        int inputs = 0;
        for (int i = 1; i < row.Arguments.Length; i++)
        {
            string argument = row.Arguments[i];
            if (argument == "-o")
            {
                if (++i == row.Arguments.Length)
                {
                    return false;
                }
            }
            else if (argument is "-c" or "--precompile" || argument.StartsWith("-fmodule-output=", StringComparison.Ordinal))
            {
                continue;
            }
            else if (argument is "-x" or "-D" or "-U" or "-I" or "-isystem" or "-iquote" or "-idirafter" or "-include" or "-imacros" or "-imsvc" or "-isysroot" or "-target")
            {
                if (++i == row.Arguments.Length || row.Arguments[i] is not { Length: > 0 } value || value.StartsWith('@') || value.StartsWith('-')
                    || argument == "-x" && value is not ("c++" or "c++-module"))
                {
                    return false;
                }
                flags.Add(argument == "-imsvc" ? "-isystem" : argument);
                flags.Add(value);
            }
            else if (argument is "-Qunused-arguments" or "-pipe" or "-pthread" or "-pedantic" or "-pedantic-errors" || SupportedFlag().IsMatch(argument))
            {
                flags.Add(argument);
            }
            else if (argument.StartsWith('-') || argument.StartsWith('@') || !PathNames.Same(Path.GetFullPath(argument, row.Directory), row.Source))
            {
                return false;
            }
            else
            {
                inputs++;
            }
        }
        arguments = [.. flags];
        return inputs == 1;
    }

    internal sealed record CompilerRow(string Directory, string Source, string Output, string Compiler, string[] Arguments);

    private static IEnumerable<CompilerRow> ReadRows(string root, JsonElement database, CancellationToken cancel)
    {
        foreach (JsonElement row in database.EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            if (JsonMembers.Text(row, "directory") is not { } directory || JsonMembers.Text(row, "file") is not { } file)
            {
                continue;
            }
            string[] args = [.. JsonMembers.Texts(row, "arguments")];
            int output = Array.IndexOf(args, "-o") + 1;
            if (output > 0 && output < args.Length)
            {
                directory = Path.GetFullPath(directory, root);
                yield return new(directory, PathNames.Canonical(Path.GetFullPath(file, directory)), Path.GetFullPath(args[output], directory), args[0], args);
            }
        }
    }
}
