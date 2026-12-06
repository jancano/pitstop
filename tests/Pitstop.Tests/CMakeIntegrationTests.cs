using System.Text.Json;
using System.Collections.Immutable;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ModelContextProtocol.Client;
using Pitstop.App;
using Pitstop.App.Debugging;
using Pitstop.App.Explorer;
using Pitstop.App.Mcp;
using Pitstop.App.Run;
using Pitstop.App.Settings;
using Pitstop.App.Workspace;
using Pitstop.CMake;
using Pitstop.Core;
using Pitstop.Modules;
using Pitstop.ProjectSystem;
using Pitstop.Tests.Debugging.Helpers;
using Pitstop.Templates;
using Pitstop.Text;
using Xunit;

namespace Pitstop.Tests;

public sealed class CMakeIntegrationTests : McpRig
{
    [AvaloniaFact]
    public void Ordinary_CMake_CPP_does_not_report_limited_analysis_after_a_complete_module_scan()
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clang-scan-deps.exe")),
            "Set PITSTOP_TEST_LLVM_MINGW to the reference toolchain with clang-scan-deps.");
        try
        {
            Ui.Await(new CMakeService().DiscoverAsync(OwnState, Cancel), "discover CMake and Ninja", AgentLimit);
        }
        catch (CMakeException unavailable)
        {
            Assert.Skip(unavailable.Message);
        }
        string root = PathNames.Canonical(TestFolders.Create("cmake-ordinary-"));
        DeleteAtEnd(root);
        TestFolders.Write(root, "CMakeLists.txt", """
            cmake_minimum_required(VERSION 3.28)
            project(OrdinaryCpp LANGUAGES CXX)
            set(CMAKE_CXX_STANDARD 20)
            set(CMAKE_CXX_SCAN_FOR_MODULES ON)
            add_executable(app main.cpp)
            include(ExternalProject)
            ExternalProject_Add(separate SOURCE_DIR "${CMAKE_CURRENT_SOURCE_DIR}/separate" INSTALL_COMMAND "")
            """);
        TestFolders.Write(root, "main.cpp", "int main() { return 0; }\n");
        TestFolders.Write(root, "separate/CMakeLists.txt", """
            cmake_minimum_required(VERSION 3.28)
            project(SeparateModule LANGUAGES CXX)
            add_library(separate)
            target_compile_features(separate PUBLIC cxx_std_20)
            target_sources(separate PUBLIC FILE_SET CXX_MODULES FILES detached.cppm)
            """);
        TestFolders.Write(root, "separate/detached.cppm", "module;\nexport module detached;\nexport int answer();\n");
        using IDisposable ask = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        MainWindow window = AgentsWindow(root, languageServer: false);
        try
        {
            Assert.True(window.Perform(AppActions.ConfigureCMake));
            Window configure = Assert.Single(window.OwnedWindows, child => child.Title == "Configure CMake Project");
            TextBox Field(string name) => Assert.Single(configure.GetVisualDescendants().OfType<TextBox>(), box => box.Name == name);
            Field("CMakeBuildDirectory").Text = Path.Combine(root, "out");
            Field("CMakeCppCompiler").Text = Path.Combine(llvm!, "bin", "clang++.exe");
            Ui.ClickButton(configure, "Configure");
            Ui.WaitFor(() => window.Session.Modules?.Snapshot?.IsComplete == true, "the completed dependency scan", AgentLimit);
            Assert.True(Assert.IsType<CMakeWorkspace>(window.Session.NativeWorkspace).AwaitingModuleMapsOnly);
            ExplorerView explorer = window.ExplorerView;
            Ui.Click(Assert.Single(explorer.GetVisualDescendants().OfType<ToggleButton>(), item => item.Name == "ExplorerModulesView"));
            Assert.Contains(explorer.Tree.Rows, row => row.Name == "No named modules");
            Assert.DoesNotContain(explorer.GetVisualDescendants().OfType<TextBlock>(), text =>
                text.IsEffectivelyVisible && text.Text == "C++ analysis is limited for this configuration.");
            ModuleSemanticIntegrationTests.Capture(window, "cmake-ordinary-no-modules");

            Assert.Null(window.OpenFile("separate/detached.cppm"));
            OpenDocument detached = Assert.IsType<OpenDocument>(window.EditorArea.Active);
            Ui.WaitFor(() => window.Session.Cpp?.Server is not null, "clangd to start for the host configuration", AgentLimit);
            CppLanguageService clangd = Assert.IsType<CppLanguageService>(window.Session.Cpp);
            CppEditorDocument detachedAnalysis = Assert.IsType<CppEditorDocument>(clangd.For(detached));
            Assert.Null(detachedAnalysis.Lsp);
            Assert.Empty(detachedAnalysis.Diagnostics);
            Assert.True(clangd.MissingCMakeModuleCommand(detached));
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == "C++ · No module command in active CMake configuration");

            Assert.Null(window.OpenFile("main.cpp"));
            OpenDocument main = Assert.IsType<OpenDocument>(window.EditorArea.Active);
            Ui.WaitFor(() => clangd.For(main)?.HasDiagnostics == true, "clangd diagnostics for the evaluated host file", AgentLimit);
            Assert.False(clangd.MissingCMakeModuleCommand(main));
            Assert.Empty(clangd.For(main)!.Diagnostics);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(root);
        }
    }

    [AvaloniaFact]
    public void Switches_CMake_only_Explorer_tabs_and_groups_CTest_dashboard_targets()
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clang-scan-deps.exe")),
            "Set PITSTOP_TEST_LLVM_MINGW to the reference toolchain with clang-scan-deps.");
        try
        {
            Ui.Await(new CMakeService().DiscoverAsync(OwnState, Cancel), "discover CMake and Ninja", AgentLimit);
        }
        catch (CMakeException unavailable)
        {
            Assert.Skip(unavailable.Message);
        }
        string root = PathNames.Canonical(TestFolders.Create("cmake-explorer-"));
        DeleteAtEnd(root);
        TestFolders.Write(root, "CMakeLists.txt", """
            cmake_minimum_required(VERSION 3.28)
            project(ExplorerTabs LANGUAGES CXX)
            set(CMAKE_CXX_STANDARD 23)
            include(CTest)
            add_custom_target(ContinuousDocs COMMAND "${CMAKE_COMMAND}" -E echo Docs)
            add_executable(app main.cpp)
            target_sources(app PRIVATE FILE_SET CXX_MODULES FILES arithmetic.cppm)
            """);
        TestFolders.Write(root, "arithmetic.cppm", "export module demo.arithmetic;\nexport int answer() { return 42; }\n");
        TestFolders.Write(root, "main.cpp", "import demo.arithmetic;\nint main() { return answer() == 42 ? 0 : 1; }\n");
        TestFolders.Write(root, "notes.txt", "This file is not attached to any build target.");
        using IDisposable ask = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        MainWindow window = AgentsWindow(root, languageServer: false);
        try
        {
            ExplorerView explorer = window.ExplorerView;
            ExplorerTree tree = explorer.Tree;
            Assert.True(window.Perform(AppActions.ConfigureCMake));
            Window configure = Assert.Single(window.OwnedWindows, child => child.Title == "Configure CMake Project");
            TextBox Field(string name) => Assert.Single(configure.GetVisualDescendants().OfType<TextBox>(), box => box.Name == name);
            Field("CMakeBuildDirectory").Text = Path.Combine(root, "out");
            Field("CMakeCppCompiler").Text = Path.Combine(llvm!, "bin", "clang++.exe");
            Ui.ClickButton(configure, "Configure");
            Ui.WaitFor(() => window.Session.NativeWorkspace is CMakeWorkspace || window.Session.NativeProjectProblem is not null,
                "evaluated CMake targets", AgentLimit);
            Assert.Null(window.Session.NativeProjectProblem);
            CMakeWorkspace workspace = Assert.IsType<CMakeWorkspace>(window.Session.NativeWorkspace);
            Assert.NotNull(workspace.CompilationDatabaseProblem);
            Assert.Contains(workspace.Targets, target => target.Name == "Continuous" && target.IsCTestDashboardTarget);
            Assert.Contains(workspace.Targets, target => target.Name == "ContinuousDocs" && !target.IsCTestDashboardTarget);

            Select("Files", ExplorerViewKind.Files);
            Assert.Contains(tree.Rows, row => row.Kind == NodeKind.File && row.Name == "notes.txt");
            Assert.DoesNotContain(tree.Rows, row => row.Kind == NodeKind.XmakeTarget);
            ModuleSemanticIntegrationTests.Capture(window, "cmake-explorer-files");

            Select("Modules", ExplorerViewKind.Modules);
            Assert.Equal("C++ Modules", tree.Root?.Name);
            Assert.DoesNotContain(tree.Rows, row => row.Kind == NodeKind.XmakeTarget);
            ModuleSemanticIntegrationTests.Capture(window, "cmake-explorer-modules-limited");

            Select("Targets", ExplorerViewKind.Xmake);
            Assert.Contains(tree.Rows, row => row.Name == "app" && row.Kind == NodeKind.XmakeTarget);
            Assert.Contains(tree.Rows, row => row.Name == "ContinuousDocs" && row.Kind == NodeKind.XmakeTarget);
            Assert.DoesNotContain(tree.Rows, row => row.Name == "Continuous");
            ExplorerNode dashboards = Assert.Single(tree.Rows, row => row.Name == "CTest dashboard");
            Assert.False(dashboards.IsExpanded);
            ModuleSemanticIntegrationTests.Capture(window, "cmake-explorer-targets");
            tree.Expand(dashboards);
            ExplorerNode continuous = Assert.Single(tree.Rows, row => row.Name == "Continuous");
            Assert.Equal(dashboards.Depth + 1, continuous.Depth);
            Assert.Equal("Continuous", continuous.NativeTarget?.Name);
            tree.Expand(continuous);
            Assert.All(continuous.Children ?? [], row => Assert.Equal(continuous.Depth + 1, row.Depth));

            Select("Modules", ExplorerViewKind.Modules);
            Assert.True(Ui.Await(window.BuildAsync(), "build the actual CMake module", AgentLimit).Succeeded);
            Ui.WaitFor(() => window.Session.Modules?.Snapshot?.Named("demo.arithmetic").Any() == true
                && tree.Rows.Any(row => row.Kind == NodeKind.ModuleGroup && row.Name == "app"), "the module view to refresh after build", AgentLimit);
            Assert.Equal(ExplorerViewKind.Modules, explorer.ViewShown);
            tree.Expand(Assert.Single(tree.Rows, row => row.Kind == NodeKind.ModuleGroup && row.Name == "app"));
            Assert.Contains(tree.Rows, row => row.Kind == NodeKind.NamedModule && row.Name == "demo.arithmetic");
            ModuleSemanticIntegrationTests.Capture(window, "cmake-explorer-modules");

            void Select(string tab, ExplorerViewKind view)
            {
                ToggleButton button = Assert.Single(explorer.GetVisualDescendants().OfType<ToggleButton>(),
                    item => item.Name == $"Explorer{tab}View");
                Ui.Click(button);
                Assert.True(button.IsChecked);
                Assert.Equal(view, explorer.ViewShown);
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(root);
        }
    }

    [AvaloniaFact]
    public void Opens_the_project_written_by_the_CMake_wizard()
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clang++.exe")),
            "Set PITSTOP_TEST_LLVM_MINGW to the reference compiler for the CMake wizard workflow.");
        string root = PathNames.Canonical(TestFolders.Create("cmake-wizard-"));
        DeleteAtEnd(root);
        string destination = Path.Combine(root, "CMakeGenerated");
        using IDisposable ask = WorkspaceTrust.Ask(destination);
        MainWindow window = new() { Width = 1200, Height = 800, StartsLanguageServer = false };
        window.Show();
        try
        {
            Window wizard = window.ShowNativeProject();
            Ui.WaitFor(() => wizard.GetVisualDescendants().OfType<ComboBox>().Any(box => box.Items.Any(item => item?.ToString() == "CMake")),
                "CMake in the real project catalog", AgentLimit);
            ComboBox provider = Assert.Single(wizard.GetVisualDescendants().OfType<ComboBox>(), box => box.Items.Any(item => item?.ToString() == "CMake"));
            provider.SelectedItem = provider.Items.Single(item => item?.ToString() == "CMake");
            ListBox templates = Assert.Single(wizard.GetVisualDescendants().OfType<ListBox>(), view => view.Name == "NativeTemplates");
            Ui.WaitFor(() => templates.Items.Count == 7, "the CMake templates", AgentLimit);
            templates.SelectedItem = templates.Items.Single(item => item?.ToString() == "C++ Console Application");
            Assert.Single(wizard.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "ProjectLocation").Text = root;
            Assert.Single(wizard.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "projectName").Text = "CMakeGenerated";
            ModuleSemanticIntegrationTests.Capture(wizard, "cmake-new-project");
            ListBox generated = Assert.Single(wizard.GetVisualDescendants().OfType<ListBox>(), box => box.Name == "GeneratedFiles");
            Ui.WaitFor(() => generated.Items.Contains("CMakeLists.txt"), "the CMake generation plan", AgentLimit);
            generated.SelectedItem = "CMakeLists.txt";
            string script = Assert.Single(wizard.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "GeneratedContents").Text!;
            ModuleSemanticIntegrationTests.Capture(wizard, "cmake-generated-preview");
            Ui.ClickButton(wizard, "Create Project");
            Ui.WaitFor(() => window.AskingTrust is not null, "trust prompt for the generated workspace", AgentLimit);
            Assert.Equal(script, File.ReadAllText(Path.Combine(destination, "CMakeLists.txt")));
            Ui.ClickButton(window.AskingTrust!, WorkspaceTrustDialog.Trust);
            Ui.WaitFor(() => window.Session.Folder is { } opened && PathNames.Same(opened, destination) && window.Session.Trusted,
                "the generated CMake workspace", AgentLimit);
            Assert.Contains(window.ExplorerView.Tree.Rows, row => row.Name == "Configure the project to discover targets.");
            Assert.Null(window.OpenFile(Path.Combine(destination, "CMakeLists.txt")));
            ModuleSemanticIntegrationTests.Capture(window, "cmake-generated-project");

            double freshDebugSeconds = Configure("Debug");
            double firstReleaseSeconds = Configure("Release");
            ModuleSemanticIntegrationTests.Capture(window, "cmake-release-targets");
            double backToDebugSeconds = Configure("Debug");
            if (Environment.GetEnvironmentVariable("PITSTOP_TEST_CMAKE_TIMINGS") is { Length: > 0 } timingFolder)
            {
                Directory.CreateDirectory(timingFolder);
                File.WriteAllText(Path.Combine(timingFolder, "cmake-configurations.json"),
                    JsonSerializer.Serialize(new { freshDebugSeconds, firstReleaseSeconds, backToDebugSeconds }));
            }

            double Configure(string mode)
            {
                Assert.True(window.Perform(AppActions.ConfigureCMake));
                Window configure = Assert.Single(window.OwnedWindows, candidate => candidate.Title == "Configure CMake Project");
                TextBox Field(string name) => Assert.Single(configure.GetVisualDescendants().OfType<TextBox>(), box => box.Name == name);
                string build = Path.Combine(root, mode);
                Field("CMakeBuildDirectory").Text = build;
                Field("CMakeBuildType").Text = mode;
                Field("CMakeCppCompiler").Text = Path.Combine(llvm!, "bin", "clang++.exe");
                Stopwatch elapsed = Stopwatch.StartNew();
                Ui.ClickButton(configure, "Configure");
                Ui.WaitFor(() => window.Session.NativeWorkspace?.Configuration.Mode == mode || window.Session.NativeProjectProblem is not null,
                    $"the generated project's {mode} targets", AgentLimit);
                Assert.Null(window.Session.NativeProjectProblem);
                Assert.Equal(build, Assert.IsType<CMakeWorkspace>(window.Session.NativeWorkspace).BuildDirectory);
                Assert.Contains(window.ExplorerView.Tree.Rows, row => row.Name == "app");
                return elapsed.Elapsed.TotalSeconds;
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(destination);
        }
    }

    [AvaloniaFact]
    public void Standard_library_modules_use_verified_exports_and_target_visibility()
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || !File.Exists(Path.Combine(llvm, "share", "libc++", "v1", "std.cppm")),
            "Requires Windows x64 and LLVM-MinGW 23.1.6 with libc++ module sources.");
        CMakeInstallation? installation = null;
        try
        {
            installation = Ui.Await(new CMakeService().DiscoverAsync(OwnState, Cancel), "discover CMake for the standard-module test", AgentLimit);
        }
        catch (CMakeException error)
        {
            Assert.Skip(error.Message);
        }
        Assert.SkipWhen(!installation!.CMake.Version.StartsWith("4.3.1", StringComparison.Ordinal), "The fixture uses the CMake 4.3.1 experimental std-module gate.");
        foreach (int standard in new[] { 23, 26 })
        {
            string root = PathNames.Canonical(TestFolders.Create("cmake-std-"));
            DeleteAtEnd(root);
            string buildDirectory = standard == 23 ? Path.Combine(root, "out") : PathNames.Canonical(TestFolders.Create("cmake-std-external-"));
            if (standard == 26)
            {
                DeleteAtEnd(buildDirectory);
            }
            string fixture = Path.Combine(Debuggees.Root, "examples", "cmake-std");
            foreach (string file in Directory.EnumerateFiles(fixture))
            {
                File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
            }
            string script = Path.Combine(root, "CMakeLists.txt");
            if (standard == 26)
            {
                File.WriteAllText(script, File.ReadAllText(script).Replace("STANDARD 23", "STANDARD 26", StringComparison.Ordinal));
            }
            using IDisposable ask = WorkspaceTrust.Ask(root);
            WorkspaceTrust.Trust(root);
            MainWindow window = AgentsWindow(root, languageServer: false);
            McpClient client = Await(Waiting.Apart(() => Start(["--mcp-attach", ProcessId])), "attach standard-module MCP");
            try
            {
                Assert.True(window.Perform(AppActions.ConfigureCMake));
                Window configure = Assert.Single(window.OwnedWindows, owned => owned.Title == "Configure CMake Project");
                Assert.Single(configure.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "CMakeBuildDirectory").Text = buildDirectory;
                Assert.Single(configure.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "CMakeCppCompiler").Text = Path.Combine(llvm!, "bin", "clang++.exe");
                Ui.ClickButton(configure, "Configure");
                Ui.WaitFor(() => window.Session.NativeWorkspace is CMakeWorkspace || window.Session.NativeProjectProblem is not null,
                    "configure CMake standard modules", AgentLimit);
                Assert.Null(window.Session.NativeProjectProblem);
                CMakeWorkspace workspace = Assert.IsType<CMakeWorkspace>(window.Session.NativeWorkspace);
                Assert.True(workspace.SupportsStandardLibraryModules("library_demo", standard == 23 ? "c++23" : "c++26"));
                Assert.False(workspace.SupportsStandardLibraryModules("traditional", standard == 23 ? "c++23" : "c++26"));
                BuildOutcome build = Ui.Await(window.BuildAsync(), "build the CMake standard module example", AgentLimit);
                Assert.True(build.Succeeded, string.Join('\n', build.Output));
                Ui.WaitFor(() => window.Session.Modules?.Semantics is { } evidence && evidence.Dependencies == window.Session.Modules.Snapshot
                    && evidence.Dependencies.Named("std").Any() && evidence.Dependencies.Named("std.compat").Any(), "libc++ export evidence", TimeSpan.FromSeconds(60));
                ModuleWorkspaceSession modules = window.Session.Modules!;
                ModuleSemantics semantics = modules.Semantics!;
                ModuleProvider std = Assert.Single(semantics.Dependencies.Named("std"));
                ModuleProvider compat = Assert.Single(semantics.Dependencies.Named("std.compat"));
                Assert.True(semantics.Api(std).Any(item => item.Symbol.QualifiedName == "std::vector"), semantics.For(std.Unit)?.Problem);
                Assert.Contains(semantics.Api(compat), item => item.Symbol.QualifiedName == "std::vector" && item.Reexported);
                Assert.Contains(semantics.Api(compat), item => item.Symbol.QualifiedName == "puts" && item.Symbol.Signature?.Contains("const char", StringComparison.Ordinal) == true);
                JsonElement api = Unasked(window, client, McpTools.ModuleSemantics, new() { ["name"] = "std", ["target"] = "library_demo", ["query"] = "std::vector" });
                Assert.Contains(api.GetProperty("symbols").EnumerateArray(), item => item.GetProperty("qualifiedName").GetString() == "std::vector");

                Assert.True(window.Session.Configurations.Select(window.Configurations.Single(item => item.CMakeTarget == "library_demo").Name));
                Assert.Null(Ui.Await(window.RunAsync(), "run CMake std and std.compat", AgentLimit));
                Assert.Equal(0, Ui.Await(window.RunEnd, "the standard-module demo exit code", AgentLimit));

                Assert.Null(window.OpenFile(Path.Combine(root, "completion.cpp")));
                OpenDocument consumer = window.EditorArea.Active!;
                Ui.WaitFor(() => window.Session.Cpp?.For(consumer)?.Lsp is not null, "clangd in the standard-module target", AgentLimit);
                string original = consumer.Text.Snapshot.ToString();
                const string typed = "int main() { std::vec";
                window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(0, original.Length, typed)]);
                window.EditorArea.CodeEditor.GoTo(consumer.Text.Snapshot.GetPosition(typed.Length));
                Assert.True(window.Perform(AppActions.Complete));
                Ui.WaitFor(() => window.Assist.CompletionLabels.FirstOrDefault() == "vector", "vector module autoimport", AgentLimit);
                Ui.Press(window, "Enter");
                Assert.StartsWith("import std;", consumer.Text.Snapshot.ToString());
                window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(0, consumer.Text.Snapshot.Length, original)]);

                Assert.Null(window.OpenFile(std.Unit.Source));
                Assert.True(window.Perform(AppActions.InspectModuleApi));
                Window dialog = Assert.Single(window.OwnedWindows, candidate => candidate.Title?.StartsWith("Module API", StringComparison.Ordinal) == true);
                TextBox search = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(), box => AutomationProperties.GetName(box) == "Filter symbols or owning units");
                search.Text = "std::vector";
                ListBox list = Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>(), box => box.Name == "ModuleApiSymbols");
                Ui.WaitFor(() => list.Items.OfType<ModuleApiSymbol>().Any(entry => entry.Symbol.QualifiedName == "std::vector"), "filter the SDK API");
                list.SelectedItem = list.Items.OfType<ModuleApiSymbol>().First(entry => entry.Symbol.QualifiedName == "std::vector");
                if (standard == 23)
                {
                    ModuleSemanticIntegrationTests.Capture(dialog, "cmake-std-api");
                }
                Ui.Click(Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Go to Declaration")));
                Assert.Equal("vector.inc", Path.GetFileName(window.EditorArea.Active?.Path));
                Assert.True(window.EditorArea.Active!.IsReadOnly);
            }
            finally
            {
                Gone(client);
                window.Close();
                WorkspaceTrust.TakeBack(root);
            }
        }
    }

    [Fact]
    public async Task Resolves_and_runs_local_CMake_dependencies_in_separate_configurations()
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clang++.exe")),
            "Requires Windows x64 and the LLVM-MinGW 23.1.6 reference profile.");
        CMakeService service = new();
        CMakeInstallation? installation = null;
        try
        {
            installation = await service.DiscoverAsync(OwnState, Cancel);
        }
        catch (CMakeException unavailable)
        {
            Assert.Skip(unavailable.Message);
        }
        Assert.NotNull(installation);
        string root = PathNames.Canonical(TestFolders.Create("cmake-dependencies-"));
        string release = PathNames.Canonical(TestFolders.Create("cmake-release-"));
        DeleteAtEnd(root);
        DeleteAtEnd(release);
        string fixture = Path.Combine(Debuggees.Root, "examples", "cmake-dependencies");
        foreach (string file in Directory.EnumerateFiles(fixture, "*", SearchOption.AllDirectories)
            .Where(file => !PathNames.Within(file, Path.Combine(fixture, "out")) && Path.GetFileName(file) != "CMakeUserPresets.json"))
        {
            string destination = Path.Combine(root, Path.GetRelativePath(fixture, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        string compiler = Path.Combine(llvm!, "bin", "clang++.exe");
        File.WriteAllText(Path.Combine(root, "CMakeUserPresets.json"), JsonSerializer.Serialize(new
        {
            version = 6,
            configurePresets = new[]
            {
                new { name = "local-release", inherits = "release", binaryDir = release,
                    cacheVariables = new { CMAKE_CXX_COMPILER = compiler, CMAKE_MAKE_PROGRAM = installation.Ninja.Path } },
            },
        }));
        using IDisposable ask = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        try
        {
            ImmutableArray<CMakePreset> presets = await service.ListPresetsAsync(root, installation, build: false, Cancel);
            Assert.Contains(presets, preset => preset.Name == "debug");
            Assert.Contains(presets, preset => preset.Name == "local-release");
            Assert.DoesNotContain(presets, preset => preset.Name == "base");
            CMakeWorkspace debugModel = await service.ConfigureAsync(root, new(Path.Combine(root, "out", "debug"), CppCompiler: compiler), OwnState, Cancel);
            CMakeWorkspace releaseModel = await service.ConfigureAsync(root, new(release, "Release", ConfigurePreset: "local-release"), OwnState, Cancel);
            Assert.Equal("Debug", debugModel.Configuration.Mode, ignoreCase: true);
            Assert.Equal("Release", releaseModel.Configuration.Mode, ignoreCase: true);
            Assert.True(PathNames.Same(releaseModel.BuildDirectory, release));
            Assert.True(File.Exists(Path.Combine(debugModel.BuildDirectory, "CMakeCache.txt")));
            Assert.Empty(((INativeWorkspace)releaseModel).InstalledPackages);
            Assert.Contains("local_math", releaseModel.DependenciesOf("dependency_demo"));
            CMakeTarget library = releaseModel.Targets.Single(target => target.Name == "local_math");
            CMakeTarget app = releaseModel.Targets.Single(target => target.Name == "dependency_demo");
            Assert.Equal("SHARED_LIBRARY", library.Kind);
            Assert.Contains(app.Sources, source => source.Generated && Path.GetFileName(source.Path) == "generated.cpp");
            Assert.Contains(releaseModel.Inputs, path => Path.GetFileName(path) == "LocalSettingsConfig.cmake");
            Assert.NotNull(releaseModel.CompilationDatabases);
            Assert.Contains("LOCAL_SETTINGS_VALUE=12", File.ReadAllText(releaseModel.CompilationDatabases.Authoritative), StringComparison.Ordinal);
            ChildResult built = await ChildProcesses.RunAsync(CMakeService.Build(releaseModel, CMakeBuildKind.Build, [app.Name]),
                limit: AgentLimit, cancel: Cancel);
            Assert.True(built.Succeeded, built.Output + built.Error);
            Assert.True(File.Exists(library.Output));
            NativeLaunchPlan launch = CMakeService.Launch(releaseModel, app.Name);
            Assert.Contains(Path.GetDirectoryName(library.Output!), launch.RuntimeLibraryPaths, PathNames.Comparer);
            ProcessStartInfo start = ChildProcesses.Command(launch.Executable, [], launch.WorkingDirectory);
            foreach ((string name, string value) in launch.Environment)
            {
                start.Environment[name] = value;
            }
            ChildResult run = await ChildProcesses.RunAsync(start, limit: AgentLimit, cancel: Cancel);
            Assert.True(run.Succeeded, run.Output + run.Error);
            Assert.Contains("Local dependencies: 42", run.Output, StringComparison.Ordinal);
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
        }
    }

    [Fact]
    public async Task A_verified_build_preset_uses_its_real_target_list()
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clang++.exe")),
            "Requires Windows x64 and the LLVM-MinGW 23.1.6 reference profile.");
        CMakeService service = new();
        CMakeInstallation? tools = null;
        try
        {
            tools = await service.DiscoverAsync(OwnState, Cancel);
        }
        catch (CMakeException unavailable)
        {
            Assert.Skip(unavailable.Message);
        }
        Assert.NotNull(tools);
        string root = PathNames.Canonical(TestFolders.Create("cmake-build-preset-"));
        DeleteAtEnd(root);
        string bin = Path.Combine(root, "binary", "local");
        File.WriteAllText(Path.Combine(root, "CMakeLists.txt"), """
            cmake_minimum_required(VERSION 3.28)
            project(BuildPreset LANGUAGES CXX)
            set(CMAKE_CXX_STANDARD 23)
            add_executable(one main.cpp)
            add_executable(two main.cpp)

            # Pitstop target membership
            """);
        File.WriteAllText(Path.Combine(root, "main.cpp"), "int main() { return 0; }");
        string includes = Path.Combine(root, "presets");
        Directory.CreateDirectory(includes);
        string sharedPresets = Path.Combine(includes, "shared.json");
        File.WriteAllText(Path.Combine(root, "CMakePresets.json"), """
            { "version": 6, "include": ["presets/shared.json"] }
            """);
        File.WriteAllText(sharedPresets, JsonSerializer.Serialize(new
        {
            version = 6,
            configurePresets = new[]
            {
                new { name = "base", hidden = true, generator = "Ninja", binaryDir = "$env{PITSTOP_FIXTURE_OUTPUT}/${presetName}",
                    environment = new { PITSTOP_FIXTURE_OUTPUT = "${fileDir}/binary" },
                    cacheVariables = new { CMAKE_CXX_COMPILER = Path.Combine(llvm!, "bin", "clang++.exe"), CMAKE_MAKE_PROGRAM = tools.Ninja.Path } },
            },
            buildPresets = new[] { new { name = "default-jobs", hidden = true, targets = new[] { "one" }, jobs = 1 } },
        }));
        File.WriteAllText(Path.Combine(root, "CMakeUserPresets.json"), """
            { "version": 6,
              "configurePresets": [ { "name": "local", "inherits": "base" } ],
              "buildPresets": [
                { "name": "for-local", "hidden": true, "inherits": "default-jobs", "configurePreset": "local" },
                { "name": "one-only", "inherits": "for-local" }
              ] }
            """);
        using IDisposable ask = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        try
        {
            Assert.Contains(await service.ListPresetsAsync(root, tools, build: true, Cancel), preset => preset.Name == "one-only");
            Assert.True(CMakePresetBindings.Matches(root, "local", "one-only", bin));
            Assert.False(CMakePresetBindings.Matches(root, "local", "one-only", Path.Combine(root, "other")));
            CMakeWorkspace evaluated = await service.ConfigureAsync(root, new(bin, ConfigurePreset: "local", BuildPreset: "one-only"), OwnState, Cancel);
            Assert.Contains(sharedPresets, evaluated.Inputs, PathNames.Comparer);
            ChildResult built = await ChildProcesses.RunAsync(CMakeService.Build(evaluated, CMakeBuildKind.Build, []), limit: AgentLimit, cancel: Cancel);
            Assert.True(built.Succeeded, built.Output + built.Error);
            Assert.True(File.Exists(Path.Combine(bin, "one.exe")));
            Assert.False(File.Exists(Path.Combine(bin, "two.exe")));
            ChildResult rebuilt = await ChildProcesses.RunAsync(CMakeService.Build(evaluated, CMakeBuildKind.Rebuild, ["two"]), limit: AgentLimit, cancel: Cancel);
            Assert.True(rebuilt.Succeeded, rebuilt.Output + rebuilt.Error);
            Assert.True(File.Exists(Path.Combine(bin, "two.exe")));
            ChildResult clean = await ChildProcesses.RunAsync(CMakeService.Build(evaluated, CMakeBuildKind.Clean, []), limit: AgentLimit, cancel: Cancel);
            Assert.True(clean.Succeeded, clean.Output + clean.Error);
            Assert.False(File.Exists(Path.Combine(bin, "two.exe")));
            Assert.True(File.Exists(Path.Combine(bin, "CMakeCache.txt")));

            string extra = Path.Combine(root, "extra.cpp");
            File.WriteAllText(extra, "int extra() { return 42; }");
            CMakeMembershipEdit edit = CMakeProjectEdits.AddExistingSource(evaluated, evaluated.Targets.Single(target => target.Name == "one"), extra);
            File.WriteAllText(edit.Script, edit.ApplyTo(File.ReadAllText(edit.Script)));
            CMakeWorkspace refreshed = await service.ConfigureAsync(root, evaluated.Profile, OwnState, Cancel);
            Assert.Contains(extra, refreshed.Targets.Single(target => target.Name == "one").SourceFiles, PathNames.Comparer);
            ChildResult withSource = await ChildProcesses.RunAsync(CMakeService.Build(refreshed, CMakeBuildKind.Build, []), limit: AgentLimit, cancel: Cancel);
            Assert.True(withSource.Succeeded, withSource.Output + withSource.Error);
            Assert.True(File.Exists(Path.Combine(bin, "one.exe")));

            CMakeProjectChange newLibrary = CMakeProjectEdits.AddTarget(refreshed, "helper", "STATIC", "helper.cpp");
            CreateAndApply(newLibrary);
            CMakeWorkspace withLibrary = await service.ConfigureAsync(root, refreshed.Profile, OwnState, Cancel);
            CMakeTarget consumer = withLibrary.Targets.Single(target => target.Name == "one");
            CMakeTarget helper = withLibrary.Targets.Single(target => target.Name == "helper");
            CMakeProjectChange dependency = CMakeProjectEdits.AddDependency(withLibrary, consumer, helper, "PRIVATE");
            Assert.Throws<IOException>(() => dependency.ApplyTo(dependency.Original + "\n# edited while the preview was open"));
            CreateAndApply(dependency);
            CMakeProjectChange header = CMakeProjectEdits.AddSource(withLibrary, consumer, "details.hpp", CMakeSourceKind.Header, "#pragma once\n");
            CreateAndApply(header);
            CMakeWorkspace revised = await service.ConfigureAsync(root, refreshed.Profile, OwnState, Cancel);
            Assert.Contains("helper", revised.DependenciesOf("one"));
            Assert.Contains(header.NewFile!, revised.Targets.Single(target => target.Name == "one").HeaderFiles, PathNames.Comparer);
            Assert.True((await ChildProcesses.RunAsync(CMakeService.Build(revised, CMakeBuildKind.Build, []), limit: AgentLimit, cancel: Cancel)).Succeeded);

            CMakeTarget moduleTarget = revised.Targets.Single(target => target.Name == "helper");
            CreateAndApply(CMakeProjectEdits.AddSource(revised, moduleTarget, "math.cppm", CMakeSourceKind.ModuleInterface,
                "export module demo.math;\nexport int answer();\n"));
            CreateAndApply(CMakeProjectEdits.AddSource(revised, moduleTarget, "detail.cppm", CMakeSourceKind.InternalPartition,
                "module demo.math:detail;\nint value() { return 42; }\n"));
            CreateAndApply(CMakeProjectEdits.AddSource(revised, moduleTarget, "api.cppm", CMakeSourceKind.InterfacePartition,
                "export module demo.math:api;\nexport int constant() { return 42; }\n"));
            CreateAndApply(CMakeProjectEdits.AddSource(revised, moduleTarget, "implementation.cpp", CMakeSourceKind.Implementation,
                "module demo.math;\nimport :detail;\nint answer() { return value(); }\n"));
            string interfaceFile = Path.Combine(root, "math.cppm");
            File.WriteAllText(interfaceFile, File.ReadAllText(interfaceFile).Replace("export int answer", "export import :api;\nexport int answer", StringComparison.Ordinal));
            CMakeWorkspace withModule = await service.ConfigureAsync(root, revised.Profile, OwnState, Cancel);
            ChildResult moduleBuild = await ChildProcesses.RunAsync(CMakeService.Build(withModule, CMakeBuildKind.Build, ["helper"]), limit: AgentLimit, cancel: Cancel);
            Assert.True(moduleBuild.Succeeded, moduleBuild.Output + moduleBuild.Error);
            CreateAndApply(CMakeProjectEdits.RemoveManagedDependency(withModule, withModule.Targets.Single(target => target.Name == "one"),
                withModule.Targets.Single(target => target.Name == "helper")));
            CMakeWorkspace removedLink = await service.ConfigureAsync(root, withModule.Profile, OwnState, Cancel);
            Assert.DoesNotContain("helper", removedLink.DependenciesOf("one"));

            File.WriteAllText(sharedPresets, File.ReadAllText(sharedPresets).Replace("/binary", "/moved", StringComparison.Ordinal));
            Assert.Throws<CMakeException>(() => CMakeService.Build(revised, CMakeBuildKind.Build, []));
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
        }

        static void CreateAndApply(CMakeProjectChange edit)
        {
            edit.CheckNewFile();
            if (edit.NewFile is { } file)
            {
                File.WriteAllText(file, edit.Content);
            }
            File.WriteAllText(edit.Script, edit.ApplyTo(File.ReadAllText(edit.Script)));
        }
    }

    [Fact]
    public async Task Generated_templates_build_outside_the_ide()
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clang-scan-deps.exe")),
            "Requires Windows x64 and the LLVM-MinGW 23.1.6 reference profile.");
        string sdk = Path.Combine(llvm!, "bin");
        CMakeService service = new();
        CMakeInstallation? installation = null;
        try
        {
            installation = await service.DiscoverAsync(OwnState, Cancel);
        }
        catch (CMakeException unavailable)
        {
            Assert.Skip(unavailable.Message);
        }
        Assert.NotNull(installation);
        string catalog = Path.Combine(Debuggees.Root, "templates");
        using FileStream input = File.OpenRead(Path.Combine(catalog, "catalogs", "language-standards.json"));
        TemplateEnvironment environment = new(LanguageStandards.Read(input),
            ImmutableHashSet.Create("c17", "c++17", "c++23", "c++26"), ImmutableHashSet.Create("cpp.modules"), ImmutableHashSet.Create("llvm-mingw"));
        TemplateCatalog templates = TemplateCatalog.Discover([Path.Combine(catalog, "cmake")], Cancel);
        Assert.Empty(templates.Problems);
        Assert.Equal(7, templates.Templates.Length);
        string parent = PathNames.Canonical(TestFolders.Create("cmake-templates-"));
        DeleteAtEnd(parent);
        using IDisposable ask = WorkspaceTrust.Ask(parent);
        WorkspaceTrust.Trust(parent);
        try
        {
            foreach (ProjectTemplate template in templates.Templates)
            {
                string name = template.Manifest.Id.Split('.')[^1];
                string[] standards = template.Manifest.Language == "cpp" && name != "cpp-modules" ? ["c++17", "c++23"]
                    : name == "cpp-modules" ? ["c++23", "c++26"] : template.Manifest.Language == "c" ? ["c17"] : [""];
                foreach (string standard in standards)
                {
                    Dictionary<string, string> values = new() { ["projectName"] = "Generated sample" };
                    if (standard.Length > 0)
                    {
                        values["standard"] = standard;
                    }
                    string root = Path.Combine(parent, $"{name}-{standard.Replace("+", "x", StringComparison.Ordinal)}");
                    GenerationPlan plan = await TemplateGeneration.PlanAsync(template, root, environment, values, Cancel);
                    await plan.WriteAsync(Cancel);
                    string build = Path.Combine(root, "out", "debug");
                    ProcessStartInfo configure = ChildProcesses.Command(installation.CMake.Path,
                        ["--preset", "debug", $"-DCMAKE_MAKE_PROGRAM={installation.Ninja.Path}"], root);
                    configure.Environment["CC"] = Path.Combine(sdk, "clang.exe");
                    configure.Environment["CXX"] = Path.Combine(sdk, "clang++.exe");
                    ChildResult evaluated = await ChildProcesses.RunAsync(configure, limit: AgentLimit, cancel: Cancel);
                    Assert.True(evaluated.Succeeded, evaluated.Output + evaluated.Error);
                    ChildResult built = await ChildProcesses.RunAsync(ChildProcesses.Command(installation.CMake.Path, ["--build", "--preset", "debug"], root),
                        limit: AgentLimit, cancel: Cancel);
                    Assert.True(built.Succeeded, built.Output + built.Error);
                    if (File.Exists(Path.Combine(build, "app.exe")))
                    {
                        ProcessStartInfo start = ChildProcesses.Command(Path.Combine(build, "app.exe"), [], root);
                        start.Environment["PATH"] = Programs.FirstOnPath(start.Environment["PATH"] ?? "", sdk);
                        ChildResult run = await ChildProcesses.RunAsync(start, limit: AgentLimit, cancel: Cancel);
                        Assert.True(run.Succeeded, run.Output + run.Error);
                    }
                }
            }
        }
        finally
        {
            WorkspaceTrust.TakeBack(parent);
        }
    }

    [AvaloniaFact]
    public void Configures_builds_runs_and_inspects_a_real_cmake_workspace()
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clang-scan-deps.exe"))
            || !File.Exists(Path.Combine(llvm, "bin", "lldb-dap.exe")),
            "Requires Windows x64 and PITSTOP_TEST_LLVM_MINGW pointing to LLVM-MinGW 23.1.6.");
        string sdk = Path.Combine(llvm!, "bin");
        string root = PathNames.Canonical(TestFolders.Create("cmake-source-"));
        string build = PathNames.Canonical(TestFolders.Create("cmake-external-build-"));
        DeleteAtEnd(root);
        DeleteAtEnd(build);
        string fixture = Path.Combine(Debuggees.Root, "examples", "cmake-modules");
        foreach (string file in Directory.EnumerateFiles(fixture, "*", SearchOption.AllDirectories)
            .Where(file => !PathNames.Within(file, Path.Combine(fixture, "out"))))
        {
            string destination = Path.Combine(root, Path.GetRelativePath(fixture, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        File.WriteAllText(Path.Combine(root, "xmake.lua"), "raise(\"This provider should not run before selection\")\n");
        CMakeInstallation? installed = null;
        try
        {
            installed = Ui.Await(new CMakeService().DiscoverAsync(OwnState, Cancel), "discover CMake and Ninja", AgentLimit);
        }
        catch (CMakeException unavailable)
        {
            Assert.Skip(unavailable.Message);
        }
        Assert.NotNull(installed);
        using IDisposable ask = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        MainWindow window = AgentsWindow(root, languageServer: false);
        McpClient client = Await(Waiting.Apart(() => Start(["--mcp-attach", ProcessId])), "attach the CMake MCP client");
        string? analysisDirectory = null;
        bool screenshots = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PITSTOP_TEST_MODULE_SEMANTIC_SHOTS"));
        try
        {
            Assert.Null(window.Session.NativeWorkspace);
            Assert.False(File.Exists(Path.Combine(build, "CMakeCache.txt")));
            Assert.Null(window.Session.Xmake?.Snapshot);
            ModuleSemanticIntegrationTests.Capture(window, "cmake-open");
            Assert.True(window.Perform(AppActions.SelectNativeProvider));
            Window providerChoice = Assert.Single(window.OwnedWindows, item => item.Title == "Native Project System");
            ModuleSemanticIntegrationTests.Capture(providerChoice, "cmake-provider-choice");
            Ui.Click(Assert.Single(providerChoice.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "CMake")));
            JsonElement before = Unasked(window, client, McpTools.NativeProject);
            Assert.Equal(CMakeWorkspace.Id, before.GetProperty("provider").GetString());
            Assert.Equal("configuration required", before.GetProperty("status").GetString());
            if (screenshots)
            {
                Assert.Null(window.OpenFile(Path.Combine(root, "CMakeLists.txt")));
                ModuleSemanticIntegrationTests.Capture(window, "cmake-editor");
                AppSettings saved = window.Settings;
                window.ApplySettings(saved with { NativeTools = saved.NativeTools with { CMake = installed.CMake.Path, Ninja = installed.Ninja.Path,
                    Compiler = Path.Combine(sdk, "clang++.exe"), Clang = Path.Combine(sdk, "clang.exe") } });
                SettingsDialog toolchains = window.ShowSettings();
                toolchains.Page = SettingsDialog.NativeToolchainsPage;
                Ui.Settle();
                Ui.Click(Assert.Single(toolchains.GetVisualDescendants().OfType<Control>(), item => item.Name == "NativeToolchainAdvanced"));
                ModuleSemanticIntegrationTests.Capture(toolchains, "cmake-toolchains");
                toolchains.Close();
                window.ApplySettings(saved);
            }

            Assert.True(window.Perform(AppActions.ConfigureCMake));
            Window dialog = Assert.Single(window.OwnedWindows, item => item.Title == "Configure CMake Project");
            Field("CMakeBuildDirectory").Text = build;
            Field("CMakeCCompiler").Text = Path.Combine(sdk, "clang.exe");
            Field("CMakeCppCompiler").Text = Path.Combine(sdk, "clang++.exe");
            Ui.Click(Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Load Presets")));
            ComboBox presets = Assert.Single(dialog.GetVisualDescendants().OfType<ComboBox>(), box => box.Name == "CMakeConfigurePresets");
            Ui.WaitFor(() => presets.Items.OfType<CMakePreset>().Any(preset => preset.Name == "debug-26"), "CMake's effective configure presets", AgentLimit);
            Assert.DoesNotContain(presets.Items.OfType<CMakePreset>(), preset => preset.Name == "ninja-base");
            presets.IsDropDownOpen = true;
            ModuleSemanticIntegrationTests.Capture(dialog, "cmake-presets");
            presets.IsDropDownOpen = false;
            ModuleSemanticIntegrationTests.Capture(dialog, "cmake-configure");
            if (screenshots)
            {
                TextBox mode = Field("CMakeBuildType");
                mode.Text = "Release";
                ModuleSemanticIntegrationTests.Capture(dialog, "cmake-release-selection");
                mode.Text = "Debug";
            }
            Ui.Click(Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Configure")));

            Ui.WaitFor(() => window.Session.NativeWorkspace is not null || window.Session.NativeProjectProblem is not null,
                "evaluated CMake targets", AgentLimit);
            Assert.Null(window.Session.NativeProjectProblem);
            CMakeWorkspace configured = Assert.IsType<CMakeWorkspace>(window.Session.NativeWorkspace);
            Assert.Equal("Ninja", configured.Generator);
            Assert.Equal(build, configured.BuildDirectory);
            Assert.Equal(["arithmetic"], configured.DependenciesOf("cmake_demo"));
            Assert.Contains("23", configured.Targets.Single(target => target.Name == "arithmetic").LanguageStandards);
            Assert.Contains("awaiting module maps", configured.CompilationDatabaseProblem, StringComparison.Ordinal);
            Assert.NotNull(configured.CompilationDatabases);
            string generation = Path.GetDirectoryName(configured.CompilationDatabases.Semantic)!;
            analysisDirectory = Path.GetDirectoryName(generation)!;
            string authoritative = File.ReadAllText(configured.CompilationDatabases.Authoritative);
            Assert.Contains(".modmap", authoritative, StringComparison.Ordinal);
            Assert.NotEqual(configured.CompilationDatabases.Authoritative, configured.CompilationDatabases.Semantic);

            ModuleSemanticIntegrationTests.Capture(window, "cmake-targets");
            if (screenshots)
            {
                Assert.True(window.Perform(AppActions.CMakeProjectChanges));
                Window editing = Assert.Single(window.OwnedWindows, item => item.Title == "CMake Project Changes");
                Assert.Single(editing.GetVisualDescendants().OfType<ComboBox>(), box => box.Name == "CMakeEditOperation").SelectedItem = "Add Header";
                Assert.Single(editing.GetVisualDescendants().OfType<ComboBox>(), box => box.Name == "CMakeEditTarget").SelectedItem = "arithmetic";
                Assert.Single(editing.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "CMakeEditFile").Text = "support.hpp";
                Ui.ClickButton(editing, "Preview Changes");
                Assert.False(File.Exists(Path.Combine(root, "lib", "support.hpp")));
                ModuleSemanticIntegrationTests.Capture(editing, "cmake-edit-preview");
                Ui.ClickButton(editing, "Apply and Configure");
                Ui.WaitFor(() => window.Session.NativeWorkspace is CMakeWorkspace changed && !ReferenceEquals(changed, configured),
                    "the reviewed membership in the refreshed CMake model", AgentLimit);
                Assert.Contains(Path.Combine(root, "lib", "support.hpp"), window.Session.NativeWorkspace!.Targets.Single(target => target.Name == "arithmetic").HeaderFiles,
                    PathNames.Comparer);
                configured = Assert.IsType<CMakeWorkspace>(window.Session.NativeWorkspace);
                generation = Path.GetDirectoryName(configured.CompilationDatabases!.Semantic)!;
                authoritative = File.ReadAllText(configured.CompilationDatabases.Authoritative);
            }
            BuildOutcome built = Ui.Await(window.BuildAsync(), "build the actual CMake project", AgentLimit);
            Assert.True(built.Succeeded, built.Message + "\n" + string.Join('\n', built.Output));
            CMakeWorkspace current = Assert.IsType<CMakeWorkspace>(window.Session.NativeWorkspace);
            Assert.Null(current.CompilationDatabaseProblem);
            Assert.Equal(authoritative, File.ReadAllText(current.CompilationDatabases!.Authoritative));
            Assert.Contains("-fmodule-file=", File.ReadAllText(current.CompilationDatabases.Semantic), StringComparison.Ordinal);
            Assert.True(window.Session.Configurations.Select(window.Configurations.Single(item => item.CMakeTarget == "cmake_demo").Name));
            Assert.Null(Ui.Await(window.RunAsync(), "launch the evaluated CMake artifact", AgentLimit));
            Assert.Equal(0, Ui.Await(window.RunEnd, "the CMake executable's exit code", AgentLimit));
            ModuleSemanticIntegrationTests.Capture(window, "cmake-run");

            string shared = Path.Combine(root, "shared.cpp");
            Assert.Null(window.OpenFile(shared));
            Ui.WaitFor(() => window.Session.Cpp?.AnalysisContextsFor(shared).Count() == 2,
                "clangd and both evaluated shared-source contexts", AgentLimit);
            Assert.True(File.Exists(Path.Combine(generation, "selected", "compile_commands.json")));
            string[] targets = [.. window.Session.Cpp!.AnalysisContextsFor(shared).Select(context => context.Target!).Order(StringComparer.Ordinal)];
            Assert.Equal(["cmake_alternate", "cmake_demo"], targets);
            Assert.True(window.Perform(AppActions.CppAnalysisContext));
            Window selector = Assert.Single(window.OwnedWindows, item => item.Title == "C++ Analysis Context");
            ModuleSemanticIntegrationTests.Capture(selector, "cmake-analysis-context");
            ListBox contexts = Assert.Single(selector.GetVisualDescendants().OfType<ListBox>());
            if (contexts.SelectedIndex != 1)
            {
                contexts.SelectedIndex = 1;
                Ui.ClickButton(selector, "Use Context");
                OpenDocument selected = window.EditorArea.Active!;
                Ui.WaitFor(() => window.Session.Cpp?.Label(selected) is { } label && label.StartsWith("clangd", StringComparison.Ordinal)
                    && label.Contains("cmake_demo", StringComparison.Ordinal), "the editor's selected CMake analysis context", AgentLimit);
            }
            else
            {
                selector.Close();
            }

            JsonElement evaluated = Unasked(window, client, McpTools.NativeProject, new() { ["target"] = "cmake_demo" });
            Assert.Equal(CMakeWorkspace.Id, evaluated.GetProperty("provider").GetString());
            JsonElement target = Assert.Single(evaluated.GetProperty("targets").EnumerateArray());
            Assert.Equal("cmake_demo", target.GetProperty("name").GetString());
            Assert.Equal("arithmetic", target.GetProperty("dependencies")[0].GetString());
            Ui.WaitFor(() => window.Session.Modules?.Snapshot?.Named("demo.arithmetic").Any() == true &&
                window.Session.Modules.Snapshot.Named("demo.arithmetic:detail").Any(),
                "compiler-backed CMake module graph", AgentLimit);
            ModuleProvider provider = Assert.Single(window.Session.Modules!.Snapshot!.Named("demo.arithmetic"));
            Assert.Equal("arithmetic", provider.Unit.Context.Target);
            ModuleProvider internalPartition = Assert.Single(window.Session.Modules.Snapshot.Named("demo.arithmetic:detail"));
            Assert.Equal("arithmetic", internalPartition.Unit.Context.Target);
            JsonElement modules = Unasked(window, client, McpTools.ModuleWorkspace, new() { ["name"] = "demo.arithmetic" });
            Assert.NotEmpty(modules.GetProperty("modules").EnumerateArray());
            Ui.WaitFor(() => window.Session.Modules?.Semantics is { } available && ReferenceEquals(available.Dependencies, window.Session.Modules.Snapshot),
                "Clang module API from the CMake-built artifacts", TimeSpan.FromSeconds(45));
            ModuleSemantics semantic = window.Session.Modules!.Semantics!;
            Assert.True(semantic.Api(provider).Any(entry => entry.Symbol.Name == "answer"), semantic.For(provider.Unit)?.Problem);
            Assert.DoesNotContain(semantic.Api(provider), entry => entry.Symbol.Name == "minimum_build_score");
            JsonElement api = Unasked(window, client, McpTools.ModuleSemantics, new() { ["name"] = "demo.arithmetic" });
            Assert.Contains(api.GetProperty("symbols").EnumerateArray(), symbol => symbol.GetProperty("qualifiedName").GetString() == "answer");
            JsonElement rename = Unasked(window, client, McpTools.ModuleRenamePlan,
                new() { ["name"] = "demo.arithmetic", ["newName"] = "demo.renamed", ["target"] = "arithmetic" });
            Assert.True(rename.TryGetProperty("files", out JsonElement renameFiles), rename.ToString());
            Assert.Contains(renameFiles.EnumerateArray(), file => file.GetProperty("path").GetString() == "main.cpp");
            Assert.Contains(rename.GetProperty("targets").EnumerateArray(), target => target.GetString() == "cmake_alternate");
            Assert.Null(window.OpenFile(provider.Unit.Source));
            window.ShowModules(provider.Unit.Source);
            ModuleSemanticIntegrationTests.Capture(window, "cmake-module-explorer");
            Assert.True(window.Perform(AppActions.InspectModuleApi));
            Window moduleApi = Assert.Single(window.OwnedWindows, item => item.Title?.StartsWith("Module API", StringComparison.Ordinal) == true);
            Assert.Single(moduleApi.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "ModuleApiSymbols").SelectedIndex = 0;
            ModuleSemanticIntegrationTests.Capture(moduleApi, "cmake-module-api");
            moduleApi.Close();
            Stopwatch toolClock = Stopwatch.StartNew();
            JsonElement performance = Unasked(window, client, McpTools.CppPerformance,
                new() { ["file"] = "shared.cpp", ["target"] = "cmake_demo", ["analyze"] = true });
            double performanceSeconds = toolClock.Elapsed.TotalSeconds;
            Assert.True(performance.TryGetProperty("findings", out JsonElement findings) && findings.GetArrayLength() > 0, performance.ToString());
            toolClock.Restart();
            JsonElement inspections = Unasked(window, client, "cpp_inspections", new()
            {
                ["file"] = "shared.cpp", ["target"] = "cmake_demo", ["analyze"] = true,
                ["rule"] = "modernize-use-nullptr", ["includeFixes"] = true,
            });
            double tidySeconds = toolClock.Elapsed.TotalSeconds;
            Assert.True(inspections.TryGetProperty("findings", out JsonElement reported) && reported.GetArrayLength() == 1, inspections.ToString());
            Assert.True(reported[0].GetProperty("hasFix").GetBoolean());
            if (Environment.GetEnvironmentVariable("PITSTOP_TEST_CMAKE_TIMINGS") is { Length: > 0 } timingFolder)
            {
                Directory.CreateDirectory(timingFolder);
                File.WriteAllText(Path.Combine(timingFolder, "cmake-analysis-tools.json"), JsonSerializer.Serialize(new { performanceSeconds, tidySeconds }));
            }
            Assert.Null(window.OpenFile(shared));
            Assert.True(window.Perform(AppActions.AnalyzeCppCode));
            ListBox analysis = Assert.Single(window.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "CodeAnalysisFindings");
            analysis.SelectedIndex = Math.Max(analysis.ItemCount - 1, 0);
            ModuleSemanticIntegrationTests.Capture(window, "cmake-code-analysis");
            if (screenshots)
            {
                Assert.True(window.Perform(AppActions.PerformanceExplorer));
                ModuleSemanticIntegrationTests.Capture(window, "cmake-performance");
                OpenDocument document = window.EditorArea.Active!;
                int offset = document.Text.Snapshot.ToString().IndexOf("return 0", StringComparison.Ordinal) + "return ".Length;
                window.EditorArea.CodeEditor.GoTo(document.Text.Snapshot.GetPosition(offset));
                Point marked = window.EditorArea.CodeEditor.TranslatePoint(window.EditorArea.CodeEditor.PointOf(offset)
                    + new Point(2, window.EditorArea.CodeEditor.LineHeight / 2), window)!.Value;
                window.MouseMove(marked);
                Ui.WaitFor(() => window.Assist.HoverText?.Contains("dedicated null pointer constant", StringComparison.Ordinal) == true,
                    "the actual clang-tidy explanation on hover", AgentLimit);
                ModuleSemanticIntegrationTests.Capture(window, "cmake-inspection");
                window.MouseMove(new Point(900, 230));
                Assert.True(window.Perform(AppActions.QuickFix));
                Ui.WaitFor(() => window.Assist.Offered.Any(item => item.Contains("nullptr", StringComparison.Ordinal)), "CMake clang-tidy context actions", AgentLimit);
                ModuleSemanticIntegrationTests.Capture(window, "cmake-context-actions");
                Ui.Press(window, "ESCAPE");
            }

            string main = Path.Combine(root, "main.cpp");
            window.Session.Debug.Breakpoints.Set(main, 8);
            Ui.Launched(window, window.DebugAsync(), "launch the CMake artifact with LLDB", AgentLimit);
            Ui.WaitFor(() => window.Session.Debug.Session is { State: DebugState.Paused }, "the CMake source breakpoint", AgentLimit);
            Assert.Equal(main, window.EditorArea.Active?.Path, PathNames.Comparer);
            JsonElement debug = Unasked(window, client, McpTools.NativeDebugInspect);
            Assert.Equal("cmake_demo", debug.GetProperty("target").GetString());
            ModuleSemanticIntegrationTests.Capture(window, "cmake-debug");
            Assert.True(window.Perform(AppActions.Resume));
            Ui.WaitFor(() => window.Session.Debug.Session is { State: DebugState.Ended }, "exit the CMake debuggee", AgentLimit);
            Assert.Equal(0, window.Session.Debug.Session!.ExitCode);

            File.AppendAllText(main, "\n#error deliberate_cmake_build_failure\n");
            BuildOutcome failed = Ui.Await(window.BuildAsync(), "CMake failure diagnostics", AgentLimit);
            Assert.False(failed.Succeeded);
            Assert.Contains(failed.Problems, problem => problem.Path == main && problem.Message.Contains("deliberate_cmake_build_failure", StringComparison.Ordinal));
            ModuleSemanticIntegrationTests.Capture(window, "cmake-build-diagnostics");

            if (screenshots)
            {
                string script = Path.Combine(root, "CMakeLists.txt");
                string valid = File.ReadAllText(script);
                Assert.Null(window.OpenFile(script));
                ChangeScript(valid + "\nmessage(FATAL_ERROR \"Deliberate example configuration failure\")\n");
                CaptureConfigurationProblem("cmake-configure-failure", build, "Deliberate example configuration failure");
                ChangeScript(valid.Replace("STANDARD 23", "STANDARD 17", StringComparison.Ordinal));
                CaptureConfigurationProblem("cmake-module-unsupported", Path.Combine(build, "unsupported"), "cxx_std_20");
                ChangeScript(valid);
                AppSettings saved = window.Settings;
                window.ApplySettings(saved with { NativeTools = saved.NativeTools with { CMake = Path.Combine(root, "missing-cmake.exe") } });
                CaptureConfigurationProblem("cmake-missing-cmake", build, "cmake was not found");
                window.ApplySettings(saved with { NativeTools = saved.NativeTools with { Ninja = Path.Combine(root, "missing-ninja.exe") } });
                CaptureConfigurationProblem("cmake-missing-ninja", build, "ninja was not found");
                window.ApplySettings(saved);

                void ChangeScript(string contents)
                {
                    File.WriteAllText(script, contents);
                    Ui.WaitFor(() => window.Session.NativeProjectProblem == "CMake inputs changed. Configure the project again.",
                        "the CMake script watcher to invalidate the previous evaluation", AgentLimit);
                }
            }

            TextBox Field(string name) => Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(), box => box.Name == name);

            void CaptureConfigurationProblem(string screenshot, string directory, string expected)
            {
                window.BottomPanel.Build.Clear();
                Assert.True(window.Perform(AppActions.ConfigureCMake));
                Window error = Assert.Single(window.OwnedWindows, candidate => candidate.Title == "Configure CMake Project");
                Assert.Single(error.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "CMakeBuildDirectory").Text = directory;
                Ui.ClickButton(error, "Configure");
                Ui.WaitFor(() => window.Session.NativeProjectProblem is not null, "the actual CMake configuration refusal", AgentLimit);
                Assert.Contains(expected, window.Session.NativeProjectProblem!, StringComparison.OrdinalIgnoreCase);
                ModuleSemanticIntegrationTests.Capture(window, screenshot);
            }
        }
        finally
        {
            Gone(client);
            window.Close();
            WorkspaceTrust.TakeBack(root);
        }
        Ui.AwaitPumped(window.Ended ?? Task.CompletedTask, "the CMake workspace shutdown", MainWindow.EndLimit + TimeSpan.FromSeconds(5));
        Assert.NotNull(analysisDirectory);
        Assert.False(Directory.Exists(analysisDirectory));
        Assert.True(File.Exists(Path.Combine(build, "compile_commands.json")));
    }
}
