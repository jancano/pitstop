using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pitstop.Core;
using Pitstop.ProjectSystem;

namespace Pitstop.Xmake;

public sealed class XrepoService
{
    private const string Provider = "xrepo";
    private const string SourcesScript = """
        import("core.base.json")
        import("core.project.config")
        import("core.package.repository")

        function main()
            config.load()
            local result = {}
            for _, global in ipairs({false, true}) do
                for _, repo in ipairs(repository.repositories({global = global, network = false})) do
                    table.insert(result, { name = repo:name(), directory = repo:directory(), url = repo:url(),
                        branch = repo:branch(), global = global })
                end
            end
            print(json.encode(json.mark_as_array(result)))
        end
        """;
    private const string RecipeScript = """
        import("core.base.json")
        import("core.project.config")
        import("core.package.package")
        import("core.base.semver")

        function main(name, directory, plat, arch)
            config.load()
            local recipe = package.load_from_repository(name, directory, {plat = plat, arch = arch})
            local versions = recipe:versions()
            local latest
            for _, version in ipairs(versions) do
                if semver.is_valid(version) and (not latest or semver.compare(version, latest) > 0) then
                    latest = version
                end
            end
            print(json.encode({versions = json.mark_as_array(versions), homepage = recipe:get("homepage"), latest = latest}))
        end
        """;

    public async Task<string> ValidateAsync(XmakeWorkspace workspace, CancellationToken cancel)
    {
        WorkspaceTrust.Check(workspace.Root);
        ProcessStartInfo process = ChildProcesses.Command(workspace.Installation.Executable,
            ["lua", "private.xrepo", "--version"], workspace.Root);
        process.Environment["XMAKE_COLORTERM"] = "nocolor";
        process.Environment["XMAKE_STATS"] = "false";
        string banner = await RunAsync(process, "checking Xrepo", cancel).ConfigureAwait(false);
        string prefix = $"xRepo {workspace.Installation.BuildVersion}/";
        if (!banner.Split('\n').Any(line => line.StartsWith(prefix, StringComparison.Ordinal)))
        {
            throw new XmakeException("The selected Xmake installation did not report a matching Xrepo backend.");
        }
        return workspace.Installation.BuildVersion;
    }

    public async Task<ImmutableArray<NativePackageSource>> ReadSourcesAsync(XmakeWorkspace workspace, CancellationToken cancel)
    {
        string output = await ProjectAsync(workspace, ["lua", "--stdin"], "reading package sources", cancel, SourcesScript + "\n")
            .ConfigureAwait(false);
        Source[] sources = XmakeJson.ReadCommand<Source[]>(output);
        return [.. sources.Select(source => new NativePackageSource(Provider, source.Name,
            Path.GetFullPath(source.Directory, workspace.Root), source.Global, source.Branch, SourceLocation(source.Url)))];
    }

