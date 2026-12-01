using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ModelContextProtocol.Client;
using Pitstop.App;
using Pitstop.App.Workspace;
using Pitstop.CMake;
using Pitstop.Core;
using Pitstop.Cpp.Refactorings;
using Pitstop.Modules;
using Pitstop.Modules.Performance;
using Pitstop.Text;
using Pitstop.Xmake;

namespace Pitstop.Tests;

public sealed class CppRefactoringIntegrationTests : McpRig
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Refactors_shared_sources_only_under_equivalent_evaluated_commands(bool equivalent)
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clangd.exe")),
            "Set PITSTOP_TEST_LLVM_MINGW to the reference toolchain with clangd.");
        try
        {
            Ui.Await(new CMakeService().DiscoverAsync(OwnState, Cancel), "discover CMake and Ninja", AgentLimit);
        }
        catch (CMakeException unavailable)
        {
            Assert.Skip(unavailable.Message);
        }
        string root = PathNames.Canonical(TestFolders.Create("cpp-shared-refactor-"));
        DeleteAtEnd(root);
        string project = """
            cmake_minimum_required(VERSION 3.28)
            project(SharedRewrite LANGUAGES CXX)
            set(CMAKE_CXX_STANDARD 23)
            add_executable(alpha shared.cpp)
            add_executable(beta shared.cpp)
            """;
        if (!equivalent)
        {
            project += "\ntarget_compile_definitions(beta PRIVATE DIFFERENT_CONTEXT=1)\n";
        }
        TestFolders.Write(root, "CMakeLists.txt", project);
        const string text = "int main() {\n    int code = 17;\n    return code == 17 ? 0 : 1;\n}\n";
        string file = TestFolders.Write(root, "shared.cpp", text);
        using IDisposable asking = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        MainWindow window = AgentsWindow(root, languageServer: false);
        try
        {
            Assert.True(window.Perform(AppActions.ConfigureCMake));
            Window configure = Assert.Single(window.OwnedWindows, child => child.Title == "Configure CMake Project");
            TextBox Field(string name) => Assert.Single(configure.GetVisualDescendants().OfType<TextBox>(), field => field.Name == name);
            Field("CMakeBuildDirectory").Text = Path.Combine(root, "build");
            Field("CMakeCppCompiler").Text = Path.Combine(llvm!, "bin", "clang++.exe");
            Ui.ClickButton(configure, "Configure");
            Assert.Null(window.OpenFile(file));
            OpenDocument document = window.EditorArea.Active!;
            Ui.WaitFor(() => window.Session.Cpp is { } cpp && cpp.AnalysisContextsFor(file).Count() == 2
                && cpp.For(document) is { HasDiagnostics: true, Lsp: not null }, "clangd and both evaluated compile contexts", AgentLimit);
            TextRange where = new(text.IndexOf("17", StringComparison.Ordinal), 2);
            CppRefactoringSession planner = new(window.Session.Cpp!, window.EditorArea, document);
            Stopwatch discovery = Stopwatch.StartNew();
            IReadOnlyList<NativeRefactoringOffer> offers = Ui.Await(planner.OfferAsync(where, null, Cancel), "discover shared-context refactorings", AgentLimit);
            discovery.Stop();
            if (!equivalent)
            {
                Assert.Empty(offers);
                Assert.Equal(text, File.ReadAllText(file));
                Assert.NotNull(planner.UnavailableReason);
                window.EditorArea.CodeEditor.Selections = SelectionSet.Single(new Selection(where.Start, where.End));
                Assert.True(window.Perform(AppActions.RefactorThis));
                Ui.WaitFor(() => window.GetVisualDescendants().OfType<TextBlock>().Any(item => item.Text == planner.UnavailableReason),
                    "the reason for withholding an incompatible target edit", AgentLimit);
                ModuleSemanticIntegrationTests.Capture(window, "cpp-incompatible-context-refactoring");
                return;
            }
            NativeRefactoringOffer offer = Assert.Single(offers, item => item.Operation.Id == "cpp.introduce-constant");
            Stopwatch validation = Stopwatch.StartNew();
            NativeRefactoringPlan plan = Ui.Await(planner.PlanAsync(offer with { Name = "success_check" }, where, Cancel),
                "validate an edit against equivalent contexts", AgentLimit);
            validation.Stop();
            Assert.Equal(["alpha", "beta"], plan.EquivalentTargets);
            Assert.Equal(text, File.ReadAllText(file));
            Stopwatch review = Stopwatch.StartNew();
            window.Assist.Actions.ReviewCppRefactoring!(planner, plan);
            Ui.WaitFor(() => window.OwnedWindows.Any(dialog => dialog is CppRefactoringDialog), "the shared-source preview", AgentLimit);
            Window preview = Assert.Single(window.OwnedWindows, item => item is CppRefactoringDialog);
            review.Stop();
            ModuleSemanticIntegrationTests.Capture(preview, "cmake-equivalent-context-refactoring");
            Ui.ClickButton(preview, "Apply Refactoring");
            Assert.True(window.EditorArea.SaveAll(asked: true));
            Assert.Contains("constexpr int success_check", File.ReadAllText(file), StringComparison.Ordinal);
            foreach (string target in plan.EquivalentTargets)
            {
                Assert.True(window.Session.Configurations.Select(window.Configurations.Single(item => item.CMakeTarget == target).Name));
                Assert.Null(Ui.Await(window.RunAsync(), "run the refactored " + target, AgentLimit));
                Assert.Equal(0, Ui.Await(window.RunEnd, "verify " + target, AgentLimit));
            }
            if (Environment.GetEnvironmentVariable("PITSTOP_TEST_REFACTORING_TIMINGS") is { } output)
            {
                Directory.CreateDirectory(output);
                File.WriteAllText(Path.Combine(output, "equivalent-context.json"), JsonSerializer.Serialize(new
                {
                    discoveryMilliseconds = discovery.Elapsed.TotalMilliseconds,
                    validationMilliseconds = validation.Elapsed.TotalMilliseconds,
                    firstPreviewMilliseconds = review.Elapsed.TotalMilliseconds,
                }));
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(root);
        }
    }

    [AvaloniaFact]
    public void Moves_a_confirmed_export_definition_in_a_real_CMake_module()
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clang-scan-deps.exe")),
            "Set PITSTOP_TEST_LLVM_MINGW to the reference toolchain with clang-scan-deps.");
        try
        {
            Ui.Await(new CMakeService().DiscoverAsync(OwnState, Cancel), "discover real CMake and Ninja", AgentLimit);
        }
        catch (CMakeException unavailable)
        {
            Assert.Skip(unavailable.Message);
        }
        string root = PathNames.Canonical(TestFolders.Create("cpp-move-module-"));
        DeleteAtEnd(root);
        TestFolders.Write(root, "CMakeLists.txt", """
            cmake_minimum_required(VERSION 3.28)
            project(ModuleRewrite LANGUAGES CXX)
            set(CMAKE_CXX_STANDARD 23)
            add_executable(fixture main.cpp implementation.cpp)
            target_sources(fixture PRIVATE FILE_SET CXX_MODULES FILES definition.cppm)
            """);
        string text = "export module rewrite.demo;\n\nexport int double_it(int value) {\n"
            + "    auto result = new int(value * 2);\n    int answer = *result;\n    delete result;\n    return answer;\n}\n";
        string file = TestFolders.Write(root, "definition.cppm", text);
        string implementation = TestFolders.Write(root, "implementation.cpp", "module rewrite.demo;\n");
        TestFolders.Write(root, "main.cpp", "import rewrite.demo;\nint main() { return double_it(21) == 42 ? 0 : 1; }\n");
        using IDisposable ask = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        MainWindow window = AgentsWindow(root, languageServer: false);
        try
        {
            Assert.True(window.Perform(AppActions.ConfigureCMake));
            Window configure = Assert.Single(window.OwnedWindows, child => child.Title == "Configure CMake Project");
            TextBox Field(string name) => Assert.Single(configure.GetVisualDescendants().OfType<TextBox>(), box => box.Name == name);
            Field("CMakeBuildDirectory").Text = Path.Combine(root, "build");
            Field("CMakeCppCompiler").Text = Path.Combine(llvm!, "bin", "clang++.exe");
            Ui.ClickButton(configure, "Configure");
            Ui.WaitFor(() => window.Session.NativeWorkspace is not null, "the native CMake module project", AgentLimit);
            Assert.True(window.Session.Configurations.Select(window.Configurations.Single(item => item.CMakeTarget == "fixture").Name));
            VerifyRun("original executable");
            Assert.Null(window.OpenFile(implementation));
            Assert.Null(window.OpenFile(file));
            OpenDocument document = window.EditorArea.Active!;
            Ui.WaitFor(() => window.Session.Cpp?.For(document)?.Lsp is not null && window.Session.Modules?.Semantics is { } known
                && known.Units.Any(unit => unit.Kind == ModuleUnitKind.Implementation)
                && known.Units.Any(unit => unit.Symbols.Any(symbol => symbol.Name == "double_it" && symbol.Definition is not null)),
                "compiler-confirmed module symbol and implementation", AgentLimit);
            CppRefactoringSession planner = new(window.Session.Cpp!, window.EditorArea, document, window.Session.Modules);
            TextRange where = new(text.IndexOf("double_it", StringComparison.Ordinal), "double_it".Length);
            NativeRefactoringOffer offered = Assert.Single(Ui.Await(planner.OfferAsync(where, null, Cancel), "discover the module placement",
                AgentLimit), offer => offer.Operation.Id == "cpp.move-module-definition");
            NativeRefactoringPlan plan = Ui.Await(planner.PlanAsync(offered, where, Cancel), "validate the two overlays with a private BMI", AgentLimit);
            Assert.Equal(2, plan.Files.Length);
            Assert.Equal(text, File.ReadAllText(file));
            Assert.Equal("module rewrite.demo;\n", File.ReadAllText(implementation));
            PerformanceWorkspaceSession performance = window.Session.Performance!;
            PerformanceSnapshot? findings = Ui.Await(performance.AnalyzeAsync(new(file, "fixture"), force: true, Cancel),
                "collect static performance evidence before moving the definition", AgentLimit);
            Assert.NotNull(findings);
            Assert.NotEmpty(findings.Findings);
            window.Assist.Actions.ReviewCppRefactoring!(planner, plan);
            Ui.WaitFor(() => window.OwnedWindows.Any(dialog => dialog is CppRefactoringDialog), "the two-file module preview", AgentLimit);
            Window preview = Assert.Single(window.OwnedWindows, item => item is CppRefactoringDialog);
            ModuleSemanticIntegrationTests.Capture(preview, "cmake-module-move-definition");
            Assert.Contains(preview.GetVisualDescendants().OfType<TextBlock>(), item =>
                item.Text?.Contains("Existing static Performance Insights", StringComparison.Ordinal) == true);
            ModuleSemanticIntegrationTests.Capture(preview, "cmake-performance-refactoring-preview");
            Ui.ClickButton(preview, "Apply Refactoring");
            Assert.True(window.EditorArea.SaveAll(asked: true));
            Assert.Contains("export int double_it(int value);", File.ReadAllText(file), StringComparison.Ordinal);
            Assert.Contains("int double_it(int value) {", File.ReadAllText(implementation), StringComparison.Ordinal);
            VerifyRun("executable with the relocated definition");

            void VerifyRun(string scenario)
            {
                Assert.Null(Ui.Await(window.RunAsync(), "run the " + scenario, AgentLimit));
                Assert.Equal(0, Ui.Await(window.RunEnd, "verify the " + scenario, AgentLimit));
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(root);
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Previews_real_clangd_refactorings_in_native_projects_and_builds_the_result(bool cmake)
    {
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        string? xmake = Environment.GetEnvironmentVariable(XmakeService.ExecutableVariable);
        Assert.SkipWhen(!OperatingSystem.IsWindows() || llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clangd.exe")),
            "Set PITSTOP_TEST_LLVM_MINGW to the reference toolchain with clangd.");
        Assert.SkipWhen(!cmake && (xmake is null || !File.Exists(xmake)), "Set PITSTOP_XMAKE to the reference Xmake executable.");
        if (cmake)
        {
            try
            {
                Ui.Await(new CMakeService().DiscoverAsync(OwnState, Cancel), "discover real CMake and Ninja", AgentLimit);
            }
            catch (CMakeException unavailable)
            {
                Assert.Skip(unavailable.Message);
            }
        }
        string root = PathNames.Canonical(TestFolders.Create(cmake ? "cpp-refactor-cmake-" : "cpp-refactor-xmake-"));
        DeleteAtEnd(root);
        string source = """
            struct Point {
                int x;
                int y;
            };

            struct Reading {
                int amount;
            };

            struct Value {
                int payload;
            };

            struct Copyable {
                int token;
            };

            struct Base {
                virtual int read() const = 0;
            };

            struct Derived : Base {
            };

            static void prepare();

            static int limit() {
                return 42;
            }

            static int expected_scale() {
                return 42;
            }

            static int initial() {
                int seed = 7;
                return seed;
            }

            static int constant_expression() {
                int result = 2 * 3 + 4;
                return result;
            }

            static int compute(int input, int bias) {
                int unused = 11;
                int value = input * 3 + 4;
                return value - bias;
            }

            static int scale(int base) {
                return base * 2;
            }

            static bool guard(int input) {
                return input != 0 && (10 / input) > 0;
            }

            int main() {
                return compute(2, 1) == 9 && scale(21) == expected_scale() && limit() == 42 && initial() == 7 && constant_expression() == 10 && !guard(0) ? 0 : 1;
            }
            """ + "\n";
        string file = TestFolders.Write(root, "fixture.cpp", source);
        if (cmake)
        {
            TestFolders.Write(root, "CMakeLists.txt", """
                cmake_minimum_required(VERSION 3.28)
                project(RefactoringFixture LANGUAGES CXX)
                add_executable(fixture fixture.cpp)
                target_compile_features(fixture PRIVATE cxx_std_23)
                """);
        }
        else
        {
            TestFolders.Write(root, "xmake.lua", """
                set_project("refactoring-fixture")
                set_languages("cxx23")
                set_policy("network.mode", "private")
                target("fixture")
                    set_kind("binary")
                    add_files("fixture.cpp")
                """);
            ProcessStartInfo configure = ChildProcesses.Command(xmake!,
                ["f", "-m", "debug", "-p", "mingw", "--toolchain=llvm", $"--mingw={llvm}", $"--sdk={llvm}", "--require=no", "-y"], root);
            configure.Environment["XMAKE_STATS"] = "false";
            ChildResult configured = Ui.Await(ChildProcesses.RunAsync(configure, limit: AgentLimit, cancel: Cancel), "configure the Xmake fixture", AgentLimit);
            Assert.True(configured.Succeeded, configured.Output + configured.Error);
        }

        using IDisposable ask = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        MainWindow window = AgentsWindow(root, languageServer: false);
        try
        {
            if (cmake)
            {
                Assert.True(window.Perform(AppActions.ConfigureCMake));
                Window configure = Assert.Single(window.OwnedWindows, child => child.Title == "Configure CMake Project");
                TextBox Field(string name) => Assert.Single(configure.GetVisualDescendants().OfType<TextBox>(), box => box.Name == name);
                Field("CMakeBuildDirectory").Text = Path.Combine(root, "refactoring-build");
                Field("CMakeCppCompiler").Text = Path.Combine(llvm!, "bin", "clang++.exe");
                Ui.ClickButton(configure, "Configure");
            }
            Assert.Null(window.OpenFile(file));
            OpenDocument document = window.EditorArea.Active!;
            Ui.WaitFor(() => window.Session.Cpp?.For(document)?.Lsp is not null, "native clangd and the evaluated target", AgentLimit);
            CppLanguageService cpp = window.Session.Cpp!;
            Assert.True(window.Session.Configurations.Select(window.Configurations.Single(item =>
                (cmake ? item.CMakeTarget : item.XmakeTarget) == "fixture").Name));
            Assert.Null(Ui.Await(window.RunAsync(), "run the original native target", AgentLimit));
            Assert.Equal(0, Ui.Await(window.RunEnd, "verify behavior before refactoring", AgentLimit));
            Ui.WaitFor(() => cpp.For(document)?.Lsp is not null, "clangd after building the fixture", TimeSpan.FromSeconds(35));
            TextRange signature = new(source.IndexOf("compute", StringComparison.Ordinal), "compute".Length);
            CppRefactoringSession signaturePlanner = new(cpp, window.EditorArea, document);
            NativeRefactoringPlan swapped = Ui.Await(signaturePlanner.PlanAsync(Offer(signaturePlanner, signature, "cpp.change-signature"), signature, Cancel),
                "validate the updated declaration and callers", AgentLimit);
            if (cmake)
            {
                Review(signaturePlanner, swapped, "change-signature");
            }
            else
            {
                signaturePlanner.Apply(swapped);
            }
            Assert.Contains("compute(1, 2)", document.Text.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Equal(source, File.ReadAllText(file));
            Assert.True(window.EditorArea.SaveAll(asked: true));
            source = File.ReadAllText(file);
            Ui.WaitFor(() => cpp.For(document) is { HasDiagnostics: true, Lsp: { } latest }
                && latest.Pushed.Version == document.Text.Version, "clangd to publish the edited buffer version", TimeSpan.FromSeconds(35));
            int start = source.IndexOf("input * 3", StringComparison.Ordinal);
            TextRange where = new(start, "input * 3".Length);
            CppRefactoringSession planner = new(cpp, window.EditorArea, document);
            NativeRefactoringOffer offered = Offer(planner, where, "cpp.extract-variable");
            NativeRefactoringPlan plan = Ui.Await(planner.PlanAsync(offered, where, Cancel), "plan the clangd action without applying it", AgentLimit);
            Assert.NotEmpty(Assert.Single(plan.Files).Edits);
            Assert.Equal(source, document.Text.Snapshot.ToString());
            Assert.Equal(source, File.ReadAllText(file));

            McpClient client = Await(Waiting.Apart(() => Start(["--mcp-attach", ProcessId])), "connect a real MCP client");
            TextPosition at = document.Text.Snapshot.GetPosition(where.Start);
            JsonElement remote = Unasked(window, client, "cpp_refactoring_plan", new()
            {
                ["file"] = "fixture.cpp", ["line"] = at.Line + 1, ["column"] = at.Column + 1,
                ["endLine"] = at.Line + 1, ["endColumn"] = at.Column + where.Length + 1, ["operation"] = "cpp.extract-variable",
            });
            Assert.Equal("cpp.extract-variable", remote.GetProperty("operation").GetString());
            Assert.Equal(plan.Files[0].Edits.Length, Assert.Single(remote.GetProperty("files").EnumerateArray()).GetProperty("edits").GetArrayLength());
            if (cmake)
            {
                Review(planner, plan, "mcp-extraction-plan", apply: false);
            }

            TextRange unused = new(source.IndexOf("unused", StringComparison.Ordinal), "unused".Length);
            NativeRefactoringOffer deletion = Offer(planner, unused, "cpp.safe-delete");
            NativeRefactoringPlan stale = Ui.Await(planner.PlanAsync(deletion, unused, Cancel), "plan removal of the side-effect-free local", AgentLimit);
            TextRange type = new(source.IndexOf("Point", StringComparison.Ordinal), "Point".Length);
            NativeRefactoringPlan constructor = Ui.Await(planner.PlanAsync(Offer(planner, type, "cpp.generate-constructor"), type, Cancel),
                "validate the generated constructor in Clang", AgentLimit);
            Assert.Contains("Point(", string.Join("", constructor.Files[0].Edits.Select(edit => edit.Text)), StringComparison.Ordinal);
            NativeRefactoringPlan equality = Ui.Await(planner.PlanAsync(Offer(planner, type, "cpp.generate-equality"), type, Cancel),
                "validate the generated comparison in Clang", AgentLimit);
            Assert.Contains("operator==", string.Join("", equality.Files[0].Edits.Select(edit => edit.Text)), StringComparison.Ordinal);
            TextRange shortCircuit = new(source.IndexOf("10 / input", StringComparison.Ordinal), "10 / input".Length);
            Assert.DoesNotContain(Ui.Await(planner.OfferAsync(shortCircuit, null, Cancel), "check short-circuit selection", AgentLimit),
                item => item.Operation.Id is "cpp.extract-variable" or "cpp.extract-free-function");
            window.EditorArea.CodeEditor.Selections = SelectionSet.Single(new Selection(where.Start, where.End));
            Assert.True(window.Perform(AppActions.RefactorThis));
            Ui.WaitFor(() => window.Assist.Offered.Contains("Extract Variable"), "the native Refactor This menu", AgentLimit);
            if (cmake)
            {
                ModuleSemanticIntegrationTests.Capture(window, "cpp-refactor-this");
            }
            Ui.Press(window, "Enter", settle: false);
            Ui.WaitFor(() => window.GetVisualDescendants().OfType<Pitstop.App.Vcs.NamePopup>().Any(), "the proposed variable name", AgentLimit);
            Pitstop.App.Vcs.NamePopup naming = Assert.Single(window.GetVisualDescendants().OfType<Pitstop.App.Vcs.NamePopup>());
            naming.Text = "scaled_input";
            Ui.Press(window, "Enter", settle: false);
            Ui.WaitFor(() => window.OwnedWindows.Any(dialog => dialog is CppRefactoringDialog), "the compiler edit preview", AgentLimit);
            Window preview = Assert.Single(window.OwnedWindows, dialog => dialog is CppRefactoringDialog);
            ModuleSemanticIntegrationTests.Capture(preview, cmake ? "cmake-extract-variable" : "xmake-extract-variable");
            Ui.ClickButton(preview, "Apply Refactoring");
            Assert.False(planner.IsCurrent(stale));
            Assert.Throws<IOException>(() => planner.Apply(stale));
            if (cmake)
            {
                window.Assist.Actions.ReviewCppRefactoring!(planner, stale);
                Ui.WaitFor(() => window.OwnedWindows.Any(dialog => dialog is CppRefactoringDialog), "a preview that became stale", AgentLimit);
                Window rejected = Assert.Single(window.OwnedWindows, dialog => dialog is CppRefactoringDialog);
                Ui.ClickButton(rejected, "Apply Refactoring");
                Assert.Contains(rejected.GetVisualDescendants().OfType<TextBlock>(), item => item.Text?.Contains("preview is stale", StringComparison.Ordinal) == true);
                ModuleSemanticIntegrationTests.Capture(rejected, "cpp-stale-refactoring-preview");
                Ui.ClickButton(rejected, "Cancel");
            }
            Assert.NotEqual(source, document.Text.Snapshot.ToString());
            Assert.Contains("auto scaled_input = ", document.Text.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Equal(source, File.ReadAllText(file));
            string withVariable = document.Text.Snapshot.ToString();
            TextRange body = new(withVariable.IndexOf("base * 2", StringComparison.Ordinal), "base * 2".Length);
            CppRefactoringSession extraction = new(cpp, window.EditorArea, document);
            NativeRefactoringPlan function = Ui.Await(extraction.PlanAsync(Offer(extraction, body, "cpp.extract-free-function")
                with { Name = "double_input" }, body, Cancel), "validate the extracted internal function", AgentLimit);
            if (cmake)
            {
                Review(extraction, function, "extract-function");
            }
            else
            {
                extraction.Apply(function);
            }
            Assert.Contains("static int double_input(int base)", document.Text.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.True(window.EditorArea.SaveAll(asked: true));
            Assert.Null(Ui.Await(window.RunAsync(), "run the refactored native target", AgentLimit));
            Assert.Equal(0, Ui.Await(window.RunEnd, "verify behavior of the refactored executable", AgentLimit));

            Apply("unused", "cpp.safe-delete", "int unused", expected: false);
            Apply("42", "cpp.introduce-constant", "constexpr int ceiling = 42;", name: "ceiling");
            Apply("2 * 3", "cpp.extract-variable", "    auto product = 2 * 3;\n    int result = product + 4;", name: "product");
            Apply("seed", "cpp.inline-variable", "return 7;");
            Apply("value - bias", "cpp.extract-lambda", "auto compute_result", name: "compute_result");
            if (cmake)
            {
                int record = document.Text.Snapshot.ToString().IndexOf("Point", StringComparison.Ordinal);
                window.EditorArea.CodeEditor.Selections = SelectionSet.Single(new Selection(record, record + "Point".Length));
                Assert.True(window.Perform(AppActions.Generate));
                Ui.WaitFor(() => window.Assist.Offered.Contains("Generate Constructor"), "the native Generate menu", AgentLimit);
                ModuleSemanticIntegrationTests.Capture(window, "cpp-generate-menu");
                Ui.Press(window, "Escape");
            }
            Apply("Point", "cpp.generate-constructor", "Point(");
            Apply("Copyable", "cpp.generate-special-members", "Copyable(const Copyable &) = default;");
            Apply("amount", "cpp.generate-accessor", "int get_amount() const");
            Apply("Value", "cpp.generate-equality", "operator==");
            Apply("Derived", "cpp.implement-virtual-methods", "read() const override;");
            Apply("prepare", "cpp.generate-definition", "// TODO: Implement prepare.");
            Ui.WaitFor(() => cpp.For(document) is { HasDiagnostics: true, Lsp: { } latest }
                && latest.Pushed.Version == document.Text.Version, "the current clangd version for inline function", AgentLimit);
            string stagedCode = document.Text.Snapshot.ToString();
            TextRange call = new(stagedCode.LastIndexOf("expected_scale", StringComparison.Ordinal), "expected_scale".Length);
            CppRefactoringSession inline = new(cpp, window.EditorArea, document);
            NativeRefactoringPlan inlined = Ui.Await(inline.PlanAsync(Offer(inline, call, "cpp.inline-function"), call, Cancel),
                "inline the resolved constant-returning call", AgentLimit);
            if (cmake)
            {
                Review(inline, inlined, "inline-function-call");
            }
            else
            {
                inline.Apply(inlined);
            }
            Assert.Contains("scale(21) == 42", document.Text.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.True(window.EditorArea.SaveAll(asked: true));
            Assert.Null(Ui.Await(window.RunAsync(), "run after applying local transformations and generation", AgentLimit));
            Assert.Equal(0, Ui.Await(window.RunEnd, "verify the generated and refactored sources", AgentLimit));

            NativeRefactoringOffer Offer(CppRefactoringSession session, TextRange range, string id) =>
                Assert.Single(Ui.Await(session.OfferAsync(range, null, Cancel), $"discover {id}", AgentLimit)
                    .Select(item => (Id: item.Operation.Id, Offer: item)), item => item.Id == id).Offer;

            void Apply(string selected, string operation, string required, bool expected = true, string? name = null)
            {
                Ui.WaitFor(() => cpp.For(document) is { HasDiagnostics: true, Lsp: { } latest }
                    && latest.Pushed.Version == document.Text.Version, $"the analysis version for {operation}", AgentLimit);
                int offset = document.Text.Snapshot.ToString().IndexOf(selected, StringComparison.Ordinal);
                Assert.True(offset >= 0, selected);
                TextRange range = new(offset, selected.Length);
                CppRefactoringSession session = new(cpp, window.EditorArea, document);
                NativeRefactoringPlan planned = Ui.Await(session.PlanAsync(Offer(session, range, operation) with { Name = name }, range, Cancel),
                    $"validate {operation} with Clang", AgentLimit);
                if (cmake)
                {
                    Review(session, planned, operation["cpp.".Length..]);
                }
                else
                {
                    session.Apply(planned);
                }
                Assert.Equal(expected, document.Text.Snapshot.ToString().Contains(required, StringComparison.Ordinal));
            }

            void Review(CppRefactoringSession session, NativeRefactoringPlan planned, string scene, bool apply = true)
            {
                window.Assist.Actions.ReviewCppRefactoring!(session, planned);
                Ui.WaitFor(() => window.OwnedWindows.Any(dialog => dialog is CppRefactoringDialog), "the " + scene + " preview", AgentLimit);
                Window dialog = Assert.Single(window.OwnedWindows, item => item is CppRefactoringDialog);
                ModuleSemanticIntegrationTests.Capture(dialog, "cpp-" + scene);
                Ui.ClickButton(dialog, apply ? "Apply Refactoring" : "Cancel");
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(root);
        }
    }
}
