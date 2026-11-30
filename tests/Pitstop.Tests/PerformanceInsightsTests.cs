using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ModelContextProtocol.Client;
using Pitstop.App;
using Pitstop.App.Mcp;
using Pitstop.App.Settings;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Modules.Performance;
using Pitstop.Tests.Debugging.Helpers;
using Pitstop.Text;
using Pitstop.Xmake;

namespace Pitstop.Tests;

public sealed class PerformanceInsightsTests : McpRig
{
    [AvaloniaTheory]
    [InlineData(23)]
    [InlineData(26)]
    public void Uses_real_Clang_evidence_in_the_editor_Explorer_and_MCP(int standard)
    {
        string? xmake = Environment.GetEnvironmentVariable(XmakeService.ExecutableVariable);
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || xmake is null || !File.Exists(xmake) || llvm is null || !File.Exists(Path.Combine(llvm, "bin", "clang++.exe")),
            "Requires Windows x64, PITSTOP_XMAKE set to Xmake 3.1.2 and PITSTOP_TEST_LLVM_MINGW to LLVM-MinGW 23.1.6.");
        string root = PathNames.Canonical(TestFolders.Create($"performance-cxx{standard}-"));
        DeleteAtEnd(root);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Debuggees.Root, "tests", "CppWorkspaces", "performance-insights")))
        {
            File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
        }
        string project = Path.Combine(root, "xmake.lua");
        AtomicFile.Write(project, System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(project).Replace("cxx23", $"cxx{standard}", StringComparison.Ordinal)));
        Execute(["f", "-m", "debug", "-p", "mingw", "--toolchain=llvm", $"--mingw={llvm}", $"--sdk={llvm}", "--require=no", "-y"]);
        Execute(["build", "-j", "2"]);
        Execute(["run", "performance-app"]);
        using IDisposable asking = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        MainWindow window = AgentsWindow(root, languageServer: false);
        Dictionary<string, double> timings = new(StringComparer.Ordinal);
        try
        {
            string source = Path.Combine(root, "semantic.cpp");
            Assert.Null(window.OpenFile(source));
            WaitFor(() => window.Session.Performance?.IsReady == true && window.Session.Modules?.Semantics is not null, "Xmake and module evidence");
            PerformanceWorkspaceSession service = window.Session.Performance!;
            OpenDocument document = window.EditorArea.Active!;
            Assert.Empty(document.Decorations.PerformanceMarkers);
            Assert.Empty(service.Snapshots);
            long enabling = Stopwatch.GetTimestamp();
            Assert.True(window.Perform(AppActions.TogglePerformanceOverlay));
            WaitFor(() => Current(source)?.Status == PerformanceStatus.Ready && document.Decorations.PerformanceMarkers.Count > 0, "compiler-backed editor decorations");
            Assert.DoesNotContain(window.EditorArea.CodeEditor.InlayHints, hint => hint.Kind == InlayHintKind.Performance);
            PerformanceSnapshot language = Current(source)!;
            timings["firstEditorSeconds"] = Stopwatch.GetElapsedTime(enabling).TotalSeconds;
            timings["semanticSeconds"] = language.Elapsed.TotalSeconds;
            Assert.Equal($"c++{standard}", language.Context.Standard);
            Assert.Equal(document.Text.Version, language.DocumentVersion);
            Assert.Contains(language.Findings, item => item.Id == "clang.new.placement");
            Assert.Contains(language.Findings, item => item.Id == "clang.copy.construct");
            Assert.Contains(language.Findings, item => item.Id == "clang.move.construct");
            Assert.Contains(language.Findings, item => item.Id == "clang.nrvo");
            Assert.Contains(language.Findings, item => item.Title == "Automatic storage duration");
            string text = document.Text.Snapshot.ToString();
            Assert.DoesNotContain(language.Findings, item => item.Category == PerformanceCategory.Move
                && text.AsSpan(item.Range.Start, item.Range.Length).Contains("std::move(copied);", StringComparison.Ordinal));
            Assert.DoesNotContain(language.Findings, item => item.Function == "negative_cases" && item.Category is PerformanceCategory.Copy or PerformanceCategory.Move);
            Assert.DoesNotContain(language.Findings, item => item.Category == PerformanceCategory.Allocation
                && text.AsSpan(item.Range.Start, item.Range.Length).SequenceEqual("new int"));
            int at = Assert.Single(language.Findings, item => item.Id == "clang.new.placement").Range.Start;
            CodeEditor editor = window.EditorArea.CodeEditor;
            foreach ((string id, string scene) in new[] { ("clang.new", "explicit-allocation"), ("clang.copy.construct", "copy"), ("clang.move.construct", "move"),
                ("clang.move.copy", "ineffective-move"), ("clang.nrvo", "elision"), ("clang.storage", "object-storage"), ("clang.materialize", "temporary") })
            {
                editor.GoTo(document.Text.Snapshot.GetPosition(language.Findings.First(finding => finding.Id == id
                    && (id != "clang.storage" || finding.Title == "Automatic storage duration")).Range.Start));
                Capture(scene);
            }
            Capture("on-demand-overlay");
            editor.GoTo(document.Text.Snapshot.GetPosition(at));
            Point point = editor.TranslatePoint(editor.PointOf(at) + new Point(2, editor.LineHeight / 2), window)!.Value;
            window.MouseMove(point, RawInputModifiers.None);
            WaitFor(() => window.Assist.HoverText?.Contains("Placement construction", StringComparison.Ordinal) == true, "placement explanation tooltip");
            Capture("placement-tooltip");
            window.MouseMove(new Point(1, 1), RawInputModifiers.None);
            Assert.True(window.Perform(AppActions.TogglePerformanceOverlay));
            Assert.Empty(document.Decorations.PerformanceMarkers);

            window.ApplySettings(window.Settings with { CppPerformance = new(Enabled: true, Presentation: PerformancePresentation.Both) });
            WaitFor(() => editor.InlayHints.Any(hint => hint.Kind == InlayHintKind.Performance) && document.Decorations.PerformanceMarkers.Count > 0, "combined performance hints and marks");
            Capture("inline-hints");
            Assert.True(window.Perform(AppActions.TogglePerformanceOverlay));
            Assert.NotEmpty(document.Decorations.PerformanceMarkers);
            Assert.DoesNotContain(editor.InlayHints, hint => hint.Kind == InlayHintKind.Performance);
            Assert.True(window.Perform(AppActions.TogglePerformanceOverlay));
            Assert.Contains(editor.InlayHints, hint => hint.Kind == InlayHintKind.Performance);
            if (standard == 23)
            {
                SettingsDialog settings = window.ShowSettings();
                settings.Page = SettingsDialog.CppPerformancePage;
                Assert.Contains("Analyze the active C++ editor", settings.Shown);
                Assert.Contains("Editor presentation", settings.Shown);
                ModuleSemanticIntegrationTests.Capture(settings, "settings");
                settings.Close();
            }
            window.ApplySettings(window.Settings with { CppPerformance = new(Enabled: true, Groups: PerformanceGroups.CopyMove) });
            WaitFor(() => document.Decorations.PerformanceMarkers.Any(mark => mark.Message.Contains("Move", StringComparison.Ordinal))
                && document.Decorations.PerformanceMarkers.All(mark => !mark.Message.Contains("allocation function", StringComparison.Ordinal)), "inspection category change");

            McpClient client = Await(Waiting.Apart(() => Start(["--mcp-attach", ProcessId])), "attach the C++ performance MCP client");
            JsonElement catalog = Unasked(window, client, McpTools.CppPerformance, new() { ["catalog"] = true });
            Assert.Contains(catalog.GetProperty("categories").EnumerateArray(), category => category.GetString() == "Reallocation");
            JsonElement served = Unasked(window, client, McpTools.CppPerformance, new() { ["file"] = "semantic.cpp", ["category"] = "Move", ["limit"] = 1 });
            JsonElement move = Assert.Single(served.GetProperty("findings").EnumerateArray());
            Assert.Equal(language.Generation, move.GetProperty("generation").GetGuid());
            Assert.True(served.GetProperty("truncated").GetBoolean());

            Assert.True(window.Perform(AppActions.PerformanceExplorer));
            WaitFor(() => window.GetVisualDescendants().OfType<ListBox>().Any(list => list.Name == "PerformanceFindings"), "Performance Insights dock layout");
            ListBox findings = Assert.Single(window.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "PerformanceFindings");
            ComboBox categories = Assert.Single(window.GetVisualDescendants().OfType<ComboBox>(), picker => AutomationProperties.GetName(picker) == "Category");
            categories.SelectedItem = "Move";
            WaitFor(() => findings.ItemCount > 0 && findings.ItemCount < language.Findings.Length, "filtered performance rows");
            findings.SelectedIndex = 0;
            WaitFor(() => window.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "Go to Source") && button.IsEnabled),
                "selected finding details and navigation");
            Capture("performance-explorer");
            Ui.ClickButton(window, "Go to Source");
            Assert.Equal(source, window.EditorArea.Active?.Path, ignoreCase: true);

            PerformanceRewrite rewrite = Assert.Single(language.Findings, item => item.Rewrite is not null).Rewrite!;
            editor.GoTo(document.Text.Snapshot.GetPosition(rewrite.Range.Start));
            Ui.Run(window, AppActions.QuickFix);
            const string quickFix = "Review removal of ineffective move";
            WaitFor(() => window.Assist.Offered.Contains(quickFix), "the compiler-backed copy quick fix");
            int option = window.Assist.Offered.ToList().IndexOf(quickFix);
            for (int index = 0; index < option; index++)
            {
                Ui.Press(window, "Down");
            }
            Ui.Press(window, "Enter");
            WaitFor(() => window.OwnedWindows.Any(dialog => dialog.Title == quickFix), "Clang-verified ineffective move preview");
            Window removal = Assert.Single(window.OwnedWindows, dialog => dialog.Title == quickFix);
            if (standard == 23)
            {
                ModuleSemanticIntegrationTests.Capture(removal, "verified-move-fix");
            }
            Ui.ClickButton(removal, "Remove Move");
            Assert.Equal(rewrite.Replacement, document.Text.Snapshot.GetText(rewrite.Range.Start, rewrite.Replacement.Length));
            Assert.Equal(text, File.ReadAllText(source));
            editor.ApplyEdits([new TextEdit(rewrite.Range.Start, rewrite.Replacement.Length, text.Substring(rewrite.Range.Start, rewrite.Range.Length))]);
            Assert.Equal(text, document.Text.Snapshot.ToString());

            window.ApplySettings(window.Settings with { CppPerformance = new() });
            editor.ApplyEdits([new TextEdit(text.Length, 0, "\nint* extra_storage() { return new int(5); }\n")]);
            Assert.Empty(document.Decorations.PerformanceMarkers);
            Assert.False(service.IsCurrent(language));
            Capture("stale-analysis");
            long modifying = Stopwatch.GetTimestamp();
            window.ApplySettings(window.Settings with { CppPerformance = new(Enabled: true, Presentation: PerformancePresentation.Both) });
            WaitFor(() => Current(source) is { Status: PerformanceStatus.Ready } overlaid && overlaid.DocumentVersion == document.Text.Version
                && overlaid.Findings.Any(item => item.Id == "clang.new" && item.Function == "extra_storage"), "private VFS analysis of unsaved source");
            timings["unsavedRefreshSeconds"] = Stopwatch.GetElapsedTime(modifying).TotalSeconds;
            Assert.Equal(text, File.ReadAllText(source));
            Assert.True(document.Text.Snapshot.ToString().Contains("extra_storage", StringComparison.Ordinal));

            string library = Path.Combine(root, "library.cpp");
            Assert.Null(window.OpenFile(library));
            WaitFor(() => Current(library) is { Status: PerformanceStatus.Ready }, "library effects from the streamed libc++ AST", TimeSpan.FromSeconds(65));
            PerformanceSnapshot effects = Current(library)!;
            timings["librarySeconds"] = effects.Elapsed.TotalSeconds;
            Assert.Contains(effects.Findings, item => item.Id == "std.shared.factory");
            Assert.Contains(effects.Findings, item => item is { Id: "std.contiguous.growth", Effect: PerformanceEffect.Conditional });
            Assert.Contains(effects.Findings, item => item is { Id: "std.owner.construct", Category: PerformanceCategory.Ownership });
            if (standard == 23 && File.Exists(Environment.GetEnvironmentVariable("PITSTOP_CLANGD")))
            {
                OpenDocument libraryDocument = window.EditorArea.Active!;
                WaitFor(() => window.Session.Cpp?.For(libraryDocument) is { Lsp: not null, HasDiagnostics: true }, "clangd to open the library example");
                Ui.PlaceAfter(editor, "std::real");
                Point realloc = editor.TranslatePoint(editor.PointOf(editor.Selections.Primary.Caret) + new Point(2, editor.LineHeight / 2), window)!.Value;
                window.MouseMove(realloc, RawInputModifiers.None);
                WaitFor(() => window.Assist.HoverText?.Contains("C library reallocation request", StringComparison.Ordinal) == true,
                    "the clangd documentation and reallocation finding");
                string hover = window.Assist.HoverText!;
                Assert.StartsWith("void *realloc(", hover);
                Assert.Contains("provided by <cstdlib>", hover);
                Assert.DoesNotContain("###", hover);
                Assert.DoesNotContain("---", hover);
                Capture("clangd-allocation-hover");
                window.MouseMove(new Point(1, 1), RawInputModifiers.None);
            }
            foreach ((string id, string scene) in new[] { ("std.shared.factory", "hidden-allocation"), ("std.contiguous.growth", "conditional-growth"),
                ("std.storage.construct", "combined-allocation-copy") })
            {
                int where = effects.Findings.First(item => item.Id == id).Range.Start;
                editor.GoTo(window.EditorArea.Active!.Text.Snapshot.GetPosition(where));
                categories.SelectedItem = id == "std.contiguous.growth" ? "Reallocation" : "Allocation";
                Capture(scene);
            }
            Capture("traditional-headers");

            string coroutine = Path.Combine(root, "coroutine.cpp");
            Assert.Null(window.OpenFile(coroutine));
            WaitFor(() => Current(coroutine) is { Status: PerformanceStatus.Ready }, "real coroutine AST");
            Assert.Contains(Current(coroutine)!.Findings, item => item is { Id: "clang.coroutine", Effect: PerformanceEffect.Potential });

            string standardLibrary = Path.Combine(root, "std-import.cpp");
            Assert.Null(window.OpenFile(standardLibrary));
            WaitFor(() => Current(standardLibrary) is { Status: PerformanceStatus.Ready }, "semantic analysis with an existing standard module BMI");

            string partition = Path.Combine(root, "partition.cppm");
            Assert.Null(window.OpenFile(partition));
            WaitFor(() => Current(partition) is { Status: PerformanceStatus.Ready, Context.Module: "insights:public_api" }, "confirmed performance ownership of the module partition");
            Assert.True(window.Perform(AppActions.ModulePerformance));
            categories.SelectedItem = "All categories";
            WaitFor(() => findings.ItemCount > 0, "the partition's actual findings in the module scope");
            Capture("module-performance");
            if (standard == 26)
            {
                ModuleSemanticIntegrationTests.Capture(window, "cxx26-module");
            }
            JsonElement module = Unasked(window, client, McpTools.CppPerformance, new() { ["module"] = "insights" });
            Assert.Contains(module.GetProperty("findings").EnumerateArray(), result => result.GetProperty("module").GetString() == "insights:public_api");

            string shared = Path.Combine(root, "shared.cpp");
            Assert.Null(window.OpenFile(shared));
            OpenDocument selected = window.EditorArea.Active!;
            WaitFor(() => window.Session.Cpp!.AnalysisContextsFor(shared).Count() == 2 && Current(shared) is { Status: PerformanceStatus.Ready }, "evaluated shared contexts");
            string initialTarget = Current(shared)!.Context.Target;
            string newTarget = initialTarget == "performance-app" ? "other-context" : "performance-app";
            string database = window.Session.Xmake!.Snapshot!.CompilationDatabases!.Authoritative;
            byte[] before = File.ReadAllBytes(database);
            long choosing = Stopwatch.GetTimestamp();
            Assert.True(window.Perform(AppActions.CppAnalysisContext));
            Window contexts = Assert.Single(window.OwnedWindows, item => item.Title == "C++ Analysis Context");
            ListBox targets = Assert.Single(contexts.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "CppAnalysisTargets");
            Assert.Equal(2, targets.ItemCount);
            targets.SelectedIndex = 1 - targets.SelectedIndex;
            Ui.ClickButton(contexts, "Use Context");
            WaitFor(() => Current(shared) is { Status: PerformanceStatus.Ready } context && context.Context.Target == newTarget, "replacement target findings");
            timings["contextSwitchSeconds"] = Stopwatch.GetElapsedTime(choosing).TotalSeconds;
            Assert.Equal(newTarget == "performance-app", Current(shared)!.Findings.Any(item => item.Id == "clang.new"));
            Assert.Equal(before, File.ReadAllBytes(database));
            string withoutCommand = Path.Combine(root, "outside-target.cpp");
            AtomicFile.Write(withoutCommand, "int unattached() { return 0; }\n"u8.ToArray());
            Assert.Null(window.OpenFile(withoutCommand));
            WaitFor(() => Current(withoutCommand) is { Status: PerformanceStatus.Unavailable }, "the missing analysis command state");
            Assert.Empty(window.EditorArea.Active!.Decorations.PerformanceMarkers);
            window.Perform(AppActions.PerformanceExplorer);
            ComboBox scope = Assert.Single(window.GetVisualDescendants().OfType<ComboBox>(), picker => AutomationProperties.GetName(picker) == "Scope");
            scope.SelectedItem = "Active file";
            Capture("analysis-unavailable");

            using Process editorHost = Process.GetCurrentProcess();
            timings["testHostWorkingSetMiB"] = editorHost.WorkingSet64 / 1_048_576d;
            timings["testHostCpuSeconds"] = editorHost.TotalProcessorTime.TotalSeconds;
            if (Environment.GetEnvironmentVariable("PITSTOP_TEST_MODULE_SEMANTIC_SHOTS") is { Length: > 0 } artifact)
            {
                Directory.CreateDirectory(artifact);
                AtomicFile.Write(Path.Combine(artifact, $"cxx{standard}-timings.json"), JsonSerializer.SerializeToUtf8Bytes(timings));
            }
            WorkspaceTrust.TakeBack(root);
            WaitFor(() => !service.IsReady && !service.Snapshots.Any() && selected.Decorations.PerformanceMarkers.Count == 0, "trust revocation clears compiler evidence");
            JsonElement unavailable = Unasked(window, client, McpTools.CppPerformance, new() { ["file"] = "semantic.cpp", ["analyze"] = true });
            Assert.DoesNotContain("findings", unavailable.EnumerateObject().Select(property => property.Name));

            PerformanceSnapshot? Current(string path) => service.Snapshots.FirstOrDefault(item => PathNames.Same(item.Context.File, path));
            void Capture(string scene)
            {
                if (standard == 23)
                {
                    ModuleSemanticIntegrationTests.Capture(window, scene);
                }
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(root);
        }

        void Execute(string[] arguments)
        {
            ProcessStartInfo command = ChildProcesses.Command(xmake!, arguments, root);
            command.Environment["XMAKE_STATS"] = "false";
            ChildResult result = Ui.Await(ChildProcesses.RunAsync(command, limit: AgentLimit), "the performance fixture's explicit Xmake step", AgentLimit);
            Assert.True(result.Succeeded, result.Output + result.Error);
        }
    }
}
