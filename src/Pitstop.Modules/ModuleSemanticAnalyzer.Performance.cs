using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Pitstop.Core;
using Pitstop.Modules.Performance;
using Pitstop.ProjectSystem;

namespace Pitstop.Modules;

public sealed partial class ModuleSemanticAnalyzer
{
    private static readonly SemaphoreSlim PerformanceSlots = new(2);
    private static readonly TimeSpan PerformanceTimeLimit = TimeSpan.FromSeconds(25);

    /// <summary>Obtains one bounded Clang analysis from the same authoritative rows and safe replay used for module evidence.</summary>
    public async Task<PerformanceSnapshot> InspectPerformanceAsync(INativeWorkspace workspace, PerformanceRequest request, string stateRoot,
        ModuleSemantics? modules, CancellationToken cancel)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        string digest = "";
        PerformanceContext context = new(request.Source, request.Target ?? "", workspace.Configuration, "", null, null, null, null);
        WorkspaceTrust.Check(workspace.Root);
        if (request.BufferExceedsLimit)
        {
            return Result(PerformanceStatus.Limited, "The editor buffer exceeds the analysis limit.");
        }
        if (workspace.CompilationDatabases is not { } database)
        {
            return Result(PerformanceStatus.Unavailable, "There is no evaluated native compilation database.");
        }
        await PerformanceSlots.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            CompilerRow? row;
            await using (FileStream input = new(database.Authoritative, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, true))
            {
                if (input.Length > 32 * 1024 * 1024)
                {
                    return Result(PerformanceStatus.Limited, "The evaluated compilation database exceeds the analysis limit.");
                }
                using JsonDocument rows = await JsonDocument.ParseAsync(input, cancellationToken: cancel).ConfigureAwait(false);
                row = ChooseRow(workspace, request, rows.RootElement, cancel);
            }
            if (row is null || !(SafeCompiler(row.Compiler, workspace.Root) || MatchesConfiguredLlvm(row.Compiler, workspace.Root, request.ConfiguredLlvmBin))
                || !TryArguments(row, out string[] flags))
            {
                return Result(PerformanceStatus.Unavailable, "The selected file needs an evaluated, replayable Clang C++ command.");
            }
            string? sdk = Path.GetDirectoryName(Path.GetDirectoryName(row.Compiler));
            string? standard = flags.LastOrDefault(flag => flag.StartsWith("-std=", StringComparison.Ordinal))?[5..];
            if (!OperatingSystem.IsWindows() || sdk is null || !File.Exists(Path.Combine(sdk, "include", "c++", "v1", "__config"))
                || workspace.Configuration.Platform != "mingw" || workspace.Configuration.Architecture is not ("x86_64" or "x64")
                || standard is not ("c++23" or "c++26" or "gnu++23" or "gnu++26")
                || flags.Any(flag => flag.StartsWith("-stdlib=", StringComparison.Ordinal) && flag != "-stdlib=libc++")
                || !await SupportsAsync(row.Compiler, workspace.Root, cancel).ConfigureAwait(false))
            {
                return Result(PerformanceStatus.Unavailable, "Performance Insights requires the verified LLVM-MinGW 23.1.6, libc++, Windows x64 C++23 or C++26 profile.");
            }
            string? saved = await ReadSourceAsync(row.Source, cancel).ConfigureAwait(false);
            string? text = request.Buffer ?? saved;
            if (text is null || Utf8.GetByteCount(text) > MostSourceBytes || text.Contains('\0'))
            {
                return Result(PerformanceStatus.Unavailable, "The source is unavailable, too large, or uses an unsupported encoding.");
            }
            digest = Digest(text);
            context = DescribeContext(workspace, request, row, standard, modules, digest);
            if (!PathNames.Within(row.Source, workspace.Root) && context.Package is null)
            {
                return Result(PerformanceStatus.Unavailable, "Analysis outside the workspace requires confirmed installed-package ownership.");
            }
            if (request.Buffer is not null && saved is null)
            {
                return Result(PerformanceStatus.Unavailable, "This buffer has no existing source file for Clang's overlay.");
            }
            ImmutableArray<DeclaredLibraryEffect> models = [];
            string? modelProblem = null;
            string modelFile = Path.Combine(workspace.Root, ".pitstop", "performance-models.json");
            if (File.Exists(modelFile))
            {
                try
                {
                    if (!PathNames.Within(PathNames.Canonical(modelFile), workspace.Root) || new FileInfo(modelFile).Length > 32_768)
                    {
                        throw new JsonException("The model must be a bounded local file.");
                    }
                    models = LibraryEffects.ReadDeclared(await ReadSourceAsync(modelFile, cancel).ConfigureAwait(false)
                        ?? throw new JsonException("The model must use UTF-8."));
                }
                catch (JsonException)
                {
                    modelProblem = "The workspace's performance models are invalid. Built-in analysis is available.";
                }
            }
            WorkspaceTrust.Check(workspace.Root);
            using CancellationTokenSource clock = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            clock.CancelAfter(PerformanceTimeLimit);
            ChildRead<ClangPerformanceAst> ast;
            try
            {
                ast = await ReadPerformanceAstAsync(row, flags, sdk, stateRoot, text == saved ? null : text, models, clock.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                return Result(PerformanceStatus.Limited, "The Clang analysis exceeded its time limit.");
            }
            if (ast.ExitCode != 0)
            {
                return Result(PerformanceStatus.Failed, "Clang could not analyze this source. Check C++ diagnostics and whether required module artifacts exist.");
            }
            (ImmutableArray<PerformanceFinding> findings, bool limited) = new ClangPerformanceAnalysis(ast.Output, row.Source, text, models).Analyze(cancel);
            if (request.Buffer is null && await ReadSourceAsync(row.Source, cancel).ConfigureAwait(false) != saved)
            {
                return Result(PerformanceStatus.Unavailable, "The source changed during analysis.");
            }
            WorkspaceTrust.Check(workspace.Root);
            return Result(limited ? PerformanceStatus.Limited : PerformanceStatus.Ready,
                limited ? "Showing the bounded set of source findings." : modelProblem, findings);
        }
        catch (Exception error) when (error is JsonException or ChildOutputException or TimeoutException)
        {
            return Result(PerformanceStatus.Limited, "Clang returned evidence outside the supported AST format or analysis limits.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or Win32Exception)
        {
            return Result(PerformanceStatus.Failed, "The selected source or compiler context could not be analyzed.");
        }
        finally
        {
            PerformanceSlots.Release();
        }

        PerformanceSnapshot Result(PerformanceStatus status, string? detail, ImmutableArray<PerformanceFinding> findings = default) =>
            new(Guid.NewGuid(), DateTimeOffset.UtcNow, request.DocumentVersion, digest, context, status, detail, findings.IsDefault ? [] : findings, stopwatch.Elapsed);
    }

    private static bool MatchesConfiguredLlvm(string compiler, string root, string? bin) => Path.IsPathFullyQualified(bin ?? "")
        && Path.IsPathFullyQualified(compiler) && Path.GetFileNameWithoutExtension(compiler).ToLowerInvariant() is "clang" or "clang++"
        && !PathNames.Within(PathNames.Canonical(compiler), root)
        && PathNames.Same(PathNames.Canonical(compiler), PathNames.Canonical(Path.Combine(bin!, Path.GetFileName(compiler))));

    private static CompilerRow? ChooseRow(INativeWorkspace workspace, PerformanceRequest request, JsonElement database, CancellationToken cancel)
    {
        string[] targets = [.. workspace.Targets.Where(target => target.SourceFiles.Any(path => PathNames.Same(path, request.Source)))
            .Select(target => target.Name).Distinct(StringComparer.Ordinal)];
        CompilerRow[] matches = [.. ReadRows(workspace.Root, database, cancel).Where(row => PathNames.Same(row.Source, request.Source)
            && (request.Output is not null ? PathNames.Same(row.Output, request.Output) : request.Target is null && targets.Length <= 1
                || request.Target is not null && (targets is [var only] && only == request.Target || workspace.MatchOutputTarget(row.Output, targets) == request.Target)))];
        if (matches.Length <= 1)
        {
            return matches.SingleOrDefault();
        }
        // A module can have an object row and an interface-precompile row for the same target.
        CompilerRow[] moduleRows = [.. matches.Where(row => row.Arguments.Contains("--precompile", StringComparer.Ordinal))];
        return moduleRows.Length == 1 ? moduleRows[0] : null;
    }

    private static PerformanceContext DescribeContext(INativeWorkspace workspace, PerformanceRequest request, CompilerRow row, string standard,
        ModuleSemantics? modules, string digest)
    {
        TranslationUnit? unit = modules?.Dependencies.UnitsFor(row.Source).FirstOrDefault(candidate => PathNames.Same(candidate.Output, row.Output)
            && PathNames.Same(candidate.Context.Compiler, row.Compiler) && (request.Target is null || candidate.Context.Target == request.Target));
        ModuleProvider? provider = unit is null ? null : modules?.Dependencies.Providers.FirstOrDefault(candidate => candidate.Unit == unit);
        ModuleUnitSemantics? analyzed = unit is null ? null : modules?.For(unit);
        bool sourceMatches = analyzed?.SourceDigest == digest;
        return new(row.Source, request.Target ?? unit?.Context.Target ?? "", workspace.Configuration, standard,
            sourceMatches ? analyzed?.ModuleName : null, sourceMatches ? analyzed?.Kind : null, provider?.Package?.Name, provider?.Package?.Version);
    }

    private static async Task<ChildRead<ClangPerformanceAst>> ReadPerformanceAstAsync(CompilerRow row, string[] flags, string sdk,
        string stateRoot, string? buffer, ImmutableArray<DeclaredLibraryEffect> models, CancellationToken cancel)
    {
        string? contents = null;
        string? overlay = null;
        try
        {
            if (buffer is not null)
            {
                string root = UserTemporary.Own(UserTemporary.Of(stateRoot, "performance"));
                string folder = UserTemporary.OfThisProcess(root);
                string stem = Guid.NewGuid().ToString("N");
                contents = Path.Combine(folder, stem + ".cpp");
                overlay = Path.Combine(folder, stem + ".json");
                cancel.ThrowIfCancellationRequested();
                AtomicFile.Write(contents, Utf8.GetBytes(buffer));
                byte[] spec = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
                {
                    ["version"] = 0,
                    ["case-sensitive"] = !OperatingSystem.IsWindows(),
                    ["use-external-names"] = false,
                    ["roots"] = new[] { new Dictionary<string, string> { ["type"] = "file", ["name"] = row.Source, ["external-contents"] = contents } },
                });
                AtomicFile.Write(overlay, spec);
            }
            string[] vfs = overlay is null ? [] : ["-ivfsoverlay", overlay];
            ClangPerformanceTree reader = new(row.Source, row.Directory, sdk,
                models.IsEmpty ? null : models.Select(model => model.Function).ToHashSet(StringComparer.Ordinal));
            cancel.ThrowIfCancellationRequested();
            WorkspaceTrust.Check(row.Directory);
            ProcessStartInfo start = ChildProcesses.WithoutLoggedArguments(ChildProcesses.Command(row.Compiler,
                ["--no-default-config", "-stdlib=libc++", .. flags, .. vfs, "-fno-implicit-modules", "-fno-implicit-module-maps", "-w",
                "-ferror-limit=10", "-fno-caret-diagnostics", "-fsyntax-only", "-Xclang", "-ast-dump=json", "--", row.Source], row.Directory), "Clang performance analysis");
            return await ChildProcesses.RunAsync(start, stream => reader.ReadAsync(stream, cancel), cancel: cancel).ConfigureAwait(false);
        }
        finally
        {
            Remove(overlay);
            Remove(contents);
        }

        static void Remove(string? file)
        {
            if (file is null)
            {
                return;
            }
            try
            {
                File.Delete(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
