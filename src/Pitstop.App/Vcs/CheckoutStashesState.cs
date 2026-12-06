using System.Text.Json.Nodes;
using Pitstop.App.State;
using Pitstop.Core;
using Pitstop.Vcs;

namespace Pitstop.App.Vcs;

public sealed record ReturningStash(string Root, string GitDir, string Branch, string Commit)
{
    public bool IsFor(Git repository) => PathNames.Same(Root, repository.Root) && PathNames.Same(GitDir, repository.GitDir);
}

/// <summary>Stashes explicitly saved for restoration on return to a branch in the same working tree.</summary>
public sealed record CheckoutStashesState : IStateDocument<CheckoutStashesState>
{
    public IReadOnlyList<ReturningStash> Pending { get; init; } = [];

    public static IReadOnlyList<Action<JsonObject>> Upgrades { get; } = [StateStore.Unversioned];

    public static IReadOnlyList<string> Sets { get; } = [nameof(Pending)];

    public CheckoutStashesState Clamped() => this with
    {
        Pending = [.. (Pending ?? []).Where(entry => entry is { Root.Length: > 0, GitDir.Length: > 0, Branch.Length: > 0,
            Commit.Length: 40 or 64 } && entry.Commit.All(char.IsAsciiHexDigit)).Distinct()],
    };
}
