using System.Text;
using Pitstop.Core;

namespace Pitstop.CMake;

public static partial class CMakeProjectEdits
{
    private const string Marker = "# Pitstop target membership";
    private const int MaxScript = 512 * 1024;

    public static CMakeMembershipEdit AddExistingSource(CMakeWorkspace workspace, CMakeTarget target, string file)
    {
        WorkspaceTrust.Check(workspace.Root);
        if (!workspace.Targets.Contains(target) || target.Kind is not ("EXECUTABLE" or "STATIC_LIBRARY" or "SHARED_LIBRARY" or "OBJECT_LIBRARY")
            || target.Name.Length == 0 || target.Name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.' or '+')))
        {
            throw new CMakeException("Choose a supported evaluated CMake target.");
        }
        string script = Path.Combine(target.SourceDirectory, CMakeService.ProjectFile);
        if (!workspace.Inputs.Contains(script, PathNames.Comparer) || !PathNames.Within(script, workspace.Root)
            || !PathNames.Same(script, PathNames.Canonical(script)))
        {
            throw new CMakeException("Use the target's CMake script to manage its source membership.");
        }
        string source = Path.GetFullPath(file);
        if (!PathNames.IsUnder(source, target.SourceDirectory) || !PathNames.Same(source, PathNames.Canonical(source))
            || PathNames.Within(source, workspace.BuildDirectory) || !File.Exists(source)
            || target.Sources.Any(item => PathNames.Same(item.Path, source)))
        {
            throw new CMakeException("Choose an existing source file in the target directory that is available to add.");
        }
        string relative = Path.GetRelativePath(target.SourceDirectory, source).Replace('\\', '/');
        if (relative.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.' or '/' or ' ')))
        {
            throw new CMakeException("This file name needs a manual CMake membership declaration.");
        }
        string? language = Path.GetExtension(source).ToLowerInvariant() switch
        {
            ".c" => "C",
            ".cpp" or ".cc" or ".cxx" => "CXX",
            ".h" or ".hh" or ".hpp" or ".hxx" => null,
            _ => throw new CMakeException("Choose a traditional C/C++ source or header."),
        };
        if (language is not null && !workspace.Compilers.Any(compiler => compiler.Language == language))
        {
            throw new CMakeException("Enable the source file's language in CMake before adding it to the target.");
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
        if (trimmed[offset..] != Marker || before.IndexOf(Marker, StringComparison.Ordinal) != offset)
        {
            throw new CMakeException("Use the CMake editor to change membership in this project. Reviewed insertion is available in Pitstop-generated projects.");
        }
        string line = $"target_sources({target.Name} PRIVATE \"{relative}\")";
        string newline = before.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return new(workspace.Root, script, source, before, before.Insert(offset, line + newline), line);
    }
}

public sealed record CMakeMembershipEdit(string Root, string Script, string Source, string Original, string Proposed, string Line)
{
    public string ApplyTo(string current)
    {
        WorkspaceTrust.Check(Root);
        if (current != Original || !PathNames.Same(Script, PathNames.Canonical(Script))
            || !PathNames.Same(Source, PathNames.Canonical(Source)) || !File.Exists(Source))
        {
            throw new IOException("The CMake script or source changed after the preview. Review the change again.");
        }
        return Proposed;
    }
}
