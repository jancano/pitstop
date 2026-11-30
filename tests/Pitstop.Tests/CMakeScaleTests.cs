using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Pitstop.App;
using Pitstop.App.Workspace;
using Pitstop.CMake;
using Pitstop.Core;
using Pitstop.Modules;
using Pitstop.Text;

namespace Pitstop.Tests;

public sealed class CMakeScaleTests : McpRig
{
    [AvaloniaFact]
    public void Measures_CMake_editor_semantics_and_incremental_changes()
    {
        string? output = Environment.GetEnvironmentVariable("PITSTOP_TEST_CMAKE_TIMINGS");
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        bool publicationOnly = Environment.GetEnvironmentVariable("PITSTOP_TEST_CMAKE_PUBLICATION_ONLY") == "1";
        Assert.SkipWhen(output is null || llvm is null, "Set PITSTOP_TEST_CMAKE_TIMINGS and PITSTOP_TEST_LLVM_MINGW for the opt-in CMake scale benchmark.");
        TimeSpan limit = TimeSpan.FromMinutes(5);
        foreach (int size in new[] { 10, 100, 500, 1000 })
        {
            string root = PathNames.Canonical(TestFolders.Create($"cmake-scale-{size}-"));
            DeleteAtEnd(root);
            string modulesFile = string.Join('\n', Enumerable.Range(0, size).Select(index => $"m{index}.cppm"));
            string project = $$"""
                cmake_minimum_required(VERSION 3.28)
                project(PitstopCMakeScale LANGUAGES CXX)
                set(CMAKE_CXX_STANDARD 23)
                add_library(chain STATIC)
                target_sources(chain PUBLIC FILE_SET CXX_MODULES FILES
                {{modulesFile}}
                )
                add_executable(first main.cpp anchor.cpp)
                add_executable(second main.cpp)
                target_link_libraries(first PRIVATE chain)
                target_link_libraries(second PRIVATE chain)
                """;
            File.WriteAllText(Path.Combine(root, "CMakeLists.txt"), project);
            string header = Path.Combine(root, "value.hpp");
            string provider = Path.Combine(root, "m0.cppm");
            string main = Path.Combine(root, "main.cpp");
            File.WriteAllText(header, "#pragma once\n#define BENCHMARK_TYPE int\n");
            File.WriteAllText(main, "int main() { return 0; }\n");
            File.WriteAllText(Path.Combine(root, "anchor.cpp"), "import scale.m0;\nint anchor() { return value0(); }\n");
            for (int index = 0; index < size; index++)
            {
                string preamble = index == 0 ? "module;\n#include \"value.hpp\"\n" : "";
                string type = index == 0 ? "BENCHMARK_TYPE" : "int";
                File.WriteAllText(Path.Combine(root, $"m{index}.cppm"), $"{preamble}export module scale.m{index};\nexport {type} value{index}() {{ return {index}; }}\n");
            }

            using IDisposable asking = WorkspaceTrust.Ask(root);
            WorkspaceTrust.Trust(root);
            Stopwatch watch = Stopwatch.StartNew();
            MainWindow window = AgentsWindow(root, languageServer: false);
            Dictionary<string, object> row = new() { ["modules"] = size, ["windowOpenedSeconds"] = watch.Elapsed.TotalSeconds };
            try
            {
                Assert.Null(window.OpenFile(main));
                row["usableEditorSeconds"] = watch.Elapsed.TotalSeconds;
                ModuleWorkspaceSession session = window.Session.Modules!;
                CppLanguageService cpp = window.Session.Cpp!;
                Stopwatch publication = new();
                session.Changed += Published;
                cpp.Changed += Published;
                Assert.True(window.Perform(AppActions.ConfigureCMake));
                Window configure = Assert.Single(window.OwnedWindows, item => item.Title == "Configure CMake Project");
                Assert.Single(configure.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "CMakeBuildDirectory").Text = Path.Combine(root, "out");
                Assert.Single(configure.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "CMakeCppCompiler").Text = Path.Combine(llvm!, "bin", "clang++.exe");
                publication.Start();
                Ui.Click(Assert.Single(configure.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Configure")), settle: false);
                Ui.PumpUntil(() => window.Session.NativeWorkspace is CMakeWorkspace || window.Session.NativeProjectProblem is not null,
                    "the evaluated scale workspace", limit);
                Assert.Null(window.Session.NativeProjectProblem);
                CMakeWorkspace workspace = Assert.IsType<CMakeWorkspace>(window.Session.NativeWorkspace);
                row["configureStages"] = workspace.EvaluationTimes!;
                Ui.PumpUntil(() => window.Session.Cpp?.AnalysisContextsFor(main).Count() == 2, "both native ownership contexts", limit);
                Ui.PumpUntil(() => window.Session.Modules?.Snapshot is not null, "the module dependency snapshot", limit);
                ModuleWorkspace graph = session.Snapshot!;
                Assert.Equal(size, graph.Providers.Length);
                Ui.PumpUntil(() => session.Semantics is { } semantics && ReferenceEquals(graph, semantics.Dependencies), "the initial Clang export evidence", limit);
                Published(null, EventArgs.Empty);
                session.Changed -= Published;
                cpp.Changed -= Published;
                ModuleSemantics initial = session.Semantics!;
                Assert.Equal(size, initial.Units.Count(item => item.Symbols.Any(symbol => symbol.Name.StartsWith("value", StringComparison.Ordinal))));
                if (publicationOnly)
                {
                    row["complete"] = true;
                    continue;
                }

                watch.Restart();
                Assert.True(window.Perform(AppActions.CppAnalysisContext));
                Window context = Assert.Single(window.OwnedWindows, item => item.Title == "C++ Analysis Context");
                ListBox targets = Assert.Single(context.GetVisualDescendants().OfType<ListBox>());
                int requested = targets.SelectedIndex == 0 ? 1 : 0;
                targets.SelectedIndex = requested;
                string expected = requested == 1 ? "second" : "first";
                Ui.Click(Assert.Single(context.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Use Context")), settle: false);
                OpenDocument mainDocument = window.EditorArea.Active!;
                Ui.PumpUntil(() => window.Session.Cpp?.Label(mainDocument) is { } label && label.StartsWith("clangd", StringComparison.Ordinal)
                    && label.Contains(expected, StringComparison.Ordinal), "the switched editor context", limit);
                row["contextSwitchSeconds"] = watch.Elapsed.TotalSeconds;
                string anchor = Path.Combine(root, "anchor.cpp");
                Assert.Null(window.OpenFile(anchor));
                OpenDocument consumer = window.EditorArea.Active!;
                Ui.PumpUntil(() => window.Session.Cpp?.For(consumer)?.Lsp is not null, "clangd ready for module completion", limit);
                string original = consumer.Text.Snapshot.ToString();
                const string typed = "int anchor() { return valu";
                window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(0, original.Length, typed)]);
                window.EditorArea.CodeEditor.GoTo(consumer.Text.Snapshot.GetPosition(typed.Length));
                watch.Restart();
                Assert.True(window.Perform(AppActions.Complete));
                Ui.PumpUntil(() => window.Assist.CompletionLabels.Contains("value0"), "module autoimport on a saved-context consumer", limit);
                row["autoimportQuerySeconds"] = watch.Elapsed.TotalSeconds;
                Ui.Press(window, "ESCAPE", settle: false);
                window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(0, consumer.Text.Snapshot.Length, original)]);

                watch.Restart();
                Assert.Null(window.OpenFile(provider));
                Assert.True(window.Perform(AppActions.InspectModuleApi));
                Window api = Assert.Single(window.OwnedWindows, item => item.Title?.StartsWith("Module API", StringComparison.Ordinal) == true);
                row["apiDialogSeconds"] = watch.Elapsed.TotalSeconds;
                api.Close();

                watch.Restart();
                File.AppendAllText(provider, "\nexport int saved_marker();\n");
                Ui.PumpUntil(() => session.Semantics is { } edited && !ReferenceEquals(edited, initial) && Has(edited, "saved_marker", null),
                    "the saved source's export evidence", limit);
                row["savedSourceRefreshSeconds"] = watch.Elapsed.TotalSeconds;
                ModuleSemantics saved = session.Semantics!;
                row["savedSourceReusedAsts"] = saved.ReusedAsts;

                watch.Restart();
                File.WriteAllText(header, "#pragma once\n#define BENCHMARK_TYPE long\n");
                Ui.PumpUntil(() => session.Semantics is { } edited && !ReferenceEquals(edited, saved) && Has(edited, "value0", "long ()"),
                    "the included header's export evidence", limit);
                row["headerRefreshSeconds"] = watch.Elapsed.TotalSeconds;
                ModuleSemantics changed = session.Semantics!;
                row["headerReusedAsts"] = changed.ReusedAsts;
                if (size == 100)
                {
                    watch.Restart();
                    ModuleSemantics clean = Ui.Await(new ModuleSemanticAnalyzer().ScanAsync(changed.Dependencies, Cancel), "recompute the 100-module snapshot", limit);
                    Assert.Equal(Symbols(clean), Symbols(changed));
                    row["cleanComparisonSeconds"] = watch.Elapsed.TotalSeconds;
                }
                using Process process = Process.GetCurrentProcess();
                row["desktopPeakWorkingSetBytes"] = process.PeakWorkingSet64;
                row["semanticDatabaseBytes"] = new FileInfo(workspace.CompilationDatabases!.Semantic).Length;
                row["complete"] = true;

                void Published(object? sender, EventArgs args)
                {
                    double seconds = publication.Elapsed.TotalSeconds;
                    if (window.Session.NativeWorkspace is CMakeWorkspace)
                    {
                        row.TryAdd("evaluatedContextSeconds", seconds);
                    }
                    if (cpp.AnalysisContextsFor(main).Count() == 2)
                    {
                        row.TryAdd("targetContextsSeconds", seconds);
                    }
                    if (session.Snapshot is not null)
                    {
                        row.TryAdd("scanPublicationSeconds", seconds);
                    }
                    if (session.Semantics is not null)
                    {
                        row.TryAdd("semanticPublicationSeconds", seconds);
                    }
                }
            }
            finally
            {
                window.Close();
                WorkspaceTrust.TakeBack(root);
                Directory.CreateDirectory(output!);
                string filename = publicationOnly ? $"cmake-publication-{size}.json" : $"cmake-{size}.json";
                File.WriteAllText(Path.Combine(output!, filename), JsonSerializer.Serialize(row, new JsonSerializerOptions { WriteIndented = true }));
            }
        }

        static bool Has(ModuleSemantics semantics, string name, string? signature) => semantics.Dependencies.Named("scale.m0")
            .Any(provider => semantics.Api(provider).Any(item => item.Symbol.Name == name && (signature is null || item.Symbol.Signature == signature)));

        static string[] Symbols(ModuleSemantics semantics) => [.. semantics.Units.SelectMany(item => item.Symbols.Select(symbol =>
            $"{item.ModuleName}/{symbol.QualifiedName}/{symbol.Signature}/{symbol.Visibility}")).Order(StringComparer.Ordinal)];
    }
}
