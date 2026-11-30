using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Pitstop.App.ToolWindows;
using Pitstop.Core;
using Pitstop.Modules.Inspections;

namespace Pitstop.App.Settings;

public sealed partial class SettingsDialog
{
    internal InspectionPreferences? ProjectInspections { get; init; }

    private void AddCppInspectionSettings()
    {
        ComboBox profiles = new() { ItemsSource = Enum.GetValues<InspectionProfile>(), SelectedItem = Working.CppInspections.Profile ?? InspectionProfile.Recommended };
        TextBox search = SearchBox.Finding("Search inspections");
        ListBox rules = new() { Name = "CppInspectionRules", Classes = { StyleClasses.Tree }, MinHeight = 220, MaxHeight = 375 };
        Button reset = new() { Content = "Restore Defaults" };
        Button import = new() { Content = "Import Profile" };
        Button export = new() { Content = "Export Profile" };
        ComboBox enabled = new() { ItemsSource = new[] { "Use profile", "Enabled", "Disabled" } };
        ComboBox severity = new() { ItemsSource = new[] { "Use profile" }.Concat(Enum.GetNames<InspectionSeverity>()).ToArray() };
        TextBlock details = new() { TextWrapping = TextWrapping.Wrap };
        TextBlock status = FormRows.Note(ProjectInspections is null ? "User profile" : "User profile with project overrides");
        CheckBox automatic = Check(Working.CppInspectOnEdit, value => Change(all => all with { CppInspectOnEdit = value }));
        AutomationProperties.SetName(rules, "C++ inspection rules");
        AutomationProperties.SetName(profiles, "Inspection profile");
        ReusedRows.Use(rules, () =>
        {
            TextBlock rule = new() { TextTrimming = TextTrimming.CharacterEllipsis };
            return rule.Showing<InspectionRule>(item => rule.Text = $"{item.Category} · {item.Title}");
        });
        PaneSplit split = new(rules, new StackPanel
        {
            Margin = new Thickness(Gaps.Normal, 0), Spacing = Gaps.Small,
            Children = { details, FormRows.Of("Enablement", enabled), FormRows.Of("Severity", severity) },
        }, "1*,1,1*");
        AddPage(CppInspectionsPage, new StackPanel
        {
            Spacing = Gaps.Small,
            Children =
            {
                FormRows.Of("Profile", profiles), FormRows.Of("Analyze the active editor after a pause", automatic),
                new ToolFlow { Spacing = Gaps.Small, Children = { import, export, reset } },
                search, split, status,
            },
        }, "clang-tidy c++ checks profiles severity warnings refactoring cleanup");

        bool updating = false;
        profiles.SelectionChanged += (_, _) =>
        {
            if (!updating && profiles.SelectedItem is InspectionProfile profile)
            {
                Change(all => all with { CppInspections = all.CppInspections with { Profile = profile } });
                Describe();
            }
        };
        rules.SelectionChanged += (_, _) => Describe();
        search.TextChanged += (_, _) => Filter();
        enabled.SelectionChanged += (_, _) => RuleChanged();
        severity.SelectionChanged += (_, _) => RuleChanged();
        reset.Click += (_, _) => Load(new());
        import.Click += (_, _) => IdeErrors.Observe(ImportAsync());
        export.Click += (_, _) => IdeErrors.Observe(ExportAsync());
        Opened += (_, _) =>
        {
            status.Text = ProjectInspections is null ? "User profile" : "User profile with project overrides";
            Describe();
        };
        Filter();

        void RuleChanged()
        {
            if (updating || rules.SelectedItem is not InspectionRule rule)
            {
                return;
            }
            InspectionOverride value = new(enabled.SelectedIndex == 0 ? null : enabled.SelectedIndex == 1,
                severity.SelectedIndex > 0 ? (InspectionSeverity)(severity.SelectedIndex - 1) : null);
            Change(all => all with { CppInspections = all.CppInspections with
            {
                Rules = value is { Enabled: null, Severity: null } ? all.CppInspections.Rules.Remove(rule.Id)
                    : all.CppInspections.Rules.SetItem(rule.Id, value),
            } });
            Describe();
        }

        void Describe()
        {
            updating = true;
            if (rules.SelectedItem is InspectionRule rule)
            {
                InspectionOverride? local = Working.CppInspections.Rules.GetValueOrDefault(rule.Id);
                EffectiveInspection effective = InspectionCatalog.Resolve(Working.CppInspections, ProjectInspections).Single(item => item.Rule.Id == rule.Id);
                details.Text = $"{rule.Title}\n{rule.Id}\n{rule.Provider}\n\n{(effective.Enabled ? effective.Severity.ToString() : "Off")} · {effective.Origin}";
                enabled.SelectedIndex = local?.Enabled is bool on ? on ? 1 : 2 : 0;
                severity.SelectedIndex = local?.Severity is { } level ? (int)level + 1 : 0;
                enabled.IsEnabled = severity.IsEnabled = true;
            }
            else
            {
                details.Text = "Select a rule to inspect its effective settings.";
                enabled.IsEnabled = severity.IsEnabled = false;
            }
            updating = false;
        }

        void Filter()
        {
            InspectionRule? selected = rules.SelectedItem as InspectionRule;
            string query = search.Text?.Trim() ?? "";
            InspectionRule[] found = [.. InspectionCatalog.Rules.Where(rule =>
                $"{rule.Id} {rule.Title} {rule.Category}".Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(rule => rule.Category).ThenBy(rule => rule.Title, StringComparer.Ordinal)];
            rules.ItemsSource = found;
            rules.SelectedIndex = Math.Max(0, Array.IndexOf(found, selected));
            Describe();
        }

        void Load(InspectionPreferences preferences)
        {
            Change(all => all with { CppInspections = preferences });
            updating = true;
            profiles.SelectedItem = preferences.Profile ?? InspectionProfile.Recommended;
            updating = false;
            Describe();
        }

        async Task ImportAsync()
        {
            IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import Inspection Profile", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Inspection profiles") { Patterns = ["*.json"] }],
            });
            if (files.SingleOrDefault()?.TryGetLocalPath() is not { } path)
            {
                return;
            }
            try
            {
                if (new FileInfo(path).Length > 32 * 1024)
                {
                    throw new IOException("The profile exceeds 32 KiB.");
                }
                Load(InspectionCatalog.Parse(await File.ReadAllTextAsync(path)));
                status.Text = "Profile loaded. Apply to keep it.";
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                status.Text = problem.Message;
            }
        }

        async Task ExportAsync()
        {
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Inspection Profile", SuggestedFileName = "inspections.json", DefaultExtension = "json",
            });
            if (file?.TryGetLocalPath() is { } path)
            {
                try
                {
                    byte[] json = System.Text.Encoding.UTF8.GetBytes(InspectionCatalog.Serialize(Working.CppInspections));
                    await BackgroundWork.Run(() => AtomicFile.Write(path, json));
                    status.Text = "Profile exported.";
                }
                catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
                {
                    status.Text = problem.Message;
                }
            }
        }
    }
}
