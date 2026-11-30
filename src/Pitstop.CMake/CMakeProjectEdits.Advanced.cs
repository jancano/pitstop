using System.Text;
using Pitstop.Core;

namespace Pitstop.CMake;

public enum CMakeSourceKind { C, Cpp, Header, ModuleInterface, InterfacePartition, InternalPartition, Implementation }

public static partial class CMakeProjectEdits
{
    private const string DependencyTag = " # Pitstop managed dependency";

    public static CMakeProjectChange AddSource(CMakeWorkspace workspace, CMakeTarget target, string userPath,
        CMakeSourceKind kind, string content)
    {
        WorkspaceTrust.Check(workspace.Root);
        CheckTarget(workspace, target);
        bool moduleFile = kind is CMakeSourceKind.ModuleInterface or CMakeSourceKind.InterfacePartition or CMakeSourceKind.InternalPartition;
        if ((moduleFile || kind == CMakeSourceKind.Implementation) && !target.LanguageStandards.Any(standard => standard is "20" or "23" or "26"))
        {
            throw new CMakeException("The selected target needs an evaluated C++20 or newer compilation context.");
        }
        string extension = kind switch { CMakeSourceKind.C => ".c", CMakeSourceKind.Header => ".hpp", _ when moduleFile => ".cppm", _ => ".cpp" };
        string path = NewPath(workspace, target.SourceDirectory, userPath, extension);
        string relative = Relative(target.SourceDirectory, path);
        string? language = kind switch { CMakeSourceKind.C => "C", CMakeSourceKind.Header => null, _ => "CXX" };
        if (language is not null && !workspace.Compilers.Any(compiler => compiler.Language == language))
        {
            throw new CMakeException("Enable the source language in CMake before adding this file.");
        }
        string membership = kind switch
        {
            CMakeSourceKind.InternalPartition => "PRIVATE FILE_SET pitstop_internal_modules TYPE CXX_MODULES FILES",
            CMakeSourceKind.ModuleInterface or CMakeSourceKind.InterfacePartition => "PUBLIC FILE_SET CXX_MODULES FILES",
            _ => "PRIVATE",
        };
        return Plan(workspace, target.SourceDirectory, $"target_sources({target.Name} {membership} \"{relative}\")", path, content);
    }

