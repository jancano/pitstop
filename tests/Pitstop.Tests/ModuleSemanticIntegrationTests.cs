using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ModelContextProtocol.Client;
using Pitstop.App;
using Pitstop.App.Mcp;
using Pitstop.App.Run;
using Pitstop.App.Vcs;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Lsp;
using Pitstop.Modules;
using Pitstop.Tests.Debugging.Helpers;
using Pitstop.Text;
using Pitstop.Xmake;

namespace Pitstop.Tests;

public sealed class ModuleSemanticIntegrationTests : McpRig
{
    [AvaloniaFact]
    public void Inspects_compiler_evidence_and_autoimports_a_reexported_symbol()
    {
        string? xmake = Environment.GetEnvironmentVariable(XmakeService.ExecutableVariable);
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || xmake is null || !File.Exists(xmake) || llvm is null
            || !File.Exists(Path.Combine(llvm, "bin", "clang-scan-deps.exe")),
            "Requires Windows x64, PITSTOP_XMAKE set to Xmake 3.1.2 and PITSTOP_TEST_LLVM_MINGW set to LLVM-MinGW 23.1.6.");
        string root = PathNames.Canonical(TestFolders.Create("module-semantics-"));
        DeleteAtEnd(root);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Debuggees.Root, "tests", "CppWorkspaces", "module-semantics")))
        {
            File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
        }
        Configure(["f", "-m", "debug", "-p", "mingw", "--toolchain=llvm", $"--mingw={llvm}", $"--sdk={llvm}", "--require=no", "-y"]);
        using IDisposable asking = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        MainWindow window = AgentsWindow(root, languageServer: false);
        McpClient client = Await(Waiting.Apart(() => Start(["--mcp-attach", ProcessId])), "attach the Phase 11 MCP client");
        try
        {
            WaitFor(() => window.Session.Modules?.Semantics is not null, "current compiler module evidence");
            ModuleSemantics beforeBuild = window.Session.Modules!.Semantics!;
            ModuleProvider initial = Assert.Single(beforeBuild.Dependencies.Named("phase.evidence"));
            Assert.NotNull(beforeBuild.For(initial.Unit)?.Problem);
            Assert.Null(window.OpenFile(initial.Unit.Source));
            Assert.True(window.Perform(AppActions.InspectModuleApi));
            Window unavailable = Assert.Single(window.OwnedWindows, candidate => candidate.Title?.StartsWith("Module API", StringComparison.Ordinal) == true);
            Capture(unavailable, "unavailable-module-api");
            unavailable.Close();
            BuildOutcome build = Ui.Await(window.BuildAsync(), "explicit build of module artifacts", AgentLimit);
            Assert.True(build.Succeeded, string.Join('\n', build.Output));
            WaitFor(() => window.Session.Modules?.Semantics is { } built && built != beforeBuild, "source analysis to use the built module artifacts");
            Configure(["run", "consumer"]);
            ModuleSemantics semantics = window.Session.Modules!.Semantics!;
            ModuleProvider provider = Assert.Single(semantics.Dependencies.Named("phase.evidence"));
            ModuleUnitSemantics source = Assert.IsType<ModuleUnitSemantics>(semantics.For(provider.Unit));
            Assert.Null(source.Problem);
            Assert.True(source.DirectivesComplete);
            Assert.Contains(source.Directives, directive => directive.Kind == ModuleDirectiveKind.GlobalFragment);
            Assert.Equal("phase.evidence:surface", Assert.Single(semantics.Reexports(provider.Unit)).Name);
            Assert.Equal(2, semantics.Implementations(provider).Count());
            ModuleApiSymbol[] api = [.. semantics.Api(provider)];
            Assert.Contains(api, entry => entry.Symbol is { Name: "hidden", Visibility: ModuleSymbolVisibility.Internal });
            Assert.Contains(api, entry => entry is { Reexported: true, Symbol: { Name: "twice", Visibility: ModuleSymbolVisibility.Exported } });
            Assert.Equal(2, api.Where(entry => entry.Symbol.Name == "overload").Select(entry => entry.Symbol.LinkageIdentity).Distinct().Count());
            ModuleApiSymbol total = Assert.Single(api, entry => entry.Symbol.Name == "total");
            Assert.Equal("total.cpp", Path.GetFileName(Assert.Single(semantics.Definitions(total)).Source.Unit.Source));
            ModuleSemanticAnalyzer indexer = new();
            ModuleSemantics cold = Ui.Await(indexer.ScanAsync(semantics.Dependencies, TestContext.Current.CancellationToken), "cold source analysis", AgentLimit);
            ModuleSemantics warm = Ui.Await(indexer.ScanAsync(semantics.Dependencies, TestContext.Current.CancellationToken), "warm source analysis", AgentLimit);
            Assert.True(warm.ReusedAsts > 0);
            Assert.Equal(cold.Api(provider).Select(entry => entry.Symbol), warm.Api(provider).Select(entry => entry.Symbol));

            JsonElement answer = Unasked(window, client, McpTools.ModuleSemantics,
                new() { ["name"] = "phase.evidence", ["query"] = "twice", ["limit"] = 1 });
            Assert.Equal("phase_api::twice", Assert.Single(answer.GetProperty("symbols").EnumerateArray()).GetProperty("qualifiedName").GetString());
            Assert.True(answer.GetProperty("truncated").GetBoolean());
            JsonElement rename = Unasked(window, client, McpTools.ModuleRenamePlan,
                new() { ["name"] = "phase.evidence", ["newName"] = "phase.probed", ["limit"] = 1 });
            Assert.Equal("phase.probed", rename.GetProperty("newName").GetString());
            Assert.True(rename.GetProperty("fileCount").GetInt32() > 1);
            Assert.Single(rename.GetProperty("files").EnumerateArray());
            Assert.Contains("export module phase.evidence;", File.ReadAllText(provider.Unit.Source), StringComparison.Ordinal);
            foreach (string invalid in new[] { "std.compat", "std14", "phase.standalone", "class" })
            {
                JsonElement refused = Unasked(window, client, McpTools.ModuleRenamePlan,
                    new() { ["name"] = "phase.evidence", ["newName"] = invalid });
                Assert.False(refused.TryGetProperty("files", out _));
            }

            Assert.Null(window.OpenFile(provider.Unit.Source));
            Assert.True(window.Perform(AppActions.InspectModuleApi));
            Window dialog = Assert.Single(window.OwnedWindows, candidate => candidate.Title?.StartsWith("Module API", StringComparison.Ordinal) == true);
            Capture(dialog, "module-api");
            ListBox list = Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>(), item => item.Name == "ModuleApiSymbols");
            ComboBox visible = Assert.Single(dialog.GetVisualDescendants().OfType<ComboBox>(), filter => filter.Items.Contains("Internal"));
            visible.SelectedItem = "Internal";
            Capture(dialog, "internal-module-api");
            visible.SelectedItem = "Re-exported";
            Capture(dialog, "reexported-module-api");
            visible.SelectedIndex = 0;
            list.SelectedItem = Assert.Single(list.Items.OfType<ModuleApiSymbol>(), item => item.Symbol.Name == "total");
            Ui.ClickButton(dialog, "Go to Definition");
            Assert.Equal("total.cpp", Path.GetFileName(window.EditorArea.Active?.Path));
            Assert.Null(window.OpenFile(provider.Unit.Source));
            window.ShowModuleGraph(provider);
            Capture(window, "advanced-module-graph");
            OpenDocument opened = window.EditorArea.Active!;
            int originalEnd = opened.Text.Snapshot.Length;
            window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(originalEnd, 0, "// saved API locations are stale\n")]);
            Assert.True(window.Perform(AppActions.InspectModuleApi));
            Window staleApi = Assert.Single(window.OwnedWindows, item => item.Title?.StartsWith("Module API", StringComparison.Ordinal) == true);
            ListBox staleList = Assert.Single(staleApi.GetVisualDescendants().OfType<ListBox>(), item => item.Name == "ModuleApiSymbols");
            staleList.SelectedItem = Assert.Single(staleList.Items.OfType<ModuleApiSymbol>(), item => item.Symbol.Name == "total");
            Capture(staleApi, "stale-module-api");
            staleApi.Close();
            window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(originalEnd, opened.Text.Snapshot.Length - originalEnd, "")]);

            string consumerPath = Path.Combine(root, "consumer.cpp");
            Assert.Null(window.OpenFile(consumerPath));
            string duplicated = File.ReadAllText(consumerPath);
            TranslationUnit consumerUnit = Assert.Single(semantics.Dependencies.UnitsFor(consumerPath));
            Assert.Single(ModuleImportOrganization.DuplicateImports(semantics, consumerUnit, duplicated));
            Assert.True(window.Perform(AppActions.OrganizeModuleImports));
            Ui.WaitFor(() => window.OwnedWindows.Any(item => item.Title == "Review Duplicate Module Imports"), "the import organization preview", AgentLimit);
            Window imports = Assert.Single(window.OwnedWindows, item => item.Title == "Review Duplicate Module Imports");
            Capture(imports, "duplicate-import-preview");
            imports.Close();

            string unimported = Path.Combine(root, "unimported.cpp");
            Assert.Null(window.OpenFile(unimported));
            Ui.WaitFor(() => window.Session.Cpp?.For(window.EditorArea.Active!)?.Lsp is not null, "clangd to attach", AgentLimit);
            TextSnapshot original = window.EditorArea.Active!.Text.Snapshot;
            int replacement = original.ToString().IndexOf("legacy_value()", StringComparison.Ordinal);
            window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(replacement, "legacy_value()".Length, "phase_api::twice(3)")]);
            OpenDocument importing = window.EditorArea.Active!;
            int end = replacement + "phase_api::twice".Length;
            window.EditorArea.CodeEditor.GoTo(importing.Text.Snapshot.GetPosition(end));
            Ui.WaitFor(() => window.Session.Cpp?.For(importing) is { HasDiagnostics: true } cpp
                && cpp.Diagnostics.Any(diagnostic => diagnostic.Code == "undeclared_var_use"), "clangd to diagnose the unresolved symbol", AgentLimit);
            const string importTitle = "Preview import phase.evidence;";
            Ui.Run(window, AppActions.QuickFix);
            Ui.WaitFor(() => window.Assist.Offered.Contains(importTitle), "the module import code action", AgentLimit);
            int choice = window.Assist.Offered.ToList().IndexOf(importTitle);
            for (int i = 0; i < choice; i++)
            {
                Ui.Press(window, "Down");
            }
            Ui.Press(window, "Enter");
            Ui.WaitFor(() => window.OwnedWindows.Any(dialog => dialog.Title == importTitle), "the import edit preview", AgentLimit);
            Window proposed = Assert.Single(window.OwnedWindows, dialog => dialog.Title == importTitle);
            Capture(proposed, "module-import-preview");
            proposed.Close();
            window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(end - "ce".Length, "ce".Length, "")]);
            TextSnapshot typed = window.EditorArea.Active.Text.Snapshot;
            window.EditorArea.CodeEditor.GoTo(typed.GetPosition(replacement + "phase_api::twi".Length));
            Ui.Run(window, AppActions.Complete);
            Ui.WaitFor(() => window.Assist.CompletionLabels.Any(label => label == "twice"), "verified module autoimport", AgentLimit);
            Ui.WaitFor(() => window.Assist.ItemDocumentation?.Contains("import phase.evidence;", StringComparison.Ordinal) == true,
                "completion documentation shows the confirmed module import", AgentLimit);
            Capture(window, "module-autoimport");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Ui.WaitFor(() => window.EditorArea.Active.Text.Snapshot.ToString().Contains("import phase.evidence;", StringComparison.Ordinal), "both completion edits", AgentLimit);
            string completed = window.EditorArea.Active.Text.Snapshot.ToString();
            string eol = window.EditorArea.Active.Text.LineEnding;
            Assert.Contains($"#include \"legacy.hpp\"{eol}import phase.evidence;{eol}", completed, StringComparison.Ordinal);
            Assert.Contains("return phase_api::twice(3);", completed, StringComparison.Ordinal);
            Assert.Equal(original.ToString(), File.ReadAllText(unimported));
            Assert.True(window.Perform(AppActions.Save));
            Ui.WaitFor(() => File.ReadAllText(unimported) == completed, "explicit save of the import", AgentLimit);
            Configure(["build", "-j", "2"]);
            Configure(["run", "consumer"]);

            ModuleProvider standalone = Assert.Single(semantics.Dependencies.Named("phase.standalone"));
            Assert.Equal("int", Assert.Single(warm.Api(standalone), entry => entry.Symbol.Name == "Size").Symbol.Signature);
            string header = Path.Combine(root, "legacy.hpp");
            string savedHeader = File.ReadAllText(header);
            File.WriteAllText(header, savedHeader.Replace("PITSTOP_HEADER_WIDE 0", "PITSTOP_HEADER_WIDE 1", StringComparison.Ordinal));
            ModuleSemantics changed = Ui.Await(indexer.ScanAsync(semantics.Dependencies, TestContext.Current.CancellationToken), "changed header analysis", AgentLimit);
            ModuleSemantics clean = Ui.Await(new ModuleSemanticAnalyzer().ScanAsync(semantics.Dependencies, TestContext.Current.CancellationToken),
                "clean analysis after a header edit", AgentLimit);
            Assert.Equal("long long", Assert.Single(changed.Api(standalone), entry => entry.Symbol.Name == "Size").Symbol.Signature);
            Assert.Equal(clean.Api(standalone).Select(entry => entry.Symbol), changed.Api(standalone).Select(entry => entry.Symbol));
            ModuleApiChanges change = Assert.IsType<ModuleApiChanges>(ModuleApiChanges.Compare(warm, changed, standalone));
            Assert.Equal("int", Assert.Single(change.Removed, symbol => symbol.QualifiedName == "Size").Signature);
            Assert.Equal("long long", Assert.Single(change.Added, symbol => symbol.QualifiedName == "Size").Signature);
            File.WriteAllText(header, savedHeader);

            WorkspaceTrust.TakeBack(root);
            WaitFor(() => window.Session.Modules?.Semantics is null, "revocation to clear semantic evidence");
            Assert.False(Unasked(window, client, McpTools.ModuleSemantics, new() { ["name"] = "phase.evidence" }).TryGetProperty("symbols", out _));
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            Gone(client);
            window.Close();
        }

        void Configure(string[] arguments)
        {
            ProcessStartInfo command = ChildProcesses.Command(xmake!, arguments, root);
            command.Environment["PATH"] = Path.Combine(llvm!, "bin") + Path.PathSeparator + command.Environment["PATH"];
            command.Environment["XMAKE_STATS"] = "false";
            ChildResult result = Ui.Await(ChildProcesses.RunAsync(command, limit: AgentLimit), "Xmake fixture operation", AgentLimit);
            Assert.True(result.Succeeded, result.Output + result.Error);
        }
    }

    [AvaloniaFact]
    public void Previews_and_applies_module_and_partition_renames_without_overwriting_a_newer_buffer()
    {
        string? xmake = Environment.GetEnvironmentVariable(XmakeService.ExecutableVariable);
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || xmake is null || !File.Exists(xmake) || llvm is null
            || !File.Exists(Path.Combine(llvm, "bin", "clang-scan-deps.exe")),
            "Requires Windows x64, PITSTOP_XMAKE set to Xmake 3.1.2 and PITSTOP_TEST_LLVM_MINGW set to LLVM-MinGW 23.1.6.");
        foreach (string name in new[] { "evidence", "surface", "internal" })
        {
            bool partition = name != "evidence";
            string root = PathNames.Canonical(TestFolders.Create("module-rename-"));
            DeleteAtEnd(root);
            foreach (string file in Directory.EnumerateFiles(Path.Combine(Debuggees.Root, "tests", "CppWorkspaces", "module-semantics")))
            {
                File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
            }
            Run(["f", "-m", "debug", "-p", "mingw", "--toolchain=llvm", $"--mingw={llvm}", $"--sdk={llvm}", "--require=no", "-y"]);
            Run(["build", "-j", "2"]);
            using IDisposable asking = WorkspaceTrust.Ask(root);
            WorkspaceTrust.Trust(root);
            MainWindow window = AgentsWindow(root, languageServer: false);
            string subject = Path.Combine(root, $"{name}.cppm");
            string action = partition ? AppActions.RenamePartition : AppActions.RenameModule;
            string replacement = name switch { "evidence" => "phase.renamed", "surface" => "published", _ => "local" };
            try
            {
                WaitFor(() => window.Session.Modules?.Semantics is not null, "compiler evidence for the rename");
                Assert.Null(window.OpenFile(subject));
                OpenDocument document = window.EditorArea.Active!;
                string saved = File.ReadAllText(subject);
                Window stale = Preview();
                if (!partition)
                {
                    int unsavedAt = document.Text.Snapshot.Length;
                    window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(unsavedAt, 0, "// unsaved\n")]);
                    Ui.ClickButton(stale, "Apply Rename");
                    Ui.WaitFor(() => stale.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Name == "ModuleRenameStatus"
                        && block.Text?.Contains("changed", StringComparison.Ordinal) == true), "rejection of the stale module edit", AgentLimit);
                    Assert.EndsWith("// unsaved", document.Text.Snapshot.ToString().TrimEnd(), StringComparison.Ordinal);
                    Assert.Equal(saved, File.ReadAllText(subject));
                    stale.Close();
                    window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(unsavedAt, document.Text.Snapshot.Length - unsavedAt, "")]);
                    stale = Preview();
                }
                Capture(stale, name switch { "evidence" => "module-rename", "surface" => "partition-rename", _ => "internal-partition-rename" });
                Ui.ClickButton(stale, "Apply Rename");
                Ui.WaitFor(() => !stale.IsVisible, "confirmed rename to apply", AgentLimit);
                Assert.Equal(saved, File.ReadAllText(subject));
                document.Save();
                Ui.WaitFor(() => File.ReadAllText(subject).Contains(replacement, StringComparison.Ordinal), "explicit save of the active source", AgentLimit);
                string primary = File.ReadAllText(Path.Combine(root, "evidence.cppm"));
                Assert.Contains("namespace phase_api", primary, StringComparison.Ordinal);
                Assert.Contains(name switch { "evidence" => "export module phase.renamed;", "surface" => "export import :published;", _ => "export import :surface;" },
                    primary, StringComparison.Ordinal);
                if (name == "internal")
                {
                    Assert.Contains("import :local;", File.ReadAllText(Path.Combine(root, "total.cpp")), StringComparison.Ordinal);
                }
                Assert.Contains("export module phase.standalone;", File.ReadAllText(Path.Combine(root, "standalone.cppm")), StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
                WorkspaceTrust.TakeBack(root);
            }
            Ui.Settle();
            Run(["clean", "-a"]);
            Run(["build", "-j", "2"]);
            Run(["run", "consumer"]);

            Window Preview()
            {
                Assert.True(window.Perform(action));
                Window dialog = Assert.Single(window.OwnedWindows, item => item.Title == (partition ? "Rename Partition" : "Rename Module"));
                TextBox nameField = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(), field => field.Name == "ModuleRenameName");
                Ui.WaitFor(() => nameField.IsFocused && nameField.SelectedText == nameField.Text,
                    () => $"the current name to be selected in {dialog.Title} (focused={nameField.IsFocused}, selected={nameField.SelectedText})",
                    TimeSpan.FromSeconds(12));
                Assert.Empty(dialog.GetVisualDescendants().OfType<DiffView>());
                dialog.KeyTextInput(replacement);
                Assert.Equal(replacement, nameField.Text);
                Ui.ClickButton(dialog, "Next");
                Ui.WaitFor(() => dialog.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "Apply Rename") && button.IsEnabled)
                    || dialog.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Name == "ModuleRenameStatus"
                        && block.Text?.Contains("incomplete", StringComparison.OrdinalIgnoreCase) == true), "computing the multi-file preview", AgentLimit);
                ListBox affected = Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "ModuleRenameFiles");
                ModuleRenameFile selected = Assert.IsType<ModuleRenameFile>(affected.SelectedItem);
                DiffView diff = Assert.Single(dialog.GetVisualDescendants().OfType<DiffView>());
                Assert.Equal(selected.Path, diff.Source);
                Assert.False(diff.IsEditable);
                Assert.NotEmpty(diff.Hunks);
                Assert.Contains(replacement, diff.Compared.Text.ToString(), StringComparison.Ordinal);
                if (affected.ItemCount > 1)
                {
                    affected.SelectedIndex = 1;
                    ModuleRenameFile next = Assert.IsType<ModuleRenameFile>(affected.SelectedItem);
                    Ui.WaitFor(() => dialog.GetVisualDescendants().OfType<DiffView>().Any(view => view.Source == next.Path),
                        "the read-only comparison of the second affected file", AgentLimit);
                }
                return dialog;
            }

            void Run(string[] arguments)
            {
                ProcessStartInfo start = ChildProcesses.Command(xmake!, arguments, root);
                start.Environment["PATH"] = Path.Combine(llvm!, "bin") + Path.PathSeparator + start.Environment["PATH"];
                start.Environment["XMAKE_STATS"] = "false";
                ChildResult result = Ui.Await(ChildProcesses.RunAsync(start, limit: AgentLimit), "Xmake rename validation", AgentLimit);
                Assert.True(result.Succeeded, result.Output + result.Error);
            }
        }
    }

    internal static void Capture(Window window, string scene)
    {
        if (Environment.GetEnvironmentVariable("PITSTOP_TEST_MODULE_SEMANTIC_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }
        Directory.CreateDirectory(folder);
        ThemeVariant? previous = window.RequestedThemeVariant;
        foreach ((string name, ThemeVariant theme) in new[] { ("light", ThemeVariant.Light), ("dark", ThemeVariant.Dark) })
        {
            window.RequestedThemeVariant = theme;
            Ui.Settle();
            using WriteableBitmap frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Module UI did not render.");
            frame.Save(Path.Combine(folder, $"{scene}-{name}.png"), PngBitmapEncoderOptions.Default);
        }
        window.RequestedThemeVariant = previous;
    }

    [AvaloniaFact]
    public void Switches_a_shared_file_between_real_compilation_targets_with_unsaved_text()
    {
        string? xmake = Environment.GetEnvironmentVariable(XmakeService.ExecutableVariable);
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || xmake is null || !File.Exists(xmake) || llvm is null
            || !File.Exists(Path.Combine(llvm, "bin", "clang-scan-deps.exe")), "Requires the configured Windows x64 Xmake and LLVM-MinGW reference profile.");
        string root = PathNames.Canonical(TestFolders.Create("module-analysis-contexts-"));
        DeleteAtEnd(root);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Debuggees.Root, "tests", "CppWorkspaces", "module-analysis-contexts")))
        {
            File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
        }
        ProcessStartInfo start = ChildProcesses.Command(xmake!, ["f", "-m", "debug", "-p", "mingw", "--toolchain=llvm", $"--mingw={llvm}", $"--sdk={llvm}", "--require=no", "-y"], root);
        start.Environment["XMAKE_STATS"] = "false";
        ChildResult configured = Ui.Await(ChildProcesses.RunAsync(start, limit: AgentLimit), "Xmake context fixture configuration", AgentLimit);
        Assert.True(configured.Succeeded, configured.Output + configured.Error);
        using IDisposable asking = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        MainWindow window = AgentsWindow(root, languageServer: false);
        try
        {
            string path = Path.Combine(root, "shared.cpp");
            Assert.Null(window.OpenFile(path));
            OpenDocument file = window.EditorArea.Active!;
            WaitFor(() => window.Session.Cpp?.For(file)?.Lsp is not null && window.TargetFrameworkShown == "alpha"
                && window.Session.Modules?.Snapshot?.IsComplete == true, "the default analysis target");
            LspDocument original = window.Session.Cpp!.For(file)!.Lsp!;
            window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(file.Text.Snapshot.Length, 0, "// unsaved shared source\n")]);
            TextSnapshot overlay = file.Text.Snapshot;
            string database = window.Session.Xmake!.Snapshot!.CompilationDatabases!.Authoritative;
            string raw = File.ReadAllText(database);
            Assert.True(window.Perform(AppActions.CppAnalysisContext));
            Window chooser = Assert.Single(window.OwnedWindows, item => item.Title == "C++ Analysis Context");
            ListBox targets = Assert.Single(chooser.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "CppAnalysisTargets");
            Assert.Equal(0, targets.SelectedIndex);
            targets.SelectedIndex = 1;
            Ui.Settle();
            ListBoxItem beta = Assert.Single(targets.GetVisualDescendants().OfType<ListBoxItem>(), row => row.IsSelected);
            Assert.Contains(beta.GetVisualDescendants().OfType<TextBlock>(), label => label.Text == "beta");
            TextBox command = Assert.Single(chooser.GetVisualDescendants().OfType<TextBox>(), field => field.Name == "CppAnalysisCommand");
            Assert.False(command.IsEffectivelyVisible);
            Ui.Click(Assert.Single(chooser.GetVisualDescendants().OfType<Button>(), button => button.Name == "CppAnalysisCommandDetails"));
            Assert.True(command.IsEffectivelyVisible);
            Assert.True(command.IsReadOnly);
            Assert.Contains("shared.cpp", command.Text, StringComparison.OrdinalIgnoreCase);
            Capture(chooser, "compilation-context");
            long choosing = Stopwatch.GetTimestamp();
            Ui.ClickButton(chooser, "Use Context");
            WaitFor(() => window.TargetFrameworkShown == "beta" && window.Session.Cpp!.For(file) is { HasDiagnostics: true, Lsp: { } lsp }
                && !ReferenceEquals(lsp, original), "the alternate clangd context and replay of the unsaved buffer");
            if (Environment.GetEnvironmentVariable("PITSTOP_TEST_MODULE_SEMANTIC_SHOTS") is { Length: > 0 } capture)
            {
                File.WriteAllText(Path.Combine(capture, "context-timing.json"),
                    JsonSerializer.Serialize(new { switchToDiagnosticsSeconds = Stopwatch.GetElapsedTime(choosing).TotalSeconds }));
            }
            Assert.Same(overlay, file.Text.Snapshot);
            Assert.Equal(raw, File.ReadAllText(database));
            Assert.Equal("debug", window.Session.Xmake!.Snapshot!.Configuration.Mode);
            window.EditorArea.CodeEditor.GoTo(new(5, "int main() { return shared_".Length));
            Ui.Run(window, AppActions.Complete);
            Ui.WaitFor(() => window.Assist.CompletionLabels.Any(label => label.Contains("shared_beta", StringComparison.Ordinal)),
                "completion against the second target's provider", AgentLimit);
            Assert.DoesNotContain(window.Assist.CompletionLabels, label => label.Contains("shared_alpha", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(root);
        }
    }
}
