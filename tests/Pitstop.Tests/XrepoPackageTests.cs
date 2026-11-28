using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Pitstop.App;
using Pitstop.App.Explorer;
using Pitstop.App.Run;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Lsp;
using Pitstop.Modules;
using Pitstop.Modules.Performance;
using Pitstop.ProjectSystem;
using Pitstop.Text;
using Pitstop.Xmake;

namespace Pitstop.Tests;

[Collection(Alone.Name)]
public sealed class XrepoPackageTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    [AvaloniaFact]
    public void Local_recipe_options_and_target_bindings_are_applied_through_the_package_manager()
    {
        string? xmake = Environment.GetEnvironmentVariable("PITSTOP_XMAKE");
        string? llvm = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipUnless(OperatingSystem.IsWindows() && File.Exists(xmake) && Directory.Exists(llvm),
            "Set PITSTOP_XMAKE and PITSTOP_TEST_LLVM_MINGW to the Windows reference tools.");
        string root = TestFolders.Create("xrepo-");
        string workspace = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        string repo = Directory.CreateDirectory(Path.Combine(root, "repo")).FullName;
        string binary = Directory.CreateDirectory(Path.Combine(root, "binary")).FullName;
        string recipe = Directory.CreateDirectory(Path.Combine(repo, "packages", "p", "pitstop-probe")).FullName;
        string baseRecipe = Directory.CreateDirectory(Path.Combine(repo, "packages", "p", "pitstop-base")).FullName;
        TestFolders.Write(baseRecipe, "xmake.lua", """
            package("pitstop-base")
                set_kind("library", {headeronly = true})
                on_install(function (package)
                    io.writefile(path.join(package:installdir("include"), "pitstop_package_base.hpp"), "#define PITSTOP_BASE 7")
                end)
            package_end()
            """);
        TestFolders.Write(recipe, "xmake.lua", """
            package("pitstop-probe")
                set_kind("library", {headeronly = true})
                set_description("A configurable local fixture header")
                set_license("MIT")
                set_homepage("https://example.com/pitstop-probe")
                add_deps("pitstop-base")
                add_versions("1.1.0", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")
                add_versions("1.2.0", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")
                add_configs("extra", {default = false, type = "boolean"})
                on_install(function (package)
                    if os.getenv("PITSTOP_TEST_XREPO_SHOTS") then
                        local marker = os.getenv("PITSTOP_TEST_XREPO_INSTALL_MARKER")
                        io.writefile(marker, "Installing")
                        for _ = 1, 600 do
                            if os.isfile(marker .. ".release") then break end
                            os.sleep(50)
                        end
                    end
                    io.writefile(path.join(package:installdir("include"), "pitstop_probe.hpp"),
                                 package:config("extra") and "#include <pitstop_package_base.hpp>\ninline constexpr int pitstop_package_answer() { return PITSTOP_BASE; }"
                                    or "inline constexpr int pitstop_package_answer() { return 4; }")
                end)
            package_end()
            """);
        TestFolders.Write(repo, "pitstop-catalog.json", """
            {"packages":[{"name":"pitstop-probe","description":"Configurable fixture header","kind":"library",
              "platforms":["mingw"],"license":"MIT","tags":["fixture"]}]}
            """);
        const string original = """
            -- Keep this comment and the existing build settings.
            set_languages("cxx23")
            set_policy("network.mode", "private")
            add_requires("pitstop-base")
            target("consumer")
                set_kind("binary")
                add_files("main.cpp")
            target_end()
            target("second")
                set_kind("binary")
                add_files("main.cpp")
            target_end()
            """;
        string script = TestFolders.Write(workspace, "xmake.lua", original);
        string consumerFile = TestFolders.Write(workspace, "main.cpp", """
            #include <pitstop_probe.hpp>
            static_assert(pitstop_package_answer() == 7);
            int main() {}
            """);
        string userDatabase = TestFolders.Write(workspace, "compile_commands.json", "[]");
        using IDisposable trusted = WorkspaceTrust.Ask(workspace);
        WorkspaceTrust.Trust(workspace);
        Dictionary<string, string> environment = new()
        {
            ["XMAKE_GLOBALDIR"] = Path.Combine(root, "global"),
            ["XMAKE_PKG_INSTALLDIR"] = Path.Combine(root, "packages"),
            ["XMAKE_TMPDIR"] = Path.Combine(root, "tmp"),
            ["XMAKE_MAIN_REPO"] = repo.Replace(Path.DirectorySeparatorChar, '/'),
            ["XMAKE_BINARY_REPO"] = binary.Replace(Path.DirectorySeparatorChar, '/'),
            ["PITSTOP_TEST_XREPO_INSTALL_MARKER"] = Path.Combine(workspace, "installing.txt"),
        };
        Dictionary<string, string?> previous = environment.Keys.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        MainWindow? window = null;
        try
        {
            foreach ((string name, string value) in environment)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
            ProcessStartInfo configure = ChildProcesses.Command(xmake!,
                ["f", "-p", "mingw", "--toolchain=llvm", $"--mingw={llvm}", $"--sdk={llvm}", "--require=no", "-y"], workspace);
            configure.Environment["XMAKE_STATS"] = "false";
            ChildResult configured = Ui.Await(ChildProcesses.RunAsync(configure, limit: Limit, cancel: TestContext.Current.CancellationToken), "Xmake config", Limit);
            Assert.True(configured.Succeeded, configured.Output + configured.Error);
            window = new MainWindow(managedDevelopment: false) { Width = 1280, Height = 850, Autosaves = false, StartsLanguageServer = false };
            window.Show();
            Ui.Await(window.OpenFolder(workspace), "open the consumer");
            Ui.WaitFor(() => window.Session.Xmake is { Snapshot: not null, IsEvaluating: false }, "evaluated consumer", Limit);
            Assert.Null(window.OpenFile(consumerFile));
            OpenDocument document = window.EditorArea.Active!;
            Assert.True(window.Perform(AppActions.NativePackages));
            Window dialog = Assert.Single(window.OwnedWindows, owned => owned.Title == "Xrepo Package Manager");
            Ui.Click(Button("Refresh Catalog"));
            ListBox catalog = List("Xrepo packages");
            Ui.WaitFor(() => catalog.Items.OfType<NativeCatalogPackage>().Any(package => package.Name == "pitstop-probe"), "offline catalog fixture", Limit);
            CaptureView(dialog, "browse");
            Expander filterPanel = Section("Catalog filters");
            filterPanel.IsExpanded = true;
            Ui.Settle();
            TextBox search = dialog.GetVisualDescendants().OfType<TextBox>().Single(box => box.PlaceholderText == "Search Xrepo packages");
            search.Text = "Configurable fixture";
            ComboBox category = Field("Category");
            category.SelectedItem = "library";
            Field("Repository").SelectedItem = "xmake-repo";
            Field("Platform").SelectedItem = "mingw";
            Field("License").SelectedItem = "MIT";
            Field("Tag").SelectedItem = "fixture";
            Assert.Equal("pitstop-probe", Assert.Single(catalog.Items.OfType<NativeCatalogPackage>()).Name);
            CaptureView(dialog, "search");
            filterPanel.IsExpanded = false;
            NativeCatalogPackage selected = catalog.Items.OfType<NativeCatalogPackage>().Single(package => package.Name == "pitstop-probe");
            catalog.SelectedItem = selected;
            Ui.Click(Button("Read Package Details"));
            ListBox consumers = List("Consuming targets");
            Ui.WaitFor(() => consumers.ItemCount == 2, "evaluated package metadata and targets", Limit);
            CaptureView(dialog, "details");
            ComboBox versions = dialog.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetLabeledBy(box) is TextBlock { Text: "Recipe versions" });
            Assert.Contains("1.1.0", versions.Items);
            Assert.Contains("1.2.0", versions.Items);
            versions.IsDropDownOpen = true;
            CaptureView(dialog, "versions");
            versions.IsDropDownOpen = false;
            ComboBox extra = dialog.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetLabeledBy(box) is TextBlock { Text: "extra" });
            extra.SelectedIndex = 1;
            extra.IsDropDownOpen = true;
            CaptureView(dialog, "configuration");
            extra.IsDropDownOpen = false;
            consumers.SelectedItems!.Add("consumer");
            consumers.SelectedItems!.Add("second");
            CaptureView(dialog, "targets");
            Ui.Click(Button("Preview Add"));
            TextBox plan = dialog.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetName(box) == "Xmake package change preview");
            Assert.Contains("add_requires", plan.Text, StringComparison.Ordinal);
            Assert.Contains("alias = [=[pitstop-probe]=]", plan.Text, StringComparison.Ordinal);
            Assert.Contains("target([=[second]=])", plan.Text, StringComparison.Ordinal);
            Assert.Contains("[ [=[extra]=] ] = true", plan.Text, StringComparison.Ordinal);
            Assert.Equal(original, File.ReadAllText(script));
            Capture(dialog);
            Button cancelOperation = Button("Cancel Operation");
            Ui.Click(Button("Apply and Restore"), settle: !Capturing);
            if (Capturing)
            {
                try
                {
                    Ui.PumpUntil(() => File.Exists(Path.Combine(workspace, "installing.txt")) && cancelOperation.IsEnabled,
                        "the real package install hook to start", Limit);
                    CaptureView(dialog, "installing", whileBusy: true);
                }
                finally
                {
                    TestFolders.Write(workspace, "installing.txt.release", "");
                }
            }
            Ui.WaitFor(() => window.Session.Xmake is { IsEvaluating: false, Snapshot: { } ready } &&
                ready.Targets.All(target => target.Packages.Any(package => package.Name == "pitstop-probe")),
                "the refreshed target bindings", Limit);
            Assert.StartsWith(original, File.ReadAllText(script), StringComparison.Ordinal);
            Assert.Equal("[]", File.ReadAllText(userDatabase));
            Ui.WaitFor(() => Status().Text == "Xmake completed the package operation.", "successful package restore", Limit);
            CaptureView(dialog, "success");
            Expander installed = dialog.GetVisualDescendants().OfType<Expander>()
                .Single(section => Equals(section.Header, "Installed for this project"));
            installed.IsExpanded = true;
            Ui.Settle();
            ListBox bindings = List("Installed package bindings");
            Ui.WaitFor(() => bindings.Items.OfType<NativePackageInstallation>().Count(package => package.Name == "pitstop-probe") == 2,
                "both installed target bindings", Limit);
            ComboBox targetFilter = dialog.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetLabeledBy(box) is TextBlock { Text: "Target filter" });
            targetFilter.SelectedItem = "second";
            NativePackageInstallation installation = Assert.Single(bindings.Items.OfType<NativePackageInstallation>(), package => package.Name == "pitstop-probe");
            Assert.Equal("second", installation.Target);
            string installedHeader = Path.Combine(installation.Directory, "include", "pitstop_probe.hpp");
            Assert.True(File.Exists(installedHeader));
            Assert.True(ReadOnlyFiles.Holds(installedHeader));
            Assert.False(ReadOnlyFiles.Holds(consumerFile));
            Assert.NotNull(ExplorerNode.KeptOut(installation.Directory));
            bindings.SelectedItem = installation;
            Ui.Click(Button("List Installed Files"));
            ListBox files = List("Installed package files");
            Ui.WaitFor(() => files.ItemCount > 0, "files from the manifested installation", Limit);
            CaptureView(dialog, "installed", installed);
            files.SelectedItem = files.Items.Single(file => file?.ToString()?.Contains("pitstop_probe.hpp", StringComparison.Ordinal) == true);
            Ui.Click(Button("Open Package File"));
            Assert.Equal(installedHeader, window.EditorArea.Active!.Path, PathNames.Comparer);
            Assert.True(window.EditorArea.Active.Text.IsReadOnly);
            Assert.Null(window.OpenFile(consumerFile));
            if (Capturing)
            {
                ExplorerTree tree = window.ExplorerView.Tree;
                Ui.WaitFor(() => tree.Rows.Any(row => row.Kind == NodeKind.XmakeTarget && row.Name == "consumer"),
                    "the consuming target in Explorer", Limit);
                tree.Expand(Assert.Single(tree.Rows, row => row.Kind == NodeKind.XmakeTarget && row.Name == "consumer"));
                tree.Expand(Assert.Single(tree.Rows, row => row.Kind == NodeKind.Dependencies));
                Assert.Contains(tree.Rows, row => row.Name == "pitstop-probe" && row.Detail?.Contains("1.2.0", StringComparison.Ordinal) == true);
                CaptureView(window, "explorer");
            }
            if (File.Exists(Environment.GetEnvironmentVariable("PITSTOP_CLANGD")))
            {
                Ui.WaitFor(() => window.Session.Cpp?.For(document) is { Lsp: not null, HasDiagnostics: true } language &&
                    !language.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error),
                    "clangd diagnostics refreshed after restoring the dependency", Limit);
                LspDocument lsp = window.Session.Cpp!.For(document)!.Lsp!;
                int symbol = document.Text.Snapshot.ToString().IndexOf("pitstop_package_answer", StringComparison.Ordinal);
                (CompletionList? completion, _) = Ui.Await(lsp.CompletionAsync(symbol + 8, null), "complete the installed header symbol");
                Assert.Contains(completion!.Items, item => item.Label.Contains("pitstop_package_answer", StringComparison.Ordinal));
                Assert.Contains(Ui.Await(lsp.DefinitionAsync(symbol), "navigate to the installed header"),
                    location => location.Uri.EndsWith("pitstop_probe.hpp", StringComparison.Ordinal));
                if (Capturing)
                {
                    window.EditorArea.CodeEditor.GoTo(document.Text.Snapshot.GetPosition(symbol + 8));
                    Ui.Run(window, AppActions.Complete);
                    Ui.WaitFor(() => window.Assist.CompletionLabels.Any(label => label.Contains("pitstop_package_answer", StringComparison.Ordinal)),
                        "the visible clangd completion for the installed header", Limit);
                    CaptureView(window, "clangd-completion");
                    Ui.Press(window, "Escape");
                }
            }
            BuildOutcome build = Ui.Await(window.BuildAsync(), "compile real Xrepo header with configured value", Limit);
            Assert.True(build.Succeeded, string.Join('\n', build.Output));
            XmakeWorkspace bound = window.Session.Xmake!.Snapshot!;
            Assert.Contains(bound.DeclaredPackages, declaration => declaration.Name == "pitstop-probe" && declaration.Alias == "pitstop-probe");
            NativePackageGraph graph = Ui.Await(new XrepoService().ReadProjectGraphAsync(bound, TestContext.Current.CancellationToken),
                "read the graph with a dependency also declared directly", Limit);
            Assert.Contains(graph.Packages, package => package.Name == "pitstop-probe" && package.IsDirect && package.Dependencies.Contains("pitstop-base"));
            Assert.Contains(graph.Packages, package => package.Name == "pitstop-base" && package.IsDirect);
            XmakeScriptEdit update = XmakeProjectEdits.ChangePackageConstraint(bound, selected, "1.1.0",
                bound.Targets.Single(target => target.Name == "consumer"));
            Assert.Contains("pitstop-probe 1.1.0", update.Addition, StringComparison.Ordinal);
            Assert.Contains("[ [=[extra]=] ] = true", update.Addition, StringComparison.Ordinal);
            Assert.Contains("target([=[second]=])", update.Addition, StringComparison.Ordinal);
            update.Apply(update.Addition);
            XmakeScriptEdit locking = XmakeProjectEdits.EnablePackageLock(bound);
            locking.Apply(locking.Addition);
            XmakeWorkspace snapshot = window.Session.Xmake!.Snapshot!;
            Ui.Await(new XrepoService().RestoreAsync(snapshot, TestContext.Current.CancellationToken), "write the Xmake lockfile", Limit);
            Ui.WaitFor(() => window.Session.Xmake?.Snapshot is { PackageLockEnabled: true } locked &&
                locked.PackageLocks.Any(package => package.Key.StartsWith("xmake-repo@pitstop-probe 1.1.0#", StringComparison.Ordinal) &&
                    package.Version == "1.1.0"),
                "Xmake lock entries for the active target configuration", Limit);
            snapshot = window.Session.Xmake.Snapshot!;
            Assert.True(window.Perform(AppActions.NativePackages));
            dialog = Assert.Single(window.OwnedWindows, owned => owned.Title == "Xrepo Package Manager");
            Ui.Click(Button("Refresh Catalog"));
            catalog = List("Xrepo packages");
            Ui.WaitFor(() => catalog.Items.OfType<NativeCatalogPackage>().Any(package => package.Name == "pitstop-probe"), "catalog after version change", Limit);
            catalog.SelectedItem = catalog.Items.OfType<NativeCatalogPackage>().Single(package => package.Name == "pitstop-probe");
            Expander updatePanel = Section("Updates");
            updatePanel.IsExpanded = true;
            Ui.Settle();
            Ui.Click(Button("Check for Updates"));
            ListBox offers = List("Package update candidates");
            Ui.WaitFor(() => offers.Items.OfType<NativePackageUpdate>().Any(offer => offer.Declaration.Name == "pitstop-probe"),
                "Xmake update evidence", Limit);
            NativePackageUpdate offer = Assert.Single(offers.Items.OfType<NativePackageUpdate>(), row => row.Declaration.Name == "pitstop-probe");
            Assert.Equal(NativePackageUpdateStatus.ConstraintChangeNeeded, offer.Status);
            Assert.Equal("1.1.0", offer.LockedVersion);
            Assert.Equal("1.2.0", offer.RecipeVersion);
            CaptureView(dialog, "updates", updatePanel);
            updatePanel.IsExpanded = false;
            Expander graphPanel = Section("Dependency graph");
            graphPanel.IsExpanded = true;
            Ui.Settle();
            Ui.Click(Button("Read Project Dependency Graph"));
            Ui.WaitFor(() => Status().Text?.StartsWith("Xmake reported", StringComparison.Ordinal) == true,
                "project dependency graph ready", Limit);
            CaptureView(dialog, "dependency-graph", graphPanel);
            graphPanel.IsExpanded = false;
            Expander sourcesPanel = Section("Package sources");
            sourcesPanel.IsExpanded = true;
            Ui.Settle();
            CaptureView(dialog, "sources", sourcesPanel);
            dialog.Close();
            XrepoService xrepo = new();
            string recipePath = Path.Combine(recipe, "xmake.lua");
            string fullRecipe = File.ReadAllText(recipePath);
            TestFolders.Write(recipe, "xmake.lua", string.Join('\n', fullRecipe.Split('\n')
                .Where(line => !line.Contains("add_versions(\"1.2.0\"", StringComparison.Ordinal))));
            XmakeScriptEdit range = XmakeProjectEdits.ChangePackageConstraint(snapshot, selected, "1.*",
                snapshot.Targets.Single(target => target.Name == "consumer"));
            range.Apply(range.Addition);
            Ui.Await(xrepo.RestoreAsync(snapshot, TestContext.Current.CancellationToken), "restore the existing version under a range", Limit);
            Ui.WaitFor(() => HasRangeLock("1.1.0"), "the range lock at the existing version", Limit);
            snapshot = window.Session.Xmake.Snapshot!;
            TestFolders.Write(recipe, "xmake.lua", fullRecipe);
            string lockPath = Path.Combine(workspace, "xmake-requires.lock");
            byte[] reviewedLock = File.ReadAllBytes(lockPath);
            NativePackageUpdate candidate = Assert.Single(Ui.Await(xrepo.InspectUpdatesAsync(snapshot, selected, TestContext.Current.CancellationToken),
                "resolve a newer package with the existing constraint and configuration", Limit), row => row.Declaration.Name == "pitstop-probe");
            Assert.Equal(NativePackageUpdateStatus.ResolverCandidate, candidate.Status);
            Assert.Equal("1.2.0", candidate.ResolvedVersion);
            Assert.Equal(new[] { "consumer", "second" }, candidate.Targets.ToArray());
            Assert.Equal(reviewedLock, File.ReadAllBytes(lockPath));
            Ui.Await(xrepo.UpgradeAsync(snapshot, TestContext.Current.CancellationToken), "perform the reviewed Xmake upgrade", Limit);
            Ui.WaitFor(() => HasRangeLock("1.2.0"), "the upgraded version in the unchanged range", Limit);
            BuildOutcome upgraded = Ui.Await(window.BuildAsync(), "build the upgraded configured package", Limit);
            Assert.True(upgraded.Succeeded, string.Join('\n', upgraded.Output));
            snapshot = window.Session.Xmake.Snapshot!;
            XmakeScriptEdit remove = XmakeProjectEdits.RemovePackageBindings(snapshot, selected,
                [snapshot.Targets.Single(target => target.Name == "consumer")]);
            Assert.Contains("target([=[consumer]=])", remove.Removed, StringComparison.Ordinal);
            Assert.DoesNotContain("target([=[consumer]=])", remove.Addition, StringComparison.Ordinal);
            Assert.Contains("target([=[second]=])", remove.Addition, StringComparison.Ordinal);
            remove.Apply(remove.Addition);
            Ui.WaitFor(() => window.Session.Xmake?.Snapshot?.Targets.Single(target => target.Name == "consumer").Packages.Length == 0,
                "the removed binding to disappear", Limit);
            Assert.Contains(window.Session.Xmake!.Snapshot!.Targets.Single(target => target.Name == "second").Packages,
                package => package.Name == "pitstop-probe");
            XmakeWorkspace partial = window.Session.Xmake.Snapshot;
            XmakeScriptEdit last = XmakeProjectEdits.RemovePackageBindings(partial, selected,
                [partial.Targets.Single(target => target.Name == "second")]);
            last.Apply(last.Addition);
            Ui.WaitFor(() => window.Session.Xmake?.Snapshot?.Targets.All(target => target.Packages.IsEmpty) == true,
                "the last target binding and declaration to disappear", Limit);
            Assert.DoesNotContain("xmake-repo@pitstop-probe", File.ReadAllText(script), StringComparison.Ordinal);
            Assert.Contains("add_requires(\"pitstop-base\")", File.ReadAllText(script), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(workspace, "xmake-requires.lock")));
            XmakeWorkspace clean = window.Session.Xmake.Snapshot!;
            XmakeScriptEdit addRepo = XmakeProjectEdits.EditPackageRepository(clean, "pitstop-local", repo, null);
            addRepo.Apply(addRepo.Addition);
            Assert.Contains(Ui.Await(xrepo.ReadSourcesAsync(clean, TestContext.Current.CancellationToken), "read the project repository"),
                source => source.Name == "pitstop-local" && !source.Global && PathNames.Same(repo, source.Directory));
            XmakeScriptEdit removeRepo = XmakeProjectEdits.EditPackageRepository(clean, "pitstop-local", null, null);
            removeRepo.Apply(removeRepo.Addition);
            Assert.DoesNotContain(Ui.Await(xrepo.ReadSourcesAsync(clean, TestContext.Current.CancellationToken), "read sources after removal"),
                source => source.Name == "pitstop-local");
            if (Capturing)
            {
                CaptureFailedRestore(window, script, repo);
                CaptureNamedModule(window, root, repo, xmake!, llvm!);
            }

            Button Button(string title)
            {
                Button button = dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, title));
                button.BringIntoView();
                Ui.Settle();
                return button;
            }
            ListBox List(string title) => dialog.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationProperties.GetName(list) == title);
            Expander Section(string title) => dialog.GetVisualDescendants().OfType<Expander>().Single(section => Equals(section.Header, title));
            ComboBox Field(string label) => dialog.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetLabeledBy(box) is TextBlock text && text.Text == label);
            TextBlock Status() => dialog.GetVisualDescendants().OfType<TextBlock>()
                .Single(status => AutomationProperties.GetName(status) == "Package manager status");
            bool HasRangeLock(string version) => window.Session.Xmake is { IsEvaluating: false, Snapshot: { } current } &&
                current.PackageLocks.Any(item => item.Key.StartsWith("xmake-repo@pitstop-probe 1.*#", StringComparison.Ordinal) && item.Version == version);
        }
        finally
        {
            window?.Close();
            foreach ((string name, string? value) in previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    private static bool Capturing => Environment.GetEnvironmentVariable("PITSTOP_TEST_XREPO_SHOTS") is { Length: > 0 };

    private static void CaptureFailedRestore(MainWindow window, string script, string repo)
    {
        string recipe = Directory.CreateDirectory(Path.Combine(repo, "packages", "p", "pitstop-failure")).FullName;
        TestFolders.Write(recipe, "xmake.lua", """
            package("pitstop-failure")
                set_kind("library", {headeronly = true})
                on_install(function ()
                    raise("The local Pitstop fixture intentionally failed.")
                end)
            package_end()
            """);
        File.AppendAllText(script, "\nadd_requires(\"xmake-repo@pitstop-failure\")\n");
        Ui.WaitFor(() => window.Session.Xmake is { IsEvaluating: false, Snapshot: { } snapshot } &&
            snapshot.DeclaredPackages.Any(package => package.Name == "pitstop-failure"), "the disposable failed restore fixture", Limit);
        Assert.True(window.Perform(AppActions.NativePackages));
        Window dialog = Assert.Single(window.OwnedWindows, owned => owned.Title == "Xrepo Package Manager");
        Ui.ClickButton(dialog, "Restore Project Packages");
        Ui.WaitFor(() => dialog.GetVisualDescendants().OfType<TextBlock>().Any(status =>
            AutomationProperties.GetName(status) == "Package manager status" &&
            status.Text?.Contains("Xmake package resolution exited with code", StringComparison.Ordinal) == true),
            "Xmake to report the intentional fixture failure", Limit);
        CaptureView(dialog, "failure");
        dialog.Close();
    }

    private static void CaptureNamedModule(MainWindow window, string root, string repo, string xmake, string llvm)
    {
        string workspace = Directory.CreateDirectory(Path.Combine(root, "module-consumer")).FullName;
        string recipe = Directory.CreateDirectory(Path.Combine(repo, "packages", "p", "pitstop-probe-module")).FullName;
        TestFolders.Write(recipe, "xmake.lua", """
            package("pitstop-probe-module")
                set_kind("library", {headeronly = true})
                on_install(function (package)
                    local destination = path.join(package:installdir("modules"), "answer")
                    io.writefile(path.join(destination, "answer.cppm"), "export module pitstop.probe;\nexport constexpr int answer() { return 7; }\nexport int* service_buffer() { return new int(1); }")
                    io.writefile(path.join(destination, "answer.meta-info"), [[{"file":"answer/answer.cppm","name":"pitstop.probe"}]])
                end)
            package_end()
            """);
        TestFolders.Write(workspace, "xmake.lua", """
            set_languages("cxx23")
            set_policy("network.mode", "private")
            set_policy("build.c++.modules", true)
            add_requires("xmake-repo@pitstop-probe-module", {alias = "pitstop-probe-module"})
            target("consumer")
                set_kind("binary")
                add_files("main.cpp")
                add_packages("pitstop-probe-module")
            target_end()
            """);
        const string source = "import pitstop.probe;\nstatic_assert(answer() == 7);\nint main() {}\n";
        string consumer = TestFolders.Write(workspace, "main.cpp", source);
        using IDisposable trusted = WorkspaceTrust.Ask(workspace);
        WorkspaceTrust.Trust(workspace);
        ProcessStartInfo configure = ChildProcesses.Command(xmake,
            ["f", "-p", "mingw", "--toolchain=llvm", $"--mingw={llvm}", $"--sdk={llvm}", "--require=no", "-y"], workspace);
        configure.Environment["XMAKE_STATS"] = "false";
        ChildResult config = Ui.Await(ChildProcesses.RunAsync(configure, limit: Limit, cancel: TestContext.Current.CancellationToken),
            "configure the module consumer", Limit);
        Assert.True(config.Succeeded, config.Output + config.Error);
        Ui.Await(window.OpenFolder(workspace), "open the module consumer");
        Ui.WaitFor(() => window.Session.Xmake is { Snapshot: not null, IsEvaluating: false }, "evaluated module consumer", Limit);
        Assert.True(window.Perform(AppActions.NativePackages));
        Window dialog = Assert.Single(window.OwnedWindows, owned => owned.Title == "Xrepo Package Manager");
        Ui.ClickButton(dialog, "Restore Project Packages");
        Ui.WaitFor(() => window.Session.Xmake?.Snapshot?.InstalledPackages.Any(package => package.Name == "pitstop-probe-module") == true,
            "the named module installed by Xmake", Limit);
        dialog.Close();
        BuildOutcome build = Ui.Await(window.BuildAsync(), "compile the installed package module", Limit);
        Assert.True(build.Succeeded, string.Join('\n', build.Output));
        Ui.WaitFor(() => window.Session.Modules?.Snapshot?.Named("pitstop.probe")
            .Any(module => module.Package?.Name == "pitstop-probe-module") == true,
            "the compiler to attribute the named module to its installed package", Limit);
        ModuleProvider provider = window.Session.Modules!.Snapshot!.Named("pitstop.probe")
            .First(module => module.Package?.Name == "pitstop-probe-module");
        window.ShowModules(provider.Unit.Source);
        Ui.WaitFor(() => window.ExplorerView.Tree.Rows.Any(row => row.Name == "Package: pitstop-probe-module"),
            "the installed package module group", Limit);
        CaptureView(window, "package-modules");
        Assert.True(ReadOnlyFiles.Holds(provider.Unit.Source));
        Ui.WaitFor(() => window.Session.Modules?.Semantics is not null, "the installed module's source evidence", Limit);
        ModuleSemantics semantics = window.Session.Modules!.Semantics!;
        Assert.Contains(semantics.Api(provider), entry => entry.Symbol is { Name: "answer", Visibility: ModuleSymbolVisibility.Exported });
        Assert.Null(window.OpenFile(provider.Unit.Source));
        Assert.True(window.Perform(AppActions.InspectModuleApi));
        Window api = Assert.Single(window.OwnedWindows, owned => owned.Title?.StartsWith("Module API", StringComparison.Ordinal) == true);
        CaptureView(api, "package-module-api");
        Ui.ClickButton(api, "Inspect Performance");
        Ui.WaitFor(() => window.GetVisualDescendants().OfType<ListBox>().Any(list => list.Name == "PerformanceFindings"), "the package module's performance scope", Limit);
        Ui.ClickButton(window, "Analyze");
        Ui.WaitFor(() => window.Session.Performance?.Snapshots.Any(snapshot => snapshot.Context.Package == "pitstop-probe-module"
            && snapshot.Context.Module == "pitstop.probe" && snapshot.Findings.Any(finding => finding.Id == "clang.new")) == true,
            "confirmed package-module ownership of a static allocation request", Limit);
        PerformanceSnapshot performance = Assert.Single(window.Session.Performance!.Snapshots, snapshot => snapshot.Context.Package == "pitstop-probe-module");
        Assert.Equal(provider.Package!.Version, performance.Context.PackageVersion);
        CaptureView(window, "package-module-performance");
        Assert.True(window.Perform(AppActions.ModulePackage));
        Window revealed = Assert.Single(window.OwnedWindows, owned => owned.Title == "Xrepo Package Manager");
        ListBox selectedBinding = Assert.Single(revealed.GetVisualDescendants().OfType<ListBox>(),
            list => AutomationProperties.GetName(list) == "Installed package bindings");
        Assert.Equal("pitstop-probe-module", Assert.IsType<NativePackageInstallation>(selectedBinding.SelectedItem).Name);
        revealed.Close();
        Assert.False(window.Perform(AppActions.RenameModule));
        Assert.Null(window.OpenFile(consumer));
        OpenDocument document = window.EditorArea.Active!;
        Ui.WaitFor(() => window.Session.Cpp?.For(document) is { Lsp: not null, HasDiagnostics: true },
            "clangd to attach to the module consumer", Limit);
        int suffix = "import pitstop.".Length;
        window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(suffix, "probe;".Length, "")]);
        window.EditorArea.CodeEditor.GoTo(document.Text.Snapshot.GetPosition(suffix));
        Ui.Run(window, AppActions.Complete, settle: false);
        Ui.PumpUntil(() => window.Assist.CompletionLabels.Contains("pitstop.probe"), "the visible package module import completion", Limit);
        CaptureView(window, "import-completion", whileBusy: true);
        Ui.Press(window, "Escape", settle: false);
        window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(suffix, 0, "probe;")]);
        TextSnapshot original = document.Text.Snapshot;
        int include = original.GetLineStart(1);
        int symbol = original.ToString().IndexOf("answer", StringComparison.Ordinal);
        window.EditorArea.CodeEditor.ApplyEdits([new TextEdit(0, include, ""), new TextEdit(symbol, "answer".Length, "answ")]);
        window.EditorArea.CodeEditor.GoTo(document.Text.Snapshot.GetPosition(symbol - include + "answ".Length));
        Ui.Run(window, AppActions.Complete, settle: false);
        Ui.PumpUntil(() => window.Assist.CompletionLabels.Contains("answer"), "the verified Xrepo module symbol completion", Limit);
        CaptureView(window, "package-symbol-autoimport", whileBusy: true);
        Ui.Press(window, "Enter", settle: false);
        Ui.PumpUntil(() => document.Text.Snapshot.ToString() == original.ToString(), "the verified package import edits", Limit);
    }

    private static void Capture(Window window) => CaptureView(window, "preview");

    private static void CaptureView(Window window, string view, Control? focus = null, bool whileBusy = false)
    {
        if (Environment.GetEnvironmentVariable("PITSTOP_TEST_XREPO_SHOTS") is not { Length: > 0 } output)
        {
            return;
        }
        Directory.CreateDirectory(output);
        double originalWidth = window.Width;
        double originalHeight = window.Height;
        ThemeVariant? originalTheme = window.RequestedThemeVariant;
        window.Width = 1120;
        window.Height = 900;
        foreach ((string name, ThemeVariant theme) in new[] { ("light", ThemeVariant.Light), ("dark", ThemeVariant.Dark) })
        {
            window.RequestedThemeVariant = theme;
            Refresh();
            focus?.BringIntoView();
            Refresh();
            using WriteableBitmap frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The package manager did not render.");
            frame.Save(Path.Combine(output, $"xrepo-{view}-{name}.png"), PngBitmapEncoderOptions.Default);
        }
        window.RequestedThemeVariant = originalTheme;
        window.Width = originalWidth;
        window.Height = originalHeight;
        Refresh();

        void Refresh()
        {
            if (whileBusy)
            {
                Ui.Draw();
            }
            else
            {
                Ui.Settle();
            }
        }
    }
}