    private static string? SourceLocation(string? location)
    {
        if (string.IsNullOrWhiteSpace(location) || Path.IsPathFullyQualified(location))
        {
            return location;
        }
        return Uri.TryCreate(location, UriKind.Absolute, out Uri? address) && address.Host.Length > 0
            ? address.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped) : null;
    }

    public static ImmutableArray<NativeCatalogPackage> ReadLocalCatalog(IEnumerable<NativePackageSource> sources, CancellationToken cancel)
    {
        List<NativeCatalogPackage> results = [];
        HashSet<(string Repository, string Name)> seen = [];
        foreach (NativePackageSource source in sources)
        {
            string root = Path.Combine(source.Directory, "packages");
            if (!Directory.Exists(root))
            {
                continue;
            }
            EnumerationOptions options = new() { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            foreach (string group in Directory.EnumerateDirectories(root, "?", options))
            {
                foreach (string directory in Directory.EnumerateDirectories(group, "*", options))
                {
                    cancel.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(directory);
                    if (IsName(name) && File.Exists(Path.Combine(directory, XmakeService.ProjectFile)) && seen.Add((source.Name, name)))
                    {
                        results.Add(new NativeCatalogPackage(name, source) { RecipeDirectory = directory });
                    }
                }
            }
        }
        return [.. results.OrderBy(package => package.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(package => package.Source.Name, StringComparer.Ordinal)];
    }

    public async Task<NativePackageDetails> ReadDetailsAsync(XmakeWorkspace workspace, NativeCatalogPackage package,
        string? constraint, CancellationToken cancel)
    {
        string request = Requirement(package, constraint);
        string output = await ProjectAsync(workspace, ["require", "--info", "--format=json", request], "reading package details", cancel)
            .ConfigureAwait(false);
        Details[] matches = XmakeJson.ReadCommand<Details[]>(output)
            .Where(entry => entry.Requirement == request).Take(2).ToArray();
        if (matches is not [Details info])
        {
            throw new XmakeException("Xmake did not report a unique metadata match for the selected package requirement.");
        }
        Recipe? recipe = await ReadRecipeAsync(workspace, package, cancel).ConfigureAwait(false);
        return new NativePackageDetails(request, info.Version, info.Description, info.License, info.Repository?.Name,
            info.Requires?.Platform, info.Requires?.Architecture, info.InstallationDirectory,
            info.FetchInfo.ValueKind == JsonValueKind.Object, info.Requires?.Configuration ?? ImmutableDictionary<string, JsonElement>.Empty,
            [.. info.Platforms ?? []], [.. (info.Options ?? []).Select(option => PackageOption(option, builtIn: false)),
                .. (info.BuiltInOptions ?? []).Select(option => PackageOption(option, builtIn: true))])
        {
            AvailableVersions = [.. recipe?.Versions ?? []],
            Homepage = SourceLocation(recipe?.Homepage),
        };
    }

    private static async Task<Recipe?> ReadRecipeAsync(XmakeWorkspace workspace, NativeCatalogPackage package, CancellationToken cancel)
    {
        if (package.RecipeDirectory is not { } directory ||
            !PathNames.IsUnder(directory, Path.Combine(package.Source.Directory, "packages")))
        {
            return null;
        }
        try
        {
            return XmakeJson.ReadCommand<Recipe>(await ProjectAsync(workspace,
                ["lua", "--stdin", "pitstop", package.Name, directory, workspace.Configuration.Platform, workspace.Configuration.Architecture],
                "reading available package versions", cancel, RecipeScript + "\n").ConfigureAwait(false));
        }
        catch (Exception error) when (error is JsonException or XmakeException)
        {
            return null;
        }
    }

    private static NativePackageOption PackageOption(Option option, bool builtIn) =>
        new(option.Name, option.Description, option.Type, option.Default, [.. option.Values ?? []], option.ReadOnly, builtIn);

    public async Task<NativePackageGraph> ReadGraphAsync(XmakeWorkspace workspace, NativeCatalogPackage package,
        string? constraint, CancellationToken cancel)
    {
        string output = await ProjectAsync(workspace, ["require", "--depgraph", "--format=json", Requirement(package, constraint)],
            "reading the package dependency graph", cancel).ConfigureAwait(false);
        Graph graph = XmakeJson.ReadCommand<Graph>(output);
        return new NativePackageGraph([.. graph.Roots], [.. graph.Packages.Select(node =>
            new NativePackageGraphNode(node.Name, node.Version, [.. node.Dependencies]) { IsDirect = node.Name == package.Name })]);
    }

    public async Task<NativePackageGraph> ReadProjectGraphAsync(XmakeWorkspace workspace, CancellationToken cancel)
    {
        if (workspace.DeclaredPackages.IsDefaultOrEmpty)
        {
            return new NativePackageGraph([], []);
        }
        string output = await ProjectAsync(workspace, ["require", "--depgraph", "--format=json"], "reading project package dependencies", cancel)
            .ConfigureAwait(false);
        Graph graph = XmakeJson.ReadCommand<Graph>(output);
        HashSet<string> direct = workspace.DeclaredPackages.Select(declaration => declaration.Name).ToHashSet(StringComparer.Ordinal);
        return new NativePackageGraph([.. graph.Roots], [.. graph.Packages.Select(node =>
            new NativePackageGraphNode(node.Name, node.Version, [.. node.Dependencies]) { IsDirect = direct.Contains(node.Name) })]);
    }

    public async Task<ImmutableArray<NativePackageUpdate>> InspectUpdatesAsync(XmakeWorkspace workspace,
        NativeCatalogPackage? selectedRecipe, CancellationToken cancel)
    {
        if (workspace.DeclaredPackages.IsDefaultOrEmpty)
        {
            return [];
        }
        Details[] current = XmakeJson.ReadCommand<Details[]>(await ProjectAsync(workspace,
            ["require", "--info", "--format=json"], "reading current package resolutions", cancel).ConfigureAwait(false));
        Details[] candidates = XmakeJson.ReadCommand<Details[]>(await ProjectAsync(workspace,
            ["require", "--info", "--format=json", "--upgrade"], "checking Xmake upgrade candidates", cancel).ConfigureAwait(false));

        Recipe? recipe = selectedRecipe is null ? null : await ReadRecipeAsync(workspace, selectedRecipe, cancel).ConfigureAwait(false);
        List<NativePackageUpdate> updates = [];
        foreach (NativePackageDeclaration declaration in workspace.DeclaredPackages.Distinct())
        {
            cancel.ThrowIfCancellationRequested();
            string requirement = declaration.Repository is { } repository ? $"{repository}@{declaration.Name}" : declaration.Name;
            if (declaration.Constraint is { } constraint)
            {
                requirement += " " + constraint;
            }
            Details? before = Find(current, requirement);
            Details? after = Find(candidates, requirement);
            NativePackageInstallation[] bindings = [.. workspace.InstalledPackages.Where(item =>
                item.Name == declaration.Name && (item.Requirement == requirement ||
                    item.Requirement is null && workspace.DeclaredPackages.Count(entry => entry.Name == declaration.Name) == 1))];
            string? installed = OneVersion(bindings.Select(item => item.Version));
            string? locked = workspace.PackageLockEnabled ? OneVersion(workspace.PackageLocks
                .Where(item => item.Key.StartsWith(requirement + "#", StringComparison.Ordinal)).Select(item => item.Version)) : null;
            string? available = selectedRecipe is not null && selectedRecipe.Name == declaration.Name &&
                selectedRecipe.Source.Name == before?.Repository?.Name ? recipe?.LatestVersion : null;
            string? baseline = installed ?? locked;
            NativePackageUpdateStatus status = Classify(before, after, baseline, available);
            updates.Add(new(declaration, installed, locked, after?.Version, available, after?.Repository?.Name, status,
                [.. bindings.Select(item => item.Target).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]));
        }
        return [.. updates];

        static Details? Find(Details[] entries, string requirement) =>
            entries.Where(entry => entry.Requirement == requirement).Take(2).ToArray() is [Details found] ? found : null;

        static string? OneVersion(IEnumerable<string?> versions) =>
            versions.OfType<string>().Distinct(StringComparer.Ordinal).Take(2).ToArray() is [string version] ? version : null;
    }

    private static NativePackageUpdateStatus Classify(Details? before, Details? after, string? baseline, string? available)
    {
        if (before?.Requires is not { } saved || after?.Requires is not { } candidate || baseline is null || after.Version is null)
        {
            return NativePackageUpdateStatus.Unknown;
        }
        if (before.Repository?.Name != after.Repository?.Name || before.Repository?.Branch != after.Repository?.Branch ||
            before.Repository?.Url != after.Repository?.Url)
        {
            return NativePackageUpdateStatus.RepositoryChanged;
        }
        if (saved.Platform != candidate.Platform || saved.Architecture != candidate.Architecture ||
            !SameConfiguration(saved.Configuration, candidate.Configuration))
        {
            return NativePackageUpdateStatus.ConfigurationChanged;
        }
        if (baseline == after.Version)
        {
            return Newer(available, baseline) ? NativePackageUpdateStatus.ConstraintChangeNeeded : NativePackageUpdateStatus.CurrentResolution;
        }
        if (after.Platforms?.Any(platform => platform == "all" || platform == candidate.Platform ||
            platform == $"{candidate.Platform}|{candidate.Architecture}") != true)
        {
            return NativePackageUpdateStatus.Unknown;
        }
        return Newer(after.Version, baseline) ? NativePackageUpdateStatus.ResolverCandidate : NativePackageUpdateStatus.Unknown;

        static bool SameConfiguration(ImmutableDictionary<string, JsonElement>? left, ImmutableDictionary<string, JsonElement>? right)
        {
            left ??= ImmutableDictionary<string, JsonElement>.Empty;
            right ??= ImmutableDictionary<string, JsonElement>.Empty;
            return left.Count == right.Count && left.All(entry => right.TryGetValue(entry.Key, out JsonElement value) &&
                JsonElement.DeepEquals(entry.Value, value));
        }

        static bool Newer(string? first, string second) =>
            Version.TryParse(first?.TrimStart('v'), out Version? a) && Version.TryParse(second.TrimStart('v'), out Version? b) && a > b;
    }

    public async Task<ImmutableArray<NativeCachedPackageVariant>> ReadCacheAsync(XmakeWorkspace workspace, NativeCatalogPackage package,
        CancellationToken cancel)
    {
        _ = Requirement(package, null);
        WorkspaceTrust.Check(workspace.Root);
        ProcessStartInfo process = ChildProcesses.Command(workspace.Installation.Executable,
            ["lua", "private.xrepo", "scan", package.Name], workspace.Root);
        process.Environment["XMAKE_COLORTERM"] = "nocolor";
        process.Environment["XMAKE_STATS"] = "false";
        string text = await RunAsync(process, "reading installed Xrepo cache variants", cancel).ConfigureAwait(false);
        List<NativeCachedPackageVariant> variants = [];
        string? version = null;
        string prefix = package.Name + "-";
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd();
            if (line.StartsWith(prefix, StringComparison.Ordinal) && line.EndsWith(':'))
            {
                version = line[prefix.Length..^1];
            }
            else if (line.Length > 0 && !char.IsWhiteSpace(line[0]))
            {
                version = null;
            }
            else if (version is not null && line.StartsWith("  -> ", StringComparison.Ordinal))
            {
                int divider = line.IndexOf(':', 5);
                if (divider != 37 || !line.AsSpan(5, 32).ToString().All(char.IsAsciiHexDigit))
                {
                    continue;
                }
                string[] context = line[(divider + 1)..].Split(',', StringSplitOptions.TrimEntries);
                if (context is [string platform, string architecture] && platform.Length > 0 && architecture.Length > 0)
                {
                    variants.Add(new NativeCachedPackageVariant(version, line[5..divider], platform, architecture));
                }
            }
        }
        return [.. variants];
    }

    public Task<string> RestoreAsync(XmakeWorkspace workspace, CancellationToken cancel, IProgress<string>? progress = null) =>
        ResolveAsync(workspace, upgrading: false, cancel, progress);

    public Task<string> UpgradeAsync(XmakeWorkspace workspace, CancellationToken cancel, IProgress<string>? progress = null) =>
        ResolveAsync(workspace, upgrading: true, cancel, progress);

    public Task<string> RefreshRepositoriesAsync(XmakeWorkspace workspace, CancellationToken cancel) =>
        ProjectAsync(workspace, ["repo", "--update", "-y"], "refreshing package repositories", cancel);

    public async Task<string> AddGlobalSourceAsync(XmakeWorkspace workspace, string name, string location, string? branch, CancellationToken cancel)
    {
        ValidateGlobalSource(name, location, branch);
        ImmutableArray<NativePackageSource> sources = await ReadSourcesAsync(workspace, cancel).ConfigureAwait(false);
        if (sources.Any(source => source.Global && source.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new XmakeException("A global package source already uses this name.");
        }
        string[] arguments = string.IsNullOrEmpty(branch) ? ["repo", "--add", "--global", name, location]
            : ["repo", "--add", "--global", name, location, branch];
        return await ProjectAsync(workspace, arguments, "adding a global package repository", cancel).ConfigureAwait(false);
    }

    public async Task<string> RemoveGlobalSourceAsync(XmakeWorkspace workspace, string name, CancellationToken cancel)
    {
        ValidateGlobalSource(name, null, null);
        ImmutableArray<NativePackageSource> sources = await ReadSourcesAsync(workspace, cancel).ConfigureAwait(false);
        if (!sources.Any(source => source.Global && source.Name == name))
        {
            throw new XmakeException("Choose a configured global package source.");
        }
        return await ProjectAsync(workspace, ["repo", "--remove", "--global", name], "removing a global package repository", cancel)
            .ConfigureAwait(false);
    }

    public static void ValidateGlobalSource(string name, string? location, string? branch)
    {
        if (!IsName(name) || new[] { "xmake-repo", "builtin-repo", "build-artifacts" }.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Enter a custom repository name using letters, digits, dots, hyphens or underscores.");
        }
        if (branch is { Length: > 0 } && (branch.StartsWith('-') || branch.Any(char.IsWhiteSpace) || branch.Any(char.IsControl)))
        {
            throw new ArgumentException("Enter a branch name without spaces.");
        }
        if (location is null)
        {
            return;
        }
        if (location.Length == 0 || location.StartsWith('-') || location.Any(char.IsControl))
        {
            throw new ArgumentException("Enter an HTTPS, Git or SSH repository URL, or an absolute local directory.");
        }
        if (Path.IsPathFullyQualified(location) && Directory.Exists(location))
        {
            return;
        }
        if (!Uri.TryCreate(location, UriKind.Absolute, out Uri? url) || url.Scheme is not ("https" or "git" or "ssh")
            || url.Query.Length > 0 || url.Fragment.Length > 0 || url.UserInfo.Length > 0 &&
            (url.Scheme != "ssh" || Uri.UnescapeDataString(url.UserInfo).Contains(':')))
        {
            throw new ArgumentException("Use an absolute local directory or a repository URL without credentials. For private repositories use Git's credential or SSH configuration.");
        }
    }

    private static async Task<string> ResolveAsync(XmakeWorkspace workspace, bool upgrading, CancellationToken cancel, IProgress<string>? progress)
    {
        string[] arguments = upgrading ? ["require", "--upgrade", "-y"] : ["require", "-y"];
        ProcessStartInfo start = XmakeService.ProjectCommand(workspace.Installation.Executable, workspace.Root, arguments);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        ChildRead<string> result;
        try
        {
            result = await ChildProcesses.RunAsync(start, ReadProgressAsync, cancel: limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new XmakeException("Xmake did not finish package resolution within its operation limit.");
        }
        WorkspaceTrust.Check(workspace.Root);
        if (result.ExitCode != 0)
        {
            throw new XmakeException($"Xmake package resolution exited with code {result.ExitCode}. Check the active configuration and package sources.");
        }
        return result.Output;

        async Task<string> ReadProgressAsync(Stream output)
        {
            using StreamReader reader = new(output, leaveOpen: true);
            Queue<string> messages = new();
            while (await reader.ReadLineAsync(limit.Token).ConfigureAwait(false) is { } line)
            {
                string stage = line.Trim();
                if (stage.Length is 0 or > 512 || stage.Contains("://", StringComparison.Ordinal) ||
                    !(stage.StartsWith("=> install ", StringComparison.Ordinal) || stage.StartsWith("=> uninstall ", StringComparison.Ordinal) ||
                      stage.StartsWith("=> download ", StringComparison.Ordinal)))
                {
                    continue;
                }
                if (messages.Count == 100)
                {
                    messages.Dequeue();
                }
                messages.Enqueue(stage);
                progress?.Report(stage);
            }
            return string.Join(Environment.NewLine, messages);
        }
    }

    public static string Requirement(NativeCatalogPackage package, string? constraint)
    {
        if (package.Source.Provider != Provider || !IsName(package.Name) || !IsName(package.Source.Name))
        {
            throw new ArgumentException("Choose a package from an Xrepo source.");
        }
        string suffix = constraint?.Trim() ?? string.Empty;
        if (suffix.Length > 256 || suffix.Any(char.IsControl))
        {
            throw new ArgumentException("Enter an Xmake version constraint on one line.");
        }
        return suffix.Length == 0 ? $"{package.Source.Name}@{package.Name}" : $"{package.Source.Name}@{package.Name} {suffix}";
    }

    internal static bool IsName(string name) => name.Length is > 0 and <= 120 && char.IsAsciiLetterOrDigit(name[0])
        && name.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.' or '+');

    private static Task<string> ProjectAsync(XmakeWorkspace workspace, string[] arguments, string action, CancellationToken cancel,
        string? input = null) => RunAsync(XmakeService.ProjectCommand(workspace.Installation.Executable, workspace.Root, arguments), action, cancel, input);

    private static async Task<string> RunAsync(ProcessStartInfo start, string action, CancellationToken cancel, string? input = null)
    {
        ChildResult result = await ChildProcesses.RunAsync(start, input, limit: TimeSpan.FromMinutes(10), cancel: cancel,
            mostOutput: 4 * 1024 * 1024).ConfigureAwait(false);
        WorkspaceTrust.Check(start.WorkingDirectory);
        if (!result.Succeeded)
        {
            throw new XmakeException($"Xmake exited with code {result.ExitCode} while {action}. Check the active configuration and package sources.");
        }
        return result.Output;
    }

    private sealed record Source([property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("directory")] string Directory, [property: JsonPropertyName("global")] bool Global,
        [property: JsonPropertyName("branch")] string? Branch, [property: JsonPropertyName("url")] string? Url);

    private sealed record Details([property: JsonPropertyName("require")] string? Requirement,
        [property: JsonPropertyName("version")] string? Version,
        [property: JsonPropertyName("description")] string? Description, [property: JsonPropertyName("license")] string? License,
        [property: JsonPropertyName("repo")] Repository? Repository, [property: JsonPropertyName("requires")] Requires? Requires,
        [property: JsonPropertyName("installdir")] string? InstallationDirectory, [property: JsonPropertyName("fetchinfo")] JsonElement FetchInfo,
        [property: JsonPropertyName("platforms")] string[]? Platforms, [property: JsonPropertyName("configs")] Option[]? Options,
        [property: JsonPropertyName("builtin_configs")] Option[]? BuiltInOptions);

    private sealed record Repository([property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("branch")] string? Branch, [property: JsonPropertyName("url")] string? Url);
    private sealed record Recipe([property: JsonPropertyName("versions")] string[]? Versions,
        [property: JsonPropertyName("homepage")] string? Homepage,
        [property: JsonPropertyName("latest")] string? LatestVersion);

    private sealed record Requires([property: JsonPropertyName("plat")] string? Platform,
        [property: JsonPropertyName("arch")] string? Architecture,
        [property: JsonPropertyName("configs")] ImmutableDictionary<string, JsonElement>? Configuration);

    private sealed record Option([property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("description")] string? Description,
        [property: JsonPropertyName("type")] string? Type, [property: JsonPropertyName("default")] JsonElement Default,
        [property: JsonPropertyName("values")] JsonElement[]? Values, [property: JsonPropertyName("readonly")] bool ReadOnly);

    private sealed record Graph([property: JsonPropertyName("root_packages")] string[] Roots,
        [property: JsonPropertyName("packages")] GraphNode[] Packages);

    private sealed record GraphNode([property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("version")] string? Version,
        [property: JsonPropertyName("deps")] string[] Dependencies);
}
