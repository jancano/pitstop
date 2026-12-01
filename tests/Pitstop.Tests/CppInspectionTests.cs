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
using Pitstop.CMake;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Modules.Inspections;
using Pitstop.Text;
using Pitstop.Xmake;

namespace Pitstop.Tests;

public sealed class CppInspectionTests : McpRig
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reviews_linked_header_and_source_fixes_as_one_change(bool cmake)
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        string? xmake = Environment.GetEnvironmentVariable(XmakeService.ExecutableVariable);
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clang-tidy.exe")),
            "Requires the Windows LLVM-MinGW reference toolchain with clang-tidy.");
        Assert.SkipWhen(!cmake && (xmake is null || !File.Exists(xmake)), "Set PITSTOP_XMAKE to the reference Xmake executable.");
        if (cmake)
        {
            try
            {
                Ui.Await(new CMakeService().DiscoverAsync(OwnState, Cancel), "discover CMake and Ninja", AgentLimit);
            }
            catch (CMakeException unavailable)
            {
                Assert.Skip(unavailable.Message);
            }
        }
        string root = PathNames.Canonical(TestFolders.Create("inspection-linked-"));
        DeleteAtEnd(root);
        const string header = "// Unicode: 🛠\nstruct Settings {\n    int width;\n    Settings();\n};\n";
        const string source = "#include \"settings.hpp\"\nSettings::Settings() : width(8) {}\nint main() { return Settings().width == 8 ? 0 : 1; }\n";
        string hpp = TestFolders.Write(root, "settings.hpp", header);
        string cpp = TestFolders.Write(root, "settings.cpp", source);
        TestFolders.Write(root, ".pitstop/inspections.json", """
            {"schemaVersion":1,"rules":{"modernize-use-default-member-init":{"enabled":true}}}
            """);
        if (cmake)
        {
            TestFolders.Write(root, "CMakeLists.txt", """
                cmake_minimum_required(VERSION 3.28)
                project(LinkedCleanup LANGUAGES CXX)
                add_executable(fixture settings.cpp settings.hpp)
                target_compile_features(fixture PRIVATE cxx_std_23)
                """);
        }
        else
        {
            TestFolders.Write(root, "xmake.lua", """
                set_project("linked-cleanup")
                set_languages("cxx23")
                set_policy("network.mode", "private")
                target("fixture")
                    set_kind("binary")
                    add_files("settings.cpp")
                    add_headerfiles("settings.hpp")
                """);
            ProcessStartInfo configure = ChildProcesses.Command(xmake!,
                ["f", "-m", "debug", "-p", "mingw", "--toolchain=llvm", $"--mingw={llvm}", $"--sdk={llvm}", "--require=no", "-y"], root);
            configure.Environment["XMAKE_STATS"] = "false";
            ChildResult configured = Ui.Await(ChildProcesses.RunAsync(configure, limit: AgentLimit, cancel: Cancel), "configure the Xmake fixture", AgentLimit);
            Assert.True(configured.Succeeded, configured.Output + configured.Error);
        }

        using IDisposable asking = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        MainWindow window = AgentsWindow(root, languageServer: false);
        try
        {
            if (cmake)
            {
                Assert.True(window.Perform(AppActions.ConfigureCMake));
                Window configure = Assert.Single(window.OwnedWindows, child => child.Title == "Configure CMake Project");
                TextBox Field(string name) => Assert.Single(configure.GetVisualDescendants().OfType<TextBox>(), box => box.Name == name);
                Field("CMakeBuildDirectory").Text = Path.Combine(root, "build");
                Field("CMakeCppCompiler").Text = Path.Combine(llvm!, "bin", "clang++.exe");
                Ui.ClickButton(configure, "Configure");
            }
            Ui.WaitFor(() => window.Session.Inspections?.IsReady == true, "the native inspection context", AgentLimit);
            Assert.Null(window.OpenFile(hpp));
            OpenDocument settings = window.EditorArea.Active!;
            Assert.Null(window.OpenFile(cpp));
            OpenDocument implementation = window.EditorArea.Active!;
            Assert.True(window.Perform(AppActions.AnalyzeCppCode));
            Ui.WaitFor(() => window.GetVisualDescendants().OfType<Button>().Any(button => button.Name == "AnalyzeCppScope"),
                "Code Analysis dock", AgentLimit);
            Button analyze = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.Name == "AnalyzeCppScope");
            Ui.Click(analyze);
            InspectionWorkspaceSession inspections = window.Session.Inspections!;
            InspectionSnapshot snapshot = Assert.Single(inspections.Snapshots);
            Assert.Equal(InspectionStatus.Ready, snapshot.Status);
            Assert.Equal("fixture", snapshot.Context.Target);
            Assert.Contains(hpp, Assert.Single(window.Session.NativeWorkspace!.Targets).HeaderFiles, PathNames.Comparer);
            Assert.Contains(inspections.Effective, rule => rule.Enabled && rule.Rule.Id == "modernize-use-default-member-init");
            using JsonDocument commands = JsonDocument.Parse(File.ReadAllText(window.Session.NativeWorkspace.CompilationDatabases!.EvaluatedBindings));
            Assert.Single(commands.RootElement.EnumerateArray());
            InspectionFinding finding = Assert.Single(snapshot.Findings, item => item.RuleId == "modernize-use-default-member-init");
            Assert.Empty(finding.Fix);
            Assert.Equal(2, finding.WorkspaceFix.Length);
            McpClient client = Await(Waiting.Apart(() => Start(["--mcp-attach", ProcessId])), "linked correction MCP connection");
            JsonElement remote = Unasked(window, client, "cpp_inspections", new()
            {
                ["file"] = "settings.cpp", ["rule"] = finding.RuleId, ["includeFixes"] = true,
            });
            JsonElement[] linkedFiles = [.. Assert.Single(remote.GetProperty("findings").EnumerateArray()).GetProperty("workspaceFix").EnumerateArray()];
            Assert.Equal(["settings.cpp", "settings.hpp"], linkedFiles.Select(item => item.GetProperty("file").GetString()).Order(StringComparer.Ordinal));

            ListBox rows = Assert.Single(window.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "CodeAnalysisFindings");
            rows.SelectedIndex = 0;
            Window preview = OpenReview();
            File.SetAttributes(hpp, File.GetAttributes(hpp) | FileAttributes.ReadOnly);
            try
            {
                Ui.ClickButton(preview, "Apply Linked Fix");
                Assert.True(preview.IsVisible);
                Assert.Equal(header, settings.Text.Snapshot.ToString());
                Assert.Equal(source, implementation.Text.Snapshot.ToString());
            }
            finally
            {
                File.SetAttributes(hpp, File.GetAttributes(hpp) & ~FileAttributes.ReadOnly);
            }
            preview.Close();
            Ui.Click(analyze);
            rows.SelectedIndex = 0;
            preview = OpenReview();
            ModuleSemanticIntegrationTests.Capture(preview, cmake ? "cmake-linked-cleanup" : "xmake-linked-cleanup");
            Ui.ClickButton(preview, "Apply Linked Fix");
            Assert.Contains("int width{8};", settings.Text.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("width(8)", implementation.Text.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Equal(header, File.ReadAllText(hpp));
            Assert.Equal(source, File.ReadAllText(cpp));
            Assert.True(window.EditorArea.SaveAll(asked: true));
            Assert.True(window.Session.Configurations.Select(window.Configurations.Single(item =>
                (cmake ? item.CMakeTarget : item.XmakeTarget) == "fixture").Name));
            Assert.Null(Ui.Await(window.RunAsync(), "run the cleaned up native target", AgentLimit));
            Assert.Equal(0, Ui.Await(window.RunEnd, "verify constructor behavior", AgentLimit));

            Window OpenReview()
            {
                Button review = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.Name == "ReviewCppInspection");
                Ui.Click(review, settle: false);
                Ui.WaitFor(() => window.OwnedWindows.Any(child => child is InspectionCleanupDialog), "the linked correction preview", AgentLimit);
                Window dialog = Assert.Single(window.OwnedWindows, child => child is InspectionCleanupDialog);
                ListBox files = Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "InspectionCleanupFiles");
                Assert.Equal(2, files.ItemCount);
                return dialog;
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(root);
        }
    }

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
        string project = $"""
            set_project("inspection-fixture")
            set_languages("cxx{standard}")
            set_policy("network.mode", "private")
            target("fixture")
                set_kind("binary")
                add_files("fixture.cpp", "extra.cpp")
            """;
        const int moduleCount = 12;
        string original = "#include <vector>\n// Unicode: 🛠\nint* nothing() {\n    return 0;\n}\n\nint main() {\n    std::vector<int> data;\n    return data.empty() && nothing() == nullptr ? 0 : 1;\n}\n";
        if (standard == 23)
        {
            project += "\ntarget(\"modules\")\n    set_kind(\"static\")\n    set_policy(\"build.c++.modules\", true)\n    add_files(\"module*.cppm\")\n";
            for (int index = 0; index < moduleCount; index++)
            {
                TestFolders.Write(root, $"module{index}.cppm", $"export module scope.m{index};\nexport int* nothing() {{ return 0; }}\n");
            }
            original = "#include <utility>\n" + original + "\nint moved(int value) {\n    return std::move(value);\n}\n";
            TestFolders.Write(root, ".pitstop/inspections.json", """
                {"schemaVersion":1,"rules":{"performance-move-const-arg":{"enabled":true},"modernize-use-using":{"enabled":true}}}
                """);
        }
        TestFolders.Write(root, "xmake.lua", project);
        string file = TestFolders.Write(root, "fixture.cpp", original);
        string extra = TestFolders.Write(root, "extra.cpp", "typedef int Count;\nint* extra() { return 0; }\n");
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
                WaitFor(() => window.Assist.HoverText?.Contains("dedicated null pointer constant", StringComparison.Ordinal) == true, "inspection tooltip");
                Assert.DoesNotContain(finding.RuleId, window.Assist.HoverText!, StringComparison.Ordinal);
                CaptureTooltip(window, finding);
                window.MouseMove(new Point(900, 230));
                InspectionFinding move = Assert.Single(snapshot.Findings, item => item.RuleId == "performance-move-const-arg");
                int offset = original.IndexOf("move(value)", StringComparison.Ordinal) + 1;
                point = window.EditorArea.CodeEditor.TranslatePoint(window.EditorArea.CodeEditor.PointOf(offset)
                    + new Point(2, window.EditorArea.CodeEditor.LineHeight / 2), window)!.Value;
                window.MouseMove(point);
                WaitFor(() => window.Assist.HoverText is { } hover && hover.Contains("Ineffective std::move", StringComparison.Ordinal)
                    && hover.Contains("<utility>", StringComparison.Ordinal), "inspection and clangd symbol documentation together");
                Assert.StartsWith("Ineffective std::move", window.Assist.HoverText, StringComparison.Ordinal);
                CaptureTooltip(window, move);
                window.MouseMove(new Point(900, 230));
            }
            ShowActions();
            if (standard == 23)
            {
                Capture(window, "inspection-context-actions");
                Ui.Press(window, "Down");
                WaitFor(() => InlinePreview("NOLINTNEXTLINE"), "suppression preview follows selection");
                Capture(window, "inspection-suppression-preview");
                Ui.Press(window, "Up");
                WaitFor(() => InlinePreview("return nullptr;"), "correction preview follows selection");
                Ui.Press(window, "control Q");
                Assert.False(InlinePreview("return nullptr;"));
                Assert.Contains("Replace with nullptr", window.Assist.Offered);
                Ui.Press(window, "Enter");
                WaitFor(() => window.OwnedWindows.Any(owned => owned.Title == "Review Replace with nullptr"), "full review when the inline preview is hidden");
                Window preview = Assert.Single(window.OwnedWindows, owned => owned.Title == "Review Replace with nullptr");
                Capture(preview, "inspection-preview");
                Ui.ClickButton(preview, "Cancel");
                Assert.Equal(original, document.Text.Snapshot.ToString());
                window.EditorArea.CodeEditor.GoTo(document.Text.Snapshot.GetPosition(finding.Range.Start) with { Column = 4 });
                ShowActions();
                Ui.Press(window, "Escape");
                Assert.Empty(window.Assist.Offered);
                Assert.False(InlinePreview("return nullptr;"));
                Assert.Equal(original, document.Text.Snapshot.ToString());
                ShowActions();
            }
            Ui.Press(window, "Enter");
            Assert.DoesNotContain(window.OwnedWindows, owned => owned.Title == "Review Replace with nullptr");
            Assert.False(InlinePreview("return nullptr;"));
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
                ComboBox cleanupProfile = Assert.Single(plan.GetVisualDescendants().OfType<ComboBox>(), picker => picker.Name == "CppCleanupProfile");
                cleanupProfile.SelectedIndex = 3;
                WaitFor(() => files.ItemCount == 1, "the performance correction is isolated from modernization");
                Capture(plan, "inspection-performance-cleanup");
                cleanupProfile.SelectedIndex = 4;
                WaitFor(() => files.ItemCount == 2, "the explicitly selectable custom corrections");
                Assert.False(Assert.Single(plan.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Apply Cleanup")).IsEnabled);
                Capture(plan, "inspection-custom-cleanup");
                cleanupProfile.SelectedIndex = 1;
                WaitFor(() => files.ItemCount == 2, "both files with verified modernization corrections");
                CheckBox extraFile = Assert.Single(plan.GetVisualDescendants().OfType<CheckBox>(), check => check.Content is "extra.cpp");
                files.SelectedItem = extraFile.DataContext;
                WaitFor(() => plan.GetVisualDescendants().OfType<CheckBox>().Any(check => check.Content is "Use an alias declaration"),
                    "the selectable typedef correction");
                CheckBox alias = Assert.Single(plan.GetVisualDescendants().OfType<CheckBox>(), check => check.Content is "Use an alias declaration");
                alias.IsChecked = false;
                Assert.Contains("typedef int Count;", File.ReadAllText(extra), StringComparison.Ordinal);
                alias.IsChecked = true;
                Capture(plan, "inspection-cleanup");
                Ui.ClickButton(plan, "Apply Cleanup");
                Assert.Contains("return nullptr;", document.Text.Snapshot.ToString(), StringComparison.Ordinal);
                Assert.Equal(original, File.ReadAllText(file));
                Assert.Contains("return nullptr;", File.ReadAllText(extra), StringComparison.Ordinal);
                Assert.Contains("using Count = int;", File.ReadAllText(extra), StringComparison.Ordinal);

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

                Control explorer = window.DockHost[ToolWindowIds.CodeAnalysis].Content;
                Button analyze = Assert.Single(explorer.GetVisualDescendants().OfType<Button>(), button => button.Name == "AnalyzeCppScope");
                Button cancel = Assert.Single(explorer.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Cancel"));
                scope.SelectedIndex = (int)InspectionScope.Workspace;
                Ui.Click(analyze, settle: false);
                Ui.PumpUntil(() => !cancel.IsVisible || service.Snapshots.Any(item => item.Context.Module is not null), "progressive inspection results");
                Assert.True(cancel.IsVisible, $"Expected a module result before workspace analysis ended. {service.Status}");
                Ui.Click(cancel, settle: false);
                Ui.PumpUntil(() => !cancel.IsVisible, "workspace inspection cancellation");
                Assert.Contains(explorer.GetVisualDescendants().OfType<TextBlock>(), block => block.Text?.StartsWith("Canceled · ", StringComparison.Ordinal) == true
                    && block.Text.Contains("pending", StringComparison.Ordinal));
                Assert.InRange(service.Snapshots.Count(item => item.Context.Module is not null), 1, moduleCount - 1);
                Capture(window, "inspection-canceled");

                scope.SelectedIndex = (int)InspectionScope.Module;
                ComboBox subjects = Assert.Single(explorer.GetVisualDescendants().OfType<ComboBox>(), picker => AutomationProperties.GetName(picker) == "Target or module");
                subjects.SelectedItem = "scope.m11";
                Ui.Click(analyze);
                InspectionSnapshot named = Assert.Single(service.Snapshots, item => item.Context.Module == "scope.m11");
                Assert.Equal(InspectionStatus.Ready, named.Status);
                Assert.Contains(named.Findings, item => item.RuleId == "modernize-use-nullptr");
                Capture(window, "inspection-module-scope");

                scope.SelectedIndex = (int)InspectionScope.Workspace;
                Ui.Click(analyze);
                Assert.Equal(moduleCount, service.Snapshots.Count(item => item is { Context.Module: not null, Status: InspectionStatus.Ready }));
                int total = moduleCount + 2;
                Assert.Contains(explorer.GetVisualDescendants().OfType<TextBlock>(), block => block.Text?.StartsWith($"{total} of {total} analyzed", StringComparison.Ordinal) == true);
            }

            bool InlinePreview(string code) => window.GetVisualDescendants().OfType<Border>()
                .Any(card => card.Name == "ContextActionPreview" && card.IsVisible
                    && card.GetVisualDescendants().OfType<ColouredCode>().Any(line => line.Code.Contains(code, StringComparison.Ordinal)));

            void ShowActions()
            {
                Ui.Run(window, AppActions.QuickFix);
                WaitFor(() => window.Assist.Offered.Contains("Replace with nullptr") && InlinePreview("return nullptr;"), "inline inspection preview in Context Actions");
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
            bool symbol = finding.RuleId == "performance-move-const-arg";
            int offset = symbol ? window.EditorArea.Active!.Text.Snapshot.ToString().IndexOf("move(value)", StringComparison.Ordinal) + 1 : finding.Range.Start;
            string scene = symbol ? "inspection-symbol-hover" : "inspection-tooltip";
            foreach ((string name, ThemeVariant theme) in new[] { ("light", ThemeVariant.Light), ("dark", ThemeVariant.Dark) })
            {
                window.RequestedThemeVariant = theme;
                window.MouseMove(new Point(900, 235));
                Ui.Settle();
                CodeEditor editor = window.EditorArea.CodeEditor;
                Point point = editor.TranslatePoint(editor.PointOf(offset) + new Point(2, editor.LineHeight / 2), window)!.Value;
                window.MouseMove(point);
                Ui.WaitFor(() => window.Assist.HoverText is { } hover && (symbol
                    ? hover.StartsWith("Ineffective std::move", StringComparison.Ordinal) && hover.Contains("<utility>", StringComparison.Ordinal)
                    : hover.Contains("dedicated null pointer constant", StringComparison.Ordinal)), "visible inspection explanation");
                using WriteableBitmap frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Inspection tooltip did not render.");
                frame.Save(Path.Combine(folder, $"{scene}-{name}.png"), PngBitmapEncoderOptions.Default);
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
