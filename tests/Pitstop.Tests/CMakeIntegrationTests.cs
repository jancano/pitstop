using System.Text.Json;
using System.Collections.Immutable;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ModelContextProtocol.Client;
using Pitstop.App;
using Pitstop.App.Debugging;
using Pitstop.App.Mcp;
using Pitstop.App.Run;
using Pitstop.CMake;
using Pitstop.Core;
using Pitstop.Modules;
using Pitstop.ProjectSystem;
using Pitstop.Tests.Debugging.Helpers;
using Pitstop.Templates;
using Xunit;

namespace Pitstop.Tests;

public sealed class CMakeIntegrationTests : McpRig
{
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
        string bin = Path.Combine(root, "binary");
        File.WriteAllText(Path.Combine(root, "CMakeLists.txt"), """
            cmake_minimum_required(VERSION 3.28)
            project(BuildPreset LANGUAGES CXX)
            add_executable(one main.cpp)
            add_executable(two main.cpp)

            # Pitstop target membership
            """);
        File.WriteAllText(Path.Combine(root, "main.cpp"), "int main() { return 0; }");
        File.WriteAllText(Path.Combine(root, "CMakePresets.json"), JsonSerializer.Serialize(new
        {
            version = 6,
            configurePresets = new[]
            {
                new { name = "local", generator = "Ninja", binaryDir = "${sourceDir}/binary",
                    cacheVariables = new { CMAKE_CXX_COMPILER = Path.Combine(llvm!, "bin", "clang++.exe"), CMAKE_MAKE_PROGRAM = tools.Ninja.Path } },
            },
            buildPresets = new[] { new { name = "one-only", configurePreset = "local", targets = new[] { "one" }, jobs = 1 } },
        }));
        using IDisposable ask = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        try
        {
            Assert.Contains(await service.ListPresetsAsync(root, tools, build: true, Cancel), preset => preset.Name == "one-only");
            CMakeWorkspace evaluated = await service.ConfigureAsync(root, new(bin, ConfigurePreset: "local", BuildPreset: "one-only"), OwnState, Cancel);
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
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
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
            selector.Close();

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
            Assert.Null(window.OpenFile(provider.Unit.Source));
            Assert.True(window.Perform(AppActions.InspectModuleApi));
            Window moduleApi = Assert.Single(window.OwnedWindows, item => item.Title?.StartsWith("Module API", StringComparison.Ordinal) == true);
            Assert.Single(moduleApi.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "ModuleApiSymbols").SelectedIndex = 0;
            ModuleSemanticIntegrationTests.Capture(moduleApi, "cmake-module-api");
            moduleApi.Close();
            JsonElement performance = Unasked(window, client, McpTools.CppPerformance,
                new() { ["file"] = "shared.cpp", ["target"] = "cmake_demo", ["analyze"] = true });
            Assert.True(performance.TryGetProperty("findings", out JsonElement findings) && findings.GetArrayLength() > 0, performance.ToString());
            JsonElement inspections = Unasked(window, client, "cpp_inspections", new()
            {
                ["file"] = "shared.cpp", ["target"] = "cmake_demo", ["analyze"] = true,
                ["rule"] = "modernize-use-nullptr", ["includeFixes"] = true,
            });
            Assert.True(inspections.TryGetProperty("findings", out JsonElement reported) && reported.GetArrayLength() == 1, inspections.ToString());
            Assert.True(reported[0].GetProperty("hasFix").GetBoolean());
            Assert.Null(window.OpenFile(shared));
            Assert.True(window.Perform(AppActions.AnalyzeCppCode));
            ListBox analysis = Assert.Single(window.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "CodeAnalysisFindings");
            analysis.SelectedIndex = Math.Max(analysis.ItemCount - 1, 0);
            ModuleSemanticIntegrationTests.Capture(window, "cmake-code-analysis");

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

            TextBox Field(string name) => Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(), box => box.Name == name);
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
