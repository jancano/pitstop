using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Pitstop.Core;
using Pitstop.Modules;
using Pitstop.Modules.Inspections;
using Pitstop.ProjectSystem;
using YamlDotNet.Core;

namespace Pitstop.UnitTests.Workspace;

public sealed class InspectionCatalogTests
{
    [Fact]
    public void Project_rules_override_user_rules_and_profiles_have_stable_ids()
    {
        InspectionPreferences user = InspectionCatalog.Parse("""
            {"schemaVersion":1,"profile":"strict","rules":{"modernize-use-nullptr":{"severity":"warning"}}}
            """);
        InspectionPreferences project = InspectionCatalog.Parse("""
            {"schemaVersion":1,"profile":"modernCpp","rules":{"modernize-use-nullptr":{"severity":"hint"}}}
            """);
        EffectiveInspection rule = InspectionCatalog.Resolve(user, project).Single(item => item.Rule.Id == "modernize-use-nullptr");
        Assert.True(rule.Enabled);
        Assert.Equal(InspectionSeverity.Hint, rule.Severity);
        Assert.Equal("Project rule", rule.Origin);
        Assert.Equal(InspectionCatalog.Rules.Length, InspectionCatalog.Rules.Select(item => item.Id).Distinct().Count());
        Assert.Throws<JsonException>(() => InspectionCatalog.Parse("""{"schemaVersion":2}"""));
        Assert.Throws<JsonException>(() => InspectionCatalog.Parse("""{"rules":{"execute":{"enabled":true}}}"""));
        Assert.Throws<JsonException>(() => InspectionCatalog.Parse("""{"extraArgs":["-load"]}"""));
        Assert.Equal(InspectionProfile.ModernCpp, InspectionCatalog.Parse(InspectionCatalog.Serialize(project)).Profile);
    }

    [Fact]
    public void Report_maps_unicode_offsets_and_rejects_foreign_replacements()
    {
        string file = Path.GetFullPath("test.cpp");
        string folder = Path.GetDirectoryName(file)!;
        Dictionary<string, EffectiveInspection> rules = InspectionCatalog.Resolve(new()).ToDictionary(rule => rule.Rule.Id);
        const string report = """
            ---
            MainSourceFile: test.cpp
            Diagnostics:
              - DiagnosticName: modernize-use-nullptr
                DiagnosticMessage:
                  Message: use nullptr
                  FilePath: test.cpp
                  FileOffset: 6
                  Replacements:
                    - FilePath: test.cpp
                      Offset: 6
                      Length: 1
                      ReplacementText: nullptr
                Level: Warning
            ...
            """;
        byte[] text = Encoding.UTF8.GetBytes("🛠é0");
        InspectionFinding finding = Assert.Single(ClangTidyReport.Read(report, file, folder, text, rules, TestContext.Current.CancellationToken));
        Assert.Equal(new ModuleSourceRange(3, 1), finding.Range);
        Assert.Equal("nullptr", Assert.Single(finding.Fix).Replacement);
        Assert.Empty(Assert.Single(ClangTidyReport.Read(report.Replace("Offset: 6\n          Length:", "Offset: 1\n          Length:", StringComparison.Ordinal),
            file, folder, text, rules, TestContext.Current.CancellationToken)).Fix);
        Assert.Empty(Assert.Single(ClangTidyReport.Read(report.Replace("- FilePath: test.cpp", "- FilePath: different.cpp", StringComparison.Ordinal),
            file, folder, text, rules, TestContext.Current.CancellationToken)).Fix);
        Assert.ThrowsAny<YamlException>(() => ClangTidyReport.Read(report.Replace("Diagnostics:", "Diagnostics: &alias", StringComparison.Ordinal),
            file, folder, text, rules, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Cleanup_combines_identical_fixes_and_refuses_overlaps()
    {
        InspectionEdit edit = new(new(4, 2), "nullptr");
        Assert.Equal(edit, Assert.Single(InspectionEdits.Combine([edit, edit], 15)!.Value));
        Assert.Null(InspectionEdits.Combine([edit, new(new(5, 1), "")], 15));
        Assert.Null(InspectionEdits.Combine([edit], 5));
        Assert.Null(InspectionEdits.Combine([new(new(0, 0), "a"), new(new(0, 0), "b")], 5));
    }

    [Fact]
    public async Task Inspects_an_authoritative_database_without_an_Xmake_workspace()
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clang-tidy.exe")),
            "The optional standalone compilation database test uses the reference LLVM-MinGW toolchain.");
        string root = PathNames.Canonical(Directory.CreateTempSubdirectory("pitstop-inspections-provider-").FullName);
        string state = Directory.CreateTempSubdirectory("pitstop-inspections-state-").FullName;
        using IDisposable ask = WorkspaceTrust.Ask(root);
        try
        {
            string file = Path.Combine(root, "example.cpp");
            string output = Path.Combine(root, "artifact.o");
            string database = Path.Combine(root, "compile_commands.json");
            string bin = Path.Combine(llvm!, "bin");
            string compiler = Path.Combine(bin, "clang++.exe");
            File.WriteAllText(file, "int *example() { return 0; }");
            string[] arguments = [compiler, "-std=c++17", "-c", file, "-o", output];
            File.WriteAllText(database, JsonSerializer.Serialize(new[] { new { directory = root, file, arguments } }));
            RecordedWorkspace workspace = new(root, new(database, database));
            InspectionRequest request = new(file, "sample", output, null, null, bin);
            ModuleSemanticAnalyzer analyzer = new();
            CancellationToken cancel = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<UntrustedFolderException>(() => analyzer.InspectAsync(workspace, request, state, InspectionCatalog.Resolve(new()), cancel));
            WorkspaceTrust.Trust(root);
            InspectionSnapshot result = await analyzer.InspectAsync(workspace, request, state, InspectionCatalog.Resolve(new()), cancel);
            Assert.True(result.Status == InspectionStatus.Ready, result.Detail);
            Assert.Equal("sample", result.Context.Target);
            Assert.Single(result.Findings, finding => finding.RuleId == "modernize-use-nullptr");
            arguments[2] = "@project-controlled-arguments";
            File.WriteAllText(database, JsonSerializer.Serialize(new[] { new { directory = root, file, arguments } }));
            InspectionSnapshot refused = await analyzer.InspectAsync(workspace, request, state, InspectionCatalog.Resolve(new()), cancel);
            Assert.Equal(InspectionStatus.Unavailable, refused.Status);
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            Directory.Delete(root, recursive: true);
            Directory.Delete(state, recursive: true);
        }
    }

    private sealed record RecordedWorkspace(string Root, NativeCompilationDatabases? CompilationDatabases) : INativeWorkspace
    {
        public string ProviderId => "recorded";
        public string ProviderName => "Recorded compile commands";
        public NativeConfiguration Configuration => new("debug", "mingw", "x64", "llvm");
        public IReadOnlyList<INativeTarget> Targets => [];
        public string? CompilationDatabaseProblem => null;
        public ImmutableArray<string> DependenciesOf(string target) => [];
        public string? MatchOutputTarget(string? output, IReadOnlyCollection<string> candidates) => null;
    }
}
