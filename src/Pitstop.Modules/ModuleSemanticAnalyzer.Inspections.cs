using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Pitstop.Core;
using Pitstop.Modules.Inspections;
using Pitstop.Modules.Performance;
using Pitstop.ProjectSystem;
using YamlDotNet.Core;

namespace Pitstop.Modules;

public sealed partial class ModuleSemanticAnalyzer
{
    private const int MostInspectionOutput = 512 * 1024;
    private static readonly TimeSpan InspectionLimit = TimeSpan.FromSeconds(25);
    private readonly ConcurrentDictionary<(string Path, long Length, long Stamp), ImmutableArray<string>> tidyChecks = new();

    public async Task<InspectionSnapshot> InspectAsync(INativeWorkspace workspace, InspectionRequest request, string stateRoot,
        ImmutableArray<EffectiveInspection> rules, CancellationToken cancel)
    {
        Stopwatch time = Stopwatch.StartNew();
        InspectionContext context = new(request.File, request.Target, workspace.Configuration, null);
        string digest = "";
        ImmutableArray<string> supported = [];
        WorkspaceTrust.Check(workspace.Root);
        if (workspace.CompilationDatabases is not { } databases)
        {
            return Result(InspectionStatus.Unavailable, "No evaluated compilation database is available.");
        }
        await ClangSlots.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            ending.CancelAfter(InspectionLimit);
            CancellationToken stop = ending.Token;
            await using FileStream input = new(databases.EvaluatedBindings, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, true);
            if (input.Length > 32 * 1024 * 1024)
            {
                return Result(InspectionStatus.Limited, "The evaluated compilation database exceeds the inspection limit.");
            }
            using JsonDocument database = await JsonDocument.ParseAsync(input, cancellationToken: stop).ConfigureAwait(false);
            CompilerRow? row = ChooseRow(workspace, new PerformanceRequest(request.File, request.Target, request.Output), database.RootElement, stop);
            if (row is null || !PathNames.Within(row.Source, workspace.Root) || !ReplayDirectory(workspace, row.Directory)
                || !(SafeCompiler(row.Compiler, workspace.Root) || MatchesConfiguredLlvm(row.Compiler, workspace.Root, request.ConfiguredLlvmBin))
                || !TryArguments(row, out string[] flags))
            {
                return Result(InspectionStatus.Unavailable, "This file needs an unambiguous and replayable Clang C++ compilation command.");
            }
            string? standard = flags.LastOrDefault(flag => flag.StartsWith("-std=", StringComparison.Ordinal))?[5..];
            context = context with { Standard = standard };
            string executable = Path.Combine(Path.GetDirectoryName(row.Compiler)!, OperatingSystem.IsWindows() ? "clang-tidy.exe" : "clang-tidy");
            if (!File.Exists(executable) || PathNames.Within(PathNames.Canonical(executable), workspace.Root))
            {
                return Result(InspectionStatus.Unavailable, "clang-tidy was not found beside the selected Clang compiler.");
            }
            supported = await TidyChecksAsync(executable, workspace.Root, stop).ConfigureAwait(false);
            if (supported.IsDefaultOrEmpty || !await SupportsAsync(row.Compiler, workspace.Root, stop).ConfigureAwait(false))
            {
                return Result(InspectionStatus.Unavailable, "The verified Clang and clang-tidy profile is LLVM 23.1.6.");
            }
            Dictionary<string, EffectiveInspection> active = rules.Where(setting => setting is { Enabled: true, Severity: not InspectionSeverity.Off }
                && setting.Rule.Provider == InspectionProvider.ClangTidy && setting.Rule.MinimumCpp <= StandardNumber(standard)
                && supported.Contains(setting.Rule.Id, StringComparer.Ordinal)).ToDictionary(setting => setting.Rule.Id, StringComparer.Ordinal);
            if (active.Count == 0)
            {
                return Result(InspectionStatus.Unavailable, "No enabled inspection is available in this compilation context.");
            }
            string? saved = await ReadSourceAsync(row.Source, stop).ConfigureAwait(false);
            string? text = request.Buffer ?? saved;
            if (saved is null || text is null || text.Contains('\0') || Utf8.GetByteCount(text) > MostSourceBytes)
            {
                return Result(InspectionStatus.Unavailable, "The inspected source must exist and use bounded UTF-8 without a byte-order mark.");
            }
            byte[] bytes = Utf8.GetBytes(text);
            digest = Digest(text);
            ImmutableArray<InspectionBuffer>.Builder headers = ImmutableArray.CreateBuilder<InspectionBuffer>();
            // A declared header does not prove which other translation units include it.
            if (request.DocumentVersion is not null && request.HeaderBuffers.Length is > 0 and <= 4
                && active.ContainsKey("modernize-use-default-member-init")
                && database.RootElement.ValueKind == JsonValueKind.Array && database.RootElement.GetArrayLength() == 1
                && workspace.Targets is [var owner] && owner.Name == request.Target
                && !flags.Any(flag => flag.StartsWith("-fmodule-file=", StringComparison.Ordinal)))
            {
                foreach (InspectionBuffer header in request.HeaderBuffers.DistinctBy(item => item.Path, PathNames.Comparer))
                {
                    if (PathNames.Within(header.Path, workspace.Root) && PathNames.Same(header.Path, PathNames.Canonical(header.Path))
                        && owner.HeaderFiles.Contains(header.Path, PathNames.Comparer) && !owner.IsGeneratedSource(header.Path)
                        && !header.Text.Contains('\0') && Utf8.GetByteCount(header.Text) <= MostSourceBytes
                        && await ReadSourceAsync(header.Path, stop).ConfigureAwait(false) is not null)
                    {
                        headers.Add(header);
                    }
                }
            }
            using ClangAnalysisScratch privateFiles = new(stateRoot);
            string report = privateFiles.FilePath("diagnostics.yaml");
            Dictionary<string, string> captured = headers.ToDictionary(item => item.Path, item => item.Text, PathNames.Comparer);
            captured.Add(row.Source, text);
            string? overlay = headers.Count == 0 && text == saved ? null : privateFiles.Overlay(captured);
            string[] library = OperatingSystem.IsWindows() && workspace.Configuration.Platform == "mingw"
                && Path.GetDirectoryName(Path.GetDirectoryName(row.Compiler)) is { } sdk && File.Exists(Path.Combine(sdk, "include", "c++", "v1", "__config"))
                && !flags.Any(flag => flag.StartsWith("-stdlib=", StringComparison.Ordinal)) ? ["-stdlib=libc++"] : [];
            string[] arguments = [row.Compiler, "--no-default-config", .. library, .. flags, "-fno-implicit-modules", "-fno-implicit-module-maps", "-ferror-limit=10", "-c", row.Source];
            AtomicFile.Write(privateFiles.FilePath("compile_commands.json"),
                JsonSerializer.SerializeToUtf8Bytes(new[] { new { directory = row.Directory, file = row.Source, arguments } }));
            Dictionary<string, string> checkOptions = active.Values.SelectMany(setting => setting.Options.Select(option =>
                (Key: $"{setting.Rule.Id}.{option.Key}", Value: option.Value ? "true" : "false")))
                .ToDictionary(option => option.Key, option => option.Value, StringComparer.Ordinal);
            string configuration = JsonSerializer.Serialize(new { InheritParentConfig = false, FormatStyle = "none", CheckOptions = checkOptions });
            string[] options =
            [
                "--config=" + configuration,
                "--checks=-*," + string.Join(',', active.Keys), "--quiet", "--export-fixes=" + report,
                .. (headers.Count > 0 ? new[] { "--header-filter=.*" } : Array.Empty<string>()),
                "-p=" + privateFiles.DirectoryPath, .. (overlay is null ? Array.Empty<string>() : new[] { "--vfsoverlay=" + overlay }), row.Source,
            ];
            WorkspaceTrust.Check(workspace.Root);
            ChildResult run = await ChildProcesses.RunAsync(ClangAnalysisScratch.Command(executable, options, row.Directory, "C++ inspections"),
                cancel: stop, mostOutput: 128 * 1024).ConfigureAwait(false);
            if (!run.Succeeded)
            {
                return Result(InspectionStatus.Failed, "clang-tidy could not analyze this compilation context. Check compiler errors or required module artifacts.");
            }
            ImmutableArray<InspectionFinding> findings = File.Exists(report)
                ? ClangTidyReport.ReadWithHeaders(await ReadInspectionReportAsync(report, stop).ConfigureAwait(false), row.Source, row.Directory,
                    bytes, digest, request.DocumentVersion, headers.ToImmutable(), active, stop)
                : [];
            if (findings.Any(item => !item.WorkspaceFix.IsEmpty))
            {
                ImmutableArray<InspectionFinding>.Builder validated = ImmutableArray.CreateBuilder<InspectionFinding>();
                int checks = 0;
                foreach (InspectionFinding item in findings)
                {
                    if (item.WorkspaceFix.IsEmpty)
                    {
                        validated.Add(item);
                        continue;
                    }
                    if (++checks > 6)
                    {
                        continue;
                    }
                    Dictionary<string, string> changed = new(captured, PathNames.Comparer);
                    foreach (InspectionFixFile destination in item.WorkspaceFix)
                    {
                        string before = captured[destination.Path];
                        StringBuilder after = new(before);
                        foreach (InspectionEdit edit in destination.Edits.Reverse())
                        {
                            after.Remove(edit.Range.Start, edit.Range.Length).Insert(edit.Range.Start, edit.Replacement);
                        }
                        changed[destination.Path] = after.ToString();
                    }
                    using ClangAnalysisScratch preview = new(stateRoot);
                    string edited = preview.Overlay(changed);
                    WorkspaceTrust.Check(workspace.Root);
                    ChildResult accepted = await ChildProcesses.RunAsync(ClangAnalysisScratch.Command(row.Compiler,
                        ["--no-default-config", .. library, .. flags, "-fno-implicit-modules", "-fno-implicit-module-maps",
                            "-fsyntax-only", "-ferror-limit=5", "-ivfsoverlay", edited, row.Source], row.Directory, "C++ inspection validation"),
                        cancel: stop, mostOutput: 16_384).ConfigureAwait(false);
                    if (accepted.Succeeded)
                    {
                        validated.Add(item);
                    }
                }
                findings = validated.ToImmutable();
            }
            if (await ReadSourceAsync(row.Source, stop).ConfigureAwait(false) != saved)
            {
                return Result(InspectionStatus.Stale, "The saved source changed during inspection.");
            }
            WorkspaceTrust.Check(workspace.Root);
            return Result(InspectionStatus.Ready, null, findings);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return Result(InspectionStatus.Limited, "The native inspection exceeded its time limit.");
        }
        catch (Exception error) when (error is TimeoutException or ChildOutputException or YamlException)
        {
            return Result(InspectionStatus.Limited, "The analyzer exceeded an inspection limit or returned unsupported structured diagnostics.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException or Win32Exception)
        {
            return Result(InspectionStatus.Failed, "The compilation context, source or inspection report could not be read.");
        }
        finally
        {
            ClangSlots.Release();
        }

        InspectionSnapshot Result(InspectionStatus status, string? detail, ImmutableArray<InspectionFinding> findings = default) =>
            new(Guid.NewGuid(), context, digest, request.DocumentVersion, status, detail, findings.IsDefault ? [] : findings, supported, time.Elapsed);
    }

    private static int StandardNumber(string? standard)
    {
        string? version = standard?.Split("++", 2, StringSplitOptions.None).LastOrDefault();
        return version switch
        {
            "0x" => 11, "1y" => 14, "1z" => 17, "2a" => 20, "2b" => 23, "2c" => 26, "98" or "03" => 0,
            _ => int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0,
        };
    }

    private async Task<ImmutableArray<string>> TidyChecksAsync(string executable, string root, CancellationToken cancel)
    {
        FileInfo file = new(executable);
        (string Path, long Length, long Stamp) identity = (executable, file.Length, file.LastWriteTimeUtc.Ticks);
        if (tidyChecks.TryGetValue(identity, out ImmutableArray<string> known))
        {
            return known;
        }
        WorkspaceTrust.Check(root);
        ChildResult version = await ChildProcesses.RunAsync(ClangAnalysisScratch.Command(executable, ["--version"], root, "clang-tidy version"),
            cancel: cancel, mostOutput: 4096).ConfigureAwait(false);
        if (!version.Succeeded || !version.Output.Split('\n').Any(line => line.Trim() == "LLVM version 23.1.6"))
        {
            return [];
        }
        WorkspaceTrust.Check(root);
        ChildResult checks = await ChildProcesses.RunAsync(ClangAnalysisScratch.Command(executable, ["--config={}", "--checks=*", "--list-checks"], root, "clang-tidy check list"),
            cancel: cancel, mostOutput: 128 * 1024).ConfigureAwait(false);
        if (!checks.Succeeded)
        {
            return [];
        }
        ImmutableArray<string> found = [.. checks.Output.Split('\n').Select(line => line.Trim())
            .Where(line => InspectionCatalog.Find(line)?.Provider == InspectionProvider.ClangTidy).Distinct(StringComparer.Ordinal)];
        if (tidyChecks.Count < 8)
        {
            tidyChecks.TryAdd(identity, found);
        }
        return found;
    }

    private static async Task<string> ReadInspectionReportAsync(string path, CancellationToken cancel)
    {
        await using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        if (input.Length > MostInspectionOutput)
        {
            throw new ChildOutputException("The clang-tidy report is too large.");
        }
        byte[] data = new byte[input.Length];
        await input.ReadExactlyAsync(data, cancel).ConfigureAwait(false);
        if (input.ReadByte() != -1)
        {
            throw new ChildOutputException("The clang-tidy report changed while being read.");
        }
        return Utf8.GetString(data);
    }
}
