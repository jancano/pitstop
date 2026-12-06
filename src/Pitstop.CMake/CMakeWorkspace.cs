using System.Collections.Immutable;
using Pitstop.Core;
using Pitstop.ProjectSystem;

namespace Pitstop.CMake;

public sealed record CMakeProfile(
    string BuildDirectory,
    string BuildType = "Debug",
    string? ConfigurePreset = null,
    string? CCompiler = null,
    string? CppCompiler = null,
    string? ToolchainFile = null,
    string? BuildPreset = null);

public sealed record CMakeTool(string Path, string Version);

public sealed record CMakeInstallation(CMakeTool CMake, CMakeTool Ninja);

public sealed record CMakeCompiler(string Language, string Path, string? Id, string? Version, string? Target);
public sealed record CMakeEvaluationTimes(TimeSpan Configure, TimeSpan FileApi, TimeSpan CompilationDatabase);

public sealed record CMakeSource(string Path, string? Group, string? FileSet, bool Generated, NativeLanguage Language, int? Line);

public sealed record CMakeTarget(
    string Id,
    string Name,
    string Kind,
    string SourceDirectory,
    string BuildDirectory,
    ImmutableArray<CMakeSource> Sources,
    ImmutableArray<string> Artifacts,
    ImmutableArray<string> DependencyIds,
    ImmutableArray<string> LanguageStandards) : INativeTarget
{
    public string? Output => Artifacts.IsEmpty ? null : Artifacts[0];
    public ImmutableArray<string> CompileDependencyIds { get; init; } = [];
    public bool IsCTestDashboardTarget { get; init; }
    public ImmutableArray<string> SourceFiles { get; } = [.. Sources.Where(source => source.FileSet != "HEADERS"
        && (source.Language != NativeLanguage.Unknown || source.FileSet == "CXX_MODULES")).Select(source => source.Path)];
    public ImmutableArray<string> HeaderFiles { get; } = [.. Sources.Where(source => source.FileSet == "HEADERS"
        || Path.GetExtension(source.Path).ToLowerInvariant() is ".h" or ".hh" or ".hpp" or ".hxx" or ".inc").Select(source => source.Path)];
    public IEnumerable<NativeLanguage> CompilerLanguages => Sources.Select(source => source.Language)
        .Where(language => language != NativeLanguage.Unknown).Distinct();
    public bool IsGeneratedSource(string path) => Sources.Any(source => source.Generated && PathNames.Same(source.Path, path));
}

public sealed record CMakeWorkspace(
    string Root,
    CMakeProfile Profile,
    CMakeInstallation Installation,
    string Generator,
    NativeConfiguration Configuration,
    ImmutableArray<CMakeTarget> Targets,
    ImmutableArray<CMakeCompiler> Compilers,
    ImmutableArray<string> Inputs,
    NativeCompilationDatabases? CompilationDatabases,
    string? CompilationDatabaseProblem) : INativeWorkspace
{
    public const string Id = "cmake";
    public string ProviderId => Id;
    public string ProviderName => "CMake";
    public string BuildDirectory => Profile.BuildDirectory;
    public string AnalysisBuildDirectory => Profile.BuildDirectory;
    internal string? CompilationKey { get; init; }
    public bool AwaitingModuleMapsOnly { get; init; }
    public CMakeEvaluationTimes? EvaluationTimes { get; init; }
    IReadOnlyList<INativeTarget> INativeWorkspace.Targets => Targets;

    public ImmutableArray<string> DependenciesOf(string target)
    {
        CMakeTarget? found = Targets.FirstOrDefault(candidate => candidate.Name == target);
        return found is null ? [] : [.. Targets.Where(candidate => found.DependencyIds.Contains(candidate.Id)).Select(candidate => candidate.Name)];
    }

    public bool SupportsStandardLibraryModules(string target, string compilerStandard)
    {
        string? standard = compilerStandard.EndsWith("++23", StringComparison.Ordinal) ? "23"
            : compilerStandard.EndsWith("++26", StringComparison.Ordinal) ? "26" : null;
        return standard is not null && Targets.Any(item => item.Name == target && item.CompileDependencyIds.Any(id =>
            id.StartsWith($"__cmake_cxx_std_{standard}::@", StringComparison.Ordinal)));
    }

    public string? MatchOutputTarget(string? output, IReadOnlyCollection<string> candidates)
    {
        if (output is null || !Path.IsPathFullyQualified(output))
        {
            return null;
        }
        // Ninja assigns objects to a target's evaluated binary directory and target object directory.
        string[] owners = [.. Targets.Where(target => candidates.Contains(target.Name) &&
            PathNames.Within(output, Path.Combine(target.BuildDirectory, "CMakeFiles", target.Name + ".dir"))).Select(target => target.Name)];
        return owners.Length == 1 ? owners[0] : null;
    }
}

public sealed class CMakeException(string message) : Exception(message);

public enum CMakeBuildKind { Build, Rebuild, Clean }
