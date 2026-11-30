using System.Text.Json;
using System.Text.RegularExpressions;
using Pitstop.Core;

namespace Pitstop.CMake;

/// <summary>Resolves the preset fields needed to associate a build with an approved Ninja tree. CMake evaluates availability and runs the preset.</summary>
public sealed partial class CMakePresetBindings
{
    private const int MaxFiles = 48;
    private const int MaxDepth = 32;
    private const int MaxPresets = 2048;
    private readonly string root;
    private readonly Dictionary<string, Preset> configure = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Preset> builds = new(StringComparer.Ordinal);
    private readonly HashSet<string> inputs = new(PathNames.Comparer);
    private readonly HashSet<string> reading = new(PathNames.Comparer);

    private CMakePresetBindings(string root) => this.root = root;

    public IReadOnlyCollection<string> Inputs => inputs;

    public static CMakePresetBindings? Read(string root)
    {
        WorkspaceTrust.Check(root);
        CMakePresetBindings bindings = new(root);
        try
        {
            foreach (string name in new[] { "CMakePresets.json", "CMakeUserPresets.json" })
            {
                string path = Path.Combine(root, name);
                if (File.Exists(path))
                {
                    bindings.ReadFile(path, 0);
                }
            }
            return bindings;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or CMakeException)
        {
            return null;
        }
    }

