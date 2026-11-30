using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pitstop.Modules.Inspections;

public enum InspectionSeverity { Off, Hint, Information, Suggestion, Warning, Error }
public enum InspectionCategory { Correctness, Performance, ModernCpp, Lifetime, Modules, Readability, Portability, Concurrency }
public enum InspectionProvider { ClangTidy, PerformanceInsights, ModuleIntelligence }
public enum InspectionProfile { Recommended, Strict, Performance, ModernCpp, Minimal }

public sealed record InspectionOption(string Id, string Title, bool DefaultValue, bool WithholdFixWhenEnabled = false);

public sealed record InspectionRule(string Id, string Title, InspectionCategory Category, InspectionProvider Provider,
    InspectionSeverity Severity, bool DefaultEnabled, bool Cleanup = false, int MinimumCpp = 0)
{
    public ImmutableArray<InspectionOption> Options { get; init; } = [];

    public string? Documentation => Provider == InspectionProvider.ClangTidy
        ? $"https://clang.llvm.org/extra/clang-tidy/checks/{Id[..Id.IndexOf('-')]}/{Id[(Id.IndexOf('-') + 1)..]}.html"
        : null;
}

public sealed record InspectionOverride(bool? Enabled = null, InspectionSeverity? Severity = null)
{
    public ImmutableDictionary<string, bool>? Options { get; init; }
    [JsonIgnore]
    public bool IsEmpty => Enabled is null && Severity is null && Options is not { Count: > 0 };
}

public sealed record InspectionPreferences
{
    public const int Schema = 1;
    public int SchemaVersion { get; init; } = Schema;
    public InspectionProfile? Profile { get; init; }
    public ImmutableDictionary<string, InspectionOverride> Rules { get; init; } = ImmutableDictionary<string, InspectionOverride>.Empty;
    public ImmutableDictionary<InspectionCategory, InspectionOverride> Categories { get; init; } = ImmutableDictionary<InspectionCategory, InspectionOverride>.Empty;
}

public sealed record EffectiveInspection(InspectionRule Rule, bool Enabled, InspectionSeverity Severity, string Origin)
{
    public ImmutableDictionary<string, bool> Options { get; init; } = ImmutableDictionary<string, bool>.Empty;
}

