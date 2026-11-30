using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Pitstop.App.ToolWindows;
using Pitstop.Core;
using Pitstop.Cpp;
using Pitstop.Modules;
using Pitstop.NativeDebug;
using Pitstop.Xmake;

namespace Pitstop.App.Settings;

public sealed partial class SettingsDialog
{
    internal string? NativeWorkspaceFolder { get; init; }
    internal XmakeConfiguration? NativeConfiguration { get; init; }

    private void AddNativeToolchains()
    {
        CancellationTokenSource lifetime = new();
        CancellationToken closed = lifetime.Token;
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
        };
        ListBox profiles = new() { Name = "NativeToolchainProfiles", Classes = { StyleClasses.Tree }, MaxHeight = 300 };
        AutomationProperties.SetName(profiles, "Toolchain profiles");
        Button add = ToolButtons.Give(new Button(), IconKeys.Add, "Add Local Compiler", keys: true);
        Button find = new() { Name = "FindNativeCompilers", Content = "Find Installed" };
        Button get = new() { Name = "DownloadNativeToolchains", Content = "Download…", HorizontalAlignment = HorizontalAlignment.Left };
        TextBlock notices = FormRows.Note();
        TextBlock context = FormRows.Note("The active profile supplies Pitstop tools and new terminal tabs. The project configuration selects its compiler and SDK.");
        StackPanel profileList = new()
        {
            Margin = new Thickness(0, 0, Gaps.Wide, 0),
            Spacing = Gaps.Small,
            Children =
            {
                new ToolFlow { Spacing = Gaps.Tight, Children = { add, find } },
                new Border { Classes = { StyleClasses.Framed }, Child = profiles },
                get,
                notices,
            },
        };
        ContentControl details = new() { Margin = new Thickness(Gaps.Group, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        CancellationTokenSource? probing = null;
        Dictionary<string, ToolchainChecks> checks = new(StringComparer.Ordinal);
        Control? download = null;
        download = ManagedToolchainControls(closed, () =>
        {
            checks.Remove(string.Empty);
            Reload(profiles.SelectedItem is null ? download?.Tag as string : SelectedId());
        });
        PaneSplit content = new(profileList, details, "210,1,*", "Auto,1,Auto");
        AddPage(NativeToolchainsPage, new StackPanel { Spacing = Gaps.Group, Children = { context, content } },
            "compiler Clang LLVM GCC MinGW MSVC Xmake Xrepo CMake Ninja install download toolchain version terminal paths debugger formatter SDK detect");
        Opened += (_, _) =>
        {
            if (NativeConfiguration is { } active)
            {
                context.Text += $"\nXmake workspace · {active.Mode} · {active.Platform} {active.Architecture} · {active.Toolchain ?? "default toolchain"}";
            }
        };
        string? SelectedId() => (profiles.SelectedItem as ListBoxItem)?.Tag as string;
        profiles.SelectionChanged += (_, _) =>
        {
            if (profiles.SelectedItem is not null)
            {
                ShowProfile();
            }
        };
        Reload(Working.ActiveNativeToolchain);
        add.Click += (_, _) => IdeErrors.Observe(PickCompilerAsync());
        find.Click += (_, _) => IdeErrors.Observe(FindInstalledAsync());
        get.Click += (_, _) =>
        {
            probing?.Cancel();
            get.Classes.Remove(StyleClasses.Primary);
            profiles.SelectedIndex = -1;
            details.Content = download;
        };

        void Reload(string? selected)
        {
            ListBoxItem automatic = Row(null, "Automatic", "System defaults");
            IEnumerable<ListBoxItem> installed = ManagedNativeToolchain.Releases
                .Where(release => ManagedNativeToolchain.Installed(release.Id) is not null)
                .Select(release => Row(release.Id, release.Name, "Installed by Pitstop"));
            profiles.ItemsSource = new[] { automatic }.Concat(installed).Concat(Working.NativeToolchains
                .Select(profile => Row(profile.Id, profile.Name, profile.Tools.Compiler is { } compiler
                    ? File.Exists(compiler) ? InstallationName(compiler) : "Compiler path unavailable"
                    : "Custom paths"))).ToArray();
            profiles.SelectedItem = profiles.Items.OfType<ListBoxItem>().FirstOrDefault(row => Equals(row.Tag, selected)) ?? automatic;
        }

        ListBoxItem Row(string? id, string title, string suffix)
        {
            TextBlock name = new() { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            TextBlock source = new() { Text = suffix, Classes = { StyleClasses.Caption, StyleClasses.Muted }, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid caption = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { source } };
            bool active = id == Working.ActiveNativeToolchain;
            if (active)
            {
                Border badge = Tags.Of("Active", TokenKeys.Link);
                Grid.SetColumn(badge, 1);
                caption.Children.Add(badge);
            }
            ListBoxItem row = new()
            {
                Tag = id,
                Padding = new Thickness(Gaps.Normal, Gaps.Tight),
                Content = new StackPanel
                {
                    Spacing = Gaps.Hair,
                    Children =
                    {
                        name,
                        caption,
                    },
                },
            };
            ToolTip.SetTip(row, active ? $"{title}\nActive · {suffix}" : $"{title}\n{suffix}");
            return row;
        }

        void ShowProfile()
        {
            probing?.Cancel();
            string? id = SelectedId();
            NativeToolchainProfile? profile = Working.NativeToolchains.FirstOrDefault(value => value.Id == id);
            ManagedNativeToolchain? installed = ManagedNativeToolchain.Installed(id);
            string? downloadId = installed?.Definition.Id;
            bool active = id == Working.ActiveNativeToolchain;
            string checkKey = id ?? string.Empty;
            bool firstSetup = id is null && profiles.Items.Count == 1;
            get.Classes.Set(StyleClasses.Primary, firstSetup && ManagedNativeToolchain.Available);
            NativeToolPaths Paths() => Working.ToolsFor(id);
            NativeToolPaths DownloadOverrides() => downloadId is not null
                ? Working.NativeToolchainOverrides.GetValueOrDefault(downloadId) ?? new() : new();
            NativeToolPaths paths = installed is not null ? DownloadOverrides() : Paths();
            NativeToolPaths effective = id is not null ? Paths().PreferProfileTools() : paths;
            NativeToolPaths inherited = installed is not null
                ? new NativeToolPaths { LlvmBin = paths.LlvmBin }.WithDownloadDefaults(installed).PreferProfileTools() : effective;

            Button use = new() { Name = "ActivateNativeToolchain", Content = "Set Active", IsVisible = !active };
            use.Click += (_, _) =>
            {
                Change(settings => settings with { ActiveNativeToolchain = id });
                Reload(id);
            };
            Button remove = new() { Content = "Remove", IsVisible = profile is not null };
            ToolTip.SetTip(remove, "Remove the selected profile");
            remove.Click += (_, _) =>
            {
                Change(settings => settings with
                {
                    NativeToolchains = settings.NativeToolchains.Where(value => value.Id != id).ToArray(),
                    ActiveNativeToolchain = settings.ActiveNativeToolchain == id ? null : settings.ActiveNativeToolchain,
                });
                Reload(Working.ActiveNativeToolchain);
            };

            Button detect = new() { Name = "DetectNativeToolchains", Content = "Check Paths" };
            Button testBuild = new() { Name = "TestNativeToolchain", Content = "Test Build", Classes = { StyleClasses.Primary } };
            Control detectionRow = CheckRow("Tool detection", "NativeToolchainDetectionSummary", detect, out TextBlock detectionSummary, out RowIcon detectionIcon);
            Control buildRow = CheckRow("Compile & link", "NativeToolchainBuildSummary", testBuild, out TextBlock buildSummary, out RowIcon buildIcon);
            Border separator = new() { BorderThickness = Hairlines.Below };
            separator.Bind(Border.BorderBrushProperty, separator.GetResourceObservable(TokenKeys.Divider));
            Border checkPanel = new()
            {
                Classes = { StyleClasses.Framed },
                Padding = new Thickness(Gaps.Wide),
                Child = new StackPanel { Spacing = Gaps.Small, Children = { detectionRow, separator, buildRow } },
            };
            TextBlock buildStatus = FormRows.Note();
            buildStatus.Name = "NativeToolchainBuildStatus";
            Control buildFeedback = CheckFeedback(buildStatus, null, out Action<NativeToolCheck?> showBuild);
            Dictionary<string, Action<NativeToolCheck?>> report = new(StringComparer.Ordinal);
            StackPanel view = new() { Spacing = Gaps.Wide };
            FormFold advancedFold = new() { Title = "Advanced" };
            advancedFold.Opener.Name = "NativeToolchainAdvanced";
            AutomationProperties.SetName(advancedFold.Opener, "Advanced tool paths");
            detect.Click += (_, _) => IdeErrors.Observe(CheckAsync(build: false));
            testBuild.Click += (_, _) => IdeErrors.Observe(CheckAsync(build: true));
            Button restore = new() { Content = "Restore Defaults", IsVisible = downloadId is not null && Working.NativeToolchainOverrides.ContainsKey(downloadId) };
            ToolFlow actions = new() { Spacing = Gaps.Tight, Children = { use, remove } };
            if (installed is not null)
            {
                Button open = ToolButtons.Give(new Button(), IconKeys.FolderOpen, "Open Toolchain Folder", keys: true);
                open.Click += (_, _) => FileManager.Show(this, installed.Folder);
                restore.Click += (_, _) =>
                {
                    SetDownloadOverrides(installed.Definition.Id, new());
                    ShowProfile();
                };
                actions.Children.Insert(0, new TextBlock { Text = installed.Definition.Name, Classes = { StyleClasses.Strong }, VerticalAlignment = VerticalAlignment.Center });
                actions.Children.Insert(1, restore);
                actions.Children.Add(open);
            }
            if (actions.Children.Any(action => action.IsVisible))
            {
                view.Children.Add(actions);
            }
            if (firstSetup)
            {
                Banner setup = Banner.Wrapping();
                setup.Say(ManagedNativeToolchain.Available
                    ? "Use Find Installed to add a local compiler, or Download… for LLVM-MinGW or GCC."
                    : "Use Find Installed to discover local compilers, or add one by choosing its executable.");
                view.Children.Add(setup);
            }
            StackPanel fields = new() { Spacing = Gaps.Small };
            StackPanel advanced = advancedFold.Rows;
            FormRows.Scope(view);
            if (profile is not null)
            {
                TextBox name = new() { Text = profile.Name };
                name.TextChanged += (_, _) =>
                {
                    string title = string.IsNullOrWhiteSpace(name.Text) ? NativeToolPaths.CompilerName(paths.Compiler ?? "Local toolchain") : name.Text.Trim();
                    Update(value => value with { Name = title });
                    if (profiles.SelectedItem is ListBoxItem { Content: StackPanel { Children: [TextBlock label, ..] } })
                    {
                        label.Text = title;
                    }
                };
                fields.Children.Add(FormRows.Of("Name", name));
            }
            Field(fields, "C++ compiler", nameof(NativeToolPaths.Compiler), paths.Compiler, (value, path) => value with { Compiler = path },
                installed?.CompilerExecutable, name: "NativeToolchainCompiler");
            Field(fields, "Xmake", nameof(NativeToolPaths.Xmake), paths.Xmake, (value, path) => value with { Xmake = path },
                inherited.XmakeExecutable, name: "NativeToolchainXmake");
            Field(fields, "clangd", nameof(NativeToolPaths.Clangd), paths.Clangd, (value, path) => value with { Clangd = path },
                inherited.Clangd ?? Environment.GetEnvironmentVariable(Clangd.ExecutableVariable), name: "NativeToolchainClangd");
            Field(fields, "Debugger", nameof(NativeToolPaths.LldbDap), paths.LldbDap, (value, path) => value with { LldbDap = path },
                inherited.LldbDap ?? Environment.GetEnvironmentVariable(LldbDiscovery.AdapterVariable), name: "NativeToolchainDebugger");
            Field(advanced, "LLVM bin", nameof(NativeToolPaths.LlvmBin), paths.LlvmBin, (value, path) => value with { LlvmBin = path },
                installed is { Definition.IsLlvm: true } ? installed.LlvmBin : paths.LlvmDirectory, folder: true);
            Field(advanced, "Dependency scanner", nameof(NativeToolPaths.ScanDeps), paths.ScanDeps, (value, path) => value with { ScanDeps = path },
                inherited.ScanDeps ?? Environment.GetEnvironmentVariable(ModuleScanner.ExecutableVariable));
            Field(advanced, "Clang (C)", nameof(NativeToolPaths.Clang), paths.Clang, (value, path) => value with { Clang = path });
            Field(advanced, "Xrepo", nameof(NativeToolPaths.Xrepo), paths.Xrepo, (value, path) => value with { Xrepo = path });
            Field(advanced, "CMake", nameof(NativeToolPaths.CMake), paths.CMake, (value, path) => value with { CMake = path });
            Field(advanced, "Ninja", nameof(NativeToolPaths.Ninja), paths.Ninja, (value, path) => value with { Ninja = path });
            Field(advanced, "clang-format", nameof(NativeToolPaths.Format), paths.Format, (value, path) => value with { Format = path });
            Field(advanced, "clang-tidy", nameof(NativeToolPaths.Tidy), paths.Tidy, (value, path) => value with { Tidy = path });
            view.Children.Add(fields);
            if (installed is { Definition.IsLlvm: false })
            {
                view.Children.Add(FormRows.Note("Use an LLDB DAP adapter for integrated debugging. This GCC download includes GDB for the terminal."));
            }
            if (effective.Compiler is { } compiler && NativeToolPaths.CompilerName(compiler) == "MSVC")
            {
                view.Children.Add(FormRows.Note("MSVC uses the Visual Studio developer environment for the Windows SDK and linker."));
            }
            view.Children.Add(advancedFold.Opener);
            view.Children.Add(advanced);
            view.Children.Add(checkPanel);
            details.Content = view;
            RenderChecks();

            void Update(Func<NativeToolchainProfile, NativeToolchainProfile> update) => Change(settings => settings with
            {
                NativeToolchains = settings.NativeToolchains.Select(value => value.Id == id ? update(value) : value).ToArray(),
            });

            void Field(StackPanel group, string label, string key, string? path, Func<NativeToolPaths, string?, NativeToolPaths> write,
                string? fallback = null, bool folder = false, string? name = null)
            {
                TextBox input = new() { Name = name, Text = path ?? (installed is not null ? fallback : null), PlaceholderText = fallback ?? "Automatic" };
                TextBlock status = FormRows.Note();
                status.Name = $"NativeToolchainStatus{key}";
                bool automatic = path is null;
                string? shown = input.Text;
                ToolTip.SetTip(input, path ?? fallback ?? "Automatic");
                BrowseRow editor = BrowseRow.Of(input, PickAsync);
                ToolButtons.Give(editor.Browse, IconKeys.FolderOpen, $"Choose {label} path", keys: true);
                editor.Children.Add(PathPreview(input));
                Control feedback = CheckFeedback(status, PickAsync, out Action<NativeToolCheck?> show);
                report.Add(key, check =>
                {
                    if (check is not { Message.Length: 0 })
                    {
                        show(check);
                    }
                    if (check is not null && automatic)
                    {
                        shown = check.Path;
                        input.Text = shown;
                        ToolTip.SetTip(input, shown ?? fallback ?? "Automatic");
                    }
                });
                input.TextChanged += (_, _) =>
                {
                    if (string.Equals(input.Text, shown, StringComparison.Ordinal))
                    {
                        return;
                    }
                    probing?.Cancel();
                    string? entered = string.IsNullOrWhiteSpace(input.Text) ? null : input.Text.Trim();
                    ToolTip.SetTip(input, entered ?? fallback ?? "Automatic");
                    if (downloadId is not null)
                    {
                        if (PathNames.Comparer.Equals(entered, fallback))
                        {
                            entered = null;
                        }
                        SetDownloadOverrides(downloadId, write(DownloadOverrides(), entered));
                        restore.IsVisible = Working.NativeToolchainOverrides.ContainsKey(downloadId);
                    }
                    else if (profile is null)
                    {
                        Change(settings => settings with { NativeTools = write(settings.NativeTools, entered) });
                    }
                    else
                    {
                        Update(value => value with { Tools = write(value.Tools, entered) });
                    }
                    shown = input.Text;
                    automatic = entered is null;
                    checks.Remove(checkKey);
                    RenderChecks();
                };
                StackPanel notes = new() { Spacing = Gaps.Tight, Margin = new Thickness(0, Gaps.Tight, 0, 0), Children = { feedback } };
                if (key == nameof(NativeToolPaths.Compiler))
                {
                    notes.Children.Add(buildFeedback);
                    status.PropertyChanged += UpdateNotes;
                    buildStatus.PropertyChanged += UpdateNotes;
                    notes.IsVisible = false;
                }
                else
                {
                    notes.Bind(IsVisibleProperty, status.GetObservable(IsVisibleProperty));
                }
                editor.RowDefinitions = new RowDefinitions("Auto,Auto");
                Grid.SetRow(notes, 1);
                Grid.SetColumnSpan(notes, 2);
                editor.Children.Add(notes);
                group.Children.Add(FormRows.Of(label, editor, top: true));

                void UpdateNotes(object? sender, AvaloniaPropertyChangedEventArgs change)
                {
                    if (change.Property == IsVisibleProperty)
                    {
                        notes.IsVisible = status.IsVisible || buildStatus.IsVisible;
                    }
                }

                async Task PickAsync()
                {
                    string? selected = folder
                        ? (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"Choose {label}" })).FirstOrDefault()?.TryGetLocalPath()
                        : await ChooseToolAsync($"Choose {label}");
                    if (!closed.IsCancellationRequested && selected is not null)
                    {
                        input.Text = selected;
                    }
                }
            }

            void RenderChecks()
            {
                ToolchainChecks? result = checks.GetValueOrDefault(checkKey);
                if (result is not null && result.Paths != Paths())
                {
                    result = null;
                    checks.Remove(checkKey);
                }
                foreach ((string key, Action<NativeToolCheck?> apply) in report)
                {
                    apply(result?.Detection?.GetValueOrDefault(key));
                }
                if (result?.Build is { Path: { } compiler })
                {
                    report[nameof(NativeToolPaths.Compiler)](new(compiler, ""));
                }
                showBuild(result?.Build);
                int? issues = result?.Detection?.Values.Count(check => check.Failed);
                SetCheckState(detectionSummary, detectionIcon, issues switch
                {
                    null => "Not checked",
                    0 => "All tools checked",
                    1 => "1 issue",
                    _ => $"{issues} issues",
                }, issues is null ? null : issues == 0);
                int advancedIssues = result?.Detection?.Count(check => check.Value.Failed && check.Key
                    is not (nameof(NativeToolPaths.Compiler) or nameof(NativeToolPaths.Xmake) or nameof(NativeToolPaths.Clangd) or nameof(NativeToolPaths.LldbDap))) ?? 0;
                advancedFold.Title = advancedIssues == 0 ? "Advanced" : advancedIssues == 1 ? "Advanced · 1 issue" : $"Advanced · {advancedIssues} issues";
                SetCheckState(buildSummary, buildIcon, result?.Build switch
                {
                    null => "Not run",
                    { Failed: true } => "Failed",
                    _ => "Passed",
                }, result?.Build is { } build ? !build.Failed : null);
            }

            async Task CheckAsync(bool build)
            {
                using CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(closed);
                probing = request;
                detect.IsEnabled = testBuild.IsEnabled = false;
                SetCheckState(build ? buildSummary : detectionSummary, build ? buildIcon : detectionIcon,
                    build ? "Building…" : "Checking…", null);
                NativeToolPaths checking = Paths();
                ToolchainChecks result = checks.GetValueOrDefault(checkKey) ?? new(checking);
                try
                {
                    NativeToolPaths selected = id is not null ? checking.PreferProfileTools() : checking;
                    if (build)
                    {
                        NativeToolCheck compiled = await BackgroundWork.Run(() => selected.TestBuildAsync(CanProbe, request.Token), request.Token);
                        result = result with { Build = compiled };
                    }
                    else
                    {
                        IReadOnlyDictionary<string, NativeToolCheck> results = await BackgroundWork.Run(
                            () => selected.InspectAsync(CanProbe, request.Token), request.Token);
                        result = result with { Detection = results };
                    }
                    if (!request.IsCancellationRequested && checking == Paths())
                    {
                        checks[checkKey] = result;
                        RenderChecks();
                    }
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested)
                {
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    if (!request.IsCancellationRequested)
                    {
                        if (build)
                        {
                            showBuild(new(null, error.Message, Failed: true));
                        }
                        SetCheckState(build ? buildSummary : detectionSummary, build ? buildIcon : detectionIcon, "Failed", false);
                        ToolTip.SetTip(build ? buildSummary : detectionSummary, error.Message);
                    }
                }
                finally
                {
                    if (probing == request)
                    {
                        probing = null;
                    }
                    detect.IsEnabled = testBuild.IsEnabled = true;
                }
            }
        }

        void SetDownloadOverrides(string key, NativeToolPaths paths)
        {
            Dictionary<string, NativeToolPaths> overrides = new(Working.NativeToolchainOverrides, StringComparer.Ordinal);
            if (paths == new NativeToolPaths())
            {
                overrides.Remove(key);
            }
            else
            {
                overrides[key] = paths;
            }
            Change(settings => settings with { NativeToolchainOverrides = overrides });
        }

        async Task PickCompilerAsync()
        {
            add.IsEnabled = find.IsEnabled = false;
            try
            {
                if (await ChooseToolAsync("Choose a local C++ compiler") is { } path && !closed.IsCancellationRequested)
                {
                    await AddCompilersAsync([path]);
                }
            }
            finally
            {
                add.IsEnabled = find.IsEnabled = true;
            }
        }

        async Task<string?> ChooseToolAsync(string title)
        {
            IReadOnlyList<IStorageFile> picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                FileTypeFilter = OperatingSystem.IsWindows() ? [new FilePickerFileType("Tool executable") { Patterns = ["*.exe", "*.bat", "*.cmd"] }] : null,
            });
            return picked.FirstOrDefault()?.TryGetLocalPath();
        }

        async Task FindInstalledAsync()
        {
            add.IsEnabled = find.IsEnabled = false;
            notices.Text = "Looking for installed compilers…";
            try
            {
                string? llvm = Working.NativeTools.LlvmBin ?? Environment.GetEnvironmentVariable(Clangd.LlvmBinVariable);
                string[] found = await BackgroundWork.Run(() => NativeToolPaths.InstalledCompilers(llvm).ToArray(), closed);
                if (!closed.IsCancellationRequested)
                {
                    await AddCompilersAsync(found, collapseAliases: true);
                }
            }
            catch (OperationCanceledException) when (closed.IsCancellationRequested)
            {
            }
            finally
            {
                add.IsEnabled = find.IsEnabled = true;
            }
        }

        async Task AddCompilersAsync(IEnumerable<string> compilers, bool collapseAliases = false)
        {
            HashSet<string> known = new(Working.NativeToolchains.Select(profile => profile.Tools.Compiler).OfType<string>(), PathNames.Comparer);
            foreach (ManagedNativeToolchain.Release release in ManagedNativeToolchain.Releases)
            {
                if (ManagedNativeToolchain.Installed(release.Id) is { } managed)
                {
                    known.Add(managed.CompilerExecutable);
                    known.Add(Path.Combine(managed.LlvmBin, NativeToolPaths.Tool("g++")));
                }
            }
            string[] newPaths = [.. compilers.Where(known.Add)];
            if (newPaths.Length == 0)
            {
                notices.Text = "No new compilers found.";
                return;
            }
            notices.Text = "Reading compiler versions…";
            NativeToolchainProfile[] additions;
            try
            {
                additions = await BackgroundWork.Run(async () =>
                {
                    List<NativeToolchainProfile> found = [];
                    foreach (string path in newPaths)
                    {
                        closed.ThrowIfCancellationRequested();
                        string? version = await NativeToolPaths.CompilerVersionAsync(path, CanProbe, closed);
                        if (!collapseAliases || version is null || !found.Any(profile => profile.Name == version
                            && PathNames.Comparer.Equals(Path.GetDirectoryName(profile.Tools.Compiler), Path.GetDirectoryName(path))))
                        {
                            found.Add(new(Guid.NewGuid().ToString("N"), version ?? NativeToolPaths.CompilerName(path), NativeToolPaths.FromCompiler(path)));
                        }
                    }
                    return found.ToArray();
                }, closed);
            }
            catch (OperationCanceledException) when (closed.IsCancellationRequested)
            {
                return;
            }
            if (closed.IsCancellationRequested)
            {
                return;
            }
            notices.Text = additions.Length == 1 ? "1 compiler added." : $"{additions.Length} compilers added.";
            Change(settings => settings with { NativeToolchains = [.. settings.NativeToolchains, .. additions] });
            Reload(additions[0].Id);
        }

        bool CanProbe(string path) => NativeWorkspaceFolder is not { } folder || !PathNames.Within(path, folder) || WorkspaceTrust.Trusts(folder);
    }

    private sealed record ToolchainChecks(NativeToolPaths Paths, IReadOnlyDictionary<string, NativeToolCheck>? Detection = null, NativeToolCheck? Build = null);

    private static TextBlock PathPreview(TextBox input)
    {
        TextBlock preview = new()
        {
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = FieldInsets.InLine,
            TextTrimming = TextTrimming.PathSegmentEllipsis,
        };
        AutomationProperties.SetAccessibilityView(preview, AccessibilityView.Raw);
        input.GotFocus += (_, _) => Refresh();
        input.LostFocus += (_, _) => Refresh();
        input.TextChanged += (_, _) => Refresh();
        Refresh();
        return preview;

        void Refresh()
        {
            preview.Text = input.Text;
            preview.IsVisible = !input.IsFocused && !string.IsNullOrEmpty(preview.Text);
            if (preview.IsVisible)
            {
                input.Foreground = Brushes.Transparent;
            }
            else
            {
                input.ClearValue(TextBox.ForegroundProperty);
            }
        }
    }

    private static Control CheckFeedback(TextBlock status, Func<Task>? pick, out Action<NativeToolCheck?> show)
    {
        status.IsVisible = false;
        TextBlock diagnostic = FormRows.Note();
        ScrollViewer expanded = new() { Content = diagnostic, MaxHeight = 140, IsVisible = false };
        Button more = new() { Name = $"{status.Name}Details", Content = "Details", Classes = { StyleClasses.Link, StyleClasses.Caption }, IsVisible = false };
        more.Click += (_, _) =>
        {
            expanded.IsVisible = !expanded.IsVisible;
            more.Content = expanded.IsVisible ? "Hide details" : "Details";
        };
        Button choose = new() { Content = "Choose path…", Classes = { StyleClasses.Link, StyleClasses.Caption }, IsVisible = false };
        choose.Click += (_, _) =>
        {
            if (pick is not null)
            {
                IdeErrors.Observe(pick());
            }
        };
        StackPanel links = new()
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top,
            Spacing = Gaps.Normal, Margin = new Thickness(Gaps.Normal, 0, 0, 0),
            Children = { choose, more },
        };
        Grid line = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { status, links } };
        Grid.SetColumn(links, 1);
        NativeToolCheck? previous = null;
        show = check =>
        {
            if (previous == check)
            {
                return;
            }
            previous = check;
            bool failed = check?.Failed == true;
            status.Text = check?.Message;
            status.IsVisible = !string.IsNullOrWhiteSpace(status.Text);
            status.Classes.Set(StyleClasses.Error, failed);
            ToolTip.SetTip(status, failed ? null : check?.Detail);
            choose.IsVisible = failed && pick is not null;
            string? detail = check?.Detail?.Trim();
            more.IsVisible = failed && !string.IsNullOrWhiteSpace(detail) && detail != check?.Message;
            more.Content = "Details";
            diagnostic.Text = more.IsVisible && detail is { Length: > 4096 } ? detail[..4096] + "…" : detail;
            expanded.IsVisible = false;
        };
        return new StackPanel { Spacing = Gaps.Tight, Children = { line, expanded } };
    }

    private static Control CheckRow(string title, string name, Button action, out TextBlock state, out RowIcon icon)
    {
        state = FormRows.Note();
        state.Name = name;
        icon = RowIcon.Glyph(IconKeys.Check);
        icon.IsVisible = false;
        StackPanel outcome = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Tight, Children = { icon, state } };
        StackPanel info = new()
        {
            Spacing = Gaps.Hair, VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = title, Classes = { StyleClasses.Strong } }, outcome },
        };
        Grid.SetColumn(action, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { info, action } };
    }

    private static void SetCheckState(TextBlock state, RowIcon icon, string text, bool? passed)
    {
        state.Text = text;
        state.Classes.Set(StyleClasses.Error, passed == false);
        ToolTip.SetTip(state, null);
        icon.IsVisible = passed.HasValue;
        icon.DataKey = passed == false ? IconKeys.Error : IconKeys.Check;
        icon.ForegroundKey = passed == false ? TokenKeys.Error : TokenKeys.Test_Passed;
    }

    private static string InstallationName(string compiler)
    {
        string? folder = Path.GetDirectoryName(compiler);
        string? leaf = Path.GetFileName(folder);
        return string.Equals(leaf, "bin", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileName(Path.GetDirectoryName(folder)) ?? "Local installation"
            : leaf ?? "Local installation";
    }

    private Control ManagedToolchainControls(CancellationToken lifetime, Action changed)
    {
        IReadOnlyList<ManagedNativeToolchain.Release> releases = ManagedNativeToolchain.Releases;
        ComboBox family = new() { Name = "NativeToolchainFamily", ItemsSource = releases.Select(release => release.Family).Distinct().ToArray() };
        ComboBox version = new() { Name = "NativeToolchainVersion" };
        TextBlock state = FormRows.Note();
        state.Name = "ManagedToolchainStatus";
        TextBlock components = FormRows.Note();
        SelectableWords location = new() { Text = ManagedNativeToolchain.InstallFolder, TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Code, StyleClasses.Muted } };
        Button install = new() { Name = "InstallManagedToolchain", Classes = { StyleClasses.Primary } };
        Button stop = new() { Content = "Cancel Installation", IsVisible = false };
        CancellationTokenSource? installing = null;
        ToolFlow actions = new() { Spacing = Gaps.Small, Children = { install, stop } };
        StackPanel panel = new()
        {
            Spacing = Gaps.Wide,
            Children =
            {
                new TextBlock { Text = "Download Toolchain", Classes = { StyleClasses.Strong } },
                FormRows.Of("Compiler family", family),
                FormRows.Of("Version", version),
                components, state, actions, location,
            },
        };
        FormRows.Scope(panel);
        ManagedNativeToolchain.Release? Selected() => releases.FirstOrDefault(release =>
            Equals(release.Family, family.SelectedItem) && Equals(release.Version, version.SelectedItem));
        family.SelectionChanged += (_, _) =>
        {
            version.ItemsSource = releases.Where(release => Equals(release.Family, family.SelectedItem)).Select(release => release.Version).ToArray();
            version.SelectedIndex = 0;
        };
        version.SelectionChanged += (_, _) => ShowInstallation();
        stop.Click += (_, _) => installing?.Cancel();
        install.Click += (_, _) =>
        {
            if (Selected() is not { } release)
            {
                return;
            }
            if (ManagedNativeToolchain.Installed(release.Id) is not null)
            {
                panel.Tag = release.Id;
                changed();
            }
            else if (!AgentAsks.PersonsAlone(Refusals.AgentInstalls) && !AgentAsks.Beside)
            {
                IdeErrors.Observe(InstallAsync(release));
            }
        };
        family.SelectedIndex = 0;
        ShowInstallation();
        return panel;

        void ShowInstallation(string? message = null)
        {
            ManagedNativeToolchain.Release? release = Selected();
            bool ready = ManagedNativeToolchain.Installed(release?.Id) is not null;
            bool available = ManagedNativeToolchain.Available;
            family.IsEnabled = version.IsEnabled = available && installing is null;
            install.IsVisible = available;
            install.IsEnabled = release is not null && installing is null;
            install.Content = ready ? "Show Installed" : "Download and Install";
            stop.IsVisible = installing is not null;
            components.Text = !available || release is null ? null : release.IsLlvm
                ? "Clang, clangd, LLDB and libc++ · Xmake and Xrepo 3.1.2 · Windows x64"
                : "WinLibs GCC, MinGW-w64 UCRT and GDB · Xmake and Xrepo 3.1.2 · Windows x64";
            location.IsVisible = available;
            state.Text = message ?? (!available ? "Toolchain downloads are available on Windows x64."
                : ready ? "Installed" : release is not null ? $"Download size {Sizes.Said(release.DownloadSize)}" : "");
        }

        async Task InstallAsync(ManagedNativeToolchain.Release release)
        {
            if (installing is not null || lifetime.IsCancellationRequested)
            {
                return;
            }
            using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            installing = cancel;
            ShowInstallation("Preparing the toolchain download…");
            string? message = null;
            IProgress<string> progress = new Progress<string>(stage =>
            {
                if (installing == cancel && !cancel.IsCancellationRequested)
                {
                    state.Text = stage;
                }
            });
            try
            {
                await BackgroundWork.Run(() => ManagedNativeToolchain.InstallAsync(release, progress, cancel.Token), cancel.Token);
                if (release.Id == NativeToolchainProfile.ManagedId)
                {
                    foreach (MainWindow window in PitstopApp.Windows)
                    {
                        if (window.Session.Xmake is { IsXmake: true } workspace)
                        {
                            workspace.Refresh();
                        }
                    }
                }
                panel.Tag = release.Id;
            }
            catch (OperationCanceledException)
            {
                message = cancel.IsCancellationRequested ? "Installation canceled." : "The toolchain download timed out.";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException)
            {
                message = error.Message;
            }
            finally
            {
                installing = null;
                if (!lifetime.IsCancellationRequested)
                {
                    ShowInstallation(message);
                    if (message is null)
                    {
                        changed();
                    }
                }
            }
        }
    }
}
