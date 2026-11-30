using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ModelContextProtocol.Client;
using Pitstop.App;
using Pitstop.App.Settings;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Modules.Inspections;
using Pitstop.Text;
using Pitstop.Xmake;

namespace Pitstop.Tests;

public sealed class CppInspectionTests : McpRig
{
    [AvaloniaTheory]
    [InlineData(17)]
    [InlineData(23)]
    [InlineData(26)]
    public void Reviews_real_clang_tidy_fixes_and_reports_the_same_findings_through_MCP(int standard)
    {
        string? xmake = Environment.GetEnvironmentVariable(XmakeService.ExecutableVariable);
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || xmake is null || !File.Exists(xmake) || llvm is null
            || !File.Exists(Path.Combine(llvm, "bin", "clang-tidy.exe")), "Requires Xmake 3.1.2 and LLVM-MinGW 23.1.6 with clang-tidy.");
        string root = PathNames.Canonical(TestFolders.Create($"code-inspection-{standard}-"));
        DeleteAtEnd(root);
        TestFolders.Write(root, "xmake.lua", $"""
            set_project("inspection-fixture")
            set_languages("cxx{standard}")
            set_policy("network.mode", "private")
            target("fixture")
                set_kind("binary")
                add_files("fixture.cpp", "extra.cpp")
            """);
        const string original = "#include <vector>\n// Unicode: 🛠\nint* nothing() { return 0; }\nint main() { std::vector<int> data; return data.empty() && nothing() == nullptr ? 0 : 1; }\n";
        string file = TestFolders.Write(root, "fixture.cpp", original);
        string extra = TestFolders.Write(root, "extra.cpp", "int* extra() { return 0; }\n");
        TestFolders.Write(root, ".clang-tidy", "Checks: '-*'\nExtraArgs: ['-this-option-is-intentionally-invalid']\n");
        ProcessStartInfo configure = ChildProcesses.Command(xmake!,
            ["f", "-m", "debug", "-p", "mingw", "--toolchain=llvm", $"--mingw={llvm}", $"--sdk={llvm}", "--require=no", "-y"], root);
        configure.Environment["XMAKE_STATS"] = "false";
        ChildResult configured = Await(ChildProcesses.RunAsync(configure, limit: TimeSpan.FromSeconds(45)), "native fixture configuration");
        Assert.True(configured.Succeeded, configured.Output + configured.Error);
        using IDisposable asking = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        MainWindow window = AgentsWindow(root, languageServer: false);
        try
        {
            Assert.Null(window.OpenFile(file));
            OpenDocument document = window.EditorArea.Active!;
            WaitFor(() => window.Session.Inspections?.IsReady == true, "native inspection context");
            Assert.True(window.Perform(AppActions.AnalyzeCppCode));
            WaitFor(() => window.GetVisualDescendants().OfType<Button>().Any(button => button.Name == "AnalyzeCppScope"), "Code Analysis dock");
            Ui.Click(Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.Name == "AnalyzeCppScope"));
            InspectionWorkspaceSession service = window.Session.Inspections!;
            WaitFor(() => service.Snapshots.Any(), "structured clang-tidy diagnostics");
            InspectionSnapshot snapshot = Assert.Single(service.Snapshots);
            Assert.True(snapshot.Status == InspectionStatus.Ready, snapshot.Detail);
            InspectionFinding finding = Assert.Single(snapshot.Findings, item => item.RuleId == "modernize-use-nullptr");
            Assert.Equal($"c++{standard}", snapshot.Context.Standard);
            Assert.Equal("nullptr", Assert.Single(finding.Fix).Replacement);
            Assert.Equal("0", document.Text.Snapshot.GetText(finding.Range.Start, finding.Range.Length));
            Assert.NotEmpty(document.Decorations.InspectionMarkers);