    public static CMakeProjectChange AddTarget(CMakeWorkspace workspace, string name, string type, string relativeSource)
    {
        WorkspaceTrust.Check(workspace.Root);
        if (!SafeName(name) || name is "all" or "clean" or "help" or "install" or "package" or "test" or "edit_cache" or "rebuild_cache"
            || workspace.Targets.Any(target => string.Equals(name, target.Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new CMakeException("Choose a new, non-reserved CMake target name.");
        }
        if (type == "INTERFACE")
        {
            return Plan(workspace, workspace.Root, $"add_library({name} INTERFACE)");
        }
        if (type is not ("EXECUTABLE" or "STATIC" or "SHARED") || !workspace.Compilers.Any(compiler => compiler.Language == "CXX"))
        {
            throw new CMakeException("Choose a supported C++ target kind and enable CXX in the project.");
        }
        string path = NewPath(workspace, workspace.Root, relativeSource, ".cpp");
        string source = Relative(workspace.Root, path);
        string declaration = type == "EXECUTABLE" ? $"add_executable({name} \"{source}\")" : $"add_library({name} {type} \"{source}\")";
        string code = type == "EXECUTABLE" ? "int main() {\n    return 0;\n}\n" : "namespace {\n[[maybe_unused]] constexpr int initial_value = 0;\n}\n";
        return Plan(workspace, workspace.Root, declaration, path, code);
    }

    public static CMakeProjectChange AddDependency(CMakeWorkspace workspace, CMakeTarget consumer, CMakeTarget dependency, string visibility)
    {
        WorkspaceTrust.Check(workspace.Root);
        CheckTarget(workspace, consumer);
        CheckTarget(workspace, dependency, interfaceAllowed: true);
        if (consumer == dependency || dependency.Kind == "EXECUTABLE" || visibility is not ("PRIVATE" or "PUBLIC" or "INTERFACE")
            || consumer.DependencyIds.Contains(dependency.Id))
        {
            throw new CMakeException("Choose a different library that is not already a dependency of the selected target.");
        }
        Dictionary<string, CMakeTarget> targets = workspace.Targets.ToDictionary(target => target.Id, StringComparer.Ordinal);
        Queue<CMakeTarget> remaining = new([dependency]);
        HashSet<string> visited = [];
        while (remaining.TryDequeue(out CMakeTarget? current))
        {
            if (current.Id == consumer.Id)
            {
                throw new CMakeException("The proposed dependency would create a CMake target cycle.");
            }
            foreach (string id in current.DependencyIds)
            {
                if (visited.Add(id) && targets.TryGetValue(id, out CMakeTarget? next))
                {
                    remaining.Enqueue(next);
                }
            }
        }
        return Plan(workspace, consumer.SourceDirectory, $"target_link_libraries({consumer.Name} {visibility} {dependency.Name})" + DependencyTag);
    }

    public static CMakeProjectChange RemoveManagedDependency(CMakeWorkspace workspace, CMakeTarget consumer, CMakeTarget dependency)
    {
        WorkspaceTrust.Check(workspace.Root);
        CheckTarget(workspace, consumer);
        CheckTarget(workspace, dependency, interfaceAllowed: true);
        if (!consumer.DependencyIds.Contains(dependency.Id))
        {
            throw new CMakeException("The evaluated target has no dependency on the selected library.");
        }
        string[] declarations = [.. new[] { "PRIVATE", "PUBLIC", "INTERFACE" }.Select(visibility =>
            $"target_link_libraries({consumer.Name} {visibility} {dependency.Name})" + DependencyTag)];
        return Plan(workspace, consumer.SourceDirectory, "", removals: declarations);
    }

    private static CMakeProjectChange Plan(CMakeWorkspace workspace, string directory, string addition, string? source = null, string? contents = null,
        IReadOnlyList<string>? removals = null)
    {
        string script = Path.Combine(directory, CMakeService.ProjectFile);
        if (!PathNames.IsUnder(script, workspace.Root) || PathNames.Within(script, workspace.BuildDirectory)
            || !PathNames.Same(script, PathNames.Canonical(script)) || !workspace.Inputs.Contains(script, PathNames.Comparer))
        {
            throw new CMakeException("The evaluated project has no editable CMakeLists.txt at the target location.");
        }
        using FileStream input = File.OpenRead(script);
        if (input.Length > MaxScript)
        {
            throw new CMakeException("The CMake script exceeds the supported edit size.");
        }
        using StreamReader reader = new(input, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        string before = reader.ReadToEnd();
        string trimmed = before.TrimEnd();
        int offset = trimmed.LastIndexOf('\n') + 1;
        bool managed = trimmed[offset..] == Marker && before.IndexOf(Marker, StringComparison.Ordinal) == offset;
        string newline = before.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string? proposed = managed ? before.Insert(offset, addition + newline) : null;
        if (removals is not null)
        {
            string[] matching = [.. before.Split('\n').Select(line => line.TrimEnd('\r')).Where(removals.Contains).Take(2)];
            int start = matching is [string found] ? before.IndexOf(found, StringComparison.Ordinal) : -1;
            int end = start >= 0 ? before.IndexOf('\n', start) : -1;
            if (!managed || matching is not [string line] || start < 0 || end < 0 || end >= offset
                || (start > 0 && before[start - 1] != '\n') || before[start..end].TrimEnd('\r') != line)
            {
                throw new CMakeException("Only an unambiguous dependency previously added by Pitstop can be removed here. Review other dependencies in the CMake editor.");
            }
            addition = line;
            proposed = before.Remove(start, end + 1 - start);
        }
        return new(workspace.Root, workspace.BuildDirectory, script, before, addition, proposed, source, contents) { IsRemoval = removals is not null };
    }

    private static void CheckTarget(CMakeWorkspace workspace, CMakeTarget target, bool interfaceAllowed = false)
    {
        if (!workspace.Targets.Contains(target) || !SafeName(target.Name) || (target.Kind is not ("EXECUTABLE" or "STATIC_LIBRARY" or "SHARED_LIBRARY" or "OBJECT_LIBRARY")
            && !(interfaceAllowed && target.Kind == "INTERFACE_LIBRARY")))
        {
            throw new CMakeException("Choose a supported target from the evaluated CMake project.");
        }
    }

    private static bool SafeName(string name) => name.Length is > 0 and <= 100 && char.IsAsciiLetterOrDigit(name[0])
        && name.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '+');

    private static string NewPath(CMakeWorkspace workspace, string directory, string path, string extension)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
        {
            throw new CMakeException("Enter a source path relative to the target directory.");
        }
        string full = Path.GetFullPath(Path.HasExtension(path) ? path : path + extension, directory);
        bool validExtension = extension == ".hpp" ? Path.GetExtension(full).ToLowerInvariant() is ".h" or ".hh" or ".hpp" or ".hxx"
            : string.Equals(Path.GetExtension(full), extension, StringComparison.OrdinalIgnoreCase);
        if (!validExtension || !PathNames.IsUnder(full, directory) || !PathNames.IsUnder(full, workspace.Root)
            || PathNames.Within(full, workspace.BuildDirectory) || !Directory.Exists(Path.GetDirectoryName(full))
            || !PathNames.Same(full, PathNames.Canonical(full)) || File.Exists(full) || Directory.Exists(full))
        {
            throw new CMakeException($"Choose a new {extension} file in an existing directory of the target's source tree.");
        }
        return full;
    }

    private static string Relative(string directory, string file)
    {
        string path = Path.GetRelativePath(directory, file).Replace('\\', '/');
        if (path.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.' or '/' or ' ')))
        {
            throw new CMakeException("The source path must use portable CMake name characters.");
        }
        return path;
    }
}

public sealed record CMakeProjectChange(string Root, string Build, string Script, string Original, string Addition, string? Proposed, string? NewFile, string? Content)
{
    public bool IsRemoval { get; init; }
    public string ApplyTo(string current)
    {
        WorkspaceTrust.Check(Root);
        if (Proposed is null || current != Original || !PathNames.Same(Script, PathNames.Canonical(Script))
            || !PathNames.IsUnder(Script, Root) || PathNames.Within(Script, Build))
        {
            throw new IOException("The CMake script changed or has no managed insertion point. Review the proposal again.");
        }
        return Proposed;
    }

    public void CheckNewFile()
    {
        WorkspaceTrust.Check(Root);
        if (NewFile is { } file && (!PathNames.Same(file, PathNames.Canonical(file)) || File.Exists(file)
            || Directory.Exists(file) || !PathNames.IsUnder(file, Root) || PathNames.Within(file, Build)))
        {
            throw new IOException("The planned source path changed after review.");
        }
    }
}