public static class InspectionCatalog
{
    public static ImmutableArray<InspectionRule> Rules { get; } =
    [
        Tidy("bugprone-suspicious-semicolon", "Suspicious semicolon", InspectionCategory.Correctness, InspectionSeverity.Warning),
        Tidy("modernize-use-nullptr", "Use nullptr", InspectionCategory.ModernCpp, InspectionSeverity.Suggestion, cleanup: true, minimumCpp: 11),
        Tidy("modernize-use-override", "Mark overrides explicitly", InspectionCategory.ModernCpp, InspectionSeverity.Suggestion, cleanup: true, minimumCpp: 11, enabled: false),
        Tidy("modernize-use-using", "Use an alias declaration", InspectionCategory.ModernCpp, InspectionSeverity.Suggestion, cleanup: true, minimumCpp: 11, enabled: false),
        Tidy("modernize-use-equals-default", "Consider a defaulted special member", InspectionCategory.ModernCpp, InspectionSeverity.Suggestion, minimumCpp: 11, enabled: false),
        Tidy("modernize-use-equals-delete", "Declare an unavailable operation deleted", InspectionCategory.ModernCpp, InspectionSeverity.Suggestion, minimumCpp: 11, enabled: false),
        Tidy("modernize-use-default-member-init", "Consider default member initialization", InspectionCategory.ModernCpp, InspectionSeverity.Suggestion, minimumCpp: 11, enabled: false),
        Tidy("modernize-use-nodiscard", "Consider marking a result nodiscard", InspectionCategory.ModernCpp, InspectionSeverity.Suggestion, minimumCpp: 17, enabled: false),
        Tidy("modernize-use-emplace", "Construct the value in place", InspectionCategory.ModernCpp, InspectionSeverity.Suggestion, minimumCpp: 11, enabled: false),
        Tidy("modernize-use-ranges", "Consider a ranges algorithm", InspectionCategory.ModernCpp, InspectionSeverity.Suggestion, minimumCpp: 20, enabled: false),
        Tidy("readability-simplify-boolean-expr", "Simplify boolean expressions", InspectionCategory.Readability, InspectionSeverity.Suggestion, enabled: false),
        Tidy("readability-redundant-control-flow", "Remove redundant control flow", InspectionCategory.Readability, InspectionSeverity.Suggestion, cleanup: true, enabled: false),
        Tidy("readability-redundant-declaration", "Redundant declaration", InspectionCategory.Readability, InspectionSeverity.Suggestion, enabled: false),
        Tidy("readability-container-size-empty", "Consider checking whether the container is empty", InspectionCategory.Readability, InspectionSeverity.Suggestion, enabled: false),
        Tidy("performance-for-range-copy", "Avoid unnecessary range loop copies", InspectionCategory.Performance, InspectionSeverity.Suggestion, minimumCpp: 11)
            with { Options = [new("WarnOnAllAutoCopies", "Also report intentional auto copies", false, WithholdFixWhenEnabled: true)] },
        Tidy("performance-unnecessary-copy-initialization", "Unnecessary copy initialization", InspectionCategory.Performance, InspectionSeverity.Suggestion),
        Tidy("performance-move-const-arg", "Move from const data", InspectionCategory.Performance, InspectionSeverity.Suggestion, minimumCpp: 11, enabled: false)
            with { Options = [new("CheckMoveToConstRef", "Check moves passed to const references", true),
                new("CheckTriviallyCopyableMove", "Check moves of trivially copyable types", true)] },
        Tidy("bugprone-use-after-move", "Possible use after move", InspectionCategory.Lifetime, InspectionSeverity.Warning, minimumCpp: 11, enabled: false),
        Tidy("bugprone-dangling-handle", "Possible dangling handle", InspectionCategory.Lifetime, InspectionSeverity.Warning, minimumCpp: 17, enabled: false),
        Tidy("bugprone-unused-return-value", "A result is discarded", InspectionCategory.Correctness, InspectionSeverity.Warning, enabled: false),
        Tidy("bugprone-integer-division", "Integer division before conversion", InspectionCategory.Correctness, InspectionSeverity.Warning, enabled: false),
        Tidy("bugprone-misplaced-widening-cast", "An arithmetic result is widened after computation", InspectionCategory.Correctness, InspectionSeverity.Warning, enabled: false),
        Tidy("performance-unnecessary-value-param", "Possibly unnecessary value parameter", InspectionCategory.Performance, InspectionSeverity.Suggestion, enabled: false),
        Tidy("performance-no-automatic-move", "A named value cannot be moved on return", InspectionCategory.Performance, InspectionSeverity.Suggestion, minimumCpp: 11, enabled: false),
        Tidy("performance-inefficient-string-concatenation", "Repeated string concatenation", InspectionCategory.Performance, InspectionSeverity.Suggestion, enabled: false),
        Tidy("cppcoreguidelines-pro-type-member-init", "A member may be uninitialized", InspectionCategory.Correctness, InspectionSeverity.Warning, enabled: false),
        Tidy("portability-simd-intrinsics", "Platform-specific SIMD intrinsics", InspectionCategory.Portability, InspectionSeverity.Information, enabled: false),
        Tidy("misc-const-correctness", "Consider declaring a non-mutated local const", InspectionCategory.Readability, InspectionSeverity.Suggestion, enabled: false),
        .. Enum.GetValues<Performance.PerformanceCategory>().Select(category => new InspectionRule(PerformanceId(category), category.ToString(),
            InspectionCategory.Performance, InspectionProvider.PerformanceInsights, InspectionSeverity.Hint, true)),
        new("pitstop.modules.duplicate-import", "Duplicate named module import", InspectionCategory.Modules,
            InspectionProvider.ModuleIntelligence, InspectionSeverity.Suggestion, true),
    ];

    private static readonly ImmutableDictionary<string, InspectionRule> ById = Rules.ToImmutableDictionary(rule => rule.Id, StringComparer.Ordinal);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 12,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public static InspectionRule? Find(string id) => ById.GetValueOrDefault(id);

