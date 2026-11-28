using Pitstop.Modules.Performance;

namespace Pitstop.App.Settings;

public enum PerformancePresentation { Underlines, InlineHints, Both, ExplorerOnly }

[Flags]
public enum PerformanceGroups
{
    Allocation = 1,
    CopyMove = 2,
    Elision = 4,
    Ownership = 8,
    StorageLifetime = 16,
    Dispatch = 32,
    All = Allocation | CopyMove | Elision | Ownership | StorageLifetime | Dispatch,
}

public sealed record PerformancePreferences(bool Enabled = false, PerformancePresentation Presentation = PerformancePresentation.Underlines,
    PerformanceGroups Groups = PerformanceGroups.All, bool ShowDetails = false)
{
    internal bool Includes(PerformanceFinding finding, bool reveal) => (reveal || Groups.HasFlag(GroupOf(finding.Category)))
        && (reveal || ShowDetails || finding.VisibleByDefault);

    private static PerformanceGroups GroupOf(PerformanceCategory category) => category switch
    {
        PerformanceCategory.Allocation or PerformanceCategory.Reallocation => PerformanceGroups.Allocation,
        PerformanceCategory.Copy or PerformanceCategory.Move or PerformanceCategory.IneffectiveMove => PerformanceGroups.CopyMove,
        PerformanceCategory.Elision => PerformanceGroups.Elision,
        PerformanceCategory.Ownership => PerformanceGroups.Ownership,
        PerformanceCategory.Dispatch => PerformanceGroups.Dispatch,
        _ => PerformanceGroups.StorageLifetime,
    };
}
