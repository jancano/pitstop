using Pitstop.Core;

namespace Pitstop.CMake;

/// <summary>Serializes Pitstop operations that can change one CMake binary tree, including between windows.</summary>
public static class CMakeBuildTrees
{
    private static readonly Dictionary<string, Tree> Trees = new(PathNames.Comparer);

    public static async Task<IDisposable> EnterAsync(string build, CancellationToken cancel)
    {
        string path = PathNames.Canonical(build);
        Tree tree;
        lock (Trees)
        {
            if (!Trees.TryGetValue(path, out tree!))
            {
                Trees.Add(path, tree = new());
            }
            tree.Users++;
        }
        try
        {
            await tree.Gate.WaitAsync(cancel).ConfigureAwait(false);
            return new Lease(path, tree);
        }
        catch
        {
            Leave(path, tree);
            throw;
        }
    }

    private static void Leave(string path, Tree tree)
    {
        lock (Trees)
        {
            if (--tree.Users == 0)
            {
                Trees.Remove(path);
                tree.Gate.Dispose();
            }
        }
    }

    private sealed class Tree
    {
        public SemaphoreSlim Gate { get; } = new(1);
        public int Users { get; set; }
    }

    private sealed class Lease(string path, Tree tree) : IDisposable
    {
        private Tree? held = tree;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref held, null) is { } current)
            {
                current.Gate.Release();
                Leave(path, current);
            }
        }
    }
}