    public static string PerformanceId(Performance.PerformanceCategory category) => "pitstop.performance."
        + (category == Performance.PerformanceCategory.IneffectiveMove ? "ineffective-move" : category.ToString().ToLowerInvariant());

    public static InspectionPreferences Parse(string text)
    {
        InspectionPreferences settings = JsonSerializer.Deserialize<InspectionPreferences>(text, Json)
            ?? throw new JsonException("An inspection profile must be an object.");
        if (settings.SchemaVersion != InspectionPreferences.Schema || settings.Rules is null || settings.Categories is null
            || settings.Rules.Any(pair => Find(pair.Key) is null || pair.Value is null) || settings.Categories.Any(pair => pair.Value is null))
        {
            throw new JsonException("The inspection profile has an unsupported schema or unknown rule.");
        }
        foreach ((string id, InspectionOverride setting) in settings.Rules)
        {
            if (setting.Options?.Keys.FirstOrDefault(key => !Find(id)!.Options.Any(option => option.Id == key)) is { } unknown)
            {
                throw new JsonException($"Inspection {id} does not support the option {unknown}.");
            }
        }
        if (settings.Categories.Values.Any(setting => setting.Options is { Count: > 0 }))
        {
            throw new JsonException("Inspection options belong to individual rules.");
        }
        return settings;
    }

    public static string Serialize(InspectionPreferences preferences) => JsonSerializer.Serialize(preferences, Json);

    public static ImmutableArray<EffectiveInspection> Resolve(InspectionPreferences user, InspectionPreferences? project = null,
        InspectionProfile? temporary = null)
    {
        InspectionProfile profile = temporary ?? project?.Profile ?? user.Profile ?? InspectionProfile.Recommended;
        string profileOrigin = temporary is not null ? "Analysis profile" : project?.Profile is not null ? "Project profile"
            : user.Profile is not null ? "User profile" : "Recommended profile";
        return [.. Rules.Select(rule =>
        {
            bool enabled = rule.Provider != InspectionProvider.ClangTidy || profile switch
            {
                InspectionProfile.Strict => true,
                InspectionProfile.Minimal => rule.Category == InspectionCategory.Correctness,
                InspectionProfile.Performance => rule.Category == InspectionCategory.Performance,
                InspectionProfile.ModernCpp => rule.Category is InspectionCategory.ModernCpp or InspectionCategory.Readability,
                _ => rule.DefaultEnabled,
            };
            EffectiveInspection setting = new(rule, enabled, rule.Severity, profileOrigin)
            {
                Options = rule.Options.ToImmutableDictionary(option => option.Id, option => option.DefaultValue, StringComparer.Ordinal),
            };
            setting = Override(setting, user.Categories.GetValueOrDefault(rule.Category), "User category");
            setting = Override(setting, user.Rules.GetValueOrDefault(rule.Id), "User rule");
            setting = Override(setting, project?.Categories.GetValueOrDefault(rule.Category), "Project category");
            return Override(setting, project?.Rules.GetValueOrDefault(rule.Id), "Project rule");
        })];
    }

    private static EffectiveInspection Override(EffectiveInspection setting, InspectionOverride? change, string origin)
    {
        if (change is null || change.IsEmpty)
        {
            return setting;
        }
        ImmutableDictionary<string, bool> options = setting.Options;
        if (change.Options is { Count: > 0 } changes && (origin is "User rule" or "Project rule"))
        {
            options = options.SetItems(changes.Where(option => options.ContainsKey(option.Key)));
        }
        return setting with { Enabled = change.Enabled ?? setting.Enabled, Severity = change.Severity ?? setting.Severity,
            Options = options, Origin = change is { Enabled: null, Severity: null } ? setting.Origin : origin };
    }

    private static InspectionRule Tidy(string id, string title, InspectionCategory category, InspectionSeverity severity,
        bool cleanup = false, int minimumCpp = 0, bool enabled = true) => new(id, title, category, InspectionProvider.ClangTidy,
            severity, enabled, cleanup, minimumCpp);
}
