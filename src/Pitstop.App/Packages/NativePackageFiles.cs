using System.Collections.Concurrent;
using Pitstop.Core;
using Pitstop.ProjectSystem;
using Pitstop.Xmake;

namespace Pitstop.App.Packages;

internal static class NativePackageFiles
{
    private static readonly ConcurrentDictionary<string, string> Installations = new(PathNames.Comparer);

    internal static bool Learn(XmakeWorkspace workspace)
    {
        bool added = false;
        foreach (NativePackageInstallation package in workspace.InstalledPackages)
        {
            string folder = Path.TrimEndingDirectorySeparator(package.Directory);
            if (!Path.IsPathFullyQualified(folder) || PathNames.Same(folder, workspace.Root) ||
                PathNames.IsUnder(workspace.Root, folder) || !HasManifest(folder) || !PathNames.Same(folder, PathNames.Canonical(folder)) ||
                workspace.ProjectFiles.Any(file => PathNames.IsUnder(file, folder)))
            {
                continue;
            }
            string name = package.Version is { Length: > 0 } version ? $"{package.Name} {version}" : package.Name;
            added |= Installations.TryAdd(folder, name);
        }
        return added;
    }

    internal static string? PackageOf(string path)
    {
        if (Installations.IsEmpty)
        {
            return null;
        }
        for (string? folder = Path.TrimEndingDirectorySeparator(path); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (Installations.TryGetValue(folder, out string? name) && HasManifest(folder))
            {
                return name;
            }
        }
        return null;
    }

    internal static string? PackageBelow(string directory) =>
        Installations.FirstOrDefault(pair => PathNames.IsUnder(pair.Key, directory) && HasManifest(pair.Key)).Value;

    private static bool HasManifest(string directory) => File.Exists(Path.Combine(directory, "manifest.txt"));
}
