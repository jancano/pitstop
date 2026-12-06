using System.Collections.Immutable;
using System.Text.Json;
using Pitstop.Core;
using Pitstop.ProjectSystem;

namespace Pitstop.CMake;

internal static class CMakeFileApi
{
    private const string Client = "client-pitstop";
    private const string Query = "query.json";
    private const int MaxTargets = 10_000;
    private const int MaxReplyBytes = 32 * 1024 * 1024;
    private static readonly (string Kind, int Version)[] Requests = [("codemodel", 2), ("cache", 2), ("toolchains", 1), ("cmakeFiles", 1)];

    private static string Api(string build) => Path.Combine(build, ".cmake", "api", "v1");

    public static string WriteQuery(string build)
    {
        string folder = Within(Path.Combine(Api(build), "query", Client), build);
        Directory.CreateDirectory(folder);
        string operation = Guid.NewGuid().ToString("N");
        string file = Within(Path.Combine(folder, Query), build);
        AtomicFile.Write(file, JsonSerializer.SerializeToUtf8Bytes(new
        {
            client = new { operation },
            requests = Requests.Select(entry => new { kind = entry.Kind, version = entry.Version }),
        }));
        return operation;
    }

    public static CMakeWorkspace Read(string root, CMakeProfile profile, CMakeInstallation installation, string operation, CancellationToken cancel)
    {
        string build = profile.BuildDirectory;
        string reply = Within(Path.Combine(Api(build), "reply"), build);
        string[] indexes = [.. Directory.EnumerateFiles(reply, "index-*.json").Take(257)];
        if (indexes.Length > 256)
        {
            throw new CMakeException("The CMake File API reply directory has too many indexes.");
        }
        foreach (string index in indexes.OrderDescending(StringComparer.Ordinal))
        {
            cancel.ThrowIfCancellationRequested();
            using JsonDocument document = ReadJson(Within(index, reply));
            JsonElement data = document.RootElement;
            JsonElement? response = JsonMembers.Object(JsonMembers.Object(JsonMembers.Object(data, "reply"), Client), Query);
            if (JsonMembers.Text(JsonMembers.Object(response, "client"), "operation") != operation)
            {
                continue;
            }
            JsonElement? generator = JsonMembers.Object(JsonMembers.Object(data, "cmake"), "generator");
            if (JsonMembers.Text(generator, "name") != "Ninja" || JsonMembers.Bool(generator, "multiConfig") != false)
            {
                throw new CMakeException("This CMake profile requires the single-configuration Ninja generator.");
            }
            IReadOnlyList<JsonElement> responses = JsonMembers.Items(response, "responses");
            using JsonDocument codemodel = ReadObject(reply, responses, "codemodel", 2);
            using JsonDocument cache = ReadObject(reply, responses, "cache", 2);
            using JsonDocument toolchains = ReadObject(reply, responses, "toolchains", 1);
            using JsonDocument files = ReadObject(reply, responses, "cmakeFiles", 1);
            return ReadWorkspace(root, profile, installation, reply, codemodel.RootElement, cache.RootElement, toolchains.RootElement, files.RootElement, cancel);
        }
        throw new CMakeException("CMake did not return a File API reply for this configure operation.");
    }

