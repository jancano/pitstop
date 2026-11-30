using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pitstop.Core;
using Pitstop.ProjectSystem;

namespace Pitstop.Modules;

public sealed partial class ModuleSemanticAnalyzer
{
    private const string LibraryProbe = "__pitstop_libcxx_probe";
    private const int MaxLibraryAliases = 3_600;

    private static async Task<ModuleUnitSemantics> AnalyzeStandardLibraryAsync(ModuleProvider provider, CompilerRow row,
        string[] arguments, INativeWorkspace workspace, ConcurrentDictionary<(string Source, ModuleContext Context), CachedAst> cache,
        Action reused, CancellationToken cancel)
    {
        TranslationUnit unit = provider.Unit;
        try
        {
            string? sdk = Path.GetDirectoryName(Path.GetDirectoryName(row.Compiler));
            string folder = Path.GetDirectoryName(unit.Source)!;
            if (sdk is null || provider.Name is not ("std" or "std.compat") || !ReplayDirectory(workspace, row.Directory)
                || !PathNames.Same(folder, Path.Combine(sdk, "share", "libc++", "v1"))
                || !PathNames.Same(unit.Source, Path.Combine(folder, provider.Name + ".cppm")))
            {
                return Unavailable(unit, "The active CMake toolchain has no verified libc++ module source.");
            }
            const string moduleOutput = "-fmodule-output=";
            string? bmi = row.Arguments.FirstOrDefault(argument => argument.StartsWith(moduleOutput, StringComparison.Ordinal))?[moduleOutput.Length..];
            if (bmi is null || !Path.IsPathFullyQualified(bmi) || !File.Exists(bmi)
                || workspace.AnalysisBuildDirectory is not { } build || !PathNames.IsUnder(bmi, build) || !PathNames.IsUnder(PathNames.Canonical(bmi), build))
            {
                return Unavailable(unit, "Build the active CMake configuration to inspect this standard-library module.");
            }
            string? source = await ReadSourceAsync(unit.Source, cancel).ConfigureAwait(false);
            if (source is null)
            {
                return Unavailable(unit, "The libc++ module source is unavailable.");
            }
            ChildResult preprocessed = await RunAsync([.. arguments, "-E", "--", unit.Source], 12 * 1024 * 1024).ConfigureAwait(false);
            if (!preprocessed.Succeeded)
            {
                return Unavailable(unit, "Clang could not preprocess the configured libc++ module.");
            }
            (ImmutableArray<ModuleDirective> directives, bool complete) = ClangModuleDirectives.Read(preprocessed.Output, source, unit.Source, row.Directory);
            if (!directives.Any(item => item is { Kind: ModuleDirectiveKind.Declaration, ExportedDeclaration: true } && item.Name == provider.Name))
            {
                return Unavailable(unit, "The libc++ module declaration could not be confirmed by Clang.");
            }
            List<LibraryAlias> aliases = ReadAliases(preprocessed.Output, Path.Combine(folder, provider.Name), row.Directory, cancel);
            if (aliases.Count == 0)
            {
                return new(unit, provider.Kind, provider.Name, Digest(source), directives, complete, [], "No libc++ export declarations were recognized in this toolchain.");
            }
            string sourceDigest = Digest(source);
            const string binding = "-fmodule-file=";
            string[] artifacts = [bmi, .. arguments.Where(arg => arg.StartsWith(binding, StringComparison.Ordinal))
                .Select(arg => arg[(arg.IndexOf('=', binding.Length) + 1)..])];
            string stamp = ArtifactStamp();
            string inputs = string.Join('\0', aliases.Select(alias => alias.Digest).Distinct(StringComparer.Ordinal));
            string? fingerprint = artifacts.All(File.Exists) ? AstFingerprint(row, arguments, Digest(sourceDigest + stamp + inputs), preprocessed.Output) : null;
            (string Source, ModuleContext Context) key = (unit.Source, unit.Context);
            if (fingerprint is not null && cache.TryGetValue(key, out CachedAst? saved) && saved.Fingerprint == fingerprint)
            {
                reused();
                return new(unit, provider.Kind, provider.Name, sourceDigest, directives, complete, saved.Symbols, null);
            }
            using ClangAnalysisScratch scratch = new(Path.GetDirectoryName(workspace.CompilationDatabases!.Semantic)!);
            string input = scratch.FilePath("library-exports.cpp");
            int language = Array.IndexOf(arguments, "-x");
            string[] consumerFlags = language < 0 ? arguments : [.. arguments.Take(language), .. arguments.Skip(language + 2)];
            ImmutableArray<ModuleSymbol>.Builder symbols = ImmutableArray.CreateBuilder<ModuleSymbol>();
            bool partial = false;
            int runs = 0;
            Stopwatch budget = Stopwatch.StartNew();
            foreach (LibraryAlias[] batch in aliases.Chunk(256))
            {
                await ProbeAsync(batch).ConfigureAwait(false);
            }
            ImmutableArray<ModuleSymbol> evidence = symbols.ToImmutable();
            if (ArtifactStamp() != stamp)
            {
                return Unavailable(unit, "The standard-library module artifacts changed during analysis.");
            }
            if (!partial && !evidence.IsEmpty && fingerprint is not null && cache.Count < 512)
            {
                cache[key] = new(fingerprint, evidence);
            }
            return new(unit, provider.Kind, provider.Name, sourceDigest, directives, complete, evidence,
                partial || evidence.IsEmpty ? "Some libc++ exports could not be verified against the active BMI." : null);

            string ArtifactStamp() => string.Join('\0', artifacts.Select(path => FileStamp.Of(path) is { } file
                ? FormattableString.Invariant($"{path}/{file.Length}/{file.Written.Ticks}") : path));

            async Task ProbeAsync(LibraryAlias[] batch)
            {
                cancel.ThrowIfCancellationRequested();
                if (++runs > 60 || budget.Elapsed > TimeSpan.FromMinutes(1))
                {
                    partial = true;
                    return;
                }
                StringBuilder probe = new($"import {provider.Name};\nnamespace {LibraryProbe} {{\n");
                for (int index = 0; index < batch.Length; index++)
                {
                    probe.Append("namespace alias").Append(index.ToString(CultureInfo.InvariantCulture)).Append(" { using ::")
                        .Append(batch[index].QualifiedName).Append(" __attribute__((__using_if_exists__)); }\n");
                }
                AtomicFile.Write(input, Encoding.UTF8.GetBytes(probe.Append('}').ToString()));
                try
                {
                    WorkspaceTrust.Check(workspace.Root);
                    using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    deadline.CancelAfter(TimeSpan.FromSeconds(20));
                    ProcessStartInfo command = ClangAnalysisScratch.Command(row.Compiler,
                        ["--no-default-config", "-stdlib=libc++", "-fno-implicit-modules", "-fno-implicit-module-maps", .. consumerFlags,
                            $"-fmodule-file={provider.Name}={bmi}", "-fsyntax-only", "-Xclang", "-ast-dump=json", "-Xclang", "-ast-dump-filter", "-Xclang", LibraryProbe,
                            "--", input], row.Directory, "Clang libc++ export AST");
                    LibcxxAliasAst reader = new(LibraryProbe, batch.Length);
                    ChildRead<LibcxxAliasAst.AliasEvidence[]> verified = await ChildProcesses.RunAsync(command,
                        stream => reader.ReadAsync(stream, deadline.Token), cancel: deadline.Token).ConfigureAwait(false);
                    if (verified.ExitCode == 0)
                    {
                        for (int index = 0; index < batch.Length; index++)
                        {
                            if (verified.Output[index] is { Resolved: true } declaration)
                            {
                                LibraryAlias alias = batch[index];
                                symbols.Add(new(alias.Name, alias.QualifiedName, declaration.Kind ?? "UsingDecl", declaration.Signature, null,
                                    ModuleSymbolVisibility.Exported, alias.Range, null) { ExternalDeclaration = (alias.File, alias.Digest) });
                            }
                        }
                        return;
                    }
                }
                catch (Exception error) when (error is ChildOutputException or JsonException || error is OperationCanceledException && !cancel.IsCancellationRequested) { }
                if (batch.Length == 1)
                {
                    partial = true;
                    return;
                }
                int halfway = batch.Length / 2;
                await ProbeAsync(batch[..halfway]).ConfigureAwait(false);
                await ProbeAsync(batch[halfway..]).ConfigureAwait(false);
            }
        }
        catch (ChildOutputException)
        {
            return Unavailable(unit, "The Clang libc++ evidence exceeded its output limit.");
        }
        catch (TimeoutException)
        {
            return Unavailable(unit, "The Clang libc++ export check exceeded its time limit.");
        }
        catch (JsonException)
        {
            return Unavailable(unit, "The Clang libc++ export AST had an unsupported format.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
        {
            return Unavailable(unit, "Clang could not obtain bounded export evidence for this standard-library module.");
        }

        Task<ChildResult> RunAsync(string[] args, int mostOutput)
        {
            WorkspaceTrust.Check(workspace.Root);
            return ChildProcesses.RunAsync(ClangAnalysisScratch.Command(row.Compiler,
                ["--no-default-config", "-stdlib=libc++", "-fno-implicit-modules", "-fno-implicit-module-maps", .. args], row.Directory, "Clang libc++ module exports"),
                limit: TimeLimit, cancel: cancel, mostOutput: mostOutput);
        }
    }

    private static List<LibraryAlias> ReadAliases(string preprocessed, string fragments, string workingDirectory, CancellationToken cancel)
    {
        Dictionary<string, LibraryFragment> files = new(PathNames.Comparer);
        List<LibraryAlias> aliases = [];
        HashSet<string> emitted = new(StringComparer.Ordinal);
        LibraryFragment? current = null;
        int row = -1;
        using StringReader text = new(preprocessed);
        while (text.ReadLine() is { } line)
        {
            cancel.ThrowIfCancellationRequested();
            if (line.StartsWith("# ", StringComparison.Ordinal) && LibraryLineMarker().Match(line) is { Success: true } marker)
            {
                string path = marker.Groups["file"].Value.Replace("\\\\", "\\", StringComparison.Ordinal);
                current = null;
                if (!path.StartsWith('<') && path.EndsWith(".inc", StringComparison.OrdinalIgnoreCase))
                {
                    path = Path.GetFullPath(path, workingDirectory);
                    if (PathNames.Same(Path.GetDirectoryName(path)!, fragments) && PathNames.Same(path, PathNames.Canonical(path)))
                    {
                        if (!files.TryGetValue(path, out current))
                        {
                            if (files.Count >= 180 || new FileInfo(path).Length > 64 * 1024)
                            {
                                throw new IOException("The libc++ export fragments exceed the analysis limit.");
                            }
                            current = new(path, File.ReadAllText(path, Utf8));
                            files.Add(path, current);
                        }
                    }
                }
                row = int.TryParse(marker.Groups["line"].ValueSpan, CultureInfo.InvariantCulture, out int position) ? position - 1 : -1;
                continue;
            }
            int index = row++;
            if (current is null || index < 0 || index >= current.Lines.Length)
            {
                continue;
            }
            if (LibraryBlock().Match(line) is { Success: true } block)
            {
                (string scope, bool exported) = current.Blocks.Count == 0 ? ("", false) : current.Blocks.Peek();
                string nested = block.Groups["inline"].Success ? "" : block.Groups["scope"].Value;
                current.Blocks.Push((scope + (nested.Length == 0 ? "" : nested + "::"), exported || block.Groups["export"].Success));
            }
            else if (line.Trim() == "}" && current.Blocks.Count > 0)
            {
                current.Blocks.Pop();
            }
            else if (current.Blocks.TryPeek(out (string Scope, bool Exported) owner) && owner.Exported
                && LibraryUsing().Match(line) is { Success: true } alias)
            {
                Match saved = LibraryUsing().Match(current.Lines[index]);
                Group name = saved.Groups["name"];
                string qualified = owner.Scope + name.Value;
                if (!saved.Success || saved.Groups["name"].Value != alias.Groups["name"].Value || !emitted.Add(qualified))
                {
                    continue;
                }
                if (aliases.Count == MaxLibraryAliases)
                {
                    throw new IOException("The libc++ export count exceeds the analysis limit.");
                }
                aliases.Add(new(name.Value, qualified, current.File, current.Digest, new(current.Offsets[index] + name.Index, name.Length)));
            }
        }
        return aliases;
    }

    private sealed record LibraryAlias(string Name, string QualifiedName, string File, string Digest, ModuleSourceRange Range);

    private sealed class LibraryFragment
    {
        public LibraryFragment(string file, string source)
        {
            File = file;
            Digest = ModuleSemanticAnalyzer.Digest(source);
            Lines = source.Split('\n');
            Offsets = new int[Lines.Length];
            for (int i = 1; i < Lines.Length; i++)
            {
                Offsets[i] = Offsets[i - 1] + Lines[i - 1].Length + 1;
            }
        }

        public string File { get; }
        public string Digest { get; }
        public string[] Lines { get; }
        public int[] Offsets { get; }
        public Stack<(string Scope, bool Exported)> Blocks { get; } = new();
    }

    [GeneratedRegex("^# (?<line>[1-9][0-9]*) \"(?<file>(?:[^\"\\\\]|\\\\.)*)\"(?: [0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex LibraryLineMarker();

    [GeneratedRegex(@"^\s*(?:(?<export>export)\s+)?(?:(?:(?<inline>inline)\s+)?namespace\s+(?<scope>[a-zA-Z_][a-zA-Z_0-9]*(?:::[a-zA-Z_][a-zA-Z_0-9]*)*)?\s*|(?<export>export)\s*)\{\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex LibraryBlock();

    [GeneratedRegex("^\\s*using\\s+(?:::)?(?:[a-zA-Z_][A-Za-z_0-9]*::)*(?<name>operator(?:[+*/%<>=!&|^~\\-]+|\\[\\]|\\(\\)|\"\"[A-Za-z_0-9]+)|[a-zA-Z_][A-Za-z_0-9]*)\\s*(?:_LIBCPP_USING_IF_EXISTS|__attribute__\\(\\(__using_if_exists__\\)\\))?\\s*;\\s*(?://.*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex LibraryUsing();
}
