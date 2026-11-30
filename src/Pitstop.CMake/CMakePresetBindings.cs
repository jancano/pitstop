using System.Text.Json;
using Pitstop.Core;

namespace Pitstop.CMake;

/// <summary>Preflights direct preset bindings to the already approved binary tree. CMake evaluates the preset itself.</summary>
public static class CMakePresetBindings
{
    public static string? DirectBuildDirectory(string root, string configure)
    {
        using JsonDocument? document = DirectPresets(root);
        return document is null ? null : BuildDirectory(document.RootElement, root, configure);
    }

    public static bool Matches(string root, string configure, string buildPreset, string binaryDirectory)
    {
        using JsonDocument? document = DirectPresets(root);
        if (document is null || BuildDirectory(document.RootElement, root, configure) is not { } directory
            || !PathNames.Same(PathNames.Canonical(directory), PathNames.Canonical(binaryDirectory)))
        {
            return false;
        }
        JsonElement? build = Find(document.RootElement, "buildPresets", buildPreset);
        return JsonMembers.Text(build, "configurePreset") == configure;
    }

    public static IReadOnlySet<string> DirectBuildPresets(string root, string configure, string binaryDirectory)
    {
        using JsonDocument? document = DirectPresets(root);
        if (document is null || BuildDirectory(document.RootElement, root, configure) is not { } directory
            || !PathNames.Same(PathNames.Canonical(directory), PathNames.Canonical(binaryDirectory)))
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
        return JsonMembers.Items(document.RootElement, "buildPresets")
            .Where(preset => JsonMembers.Bool(preset, "hidden") != true && JsonMembers.Text(preset, "configurePreset") == configure)
            .Select(preset => JsonMembers.Text(preset, "name")).OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    private static JsonDocument? DirectPresets(string root)
    {
        string file = Path.Combine(root, "CMakePresets.json");
        if (!File.Exists(file) || File.Exists(Path.Combine(root, "CMakeUserPresets.json"))
            || !PathNames.Same(file, PathNames.Canonical(file)) || new FileInfo(file).Length > 512 * 1024)
        {
            return null;
        }
        try
        {
            JsonDocument document = CMakeFileApi.ReadJson(file);
            if (JsonMembers.Value(document.RootElement, "include") is null)
            {
                return document;
            }
            document.Dispose();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or CMakeException)
        {
        }
        return null;
    }

    private static string? BuildDirectory(JsonElement document, string root, string name)
    {
        if (JsonMembers.Text(Find(document, "configurePresets", name), "binaryDir") is not { Length: > 0 } directory)
        {
            return null;
        }
        const string source = "${sourceDir}";
        if (directory.StartsWith(source + "/", StringComparison.Ordinal))
        {
            directory = Path.Combine(root, directory[(source.Length + 1)..]);
        }
        try
        {
            return directory.Contains('$') || directory.Contains(';') || directory.StartsWith('~') ? null : Path.GetFullPath(directory, root);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static JsonElement? Find(JsonElement document, string group, string name)
    {
        JsonElement[] matches = [.. JsonMembers.Items(document, group).Where(preset => JsonMembers.Text(preset, "name") == name).Take(2)];
        return matches is [JsonElement found] && JsonMembers.Bool(found, "hidden") != true ? found : null;
    }
}
