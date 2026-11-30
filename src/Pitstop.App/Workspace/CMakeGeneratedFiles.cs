using System.Collections.Concurrent;
using System.Collections.Immutable;
using Pitstop.CMake;
using Pitstop.Core;

namespace Pitstop.App.Workspace;

internal static class CMakeGeneratedFiles
{
    private static readonly ConcurrentDictionary<CMakeWorkspaceSession, ImmutableHashSet<string>> Open = new();

    public static void Follow(CMakeWorkspaceSession session, CMakeWorkspace? workspace)
    {
        if (workspace is null)
        {
            Open.TryRemove(session, out _);
            return;
        }
        string build = workspace.BuildDirectory;
        Open[session] = workspace.Targets.SelectMany(target => target.Sources.Where(source => source.Generated).Select(source => source.Path)
                .Concat(target.Artifacts))
            .Concat([Path.Combine(build, "CMakeCache.txt"), Path.Combine(build, "compile_commands.json"), Path.Combine(build, "build.ninja")])
            .Where(path => PathNames.Within(path, build)).ToImmutableHashSet(PathNames.Comparer);
    }

    public static bool Holds(string path) => Open.Any(entry => entry.Value.Contains(path));
}
