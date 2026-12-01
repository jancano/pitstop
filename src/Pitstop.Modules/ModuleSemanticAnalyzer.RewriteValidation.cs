using System.ComponentModel;
using System.Text.Json;
using Pitstop.Core;
using Pitstop.Modules.Performance;
using Pitstop.ProjectSystem;

namespace Pitstop.Modules;

public sealed record ModuleRewritePair(string Name, string Interface, string Implementation);

public sealed partial class ModuleSemanticAnalyzer
{
    /// <summary>Certificate for a shared ordinary source whose evaluated commands differ only in discarded output arguments.</summary>
    public static async Task<bool> EquivalentRewriteContextsAsync(INativeWorkspace workspace, string source,
        IReadOnlyList<string> targets, CancellationToken cancel)
    {
        WorkspaceTrust.Check(workspace.Root);
        if (targets.Count is < 2 or > 4 || workspace.CompilationDatabases is not { } databases)
        {
            return false;
        }
        try
        {
            await using FileStream stream = File.OpenRead(databases.EvaluatedBindings);
            if (stream.Length > 32 * 1024 * 1024)
            {
                return false;
            }
            using JsonDocument database = await JsonDocument.ParseAsync(stream, cancellationToken: cancel).ConfigureAwait(false);
            CompilerRow[] rows = [.. ReadRows(workspace.Root, database.RootElement, cancel).Where(row => PathNames.Same(row.Source, source)).Take(5)];
            if (rows.Length != targets.Count || !rows.Select(row => workspace.MatchOutputTarget(row.Output, targets))
                    .ToHashSet(StringComparer.Ordinal).SetEquals(targets)
                || !TryArguments(rows[0], out string[] first)
                || first.Any(flag => flag.StartsWith("-fmodule-file=", StringComparison.Ordinal) || flag == "c++-module"))
            {
                return false;
            }
            return rows.Skip(1).All(row => PathNames.Same(row.Compiler, rows[0].Compiler)
                && PathNames.Same(row.Directory, rows[0].Directory) && TryArguments(row, out string[] flags)
                && first.SequenceEqual(flags, StringComparer.Ordinal));
        }
        catch (Exception issue) when (issue is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Check that an edit set remains valid in the evaluated contexts without updating native build artifacts.</summary>
    public static async Task<string?> ValidateRewriteAsync(INativeWorkspace workspace, string target,
        IReadOnlyDictionary<string, string> sources, string state, CancellationToken cancel, ModuleRewritePair? module = null)
    {
        WorkspaceTrust.Check(workspace.Root);
        if (workspace.CompilationDatabases is not { } databases || sources.Count is 0 or > 16)
        {
            return "There is no evaluated compilation database or the plan exceeds the validation limit.";
        }
        if (module is not null && (sources.Count != 2 || !sources.ContainsKey(module.Interface) || !sources.ContainsKey(module.Implementation)
            || PathNames.Same(module.Interface, module.Implementation) || module.Name.Length is 0 or > 128
            || module.Name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_'))))
        {
            return "The module pair could not be validated.";
        }
        await ClangSlots.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            await using FileStream stream = new(databases.EvaluatedBindings, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, true);
            if (stream.Length > 32 * 1024 * 1024 || sources.Any(item => Utf8.GetByteCount(item.Value) > MostSourceBytes))
            {
                return "The selected source or compilation database is too large for validation.";
            }
            using JsonDocument database = await JsonDocument.ParseAsync(stream, cancellationToken: cancel).ConfigureAwait(false);
            using ClangAnalysisScratch scratch = new(state);
            string overlay = scratch.Overlay(sources);
            string[] ordered = module is null ? [.. sources.Keys] : [module.Interface, module.Implementation];
            string? bmi = module is null ? null : scratch.FilePath("validation.pcm");
            string? interfaceCompiler = null;
            foreach (string file in ordered)
            {
                if (!PathNames.Within(file, workspace.Root) || !PathNames.Same(PathNames.Canonical(file), file)
                    || ChooseRow(workspace, new PerformanceRequest(file, target), database.RootElement, cancel) is not { } row
                    || !ReplayDirectory(workspace, row.Directory) || !SafeCompiler(row.Compiler, workspace.Root)
                    || !TryArguments(row, out string[] flags))
                {
                    return "An affected source has no validated Clang compilation command.";
                }
                if (module is null && (Path.GetExtension(file).ToLowerInvariant() is ".cppm" or ".ixx" or ".mpp" or ".ccm" or ".cxxm"
                    || flags.Contains("c++-module", StringComparer.Ordinal)))
                {
                    return "This edit needs module interface validation without changing production BMIs.";
                }
                string[] library = OperatingSystem.IsWindows() && workspace.Configuration.Platform == "mingw"
                    && Path.GetDirectoryName(Path.GetDirectoryName(row.Compiler)) is { } sdk && File.Exists(Path.Combine(sdk, "include", "c++", "v1", "__config"))
                    && !flags.Any(flag => flag.StartsWith("-stdlib=", StringComparison.Ordinal)) ? ["-stdlib=libc++"] : [];
                string[] output = ["-fsyntax-only"];
                if (module is not null)
                {
                    if (PathNames.Same(file, module.Interface))
                    {
                        if (flags.Any(flag => flag.StartsWith("-fmodule-file=", StringComparison.Ordinal)))
                        {
                            return "This module interface needs dependencies outside the private validation pair.";
                        }
                        interfaceCompiler = row.Compiler;
                        output = ["-x", "c++-module", "--precompile", "-o", bmi!];
                    }
                    else
                    {
                        string binding = $"-fmodule-file={module.Name}=";
                        if (!PathNames.Same(row.Compiler, interfaceCompiler!) || !flags.Any(flag => flag.StartsWith(binding, StringComparison.Ordinal)))
                        {
                            return "The implementation does not have a compatible evaluated binding to this interface.";
                        }
                        flags = [.. flags.Where(flag => !flag.StartsWith(binding, StringComparison.Ordinal)), binding + bmi];
                    }
                }
                WorkspaceTrust.Check(workspace.Root);
                ChildResult result = await ChildProcesses.RunAsync(ClangAnalysisScratch.Command(row.Compiler,
                    ["--no-default-config", .. library, .. flags, .. output, "-fno-implicit-modules", "-fno-implicit-module-maps",
                        "-ferror-limit=5", "-ivfsoverlay", overlay, row.Source], row.Directory, "C++ refactoring validation"),
                    cancel: cancel, mostOutput: 16_384).ConfigureAwait(false);
                if (!result.Succeeded)
                {
                    return $"Clang rejected the proposed source in {Path.GetFileName(file)}. Check the current compiler diagnostics and context.";
                }
            }
            return null;
        }
        catch (Exception issue) when (issue is IOException or UnauthorizedAccessException or JsonException or ChildOutputException or Win32Exception or TimeoutException)
        {
            return "The private compiler validation could not complete.";
        }
        finally
        {
            ClangSlots.Release();
        }
    }
}
