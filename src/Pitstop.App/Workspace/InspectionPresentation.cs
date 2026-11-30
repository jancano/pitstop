using Pitstop.Modules.Inspections;

namespace Pitstop.App.Workspace;

internal static class InspectionPresentation
{
    internal static string Title(InspectionFinding finding) => finding.RuleId == "performance-move-const-arg" ? "Ineffective std::move" : finding.Title;

    internal static string HoverText(InspectionFinding finding) => Explanation(finding) is { } explanation
        ? $"{Title(finding)}\n{explanation}" : Title(finding);

    internal static string? Explanation(InspectionFinding finding)
    {
        string message = finding.Message.Trim();
        if (finding.RuleId == "modernize-use-nullptr")
        {
            return "Use a dedicated null pointer constant. Its type, std::nullptr_t, keeps it distinct from integers in overload resolution.";
        }
        return message.TrimEnd('.').Equals(Title(finding).TrimEnd('.'), StringComparison.OrdinalIgnoreCase) || message.Length == 0
            ? null : message;
    }

    internal static string Provider(InspectionProvider provider) => provider switch
    {
        InspectionProvider.ClangTidy => "clang-tidy",
        InspectionProvider.PerformanceInsights => "Performance Insights",
        _ => "Module Intelligence",
    };
}
