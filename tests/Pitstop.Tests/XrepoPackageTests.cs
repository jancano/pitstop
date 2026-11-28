using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Pitstop.App;
using Pitstop.App.Run;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Lsp;
using Pitstop.ProjectSystem;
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
                    io.writefile(path.join(package:installdir("include"), "pitstop_probe.hpp"),
                                 package:config("extra") and "#include <pitstop_package_base.hpp>\ninline constexpr int pitstop_package_answer() { return PITSTOP_BASE; }"
                                    or "inline constexpr int pitstop_package_answer() { return 4; }")
                end)
            package_end()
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
            NativeCatalogPackage selected = catalog.Items.OfType<NativeCatalogPackage>().Single(package => package.Name == "pitstop-probe");
            catalog.SelectedItem = selected;
            Ui.Click(Button("Read Package Details"));
            ListBox consumers = List("Consuming targets");
            Ui.WaitFor(() => consumers.ItemCount == 2, "evaluated package metadata and targets", Limit);
            ComboBox versions = dialog.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetLabeledBy(box) is TextBlock { Text: "Recipe versions" });
            Assert.Contains("1.1.0", versions.Items);
            Assert.Contains("1.2.0", versions.Items);
            ComboBox extra = dialog.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetLabeledBy(box) is TextBlock { Text: "extra" });
            extra.SelectedIndex = 1;
            consumers.SelectedItems!.Add("consumer");
            consumers.SelectedItems!.Add("second");
            Ui.Click(Button("Preview Add"));
            TextBox plan = dialog.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetName(box) == "Xmake package change preview");
            Assert.Contains("add_requires", plan.Text, StringComparison.Ordinal);
            Assert.Contains("alias = [=[pitstop-probe]=]", plan.Text, StringComparison.Ordinal);
            Assert.Contains("target([=[second]=])", plan.Text, StringComparison.Ordinal);
            Assert.Contains("[ [=[extra]=] ] = true", plan.Text, StringComparison.Ordinal);
            Assert.Equal(original, File.ReadAllText(script));
            Capture(dialog);
            Ui.Click(Button("Apply and Restore"));
            Ui.WaitFor(() => window.Session.Xmake is { IsEvaluating: false, Snapshot: { } ready } &&
                ready.Targets.All(target => target.Packages.Any(package => package.Name == "pitstop-probe")),
                "the refreshed target bindings", Limit);
            Assert.StartsWith(original, File.ReadAllText(script), StringComparison.Ordinal);
            Assert.Equal("[]", File.ReadAllText(userDatabase));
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
            Assert.True(File.Exists(Path.Combine(installation.Directory, "include", "pitstop_probe.hpp")));
            dialog.Close();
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
            XrepoService xrepo = new();
            Assert.Contains(Ui.Await(xrepo.ReadSourcesAsync(clean, TestContext.Current.CancellationToken), "read the project repository"),
                source => source.Name == "pitstop-local" && !source.Global && PathNames.Same(repo, source.Directory));
            XmakeScriptEdit removeRepo = XmakeProjectEdits.EditPackageRepository(clean, "pitstop-local", null, null);
            removeRepo.Apply(removeRepo.Addition);
            Assert.DoesNotContain(Ui.Await(xrepo.ReadSourcesAsync(clean, TestContext.Current.CancellationToken), "read sources after removal"),
                source => source.Name == "pitstop-local");

            Button Button(string title) => dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, title));
            ListBox List(string title) => dialog.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationProperties.GetName(list) == title);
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

    private static void Capture(Window window)
    {
        if (Environment.GetEnvironmentVariable("PITSTOP_TEST_XREPO_SHOTS") is not { Length: > 0 } output)
        {
            return;
        }
        Directory.CreateDirectory(output);
        double originalWidth = window.Width;
        double originalHeight = window.Height;
        window.Width = 1120;
        window.Height = 900;
        foreach ((string name, ThemeVariant theme) in new[] { ("light", ThemeVariant.Light), ("dark", ThemeVariant.Dark) })
        {
            window.RequestedThemeVariant = theme;
            Ui.Settle();
            using WriteableBitmap frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The package manager did not render.");
            frame.Save(Path.Combine(output, $"xrepo-preview-{name}.png"), PngBitmapEncoderOptions.Default);
        }
        window.Width = originalWidth;
        window.Height = originalHeight;
    }
}