            McpClient client = Await(Waiting.Apart(() => Start(["--mcp-attach", ProcessId])), "inspection MCP connection");
            JsonElement answer = Unasked(window, client, "cpp_inspections", new() { ["file"] = "fixture.cpp", ["rule"] = finding.RuleId });
            Assert.Equal(snapshot.Generation, Assert.Single(answer.GetProperty("findings").EnumerateArray()).GetProperty("generation").GetGuid());
            ListBox rows = Assert.Single(window.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "CodeAnalysisFindings");
            rows.SelectedIndex = 0;
            window.MouseMove(new Point(900, 235));
            if (standard == 23)
            {
                Capture(window, "code-analysis");
            }
            window.EditorArea.CodeEditor.GoTo(document.Text.Snapshot.GetPosition(finding.Range.Start));
            if (standard == 23)
            {
                Point point = window.EditorArea.CodeEditor.TranslatePoint(window.EditorArea.CodeEditor.PointOf(finding.Range.Start)
                    + new Point(2, window.EditorArea.CodeEditor.LineHeight / 2), window)!.Value;
                window.MouseMove(point);
                WaitFor(() => window.Assist.HoverText?.Contains(finding.RuleId, StringComparison.Ordinal) == true, "inspection tooltip");
                CaptureTooltip(window, finding);
                window.MouseMove(new Point(900, 230));
            }
            Ui.Run(window, AppActions.QuickFix);
            WaitFor(() => window.Assist.Offered.Contains("Review Use nullptr"), "native fix in Context Actions");
            if (standard == 23)
            {
                Capture(window, "inspection-context-actions");
            }
            int option = window.Assist.Offered.ToList().IndexOf("Review Use nullptr");
            for (int index = 0; index < option; index++)
            {
                Ui.Press(window, "Down");
            }
            Ui.Press(window, "Enter");
            WaitFor(() => window.OwnedWindows.Any(owned => owned.Title == "Review Use nullptr"), "the review dialog");
            Window preview = Assert.Single(window.OwnedWindows, owned => owned.Title == "Review Use nullptr");
            if (standard == 23)
            {
                Capture(preview, "inspection-preview");
            }
            Ui.ClickButton(preview, "Apply");
            Assert.Contains("return nullptr;", document.Text.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Equal(original, File.ReadAllText(file));
            Assert.Empty(document.Decorations.InspectionMarkers);
            Assert.Empty(service.Snapshots);
            if (standard == 23)
            {
                Capture(window, "inspection-stale");
            }

            JsonElement refreshed = Unasked(window, client, "cpp_inspections", new() { ["file"] = "fixture.cpp", ["analyze"] = true, ["rule"] = finding.RuleId });
            Assert.Equal("Ready", refreshed.GetProperty("status").GetString());
            Assert.Empty(refreshed.GetProperty("findings").EnumerateArray());
            if (standard == 23)
            {
                window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(0, document.Text.Snapshot.Length, original)]);
                ComboBox scope = Assert.Single(window.GetVisualDescendants().OfType<ComboBox>(), picker => AutomationProperties.GetName(picker) == "Analysis scope");
                scope.SelectedIndex = (int)InspectionScope.Target;
                Ui.Click(Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.Name == "AnalyzeCppScope"));
                Button cleanup = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.Name == "ReviewCppCleanup");
                WaitFor(() => service.Snapshots.Count() == 2 && cleanup.IsEnabled, "target analysis and combined cleanup");
                Ui.Click(cleanup);
                WaitFor(() => window.OwnedWindows.Any(owned => owned.Title == "Review C++ Code Cleanup"), "cleanup preview");
                Window plan = Assert.Single(window.OwnedWindows, owned => owned.Title == "Review C++ Code Cleanup");
                ListBox files = Assert.Single(plan.GetVisualDescendants().OfType<ListBox>(), view => view.Name == "InspectionCleanupFiles");
                WaitFor(() => files.ItemCount == 2, "both cleanup files in the preview");
                Capture(plan, "inspection-cleanup");
                Ui.ClickButton(plan, "Apply Cleanup");
                Assert.Contains("return nullptr;", document.Text.Snapshot.ToString(), StringComparison.Ordinal);
                Assert.Equal(original, File.ReadAllText(file));
                Assert.Contains("return nullptr;", File.ReadAllText(extra), StringComparison.Ordinal);

                SettingsDialog settings = window.ShowSettings();
                settings.Page = SettingsDialog.CppInspectionsPage;
                Ui.Settle();
                ComboBox presets = Assert.Single(settings.GetVisualDescendants().OfType<ComboBox>(),
                    picker => AutomationProperties.GetName(picker) == "Inspection profile");
                presets.SelectedItem = InspectionProfile.Strict;
                ListBox inspectionRules = Assert.Single(settings.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "CppInspectionRules");
                inspectionRules.SelectedItem = InspectionCatalog.Find("performance-move-const-arg");
                Ui.Settle();
                ComboBox trivialMoves = Assert.Single(settings.GetVisualDescendants().OfType<ComboBox>(),
                    picker => AutomationProperties.GetName(picker) == "Check moves of trivially copyable types");
                trivialMoves.SelectedIndex = 2;
                Assert.False(settings.Working.CppInspections.Rules["performance-move-const-arg"].Options!["CheckTriviallyCopyableMove"]);
                Capture(settings, "inspection-settings");
                settings.Close();
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(root);
        }
    }

    private static void Capture(Window window, string scene)
    {
        if (Environment.GetEnvironmentVariable("PITSTOP_TEST_MODULE_SEMANTIC_SHOTS") is not { Length: > 0 })
        {
            return;
        }
        double scale = window.RenderScaling;
        try
        {
            window.SetRenderScaling(2);
            ModuleSemanticIntegrationTests.Capture(window, scene);
        }
        finally
        {
            window.SetRenderScaling(scale);
            Ui.Settle();
        }
    }

    private static void CaptureTooltip(MainWindow window, InspectionFinding finding)
    {
        if (Environment.GetEnvironmentVariable("PITSTOP_TEST_MODULE_SEMANTIC_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }
        double scale = window.RenderScaling;
        ThemeVariant? previous = window.RequestedThemeVariant;
        try
        {
            window.SetRenderScaling(2);
            foreach ((string name, ThemeVariant theme) in new[] { ("light", ThemeVariant.Light), ("dark", ThemeVariant.Dark) })
            {
                window.RequestedThemeVariant = theme;
                window.MouseMove(new Point(900, 235));
                Ui.Settle();
                CodeEditor editor = window.EditorArea.CodeEditor;
                Point point = editor.TranslatePoint(editor.PointOf(finding.Range.Start) + new Point(2, editor.LineHeight / 2), window)!.Value;
                window.MouseMove(point);
                Ui.WaitFor(() => window.Assist.HoverText?.Contains(finding.RuleId, StringComparison.Ordinal) == true, "visible inspection explanation");
                using WriteableBitmap frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Inspection tooltip did not render.");
                frame.Save(Path.Combine(folder, $"inspection-tooltip-{name}.png"), PngBitmapEncoderOptions.Default);
            }
        }
        finally
        {
            window.RequestedThemeVariant = previous;
            window.SetRenderScaling(scale);
            Ui.Settle();
        }
    }
}