    private static CMakeWorkspace ReadWorkspace(string root, CMakeProfile profile, CMakeInstallation installation, string reply,
        JsonElement codemodel, JsonElement cache, JsonElement toolchains, JsonElement files, CancellationToken cancel)
    {
        string build = profile.BuildDirectory;
        JsonElement? paths = JsonMembers.Object(codemodel, "paths");
        if (!PathNames.Same(Path.GetFullPath(Required(paths, "source")), root)
            || !PathNames.Same(Path.GetFullPath(Required(paths, "build")), build))
        {
            throw new CMakeException("The CMake File API reply belongs to another source or build directory.");
        }
        IReadOnlyList<JsonElement> configurations = JsonMembers.Items(codemodel, "configurations");
        if (configurations.Count != 1)
        {
            throw new CMakeException("The CMake File API reply must contain one Ninja configuration.");
        }
        JsonElement configuration = configurations[0];
        IReadOnlyList<JsonElement> references = JsonMembers.Items(configuration, "targets");
        if (references.Count > MaxTargets)
        {
            throw new CMakeException("The CMake configuration exceeds the target indexing limit.");
        }
        ImmutableArray<CMakeTarget>.Builder targets = ImmutableArray.CreateBuilder<CMakeTarget>(references.Count);
        HashSet<string> targetIds = new(StringComparer.Ordinal);
        string? cmakeRoot = Cache(cache, "CMAKE_ROOT");
        foreach (JsonElement reference in references)
        {
            cancel.ThrowIfCancellationRequested();
            using JsonDocument document = ReadReference(reply, reference);
            CMakeTarget target = ReadTarget(document.RootElement, root, build);
            if (target.Id != Required(reference, "id") || target.Name != Required(reference, "name") || !targetIds.Add(target.Id))
            {
                throw new CMakeException("A CMake target does not match its File API reference.");
            }
            targets.Add(target.Kind == "UTILITY" && IsCTestDashboardTarget(document.RootElement, cmakeRoot)
                ? target with { IsCTestDashboardTarget = true } : target);
        }
        ImmutableArray<CMakeCompiler> compilers = [.. JsonMembers.Items(toolchains, "toolchains").Select(item =>
        {
            JsonElement? compiler = JsonMembers.Object(item, "compiler");
            return new CMakeCompiler(Required(item, "language"), Required(compiler, "path"),
                JsonMembers.Text(compiler, "id"), JsonMembers.Text(compiler, "version"), JsonMembers.Text(compiler, "target"));
        })];
        ImmutableArray<string> inputs = [.. JsonMembers.Items(files, "inputs")
            .Where(item => JsonMembers.Bool(item, "isCMake") != true)
            .Select(item => Path.GetFullPath(Required(item, "path"), root))
            .Where(path => PathNames.Within(path, root) && !PathNames.Within(path, build)).Distinct(PathNames.Comparer)];
        string? platform = Cache(cache, "CMAKE_SYSTEM_NAME");
        string? architecture = Cache(cache, "CMAKE_SYSTEM_PROCESSOR");
        CMakeCompiler? cpp = compilers.FirstOrDefault(compiler => compiler.Language == "CXX");
        NativeConfiguration identity = new(Required(configuration, "name", allowEmpty: true), platform ?? string.Empty, architecture ?? string.Empty,
            cpp is null ? null : string.Join(' ', new[] { cpp.Id, cpp.Version }.OfType<string>()));
        return new(root, profile, installation, "Ninja", identity, targets.MoveToImmutable(), compilers, inputs, null, null);
    }

    private static bool IsCTestDashboardTarget(JsonElement target, string? cmakeRoot)
    {
        if (cmakeRoot is null || !Path.IsPathFullyQualified(cmakeRoot))
        {
            return false;
        }
        JsonElement? graph = JsonMembers.Object(target, "backtraceGraph");
        JsonElement? frame = At(JsonMembers.Items(graph, "nodes"), target, "backtrace");
        IReadOnlyList<JsonElement> files = JsonMembers.Items(graph, "files");
        return JsonMembers.Number(frame, "file") is int index && index >= 0 && index < files.Count
            && files[index].ValueKind == JsonValueKind.String && files[index].GetString() is { } path && Path.IsPathFullyQualified(path)
            && PathNames.Same(Path.GetFullPath(path), Path.GetFullPath(Path.Combine(cmakeRoot, "Modules", "CTestTargets.cmake")));
    }

