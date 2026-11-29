using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Pitstop.App;
using Pitstop.App.Settings;
using Pitstop.App.Templates;
using Pitstop.Core;
using Pitstop.Templates;

namespace Pitstop.Tests;

public sealed class NativeProjectDialogTests
{
    [AvaloniaFact]
    public void Toolchain_download_picker_lists_versions_by_compiler()
    {
        MainWindow window = new();
        window.Show();
        try
        {
            SettingsDialog dialog = window.ShowSettings();
            dialog.Page = SettingsDialog.NativeToolchainsPage;
            Ui.Settle();
            Ui.ClickButton(dialog, "Download…");
            ComboBox family = Find<ComboBox>(dialog, "NativeToolchainFamily");
            ComboBox versions = Find<ComboBox>(dialog, "NativeToolchainVersion");
            Assert.Equal(new[] { "23.1.6", "22.1.8" }, versions.Items.OfType<string>());
            family.SelectedItem = "GCC";
            Assert.Equal(new[] { "16.2.0", "15.3.0" }, versions.Items.OfType<string>());
            Assert.Equal("16.2.0", versions.SelectedItem);
            Assert.Null(dialog.Working.ActiveNativeToolchain);
            dialog.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Native_toolchain_profiles_switch_without_replacing_automatic_paths()
    {
        MainWindow window = new();
        window.Show();
        try
        {
            NativeToolPaths automatic = new() { Xmake = "automatic-xmake" };
            NativeToolPaths local = new() { Xmake = "local-xmake", Compiler = Environment.ProcessPath };
            window.ApplySettings(window.Settings with
            {
                NativeTools = automatic,
                NativeToolchains = [new("local", "Local compiler", local)],
            });
            SettingsDialog dialog = window.ShowSettings();
            dialog.Page = SettingsDialog.NativeToolchainsPage;
            Ui.Settle();
            ListBox profiles = Find<ListBox>(dialog, "NativeToolchainProfiles");
            profiles.SelectedItem = profiles.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, "local"));
            Ui.Settle();
            Assert.Null(dialog.Working.ActiveNativeToolchain);
            Ui.ClickButton(dialog, "Set Active");
            Assert.Equal("local", dialog.Working.ActiveNativeToolchain);
            Assert.Equal(automatic, window.Settings.NativeTools);
            dialog.Apply();
            Assert.Equal("local", window.Settings.ActiveNativeToolchain);
            Assert.Equal(local, Assert.Single(window.Settings.NativeToolchains).Tools);
            Ui.ClickButton(dialog, "Remove");
            dialog.Apply();
            Assert.Null(window.Settings.ActiveNativeToolchain);
            Assert.Equal(automatic, window.Settings.NativeTools);
            Assert.Empty(window.Settings.NativeToolchains);
            dialog.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Native_toolchain_settings_use_explicit_paths_and_report_capabilities()
    {
        string? xmake = Environment.GetEnvironmentVariable("PITSTOP_XMAKE");
        string? clangd = Environment.GetEnvironmentVariable("PITSTOP_CLANGD");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || xmake is null || clangd is null,
            "Set PITSTOP_XMAKE and PITSTOP_CLANGD to the Windows reference tools to verify the toolchain settings.");
        MainWindow window = new();
        window.Show();
        try
        {
            window.ApplySettings(window.Settings with
            {
                NativeTools = new() { Xmake = xmake, Clangd = clangd },
                NativeToolchains = [new("other", "Other compiler", new())],
            });
            SettingsDialog dialog = window.ShowSettings();
            dialog.Page = SettingsDialog.NativeToolchainsPage;
            Ui.Settle();
            Assert.Equal("Not checked", Find<TextBlock>(dialog, "NativeToolchainDetectionSummary").Text);
            Assert.Equal("Not run", Find<TextBlock>(dialog, "NativeToolchainBuildSummary").Text);
            Ui.ClickButton(dialog, "Check Paths");
            TextBlock xmakeStatus = Find<TextBlock>(dialog, "NativeToolchainStatusXmake");
            Ui.WaitFor(() => xmakeStatus.IsVisible, "inline toolchain results");
            Assert.StartsWith("3.1.2", xmakeStatus.Text, StringComparison.Ordinal);
            string? detection = Find<TextBlock>(dialog, "NativeToolchainDetectionSummary").Text;
            Assert.NotEqual("Not checked", detection);
            Assert.Contains("23.1.6", Find<TextBlock>(dialog, "NativeToolchainStatusClangd").Text, StringComparison.Ordinal);
            Assert.EndsWith("clang++.exe", Find<TextBox>(dialog, "NativeToolchainCompiler").Text, StringComparison.OrdinalIgnoreCase);
            Assert.Null(dialog.Working.NativeTools.Compiler);
            Ui.Click(Find<Button>(dialog, "NativeToolchainAdvanced"));
            Assert.Equal("P1689 probe succeeded", Find<TextBlock>(dialog, "NativeToolchainStatusScanDeps").Text);
            string? components = ToolTip.GetTip(Find<TextBlock>(dialog, "NativeToolchainStatusLlvmBin")) as string;
            Assert.Contains("std.cppm", components, StringComparison.Ordinal);
            Assert.Contains("windows.h", components, StringComparison.Ordinal);
            Ui.ClickButton(dialog, "Test Build");
            TextBlock build = Find<TextBlock>(dialog, "NativeToolchainBuildStatus");
            Ui.WaitFor(() => build.IsVisible, "the C++ sample build");
            Assert.Equal("C++17 sample compiled and linked.", build.Text);
            Assert.Equal("Passed", Find<TextBlock>(dialog, "NativeToolchainBuildSummary").Text);
            Assert.Equal(detection, Find<TextBlock>(dialog, "NativeToolchainDetectionSummary").Text);
            ListBox profiles = Find<ListBox>(dialog, "NativeToolchainProfiles");
            profiles.SelectedIndex = profiles.Items.Count - 1;
            Ui.Settle();
            Assert.Equal("Not run", Find<TextBlock>(dialog, "NativeToolchainBuildSummary").Text);
            profiles.SelectedIndex = 0;
            Ui.Settle();
            Assert.Equal("Passed", Find<TextBlock>(dialog, "NativeToolchainBuildSummary").Text);
            Assert.Equal(detection, Find<TextBlock>(dialog, "NativeToolchainDetectionSummary").Text);
            dialog.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Native_toolchain_settings_show_missing_tools_below_their_fields()
    {
        string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing");
        MainWindow window = new();
        window.Show();
        try
        {
            window.ApplySettings(window.Settings with
            {
                NativeTools = new()
                {
                    Compiler = missing, Xmake = missing, Clangd = missing, LldbDap = missing,
                    LlvmBin = missing, Xrepo = missing, Clang = missing, ScanDeps = missing, Format = missing, Tidy = missing,
                },
            });
            SettingsDialog dialog = window.ShowSettings();
            dialog.Page = SettingsDialog.NativeToolchainsPage;
            Ui.Settle();
            Ui.ClickButton(dialog, "Check Paths");
            TextBlock compiler = Find<TextBlock>(dialog, "NativeToolchainStatusCompiler");
            Ui.WaitFor(() => compiler.IsVisible, "the compiler path error");
            foreach (string field in new[] { "Compiler", "Xmake", "Clangd", "LldbDap" })
            {
                TextBlock error = Find<TextBlock>(dialog, $"NativeToolchainStatus{field}");
                Assert.Contains("Not found", error.Text, StringComparison.Ordinal);
                Assert.Contains(StyleClasses.Error, error.Classes);
            }
            Assert.Equal(missing, Find<TextBox>(dialog, "NativeToolchainCompiler").Text);
            Assert.Contains(dialog.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && Equals(button.Content, "Choose path…"));
            Ui.ClickButton(dialog, "Test Build");
            TextBlock build = Find<TextBlock>(dialog, "NativeToolchainBuildStatus");
            Ui.WaitFor(() => build.IsVisible, "the failed build check");
            Assert.Contains("Not found", build.Text, StringComparison.Ordinal);
            Assert.Contains(StyleClasses.Error, build.Classes);
            Assert.Equal("Failed", Find<TextBlock>(dialog, "NativeToolchainBuildSummary").Text);
            Assert.EndsWith("issues", Find<TextBlock>(dialog, "NativeToolchainDetectionSummary").Text, StringComparison.Ordinal);
            dialog.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public async Task Discovers_verified_standards_from_the_reference_toolchain()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("PITSTOP_XMAKE") is not null
            && Environment.GetEnvironmentVariable("PITSTOP_CLANGD") is not null,
            "Set PITSTOP_XMAKE and PITSTOP_CLANGD to the Windows reference tools to verify project wizard discovery.");
        NativeTemplateSetup setup = await NativeTemplateSetup.LoadAsync(TestContext.Current.CancellationToken);
        Assert.StartsWith("Xmake 3.1.2", setup.Toolchain, StringComparison.Ordinal);
        Assert.Contains("c++26", setup.Environment.VerifiedStandards);
        Assert.Contains("cpp.std-module", setup.Environment.Capabilities);
        Assert.Empty(setup.Catalog.Problems);
    }

    [AvaloniaFact]
    public void Previews_and_creates_a_native_project_without_bypassing_workspace_trust()
    {
        string root = TestFolders.Create("pitstop-native-wizard-");
        string destination = Path.Combine(root, "ReviewProject");
        using IDisposable asking = WorkspaceTrust.Ask(destination);
        MainWindow window = new();
        window.Show();
        try
        {
            NativeTemplateSetup setup = Setup();
            NativeProjectDialog dialog = window.ShowNativeProject(_ => Task.FromResult(setup));
            ListBox templates = Find<ListBox>(dialog, "NativeTemplates");
            Ui.WaitFor(() => templates.Items.Count == 7, "the bundled template catalog");
            templates.SelectedItem = templates.Items.Single(item => item?.ToString() == "C++ Console Application");
            Find<TextBox>(dialog, "ProjectLocation").Text = root;
            Find<TextBox>(dialog, "projectName").Text = "ReviewProject";
            ComboBox standard = Find<ComboBox>(dialog, "LanguageStandard");
            Assert.Equal("C++23", standard.SelectedItem?.ToString());
            ListBox preview = Find<ListBox>(dialog, "GeneratedFiles");
            Ui.WaitFor(() => preview.Items.Contains("src/answer.cppm"), "the C++23 module preview");
            Assert.False(Directory.Exists(destination));
            standard.SelectedItem = standard.Items.Single(item => item?.ToString() == "C++17");
            Ui.WaitFor(() => preview.Items.Contains("src/main.cpp") && !preview.Items.Contains("src/answer.cppm"), "the C++17 preview without a module");
            standard.SelectedItem = standard.Items.Single(item => item?.ToString() == "C++23");
            Ui.WaitFor(() => preview.Items.Contains("src/answer.cppm"), "the restored module preview");
            preview.SelectedItem = "src/main.cpp";
            string expected = Find<TextBox>(dialog, "GeneratedContents").Text!;
            Capture(dialog);
            Ui.ClickButton(dialog, "Create Project");
            Ui.WaitFor(() => window.AskingTrust is not null, "the generated workspace's trust prompt");
            Assert.False(Directory.Exists(Path.Combine(destination, ".xmake")));
            Assert.Equal(expected, File.ReadAllText(Path.Combine(destination, "src", "main.cpp")));
        }
        finally
        {
            window.Close();
            TestFolders.Delete(root);
        }
    }

    private static T Find<T>(Window window, string name) where T : Control =>
        Assert.Single(window.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static NativeTemplateSetup Setup()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "native-templates");
        using FileStream catalog = File.OpenRead(Path.Combine(root, "catalogs", "language-standards.json"));
        return new(Pitstop.Templates.TemplateCatalog.Discover([Path.Combine(root, "xmake")], TestContext.Current.CancellationToken),
            new(LanguageStandards.Read(catalog), ImmutableHashSet.Create("c++17", "c++23"), ImmutableHashSet.Create("cpp.modules", "cpp.std-module"),
                ImmutableHashSet.Create("llvm-mingw")), "Xmake 3.1.2 · LLVM-MinGW 23.1.6 · Windows x64");
    }

    private static void Capture(Window dialog)
    {
        if (Environment.GetEnvironmentVariable("PITSTOP_TEST_TEMPLATE_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }
        Directory.CreateDirectory(folder);
        ThemeVariant? previous = dialog.RequestedThemeVariant;
        foreach ((ThemeVariant theme, string name) in new[] { (ThemeVariant.Light, "light"), (ThemeVariant.Dark, "dark") })
        {
            dialog.RequestedThemeVariant = theme;
            Ui.Settle();
            using WriteableBitmap frame = dialog.CaptureRenderedFrame() ?? throw new InvalidOperationException("No project wizard frame was rendered.");
            frame.Save(Path.Combine(folder, $"new-project-{name}.png"), PngBitmapEncoderOptions.Default);
        }
        dialog.RequestedThemeVariant = previous;
    }
}
