using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Pitstop.CMake;
using Pitstop.Core;

namespace Pitstop.App.Workspace;

internal sealed class CMakeConfigureDialog : IdeWindow
{
    public CMakeConfigureDialog(CMakeWorkspaceSession session, string root, Settings.NativeToolPaths tools)
    {
        CMakeProfile profile = session.Profile;
        ComboBox presets = new() { Name = "CMakeConfigurePresets", HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 250 };
        ComboBox builds = new() { Name = "CMakeBuildPresets", HorizontalAlignment = HorizontalAlignment.Stretch };
        CMakePresetBindings? bindings = null;
        CMakePreset useDirectory = new("", "Build the active directory");
        IReadOnlyList<CMakePreset> availableBuilds = profile.BuildPreset is { } known ? [new(known, null)] : [];
        CMakePreset manual = new("", "Manual configuration");
        CMakePreset selected = profile.ConfigurePreset is { } name ? new(name, null) : manual;
        presets.ItemsSource = selected == manual ? new[] { manual } : new[] { manual, selected };
        presets.SelectedItem = selected;
        Button list = new() { Content = "Load Presets" };
        list.IsVisible = File.Exists(Path.Combine(root, "CMakePresets.json")) || File.Exists(Path.Combine(root, "CMakeUserPresets.json"));
        TextBox binary = Entry(profile.BuildDirectory, "Absolute build directory");
        binary.Name = "CMakeBuildDirectory";
        TextBox mode = Entry(profile.BuildType, "Debug");
        mode.Name = "CMakeBuildType";
        TextBox cc = Entry(profile.CCompiler ?? tools.Clang, "CMake default");
        cc.Name = "CMakeCCompiler";
        TextBox cpp = Entry(profile.CppCompiler ?? tools.Compiler, "CMake default");
        cpp.Name = "CMakeCppCompiler";
        TextBox toolchain = Entry(profile.ToolchainFile, "Optional");
        TextBlock detail = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 600 };
        Button configure = DialogFooter.Default("Configure");
        configure.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(binary.Text) || !Path.IsPathFullyQualified(binary.Text))
            {
                detail.Text = "Enter the absolute path of a dedicated build directory.";
                binary.Focus();
                return;
            }
            CMakePreset? preset = presets.SelectedItem as CMakePreset;
            bool manualMode = preset is null || preset == manual;
            string? buildPreset = !manualMode && builds.SelectedItem is CMakePreset { Name.Length: > 0 } build ? build.Name : null;
            Close(new CMakeProfile(binary.Text.Trim(), Present(mode.Text) ?? "Debug", manualMode ? null : preset!.Name,
                CCompiler: manualMode ? Present(cc.Text) : null, CppCompiler: manualMode ? Present(cpp.Text) : null,
                ToolchainFile: manualMode ? Present(toolchain.Text) : null, BuildPreset: buildPreset));
        };
        Button cancel = DialogFooter.Cancel(() => Close(null));
        CancellationTokenSource lifetime = new();
        CancellationToken stop = lifetime.Token;
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
        };
        list.Click += (_, _) => IdeErrors.Observe(LoadPresetsAsync());
        presets.SelectionChanged += (_, _) =>
        {
            if (presets.SelectedItem is CMakePreset { Name.Length: > 0 } preset
                && bindings?.BuildDirectory(preset.Name) is { } declared)
            {
                binary.Text = declared;
            }
            Update();
        };
        binary.TextChanged += (_, _) => Update();
        Update();
        DialogFooter.Question(this, "Configure CMake Project",
            [
                DialogFooter.Paragraph(root),
                Row("Configure preset", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { presets, list } }),
                Row("Build preset", builds),
                Row("Build directory", WithBrowser(binary, "Select CMake build directory", folder: true)),
                Row("Build type", mode),
                Row("C compiler", WithBrowser(cc, "Select C compiler")),
                Row("C++ compiler", WithBrowser(cpp, "Select C++ compiler")),
                Row("Toolchain file", WithBrowser(toolchain, "Select CMake toolchain file")),
                detail,
            ], DialogFooter.Answers(configure, cancel));
        MinWidth = 720;

        async Task LoadPresetsAsync()
        {
            list.IsEnabled = false;
            try
            {
                string? current = (presets.SelectedItem as CMakePreset)?.Name;
                (IReadOnlyList<CMakePreset> found, availableBuilds) = await session.PresetsAsync(stop);
                bindings = await BackgroundWork.Run(() => CMakePresetBindings.Read(root), stop);
                stop.ThrowIfCancellationRequested();
                presets.ItemsSource = new[] { manual }.Concat(found).ToArray();
                presets.SelectedItem = found.FirstOrDefault(preset => preset.Name == current) ?? manual;
                detail.Text = found.Count == 0 ? "CMake reported no available configure presets." : null;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception error) when (error is CMakeException or IOException or UnauthorizedAccessException or UntrustedFolderException)
            {
                detail.Text = error.Message;
            }
            finally
            {
                list.IsEnabled = true;
            }
        }

        void Update()
        {
            bool manualMode = presets.SelectedItem is not CMakePreset preset || preset == manual;
            mode.IsEnabled = cc.IsEnabled = cpp.IsEnabled = toolchain.IsEnabled = manualMode;
            string? current = (builds.SelectedItem as CMakePreset)?.Name ?? profile.BuildPreset;
            IReadOnlySet<string>? bound = !manualMode && presets.SelectedItem is CMakePreset configurePreset && Present(binary.Text) is { } path
                && Path.IsPathFullyQualified(path) ? bindings?.AvailableBuilds(configurePreset.Name, path) : null;
            bool keepSaved = bindings is null && !manualMode && (presets.SelectedItem as CMakePreset)?.Name == profile.ConfigurePreset
                && PathNames.Same(binary.Text ?? "", profile.BuildDirectory);
            CMakePreset[] options = [useDirectory, .. availableBuilds.Where(build => bound?.Contains(build.Name) == true
                || keepSaved && build.Name == profile.BuildPreset).Take(100)];
            builds.ItemsSource = options;
            builds.SelectedItem = options.FirstOrDefault(option => option.Name == current) ?? useDirectory;
            builds.IsEnabled = options.Length > 1;
            detail.Text = manualMode ? "Uses the Ninja generator." : "CMake applies the selected preset in the build directory entered above.";
        }
    }

    private static TextBox Entry(string? text, string placeholder) => new() { Text = text, PlaceholderText = placeholder, MinWidth = 350 };

    private Control WithBrowser(TextBox input, string title, bool folder = false)
    {
        Button browse = new() { Content = "Browse…" };
        browse.Bind(IsEnabledProperty, input.GetObservable(IsEnabledProperty));
        browse.Click += (_, _) => IdeErrors.Observe(PickAsync());
        Grid row = new() { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6, Children = { input, browse } };
        Grid.SetColumn(browse, 1);
        return row;

        async Task PickAsync()
        {
            IStorageItem? selected = folder
                ? (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title })).FirstOrDefault()
                : (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title })).FirstOrDefault();
            if (selected?.TryGetLocalPath() is { } path)
            {
                input.Text = path;
            }
        }
    }

    private static Control Row(string label, Control input)
    {
        Grid row = new() { ColumnDefinitions = new("136,*"), Margin = new Thickness(0, 4) };
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(input, 1);
        row.Children.Add(input);
        return row;
    }

    private static string? Present(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

}