    private static CMakeTarget ReadTarget(JsonElement target, string root, string build)
    {
        IReadOnlyList<JsonElement> groups = JsonMembers.Items(target, "compileGroups");
        IReadOnlyList<JsonElement> sourceGroups = JsonMembers.Items(target, "sourceGroups");
        IReadOnlyList<JsonElement> fileSets = JsonMembers.Items(target, "fileSets");
        JsonElement? paths = JsonMembers.Object(target, "paths");
        IReadOnlyList<JsonElement> backtraces = JsonMembers.Items(JsonMembers.Object(target, "backtraceGraph"), "nodes");
        ImmutableArray<CMakeSource> sources = [.. JsonMembers.Items(target, "sources").Select(item =>
        {
            string path = Path.GetFullPath(Required(item, "path"), root);
            string? group = JsonMembers.Text(At(sourceGroups, item, "sourceGroupIndex"), "name");
            string? fileSet = JsonMembers.Text(At(fileSets, item, "fileSetIndex"), "type");
            NativeLanguage language = JsonMembers.Text(At(groups, item, "compileGroupIndex"), "language") switch
            {
                "C" => NativeLanguage.C,
                "CXX" => NativeLanguage.Cpp,
                _ => NativeLanguage.Unknown,
            };
            return new CMakeSource(path, group, fileSet, JsonMembers.Bool(item, "isGenerated") == true, language,
                JsonMembers.Number(At(backtraces, item, "backtrace"), "line"));
        })];
        return new CMakeTarget(Required(target, "id"), Required(target, "name"), Required(target, "type"),
            Path.GetFullPath(Required(paths, "source"), root), Within(Path.GetFullPath(Required(paths, "build"), build), build),
            sources, [.. JsonMembers.Items(target, "artifacts").Select(item => Path.GetFullPath(Required(item, "path"), build))],
            [.. JsonMembers.Items(target, "dependencies").Select(item => Required(item, "id"))],
            [.. groups.Select(group => JsonMembers.Text(JsonMembers.Object(group, "languageStandard"), "standard")).OfType<string>().Distinct()])
        {
            CompileDependencyIds = [.. JsonMembers.Items(target, "compileDependencies").Select(item => Required(item, "id"))],
        };
    }

    private static string? Cache(JsonElement cache, string name) =>
        JsonMembers.Items(cache, "entries").Where(item => JsonMembers.Text(item, "name") == name)
            .Select(item => JsonMembers.Text(item, "value")).FirstOrDefault();

    private static JsonElement? At(IReadOnlyList<JsonElement> items, JsonElement owner, string index) =>
        JsonMembers.Number(owner, index) is int i && i >= 0 && i < items.Count ? items[i] : null;

    private static JsonDocument ReadObject(string reply, IReadOnlyList<JsonElement> responses, string kind, int version)
    {
        foreach (JsonElement response in responses)
        {
            if (JsonMembers.Text(response, "kind") != kind || JsonMembers.Number(JsonMembers.Object(response, "version"), "major") != version)
            {
                continue;
            }
            JsonDocument document = ReadReference(reply, response);
            if (JsonMembers.Text(document.RootElement, "kind") == kind &&
                JsonMembers.Number(JsonMembers.Object(document.RootElement, "version"), "major") == version)
            {
                return document;
            }
            document.Dispose();
        }
        throw new CMakeException($"CMake did not return a valid {kind} v{version} reply.");
    }

    private static JsonDocument ReadReference(string reply, JsonElement reference)
    {
        string file = Required(reference, "jsonFile");
        if (file != Path.GetFileName(file) || file.IndexOfAny([':', '/', '\\']) >= 0 || !file.EndsWith(".json", StringComparison.Ordinal))
        {
            throw new CMakeException("A CMake File API reply references an invalid filename.");
        }
        return ReadJson(Within(Path.Combine(reply, file), reply));
    }

    internal static JsonDocument ReadJson(string file)
    {
        using FileStream stream = File.OpenRead(file);
        if (stream.Length is <= 0 or > MaxReplyBytes)
        {
            throw new CMakeException("A CMake JSON file exceeds the supported size or is empty.");
        }
        byte[] bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 48 });
    }

    internal static string Within(string path, string root)
    {
        string full = Path.GetFullPath(path);
        if (!PathNames.Within(full, root) || OperatingSystem.IsWindows() && Path.GetRelativePath(root, full).Contains(':'))
        {
            throw new CMakeException("A CMake path lies outside the selected build directory.");
        }
        string canonical = PathNames.Canonical(full);
        if (!PathNames.Within(canonical, root))
        {
            throw new CMakeException("A CMake path resolves outside the selected build directory.");
        }
        return canonical;
    }

    private static string Required(JsonElement? item, string key, bool allowEmpty = false) =>
        JsonMembers.Text(item, key) is { } text && (allowEmpty || !string.IsNullOrWhiteSpace(text))
            ? text : throw new CMakeException($"The CMake File API reply has an invalid '{key}' field.");
}
