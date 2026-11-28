using System.Collections.Immutable;
using System.Text.Json;

namespace Pitstop.ProjectSystem;

public sealed record NativePackageSource(string Provider, string Name, string Directory, bool Global, string? Branch, string? Location = null);

public sealed record NativeCatalogPackage(string Name, NativePackageSource Source)
{
    public string? RecipeDirectory { get; init; }
}

public sealed record NativePackageOption(string Name, string? Description, string? Type, JsonElement Default,
    ImmutableArray<JsonElement> Choices, bool ReadOnly, bool BuiltIn);

public sealed record NativePackageDetails(string Requested, string? ResolvedVersion, string? Description, string? License,
    string? Repository, string? Platform, string? Architecture, string? InstallationDirectory, bool HasFetchInfo,
    ImmutableDictionary<string, JsonElement> Configuration, ImmutableArray<string> Platforms, ImmutableArray<NativePackageOption> Options)
{
    public ImmutableArray<string> AvailableVersions { get; init; } = [];
    public string? Homepage { get; init; }
}

public sealed record NativePackageGraph(ImmutableArray<string> Roots, ImmutableArray<NativePackageGraphNode> Packages);

public sealed record NativePackageGraphNode(string Name, string? Version, ImmutableArray<string> Dependencies)
{
    public bool IsDirect { get; init; }
}

public sealed record NativePackageModuleSource(string Name, string Path);

public sealed record NativePackageDeclaration(string Name, string? Repository, string? Alias, string? Constraint);

public enum NativePackageUpdateStatus
{
    ResolverCandidate,
    ConstraintChangeNeeded,
    CurrentResolution,
    RepositoryChanged,
    ConfigurationChanged,
    Unknown,
}

public sealed record NativePackageUpdate(NativePackageDeclaration Declaration, string? InstalledVersion, string? LockedVersion,
    string? ResolvedVersion, string? RecipeVersion, string? Repository, NativePackageUpdateStatus Status, ImmutableArray<string> Targets);

public sealed record NativePackageInstallation(string Name, string Target, string? Requirement, string? Version, string Directory,
    ImmutableArray<NativePackageModuleSource> Modules);

public sealed record NativeCachedPackageVariant(string Version, string Hash, string Platform, string Architecture);
