using Avalonia.Controls;
using Pitstop.App.State;
using Pitstop.Core;

namespace Pitstop.App.Settings;

/// <summary>What the person answered of the folders they opened, as Settings shows it and what puts a change of it in force:
/// the answers as kept (<see cref="TrustState"/>), and <see cref="Apply"/> given those Settings showed and those it has now,
/// answering those kept then.</summary>
public sealed record TrustAnswers(TrustState Kept, Func<TrustState, TrustState, TrustState> Apply);

/// <summary>The Trusted Folders page: each folder the person trusted or opened without trusting, its Trusted box trusting it or
/// taking its trust back, and Forget, so it is asked of again as it next opens; each put in force by OK or Apply, a folder
/// in a Git repository trusted with the repository, which the page then lists in its place.</summary>
public sealed partial class SettingsDialog
{
    public const string TrustPage = "Trusted Folders";

    /// <summary>The page's table of folders; empty where the window keeps no answers.</summary>
    public TrustedFoldersTable TrustedFolders { get; } = new();

    /// <summary>What the window keeps of the answers and puts a change of them in force; null where it keeps none.</summary>
    private readonly TrustAnswers? trust;

    /// <summary>The answers as the dialog opened on them or last applied them.</summary>
    private TrustState trustApplied = new();

    private void AddTrust()
    {
        if (trust is null)
        {
            return;
        }
        trustApplied = trust.Kept;
        TrustedFolders.Set(trust.Kept);
        string code = actions.ManagedDevelopment ? "MSBuild files, analyzers, generators, restore and project tools."
            : "Xmake build scripts, package recipes and project tools.";
        Add(TrustPage, "Folders answered for", new StackPanel { MaxWidth = OptionRow.EditorWidth, Children = { TrustedFolders } },
            "workspace trust trusted untrusted restricted safe mode folders forget stop trusting code runs security",
            $"Trust lets Pitstop run {code} A folder in a Git repository is trusted with the whole repository. "
            + "Clear Trusted to stop trusting a folder, and Forget to be asked again as it next opens. Taken "
            + "back from an open folder, trust stops its language services and project evaluation. Programs you started may keep running.");
    }

    /// <summary>The answers' change put in force, from those applied last to those the table has now.</summary>
    private void ApplyTrust()
    {
        if (trust is null)
        {
            return;
        }
        TrustState now = TrustedFolders.Answers();
        if (!Alike(now.Trusted, trustApplied.Trusted) || !Alike(now.Untrusted, trustApplied.Untrusted))
        {
            TrustState from = trustApplied;
            TrustState kept = trust.Apply(from, now);
            trustApplied = kept;
            if (!Alike(kept.Trusted, now.Trusted) || !Alike(kept.Untrusted, now.Untrusted))
            {
                TrustedFolders.Set(kept);
            }
        }

        static bool Alike(IReadOnlyList<string> one, IReadOnlyList<string> other) => new HashSet<string>(one, PathNames.Comparer).SetEquals(other);
    }
}
