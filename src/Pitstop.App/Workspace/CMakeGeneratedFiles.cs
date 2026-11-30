using System.Collections.Concurrent;
using System.Collections.Immutable;
using Pitstop.CMake;
using Pitstop.Core;

namespace Pitstop.App.Workspace;

internal static class CMakeGeneratedFiles
{
    private static readonly ConcurrentDictionary<CMakeWorkspaceSession, (ImmutableHashSet<string> Generated, string? Library)> Open = new();

    public static void Follow(CMakeWorkspaceSession session, CMakeWorkspace? workspace)
    {
        if (workspace is null)
        {
            Open.TryRemove(session, out _);
            return;
        }
        string build = workspace.BuildDirectory;
        ImmutableHashSet<string> generated = workspace.Targets.SelectMany(target => target.Sources.Where(source => source.Generated).Select(source => source.Path)
                .Concat(target.Artifacts))
            .Concat([Path.Combine(build, "CMakeCache.txt"), Path.Combine(build, "compile_commands.json"), Path.Combine(build, "build.ninja")])
            .Where(path => PathNames.Within(path, build)).ToImmutableHashSet(PathNames.Comparer);
        string? library = null;
        CMakeCompiler? compiler = workspace.Compilers.FirstOrDefault(compiler => compiler is { Language: "CXX", Id: "Clang" });
        if (compiler is not null && Path.IsPathFullyQualified(compiler.Path) && !PathNames.Within(compiler.Path, workspace.Root)
            && Path.GetDirectoryName(Path.GetDirectoryName(compiler.Path)) is { } sdk && workspace.Targets.Any(target =>
                target.CompileDependencyIds.Any(id => id.StartsWith("__cmake_cxx_std_", StringComparison.Ordinal))))
        {
            string directory = Path.Combine(sdk, "share", "libc++", "v1");
            if (File.Exists(Path.Combine(directory, "std.cppm")) && PathNames.Same(directory, PathNames.Canonical(directory)))
            {
                library = directory;
            }
        }
        Open[session] = (generated, library);
    }

    public static bool Holds(string path) => Open.Any(entry => entry.Value.Generated.Contains(path)
        || entry.Value.Library is { } library && PathNames.IsUnder(path, library));
}