    public string? BuildDirectory(string name)
    {
        if (!configure.TryGetValue(name, out Preset? preset) || preset.Hidden)
        {
            return null;
        }
        try
        {
            string? raw = InheritedField(preset, configure, "binaryDir", [], 0);
            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }
            string? generator = InheritedField(preset, configure, "generator", [], 0);
            string expanded = Expand(raw, preset.File, preset.Version, name, generator, preset, []);
            return expanded.Length == 0 ? null : Path.GetFullPath(expanded, root);
        }
        catch (Exception error) when (error is ArgumentException or IOException or CMakeException)
        {
            return null;
        }
    }

    public static bool Matches(string root, string configure, string buildPreset, string binaryDirectory) =>
        Read(root)?.AvailableBuilds(configure, binaryDirectory).Contains(buildPreset) == true;

    public IReadOnlySet<string> AvailableBuilds(string configurePreset, string directory)
    {
        HashSet<string> result = new(StringComparer.Ordinal);
        try
        {
            if (BuildDirectory(configurePreset) is not { } declared || !PathNames.Same(declared, Path.GetFullPath(directory))
                || !PathNames.Same(PathNames.Canonical(declared), PathNames.Canonical(directory)))
            {
                return result;
            }
            foreach ((string name, Preset preset) in builds)
            {
                if (!preset.Hidden && InheritedField(preset, builds, "configurePreset", [], 0) == configurePreset)
                {
                    result.Add(name);
                }
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or CMakeException)
        {
            result.Clear();
        }
        return result;
    }

    private void ReadFile(string file, int depth)
    {
        // The CLI also loads these exact files. Read explicitly referenced JSON only, and bound both file size and depth.
        string canonical = PathNames.Canonical(file);
        if (reading.Contains(canonical) || depth >= MaxDepth || inputs.Count >= MaxFiles
            || !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            throw new CMakeException("The CMake preset include graph is invalid or exceeds its limit.");
        }
        if (!inputs.Add(canonical))
        {
            return;
        }
        reading.Add(canonical);
        using FileStream stream = File.OpenRead(canonical);
        if (stream.Length > 512 * 1024)
        {
            throw new CMakeException("The CMake preset file exceeds its limit.");
        }
        using JsonDocument document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 48 });
        JsonElement data = document.RootElement;
        int version = JsonMembers.Number(data, "version") ?? 0;
        if (version < 1)
        {
            throw new CMakeException("The CMake preset file has an invalid version.");
        }
        foreach (string include in JsonMembers.Texts(data, "include"))
        {
            string resolved = Expand(include, file, version, null, null, null, []);
            if (resolved.Length == 0)
            {
                throw new CMakeException("The CMake preset include has no path.");
            }
            ReadFile(Path.GetFullPath(resolved, Path.GetDirectoryName(file)!), depth + 1);
        }
        ReadGroup(data, "configurePresets", configure, file, version);
        ReadGroup(data, "buildPresets", builds, file, version);
        reading.Remove(canonical);
    }

    private static void ReadGroup(JsonElement data, string key, Dictionary<string, Preset> destination, string file, int version)
    {
        foreach (JsonElement preset in JsonMembers.Items(data, key))
        {
            if (JsonMembers.Text(preset, "name") is not { Length: > 0 } name || destination.Count >= MaxPresets)
            {
                throw new CMakeException("The CMake preset group is invalid or exceeds its limit.");
            }
            string[] parents = JsonMembers.Text(preset, "inherits") is { } parent ? [parent] : [.. JsonMembers.Texts(preset, "inherits")];
            if (!destination.TryAdd(name, new(preset.Clone(), file, version, parents)))
            {
                throw new CMakeException("The CMake preset group contains a duplicate name.");
            }
        }
    }

    private static string? InheritedField(Preset preset, Dictionary<string, Preset> group, string key, HashSet<Preset> visited, int depth)
    {
        CheckDepth(depth);
        if (!visited.Add(preset))
        {
            return null;
        }
        if (JsonMembers.Text(preset.Data, key) is { Length: > 0 } own)
        {
            return own;
        }
        foreach (string parent in preset.Parents)
        {
            if (InheritedField(Parent(group, parent), group, key, visited, depth + 1) is { } inherited)
            {
                return inherited;
            }
        }
        return null;
    }

    private JsonElement? InheritedVariable(Preset preset, string key, HashSet<Preset> visited, int depth)
    {
        CheckDepth(depth);
        if (!visited.Add(preset))
        {
            return null;
        }
        if (JsonMembers.Value(JsonMembers.Object(preset.Data, "environment"), key) is { } own)
        {
            return own;
        }
        foreach (string parent in preset.Parents)
        {
            if (InheritedVariable(Parent(configure, parent), key, visited, depth + 1) is { } inherited)
            {
                return inherited;
            }
        }
        return null;
    }

    private string Expand(string text, string origin, int version, string? name, string? generator, Preset? preset, HashSet<string> expanding)
    {
        CheckDepth(expanding.Count);
        if (text.Length > 32_768)
        {
            throw new CMakeException("The CMake preset path exceeds its limit.");
        }
        string expanded = Macro().Replace(text, match =>
        {
            string key = match.Groups["key"].Value;
            return match.Groups["scope"].Value switch
            {
                "penv" when name is not null || version >= 7 => Environment.GetEnvironmentVariable(key) ?? "",
                "env" when preset is not null => Variable(key),
                "" when name is not null || version >= 9 => Standard(key),
                _ => throw new CMakeException("The CMake preset path contains an unsupported macro."),
            };
        });
        if (expanded.Length > 32_768 || expanded.IndexOf('\0') >= 0)
        {
            throw new CMakeException("The CMake preset path exceeds its limit.");
        }
        return expanded;

        string Standard(string key) => key switch
        {
            "sourceDir" => root,
            "sourceParentDir" => Path.GetDirectoryName(root) ?? root,
            "sourceDirName" => Path.GetFileName(root),
            "presetName" when name is not null => name,
            "generator" when generator is not null => generator,
            "fileDir" when version >= 4 => Path.GetDirectoryName(origin)!,
            "hostSystemName" when version >= 3 => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "Darwin" : "Linux",
            "dollar" => "$",
            "pathListSep" when version >= 5 => Path.PathSeparator.ToString(),
            _ => throw new CMakeException("The CMake preset path contains an unsupported macro."),
        };

        string Variable(string key)
        {
            JsonElement? value = InheritedVariable(preset!, key, [], 0);
            if (value?.ValueKind == JsonValueKind.Null || value is null)
            {
                return Environment.GetEnvironmentVariable(key) ?? "";
            }
            if (value is not { ValueKind: JsonValueKind.String } || !expanding.Add(key))
            {
                throw new CMakeException("The CMake preset environment is invalid.");
            }
            string resolved = Expand(value.Value.GetString()!, origin, version, name, generator, preset, expanding);
            expanding.Remove(key);
            return resolved;
        }
    }

    private static Preset Parent(Dictionary<string, Preset> group, string name) =>
        group.GetValueOrDefault(name) ?? throw new CMakeException("A CMake preset inherits an unknown parent.");

    private static void CheckDepth(int depth)
    {
        if (depth >= MaxDepth)
        {
            throw new CMakeException("The CMake preset inheritance or environment exceeds its limit.");
        }
    }

    [GeneratedRegex(@"\$(?<scope>[a-z]*)\{(?<key>[^{}]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Macro();

    private sealed record Preset(JsonElement Data, string File, int Version, string[] Parents)
    {
        public bool Hidden => JsonMembers.Bool(Data, "hidden") == true;
    }
}
