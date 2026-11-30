using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Pitstop.App.Packages;
using Pitstop.App.ToolWindows;
using Pitstop.Core;
using Pitstop.ProjectSystem;
using Pitstop.Xmake;

namespace Pitstop.App.Workspace;

internal sealed class NativePackageDialog : IdeWindow
{
    private readonly ToolTabs.Strip<string> pages = new();
    private readonly ContentControl pageHost = new();
    private readonly Dictionary<string, Control> pageContents = new(StringComparer.Ordinal);
    private readonly StackPanel packageDetails = new() { Spacing = Gaps.Normal, Margin = new Thickness(Gaps.Group), IsVisible = false };
    private readonly StackPanel packageConfiguration = new() { Spacing = Gaps.Normal, IsVisible = false };
    private readonly TextBlock packageTitle = new() { Classes = { StyleClasses.PaneTitle }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock packageSource = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption } };
    private readonly TextBlock packageFacts = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly EmptyState packageEmpty = new("Select a package to see its details.");
    private readonly EmptyState catalogEmpty = new("Reading local package recipes…");
    private readonly XmakeWorkspaceSession session;
    private readonly Func<string, bool> hasUnsavedChanges;
    private readonly XrepoService service = new();
    private readonly TextBox search = SearchBox.Of("Search Xrepo packages");
    private readonly TextBlock catalogCount = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption } };
    private readonly TextBlock indexStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button downloadIndex;
    private sealed record CatalogFilter(string Label, ComboBox Control,
        Func<NativeCatalogPackage, NativeCatalogIndex.Metadata?, IEnumerable<string>> Values);

    private readonly CatalogFilter[] filters =
    [
        new("Repository", new FormDropDown(), (package, _) => [package.Source.Name]),
        new("Category", new FormDropDown(), (_, metadata) => metadata?.Kind is { Length: > 0 } kind ? [kind] : []),
        new("Platform", new FormDropDown(), (_, metadata) => metadata?.Platforms ?? []),
        new("License", new FormDropDown(), (_, metadata) => metadata?.Licenses ?? []),
        new("Tag", new FormDropDown(), (_, metadata) => metadata?.Tags ?? []),
    ];
    private readonly ListBox catalog = new() { Classes = { StyleClasses.Tree }, [AutomationProperties.NameProperty] = "Xrepo packages" };
    private readonly ListBox targets = new() { SelectionMode = SelectionMode.Multiple, MaxHeight = 150, Classes = { StyleClasses.Tree },
        [AutomationProperties.NameProperty] = "Consuming targets" };
    private readonly TextBox constraint = new() { PlaceholderText = "Latest" };
    private readonly ComboBox versions = new FormDropDown();
    private readonly Control recipeVersions;
    private readonly TextBlock description = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, [AutomationProperties.NameProperty] = "Package manager status" };
    private readonly TextBox preview = new()
    {
        AcceptsReturn = true, IsReadOnly = true, IsVisible = false, MinHeight = 100, MaxHeight = 180, Classes = { StyleClasses.Code },
        TextWrapping = TextWrapping.Wrap,
        [AutomationProperties.NameProperty] = "Xmake package change preview",
    };
    private readonly TextBox output = new()
    {
        AcceptsReturn = true, IsReadOnly = true, IsVisible = false, Classes = { StyleClasses.Code },
        [AutomationProperties.NameProperty] = "Package operation output",
    };
    private readonly StackPanel options = new() { Spacing = FormRows.Between };
    private readonly Button refresh;
    private readonly Button updateSources;
    private readonly Button inspect;
    private readonly Button cache;
    private readonly Button planButton;
    private readonly Button remove;
    private readonly Button changeConstraint;
    private readonly Button apply;
    private readonly Button restore;
    private readonly Button upgrade;
    private readonly Button checkUpdates;
    private readonly ListBox updates = new() { Classes = { StyleClasses.Tree },
        [AutomationProperties.NameProperty] = "Package update candidates" };
    private readonly TextBlock updatesSummary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button cancel;
    private readonly List<(NativePackageOption Option, Func<JsonElement> Read)> values = [];
    private readonly TextBlock sourceSummary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock installedSummary = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox installedTarget = new FormDropDown { SelectedIndex = 0 };
    private readonly ListBox installed = new() { Classes = { StyleClasses.Tree },
        [AutomationProperties.NameProperty] = "Installed package bindings" };
    private readonly TextBlock installationTitle = new() { Classes = { StyleClasses.PaneTitle }, TextWrapping = TextWrapping.Wrap };
    private readonly SelectableWords installationPath = new() { Classes = { StyleClasses.Caption }, TextWrapping = TextWrapping.Wrap };
    private readonly EmptyState installedEmpty = new("No installed packages for this target.");
    private readonly EmptyState installationEmpty = new("Select an installed package to view its files.");
    private readonly DockPanel installation = new() { Margin = new Thickness(Gaps.Group), IsVisible = false };
    private readonly TextBox sourceName = new();
    private readonly TextBox sourceLocation = new();
    private readonly TextBox sourceBranch = new();
    private readonly Button addSource;
    private readonly Button removeSource;
    private readonly Button applySource;
    private readonly Button addProjectSource;
    private readonly Button removeProjectSource;
    private readonly Button enableLock;
    private readonly TextBlock lockSummary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button readProjectGraph;
    private readonly Button openInstallation;
    private readonly Button browseFiles;
    private readonly Button openPackageFile;
    private readonly ListBox packageFiles = new() { Classes = { StyleClasses.Tree },
        [AutomationProperties.NameProperty] = "Installed package files" };
    private readonly TextBlock graphSummary = new() { TextWrapping = TextWrapping.Wrap };
    private (string Name, string? Location, string? Branch)? sourceChange;
    private ImmutableArray<NativeCatalogPackage> packages = [];
    private NativeCatalogIndex catalogIndex = new();
    private XmakeWorkspace? inspected;
    private (XmakeWorkspace Workspace, XmakeScriptEdit Edit)? plan;
    private CancellationTokenSource? pending;
    private bool closed;

    internal string? CatalogStateFolder { get; init; }
    internal Action<string>? OpenInstalledFile { get; init; }

    public NativePackageDialog(XmakeWorkspaceSession session, Func<string, bool> hasUnsavedChanges)
    {
        this.session = session;
        this.hasUnsavedChanges = hasUnsavedChanges;
        Title = "Xrepo Package Manager";
        Width = DialogWidths.Workspace;
        Height = 700;
        MinWidth = 660;
        MinHeight = 420;
        FormRows.Scope(this);
        recipeVersions = FormRows.Of("Recipe versions", versions);
        recipeVersions.IsVisible = false;

        refresh = Button("Refresh Catalog", () => RefreshAsync(update: false));
        ToolTip.SetTip(refresh, "Read the package recipes already on disk");
        downloadIndex = Button("Refresh Official Index", DownloadIndexAsync);
        updateSources = Button("Update Repositories", () => RefreshAsync(update: true));
        inspect = Button("Read Package Details", InspectAsync);
        cache = Button("Inspect Cache Variants", InspectCacheAsync);
        openInstallation = Button($"Show in {FileManager.Name}", () =>
        {
            if (installed.SelectedItem is NativePackageInstallation item && Directory.Exists(item.Directory))
            {
                FileManager.Show(this, item.Directory);
            }
            return Task.CompletedTask;
        });
        browseFiles = Button("List Installed Files", BrowsePackageFilesAsync);
        openPackageFile = Button("Open Package File", () =>
        {
            if (packageFiles.SelectedItem is InstalledFile file && File.Exists(file.Path) &&
                NativePackageFiles.PackageOf(PathNames.Canonical(file.Path)) is not null)
            {
                OpenInstalledFile?.Invoke(file.Path);
                Close();
            }
            else
            {
                status.Text = "The installed file is unavailable. List the package files again.";
            }
            return Task.CompletedTask;
        });
        ReusedRows.Use(packageFiles, () =>
        {
            TextBlock item = new() { TextTrimming = TextTrimming.CharacterEllipsis };
            return item.Showing<InstalledFile>(file => item.Text = file.Relative);
        });
        packageFiles.SelectionChanged += (_, _) => UpdateActions();
        ReusedRows.Use(installed, () =>
        {
            TextBlock item = new() { TextTrimming = TextTrimming.CharacterEllipsis };
            return item.Showing<NativePackageInstallation>(binding => item.Text =
                $"{binding.Name} {binding.Version ?? "version unavailable"} · {binding.Target}");
        });
        installedTarget.SelectionChanged += (_, _) => RenderInstalled();
        installed.SelectionChanged += (_, _) =>
        {
            NativePackageInstallation? selected = installed.SelectedItem as NativePackageInstallation;
            installationPath.Text = selected?.Directory;
            installationTitle.Text = selected is null ? null : $"{selected.Name} {selected.Version}".TrimEnd();
            installation.IsVisible = selected is not null;
            installationEmpty.IsVisible = selected is null;
            packageFiles.ItemsSource = null;
            UpdateActions();
        };
        planButton = Button("Preview Add", () => { Preview(removing: false); return Task.CompletedTask; });
        remove = Button("Preview Remove Bindings", () => { Preview(removing: true); return Task.CompletedTask; });
        changeConstraint = Button("Preview Change Constraint", PreviewConstraintAsync);
        apply = Button("Apply and Restore", ApplyAsync);
        apply.Classes.Add(StyleClasses.Primary);
        restore = Button("Restore Project Packages", () => RestoreAsync(upgrading: false));
        upgrade = Button("Upgrade Within Constraints", () => RestoreAsync(upgrading: true));
        checkUpdates = Button("Check for Updates", CheckUpdatesAsync);
        ReusedRows.Use(updates, () =>
        {
            TextBlock heading = new() { Classes = { StyleClasses.PaneTitle } };
            TextBlock versions = new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, TextWrapping = TextWrapping.Wrap };
            TextBlock evidence = new() { TextWrapping = TextWrapping.Wrap };
            StackPanel row = new() { Margin = new Thickness(0, Gaps.Small), Spacing = Gaps.Hair, Children = { heading, versions, evidence } };
            return row.Showing<NativePackageUpdate>(update =>
            {
                heading.Text = update.Declaration.Name;
                versions.Text = $"Installed {update.InstalledVersion ?? "—"}   ·   Resolved {update.ResolvedVersion ?? "—"}   ·   Latest recipe {update.RecipeVersion ?? "—"}";
                evidence.Text = DescribeUpdate(update);
                string consumers = update.Targets.IsDefaultOrEmpty ? "No installed target bindings" : string.Join(", ", update.Targets);
                ToolTip.SetTip(row, $"{update.Repository ?? "Source unavailable"} · {consumers}\n" +
                    $"Requested {update.Declaration.Constraint ?? "default"} · Locked {update.LockedVersion ?? "unavailable"}");
            });
        });
        readProjectGraph = Button("Read Project Dependency Graph", ReadProjectGraphAsync);
        cancel = Button("Cancel Operation", () => { pending?.Cancel(); return Task.CompletedTask; });
        addSource = Button("Preview Add Global Repository", () => { PreviewSource(removing: false); return Task.CompletedTask; });
        removeSource = Button("Preview Remove Global Repository", () => { PreviewSource(removing: true); return Task.CompletedTask; });
        applySource = Button("Apply Global Source Change", ApplySourceAsync);
        addProjectSource = Button("Preview Add Project Repository", () => PreviewProjectSourceAsync(removing: false));
        removeProjectSource = Button("Preview Remove Project Repository", () => PreviewProjectSourceAsync(removing: true));
        enableLock = Button("Preview Enable Package Locking", () => WithWorkspaceAsync((operation, _) =>
        {
            XmakeWorkspace workspace = operation.Snapshot;
            ShowProjectChange(workspace, XmakeProjectEdits.EnablePackageLock(workspace));
            return Task.CompletedTask;
        }));
        sourceName.TextChanged += (_, _) => ClearSource();
        sourceLocation.TextChanged += (_, _) => ClearSource();
        sourceBranch.TextChanged += (_, _) => ClearSource();
        ReusedRows.Use(catalog, () =>
        {
            TextBlock name = new() { TextTrimming = TextTrimming.CharacterEllipsis };
            TextBlock source = new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, TextTrimming = TextTrimming.CharacterEllipsis, [Grid.ColumnProperty] = 1 };
            Grid row = new() { ColumnDefinitions = new ColumnDefinitions("3*,2*"), ColumnSpacing = Gaps.Normal, Children = { name, source } };
            return row.Showing<NativeCatalogPackage>(package => (name.Text, source.Text) = (package.Name, package.Source.Name));
        });
        ReusedRows.Use(targets, () =>
        {
            TextBlock name = new() { TextTrimming = TextTrimming.CharacterEllipsis };
            TextBlock binding = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, [Grid.ColumnProperty] = 1 };
            Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = Gaps.Normal, Children = { name, binding } };
            return row.Showing<string>(target =>
            {
                name.Text = target;
                string? package = (catalog.SelectedItem as NativeCatalogPackage)?.Name;
                NativePackageInstallation? present = inspected?.InstalledPackages.FirstOrDefault(item => item.Target == target && item.Name == package);
                binding.Text = present is not null ? $"Installed {present.Version ?? "version unavailable"}"
                    : inspected?.Targets.Any(item => item.Name == target && item.Packages.Any(required => required.Name == package)) == true ? "Required" : null;
            });
        });
        search.TextChanged += (_, _) => Filter();
        catalog.SelectionChanged += (_, _) =>
        {
            versions.ItemsSource = null;
            recipeVersions.IsVisible = false;
            constraint.Text = null;
            ClearInspection();
        };
        versions.SelectionChanged += (_, _) =>
        {
            if (versions.SelectedItem is string version)
            {
                constraint.Text = version;
            }
        };
        constraint.TextChanged += (_, _) => ClearInspection();
        targets.SelectionChanged += (_, _) => ClearPlan();
        session.Changed += WorkspaceChanged;
        Closed += (_, _) =>
        {
            closed = true;
            pending?.Cancel();
            session.Changed -= WorkspaceChanged;
        };

        FormFold filterPanel = new() { Title = "Catalog filters" };
        AutomationProperties.SetName(filterPanel.Opener, "Catalog filters");
        foreach (CatalogFilter filter in filters)
        {
            filterPanel.Rows.Children.Add(FormRows.Of(filter.Label, filter.Control));
            filter.Control.SelectionChanged += (_, _) => Filter();
        }
        filterPanel.Rows.Children.Add(downloadIndex);
        filterPanel.Rows.Children.Add(indexStatus);
        DockPanel searchBar = new() { Children = { refresh, search } };
        refresh.Margin = new Thickness(Gaps.Small, 0, 0, 0);
        DockPanel.SetDock(refresh, Dock.Right);
        DockPanel filtersBar = new() { Children = { catalogCount, filterPanel.Opener } };
        catalogCount.HorizontalAlignment = HorizontalAlignment.Right;
        catalogCount.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(catalogCount, Dock.Right);
        StackPanel browseControls = new() { Margin = new Thickness(0, 0, 0, Gaps.Small), Spacing = Gaps.Small, Children =
        {
            searchBar, filtersBar, filterPanel.Rows,
        } };
        DockPanel browser = new() { Margin = new Thickness(Gaps.Normal), Children = { browseControls, new Panel { Children = { catalog, catalogEmpty } } } };
        DockPanel.SetDock(browseControls, Dock.Top);
        packageDetails.Children.AddRange([packageTitle, packageSource, description, packageFacts, FormRows.Of("Version constraint", constraint), recipeVersions,
            new ToolFlow { Spacing = Gaps.Small, Children = { inspect, cache } }, packageConfiguration]);
        packageConfiguration.Children.AddRange([FormRows.Of("Targets", targets),
            new ToolFlow { Spacing = Gaps.Small, Children = { planButton, remove, changeConstraint } }, options]);
        AddPage("Discover", new PaneSplit(browser, new Panel
        {
            Children = { new ScrollViewer { Content = packageDetails }, packageEmpty },
        }, "2*,1,3*"));

        DockPanel bindings = new() { Margin = new Thickness(Gaps.Normal), Children =
        {
            new StackPanel { [DockPanel.DockProperty] = Dock.Top, Spacing = Gaps.Small, Margin = new Thickness(0, 0, 0, Gaps.Normal), Children =
                { FormRows.Of("Target filter", installedTarget), installedSummary } },
            new Panel { Children = { installed, installedEmpty } },
        } };
        installation.Children.AddRange([
            new StackPanel
            {
                [DockPanel.DockProperty] = Dock.Top, Spacing = Gaps.Normal,
                Children = { installationTitle, installationPath, new ToolFlow { Spacing = Gaps.Small, Children = { openInstallation, browseFiles, openPackageFile } } },
            },
            packageFiles,
        ]);
        AddPage("Installed", new PaneSplit(bindings, new Panel
        {
            Children = { installation, installationEmpty },
        }, "2*,1,3*"));
        AddPage("Updates", new DockPanel { Margin = new Thickness(Gaps.Group), Children =
        {
            new StackPanel { [DockPanel.DockProperty] = Dock.Top, Spacing = Gaps.Normal, Children =
                { new ToolFlow { Spacing = Gaps.Small, Children = { checkUpdates, upgrade } }, updatesSummary } },
            updates,
        } });
        AddPage("Sources", ScrollPage(new ToolFlow { Spacing = Gaps.Small, Children = { updateSources } }, sourceSummary,
            FormRows.Of("Repository name", sourceName), FormRows.Of("URL or local directory", sourceLocation), FormRows.Of("Branch", sourceBranch),
            new ToolFlow { Spacing = Gaps.Small, Children = { addSource, removeSource, applySource } },
            new ToolFlow { Spacing = Gaps.Small, Children = { addProjectSource, removeProjectSource } }));
        AddPage("Dependency graph", ScrollPage(readProjectGraph, graphSummary));
        AddPage("Locking", ScrollPage(lockSummary, enableLock));
        output.Margin = new Thickness(Gaps.Normal);
        EmptyState noOutput = new("Package operation output will appear here.");
        output.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty)
            {
                noOutput.IsVisible = !output.IsVisible;
            }
        };
        AddPage("Output", new Panel { Children = { output, noOutput } });

        pages.Margin = new Thickness(Gaps.Normal, Gaps.Small);
        Border pageBar = ToolBars.Top(pages);
        StackPanel review = new()
        {
            Margin = new Thickness(Gaps.Group, Gaps.Small), Spacing = Gaps.Small,
            Children = { new TextBlock { Text = "Review changes to xmake.lua", Classes = { StyleClasses.PaneTitle } }, preview },
        };
        review.Bind(IsVisibleProperty, preview.GetObservable(IsVisibleProperty));
        apply.Bind(IsVisibleProperty, preview.GetObservable(IsVisibleProperty));
        DockPanel.SetDock(review, Dock.Bottom);
        pages.Chosen += (_, page) => SelectPage(page);
        catalogEmpty.ActionRequested += (_, _) => SelectPage("Sources");
        SelectPage("Discover");
        Content = DialogFooter.Page(new DockPanel { Children = { pageBar, review, pageHost } },
            DialogFooter.Bar(DialogFooter.Listed(cancel, apply, restore), status));
        status.Text = "Reading local package repositories…";
        WorkspaceChanged(null, EventArgs.Empty);
        Opened += (_, _) => IdeErrors.Observe(ReadLocalCatalogOnOpenAsync());
    }

    private async Task ReadLocalCatalogOnOpenAsync()
    {
        await RefreshAsync(update: false);
        if (!closed)
        {
            Filter();
        }
    }

    internal void RevealInstallation(NativePackageInstallation package)
    {
        SelectPage("Installed");
        installedTarget.SelectedItem = package.Target;
        installed.SelectedItem = installed.Items.OfType<NativePackageInstallation>().FirstOrDefault(item =>
            item.Name == package.Name && item.Version == package.Version && PathNames.Same(item.Directory, package.Directory));
    }

    private void AddPage(string title, Control content)
    {
        pages.Add(title, title);
        pageContents.Add(title, content);
    }

    private void SelectPage(string page)
    {
        pages.Choice = page;
        pageHost.Content = pageContents[page];
    }

    private static ScrollViewer ScrollPage(params Control[] controls)
    {
        StackPanel panel = new() { Margin = new Thickness(Gaps.Group), Spacing = Gaps.Normal };
        panel.Children.AddRange(controls);
        return new ScrollViewer { Content = panel };
    }

    private static Button Button(string name, Func<Task> action)
    {
        Button button = new() { Content = name };
        button.Click += (_, _) => IdeErrors.Observe(action());
        return button;
    }

    private void WorkspaceChanged(object? sender, EventArgs args)
    {
        if (inspected != session.Snapshot || session.IsEvaluating)
        {
            ClearInspection();
        }
        if (session.IsEvaluating)
        {
            graphSummary.Text = "";
            updates.ItemsSource = null;
            updatesSummary.Text = "";
        }
        string? previousTarget = installedTarget.SelectedIndex > 0 ? installedTarget.SelectedItem as string : null;
        string[] installedTargets = ["All targets", .. session.Snapshot?.Targets.Select(target => target.Name) ?? []];
        installedTarget.ItemsSource = installedTargets;
        installedTarget.SelectedIndex = previousTarget is null ? 0 : Math.Max(0, Array.IndexOf(installedTargets, previousTarget));
        RenderInstalled();
        lockSummary.Text = session.Snapshot is { } snapshot
            ? $"{(snapshot.PackageLockEnabled ? "Package locking enabled" : "Package locking disabled")} · " +
                $"{snapshot.Configuration.Platform} / {snapshot.Configuration.Architecture}\n" +
                (snapshot.PackageLocks.IsDefaultOrEmpty ? "No locked entries reported." :
                    string.Join("\n", snapshot.PackageLocks.Select(package =>
                        $"{package.Key} · {package.Version ?? package.Branch ?? "version unavailable"}" +
                        (package.Revision is { } revision ? $" · {revision}" : ""))))
            : "Wait for Xmake to evaluate the active project.";
        UpdateActions();
    }

    private void RenderInstalled()
    {
        XmakeWorkspace? workspace = session.Snapshot;
        if (workspace is null)
        {
            installed.ItemsSource = null;
            installedSummary.Text = "Wait for the active Xmake configuration.";
            installedEmpty.IsVisible = false;
            return;
        }
        string? target = installedTarget.SelectedIndex > 0 ? installedTarget.SelectedItem as string : null;
        NativePackageInstallation[] bindings = [.. workspace.InstalledPackages.Where(package => target is null || package.Target == target)
            .OrderBy(package => package.Name, StringComparer.Ordinal).ThenBy(package => package.Target, StringComparer.Ordinal)];
        installed.ItemsSource = bindings;
        installedEmpty.IsVisible = bindings.Length == 0;
        installedEmpty.Text = target is null ? "No packages are installed for this project." : "No packages are installed for this target.";
        installedSummary.Text = $"{workspace.Configuration.Mode} · {workspace.Configuration.Platform} / {workspace.Configuration.Architecture}\n" +
            $"{bindings.Length} installed target bindings · {workspace.DeclaredPackages.Length} project declarations";
        if (target is not null && workspace.Targets.FirstOrDefault(item => item.Name == target) is { } consumer)
        {
            string[] unavailable = consumer.Packages.Where(package => !bindings.Any(binding => binding.Name == package.Name))
                .Select(package => package.Name).ToArray();
            if (unavailable.Length > 0)
            {
                installedSummary.Text += $"\nInstallation files unavailable for {string.Join(", ", unavailable)}.";
            }
        }
    }

    private void UpdateActions()
    {
        bool ready = !closed && pending is null && session.WhyNotOperate is null;
        refresh.IsEnabled = updateSources.IsEnabled = restore.IsEnabled = upgrade.IsEnabled = ready;
        downloadIndex.IsEnabled = ready;
        inspect.IsEnabled = ready && catalog.SelectedItem is NativeCatalogPackage;
        cache.IsEnabled = inspect.IsEnabled;
        planButton.IsEnabled = inspect.IsEnabled && inspected is not null && targets.SelectedItems?.Count > 0;
        remove.IsEnabled = planButton.IsEnabled;
        changeConstraint.IsEnabled = planButton.IsEnabled && targets.SelectedItems?.Count == 1;
        apply.IsEnabled = ready && plan is not null;
        addSource.IsEnabled = removeSource.IsEnabled = ready;
        addProjectSource.IsEnabled = removeProjectSource.IsEnabled = ready;
        readProjectGraph.IsEnabled = ready;
        checkUpdates.IsEnabled = ready && session.Snapshot is { DeclaredPackages.IsEmpty: false };
        openInstallation.IsEnabled = ready && installed.SelectedItem is NativePackageInstallation;
        browseFiles.IsEnabled = ready && installed.SelectedItem is NativePackageInstallation;
        openPackageFile.IsEnabled = ready && packageFiles.SelectedItem is InstalledFile;
        enableLock.IsEnabled = ready && session.Snapshot is { PackageLockEnabled: false };
        applySource.IsEnabled = ready && sourceChange is not null;
        cancel.IsEnabled = pending is not null;
        catalog.IsEnabled = search.IsEnabled = constraint.IsEnabled = options.IsEnabled = targets.IsEnabled = pending is null;
        sourceName.IsEnabled = sourceLocation.IsEnabled = sourceBranch.IsEnabled = pending is null;
        versions.IsEnabled = ready && versions.ItemCount > 0;
        cancel.IsVisible = pending is not null;
    }

    private void Filter()
    {
        string key = search.Text?.Trim() ?? string.Empty;
        CatalogFilter[] selected = [.. filters.Where(filter => filter.Control.SelectedIndex > 0)];
        NativeCatalogPackage[] matches = [.. packages.Where(package =>
        {
            NativeCatalogIndex.Metadata? metadata = catalogIndex.Of(package);
            return (package.Name.Contains(key, StringComparison.OrdinalIgnoreCase) ||
                package.Source.Name.Contains(key, StringComparison.OrdinalIgnoreCase) ||
                metadata?.Description?.Contains(key, StringComparison.OrdinalIgnoreCase) == true) &&
                selected.All(filter => filter.Values(package, metadata).Contains((string)filter.Control.SelectedItem!, StringComparer.OrdinalIgnoreCase));
        })];
        catalog.ItemsSource = matches;
        catalogCount.Text = $"{matches.Length} of {packages.Length} packages";
        catalogEmpty.IsVisible = matches.Length == 0;
        catalogEmpty.Text = packages.Length == 0 ? "No local package recipes are available." : "No packages match your search and filters.";
        catalogEmpty.Offer(packages.Length == 0 ? "xrepo.sources" : null, "View Package Sources");
    }

    private void ClearPlan()
    {
        plan = null;
        preview.IsVisible = false;
        UpdateActions();
    }

    private void ClearSource()
    {
        sourceChange = null;
        ClearPlan();
    }

    private Task PreviewProjectSourceAsync(bool removing)
    {
        string name = sourceName.Text?.Trim() ?? "";
        string? location = removing ? null : sourceLocation.Text?.Trim() ?? "";
        string? branch = removing ? null : sourceBranch.Text?.Trim();
        return WithWorkspaceAsync(async (operation, token) =>
        {
            XmakeWorkspace workspace = operation.Snapshot;
            if (!removing && (await service.ReadSourcesAsync(workspace, token)).Any(source =>
                !source.Global && source.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("A project repository already uses this name.");
            }
            if (operation.IsCurrent && !closed)
            {
                ShowProjectChange(workspace, XmakeProjectEdits.EditPackageRepository(workspace, name, location, branch));
            }
        });
    }

    private void ShowProjectChange(XmakeWorkspace workspace, XmakeScriptEdit edit)
    {
        plan = (workspace, edit);
        preview.Text = edit.Removed is { } removed
            ? $"Before\n{removed}\nAfter\n{(edit.Addition.Length == 0 ? "(block removed)" : edit.Addition)}"
            : edit.Addition;
        preview.IsVisible = true;
        preview.BringIntoView();
        status.Text = "Review the change to xmake.lua. Applying also runs Xmake's package restore.";
        UpdateActions();
    }

    private void PreviewSource(bool removing)
    {
        string name = sourceName.Text?.Trim() ?? "";
        string? location = removing ? null : sourceLocation.Text?.Trim() ?? "";
        string? branch = removing ? null : sourceBranch.Text?.Trim();
        try
        {
            XrepoService.ValidateGlobalSource(name, location, branch);
            sourceChange = (name, location, branch);
            status.Text = $"{(removing ? "Remove" : "Add")} the global Xmake repository {name}. This affects every Xmake project using this installation.";
        }
        catch (ArgumentException error)
        {
            sourceChange = null;
            status.Text = error.Message;
        }
        UpdateActions();
    }

    private Task ApplySourceAsync() => WithWorkspaceAsync(async (operation, token) =>
    {
        if (sourceChange is not { } source || !operation.IsCurrent)
        {
            return;
        }
        ClearSource();
        if (source.Location is { } location)
        {
            await service.AddGlobalSourceAsync(operation.Snapshot, source.Name, location, source.Branch, token);
        }
        else
        {
            await service.RemoveGlobalSourceAsync(operation.Snapshot, source.Name, token);
        }
        if (!closed)
        {
            status.Text = "Xmake changed the global source. Refresh the catalog to read its current sources.";
        }
    });

    private void ClearInspection()
    {
        inspected = null;
        options.Children.Clear();
        values.Clear();
        NativeCatalogPackage? selected = catalog.SelectedItem as NativeCatalogPackage;
        packageTitle.Text = selected?.Name;
        packageSource.Text = selected?.Source.Name;
        description.Text = selected is null ? null : catalogIndex.Of(selected)?.Description;
        description.IsVisible = !string.IsNullOrWhiteSpace(description.Text);
        packageFacts.IsVisible = false;
        packageDetails.IsVisible = selected is not null;
        packageEmpty.IsVisible = selected is null;
        packageConfiguration.IsVisible = false;
        targets.ItemsSource = null;
        ClearPlan();
    }

    private Task RefreshAsync(bool update) => WithWorkspaceAsync(async (operation, token) =>
    {
        string version = await service.ValidateAsync(operation.Snapshot, token);
        if (update)
        {
            await service.RefreshRepositoriesAsync(operation.Snapshot, token);
        }
        ImmutableArray<NativePackageSource> sources = await service.ReadSourcesAsync(operation.Snapshot, token);
        (ImmutableArray<NativeCatalogPackage> found, NativeCatalogIndex index) = await BackgroundWork.Run(() =>
            (XrepoService.ReadLocalCatalog(sources, token), NativeCatalogIndex.Read(sources, CatalogStateFolder, token)), token);
        if (operation.IsCurrent && !closed)
        {
            packages = found;
            catalogIndex = index;
            foreach (CatalogFilter filter in filters)
            {
                string[] choices = [.. found.SelectMany(package => filter.Values(package, index.Of(package)))
                    .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
                string? selected = filter.Control.SelectedIndex > 0 ? filter.Control.SelectedItem as string : null;
                filter.Control.ItemsSource = new[] { "All" }.Concat(choices).ToArray();
                filter.Control.SelectedIndex = selected is null ? 0 : Array.FindIndex(choices,
                    value => value.Equals(selected, StringComparison.OrdinalIgnoreCase)) + 1;
                filter.Control.IsEnabled = choices.Length > 0;
            }
            indexStatus.Text = index.OfficialGenerated is { } generated
                ? $"Official discovery metadata dated {generated.UtcDateTime:yyyy-MM-dd HH:mm} UTC. Local recipes determine availability."
                : "No official index cached. Local repository metadata is available where supplied.";
            Filter();
            sourceSummary.Text = string.Join("\n", sources.Select(source =>
                $"{source.Name} · {(source.Global ? "Global" : "Project")} · {source.Branch ?? "Branch unavailable"} · " +
                $"{source.Location ?? source.Directory} · {(Directory.Exists(source.Directory) ? "Local files available" : "Local files unavailable")}"));
            status.Text = $"{found.Length} packages in {sources.Length} configured sources · Xrepo {version}";
        }
    });

    private async Task DownloadIndexAsync()
    {
        bool downloaded = false;
        await WithWorkspaceAsync(async (_, token) =>
        {
            if (CatalogStateFolder is not { } folder)
            {
                return;
            }
            try
            {
                await NativeCatalogIndex.DownloadAsync(folder, token);
                downloaded = true;
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or TaskCanceledException)
            {
                status.Text = "The official package index is unavailable. The saved catalog is still available.";
            }
        });
        if (downloaded && !closed)
        {
            await RefreshAsync(update: false);
        }
    }

    private Task InspectAsync()
    {
        if (catalog.SelectedItem is not NativeCatalogPackage selected)
        {
            return Task.CompletedTask;
        }
        string? requested = constraint.Text;
        return WithWorkspaceAsync(async (operation, token) =>
        {
            NativePackageDetails data = await service.ReadDetailsAsync(operation.Snapshot, selected, requested, token);
            NativePackageGraph graph = await service.ReadGraphAsync(operation.Snapshot, selected, requested, token);
            if (!operation.IsCurrent || closed)
            {
                return;
            }
            ClearInspection();
            inspected = operation.Snapshot;
            packageConfiguration.IsVisible = true;
            versions.ItemsSource = data.AvailableVersions;
            recipeVersions.IsVisible = versions.ItemCount > 0;
            string consumers = string.Join(", ", operation.Snapshot.Targets.Where(target => target.Packages.Any(package => package.Name == selected.Name))
                .Select(target => target.Name));
            description.Text = string.Join("\n", new[] { data.Description ?? catalogIndex.Of(selected)?.Description, data.Homepage }
                .Where(line => !string.IsNullOrWhiteSpace(line)));
            description.IsVisible = !string.IsNullOrEmpty(description.Text);
            packageFacts.Text = string.Join("\n", new[]
            {
                $"Resolved {data.ResolvedVersion ?? "unavailable"} · License {data.License ?? "unavailable"}",
                $"Configuration {data.Platform ?? "unknown"} / {data.Architecture ?? "unknown"}",
                data.HasFetchInfo ? "Xmake found a usable package for this configuration." : "Xmake did not report installed library information.",
                consumers.Length == 0 ? null : $"Consuming targets: {consumers}",
            }.Where(line => !string.IsNullOrWhiteSpace(line)));
            packageFacts.IsVisible = true;
            string rootScript = Path.Combine(operation.Snapshot.Root, XmakeService.ProjectFile);
            targets.ItemsSource = operation.Snapshot.Targets.Where(target => PathNames.Same(target.Script, rootScript)).Select(target => target.Name).ToArray();
            FormFold builtIn = new() { Title = "Build options" };
            foreach (NativePackageOption option in data.Options.Where(option => !option.ReadOnly))
            {
                AddOption(option, option.BuiltIn ? builtIn.Rows : options);
            }
            if (builtIn.Rows.Children.Count > 0)
            {
                options.Children.AddRange([builtIn.Opener, builtIn.Rows]);
            }
            if (!graph.Packages.IsDefaultOrEmpty)
            {
                FormFold dependencies = new() { Title = "Package dependencies" };
                dependencies.Rows.Children.Add(new TextBlock { Text = FormatGraph(graph), TextWrapping = TextWrapping.Wrap });
                options.Children.AddRange([dependencies.Opener, dependencies.Rows]);
            }
            status.Text = $"Package details from {data.Repository ?? selected.Source.Name}.";
        });
    }

    private Task ReadProjectGraphAsync() => WithWorkspaceAsync(async (operation, token) =>
    {
        NativePackageGraph graph = await service.ReadProjectGraphAsync(operation.Snapshot, token);
        if (operation.IsCurrent && !closed)
        {
            graphSummary.Text = graph.Packages.Length == 0 ? "No project dependencies reported." : FormatGraph(graph);
            status.Text = $"Xmake reported {graph.Packages.Length} dependency graph entries.";
        }
    });

    private sealed record InstalledFile(string Path, string Relative);

    private Task BrowsePackageFilesAsync()
    {
        if (installed.SelectedItem is not NativePackageInstallation package)
        {
            return Task.CompletedTask;
        }
        return WithWorkspaceAsync(async (operation, token) =>
        {
            if (NativePackageFiles.PackageOf(package.Directory) is null)
            {
                status.Text = "Xmake has no package manifest for this directory.";
                return;
            }
            InstalledFile[] files = await BackgroundWork.Run(() =>
            {
                EnumerationOptions options = new() { RecurseSubdirectories = true, MaxRecursionDepth = 12,
                    AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
                List<InstalledFile> matching = [];
                foreach (string section in new[] { "include", "lib", "modules", "share" })
                {
                    string directory = Path.Combine(package.Directory, section);
                    if (!Directory.Exists(directory) || !PathNames.Same(directory, PathNames.Canonical(directory)))
                    {
                        continue;
                    }
                    foreach (string path in Directory.EnumerateFiles(directory, "*", options))
                    {
                        token.ThrowIfCancellationRequested();
                        matching.Add(new InstalledFile(path, Path.GetRelativePath(package.Directory, path)));
                        if (matching.Count == 500)
                        {
                            return matching.ToArray();
                        }
                    }
                }
                return matching.ToArray();
            }, token);
            if (operation.IsCurrent && !closed && Equals(installed.SelectedItem, package))
            {
                packageFiles.ItemsSource = files;
                status.Text = $"{files.Length} package files{(files.Length == 500 ? " shown. Open the installation folder for more." : ".")}";
            }
        });
    }

    private Task CheckUpdatesAsync()
    {
        NativeCatalogPackage? recipe = catalog.SelectedItem as NativeCatalogPackage;
        return WithWorkspaceAsync(async (operation, token) =>
        {
            if (operation.Snapshot.ProjectFiles.Any(hasUnsavedChanges))
            {
                status.Text = "Save modified Xmake project scripts before checking update candidates.";
                return;
            }
            ImmutableArray<NativePackageUpdate> rows = await service.InspectUpdatesAsync(operation.Snapshot, recipe, token);
            if (operation.IsCurrent && !closed)
            {
                updates.ItemsSource = rows;
                int count = rows.Count(update => update.Status == NativePackageUpdateStatus.ResolverCandidate);
                updatesSummary.Text = $"{count} resolver candidates in {operation.Snapshot.Configuration.Mode} · " +
                    $"{operation.Snapshot.Configuration.Platform} / {operation.Snapshot.Configuration.Architecture}";
                status.Text = "Xmake finished checking saved requirements. Install and build to verify a candidate.";
            }
        });
    }

    private static string DescribeUpdate(NativePackageUpdate update) => update.Status switch
    {
        NativePackageUpdateStatus.ResolverCandidate => "Xmake resolves a newer version with the same effective configuration",
        NativePackageUpdateStatus.ConstraintChangeNeeded => "A newer recipe release is outside the current resolution",
        NativePackageUpdateStatus.CurrentResolution => "The current resolution is unchanged",
        NativePackageUpdateStatus.RepositoryChanged => "Review a repository change",
        NativePackageUpdateStatus.ConfigurationChanged => "Review an effective configuration change",
        _ => "Update availability is unknown",
    };

    private static string FormatGraph(NativePackageGraph graph) => string.Join("\n", graph.Packages.Select(node =>
        $"{node.Name} {node.Version} · {(node.IsDirect ? "Direct" : "Transitive")}" +
        (node.Dependencies.IsDefaultOrEmpty ? "" : $" → {string.Join(", ", node.Dependencies)}")));

    private Task InspectCacheAsync()
    {
        if (catalog.SelectedItem is not NativeCatalogPackage selected)
        {
            return Task.CompletedTask;
        }
        return WithWorkspaceAsync(async (operation, token) =>
        {
            ImmutableArray<NativeCachedPackageVariant> variants = await service.ReadCacheAsync(operation.Snapshot, selected, token);
            if (operation.IsCurrent && !closed)
            {
                output.Text = string.Join("\n", variants.Select(item =>
                    $"{item.Version} · {item.Platform} / {item.Architecture} · {item.Hash}"));
                output.IsVisible = variants.Length > 0;
                if (output.IsVisible)
                {
                    SelectPage("Output");
                }
                status.Text = variants.Length == 0 ? "Xrepo reported no readable cache variants for this package."
                    : $"{variants.Length} cache variants for {selected.Name}.";
            }
        });
    }

    private void AddOption(NativePackageOption option, StackPanel panel)
    {
        ImmutableArray<JsonElement> choices = option.Choices;
        if (option.Type == "boolean" && choices.IsDefaultOrEmpty)
        {
            choices = [JsonSerializer.SerializeToElement(true), JsonSerializer.SerializeToElement(false)];
        }
        string fallback = option.Default.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? "Use recipe default" : $"Default: {option.Default}";
        Control editor;
        Func<JsonElement> read;
        if (!choices.IsDefaultOrEmpty)
        {
            ComboBox choice = new FormDropDown { ItemsSource = new[] { fallback }.Concat(choices.Select(value => value.ToString())).ToArray(), SelectedIndex = 0 };
            choice.SelectionChanged += (_, _) => ClearPlan();
            read = () => choice.SelectedIndex > 0 ? choices[choice.SelectedIndex - 1] : default;
            editor = choice;
        }
        else if (option.Type is "string" or "integer" or "number")
        {
            TextBox text = new() { PlaceholderText = fallback };
            text.TextChanged += (_, _) => ClearPlan();
            read = () => string.IsNullOrEmpty(text.Text) ? default
                : option.Type == "string" ? JsonSerializer.SerializeToElement(text.Text)
                : long.TryParse(text.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number)
                    ? JsonSerializer.SerializeToElement(number) : throw new ArgumentException($"{option.Name} requires an integer.");
            editor = text;
        }
        else
        {
            return;
        }
        ToolTip.SetTip(editor, option.Description);
        panel.Children.Add(FormRows.Of(option.Name, editor));
        values.Add((option, read));
    }

    private void Preview(bool removing)
    {
        if (catalog.SelectedItem is not NativeCatalogPackage selected || inspected is not { } workspace ||
            workspace != session.Snapshot)
        {
            return;
        }
        try
        {
            Dictionary<string, JsonElement> settings = values.Select(value => (value.Option.Name, Value: value.Read()))
                .Where(value => value.Value.ValueKind != JsonValueKind.Undefined).ToDictionary(value => value.Name, value => value.Value);
            XmakeTarget[] consuming = workspace.Targets.Where(target => targets.SelectedItems?.Contains(target.Name) == true).ToArray();
            XmakeScriptEdit edit = removing ? XmakeProjectEdits.RemovePackageBindings(workspace, selected, consuming)
                : XmakeProjectEdits.AddPackage(workspace, selected, constraint.Text, consuming, settings);
            plan = (workspace, edit);
            preview.Text = edit.Removed is { } removed
                ? $"Before\n{removed}\nAfter\n{(edit.Addition.Length == 0 ? "(block removed)" : edit.Addition)}"
                : edit.Addition;
            preview.IsVisible = true;
            status.Text = removing ? "Review the bindings to remove from xmake.lua. Applying refreshes Xmake's project packages."
                : "Review the text to append to xmake.lua. Applying also runs Xmake's package restore.";
            UpdateActions();
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or UntrustedFolderException)
        {
            status.Text = error.Message;
        }
    }

    private Task PreviewConstraintAsync()
    {
        if (catalog.SelectedItem is not NativeCatalogPackage package || inspected is not { } reviewed ||
            targets.SelectedItems?.Count != 1 || targets.SelectedItem is not string target)
        {
            return Task.CompletedTask;
        }
        string? requested = constraint.Text;
        return WithWorkspaceAsync((operation, _) =>
        {
            if (reviewed == operation.Snapshot)
            {
                XmakeTarget consumer = reviewed.Targets.Single(item => item.Name == target);
                XmakeScriptEdit edit = XmakeProjectEdits.ChangePackageConstraint(reviewed, package, requested, consumer);
                ShowProjectChange(reviewed, edit);
                status.Text = "Review the package requirement change for all its consuming targets. Applying runs Xmake's package restore.";
            }
            return Task.CompletedTask;
        });
    }

    private Task ApplyAsync()
    {
        if (plan is not { } reviewed)
        {
            return Task.CompletedTask;
        }
        return WithWorkspaceAsync(async (operation, token) =>
        {
            if (reviewed.Workspace != operation.Snapshot || !operation.IsCurrent || operation.Snapshot.ProjectFiles.Any(hasUnsavedChanges))
            {
                status.Text = "Review the current saved xmake.lua before applying a package change.";
                return;
            }
            reviewed.Edit.Apply(reviewed.Edit.Addition);
            ClearPlan();
            try
            {
                Report(await service.RestoreAsync(operation.Snapshot, token, ProgressFor(token)));
            }
            catch (XmakeException error)
            {
                throw new XmakeException($"The reviewed project change was saved. {error.Message}", error);
            }
            finally
            {
                session.Refresh();
            }
        });
    }

    private Task RestoreAsync(bool upgrading) => WithWorkspaceAsync(async (operation, token) =>
    {
        if (operation.Snapshot.ProjectFiles.Any(hasUnsavedChanges))
        {
            status.Text = "Save modified Xmake project scripts before resolving packages.";
            return;
        }
        try
        {
            IProgress<string> progress = ProgressFor(token);
            Report(upgrading ? await service.UpgradeAsync(operation.Snapshot, token, progress) : await service.RestoreAsync(operation.Snapshot, token, progress));
        }
        finally
        {
            session.Refresh();
        }
    });

    private void Report(string text)
    {
        if (!closed)
        {
            output.Text = text;
            output.IsVisible = text.Length != 0;
            status.Text = "Xmake completed the package operation.";
        }
    }

    private Progress<string> ProgressFor(CancellationToken token)
    {
        output.Text = "";
        output.IsVisible = false;
        Queue<string> messages = new();
        return new Progress<string>(stage =>
        {
            if (!closed && !token.IsCancellationRequested && pending?.Token == token)
            {
                if (messages.Count == 100)
                {
                    messages.Dequeue();
                }
                messages.Enqueue(stage);
                status.Text = stage;
                output.Text = string.Join(Environment.NewLine, messages);
                output.IsVisible = true;
            }
        });
    }

    private async Task WithWorkspaceAsync(Func<XmakeWorkspaceSession.Operation, CancellationToken, Task> work)
    {
        if (pending is not null || session.BeginOperation() is not { } operation)
        {
            status.Text = session.WhyNotOperate ?? "Wait for the current project evaluation.";
            return;
        }
        using (operation)
        using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(operation.Stopping))
        using (BackgroundWork.Scope())
        {
            pending = stop;
            status.Text = "Xmake is working…";
            UpdateActions();
            try
            {
                await work(operation, stop.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                status.Text = "The package operation was canceled.";
            }
            catch (Exception error) when (error is XmakeException or ArgumentException or InvalidOperationException or IOException
                or UnauthorizedAccessException or UntrustedFolderException or JsonException or TimeoutException)
            {
                status.Text = error.Message;
            }
            finally
            {
                pending = null;
            }
        }
        UpdateActions();
    }
}
