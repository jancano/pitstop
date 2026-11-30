using System.Collections.Immutable;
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
        StackPanel optionFields = new() { Spacing = Gaps.Small };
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
        StackPanel fields = new()
        {
            Margin = new Thickness(Gaps.Normal, 0), Spacing = Gaps.Small,
            Children = { details, FormRows.Of("Enablement", enabled), FormRows.Of("Severity", severity), optionFields },
        };
        FormRows.Scope(fields);
        PaneSplit split = new(rules, fields, "1*,1,1*");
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
        InspectionRule? displayedRule = null;
        Dictionary<string, (ComboBox Choice, TextBlock Effective)> optionControls = [];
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
            InspectionOverride local = Working.CppInspections.Rules.GetValueOrDefault(rule.Id) ?? new();
            SetRule(rule, local with { Enabled = enabled.SelectedIndex <= 0 ? null : enabled.SelectedIndex == 1,
                Severity = severity.SelectedIndex > 0 ? (InspectionSeverity)(severity.SelectedIndex - 1) : null });
        }

        void SetRule(InspectionRule rule, InspectionOverride value)
        {
            Change(all => all with { CppInspections = all.CppInspections with
            {
                Rules = value.IsEmpty ? all.CppInspections.Rules.Remove(rule.Id)
                    : all.CppInspections.Rules.SetItem(rule.Id, value),
            } });
            Describe();
        }

        void Describe()
        {
            updating = true;
            InspectionRule? chosen = rules.SelectedItem as InspectionRule;
            if (chosen != displayedRule)
            {
                displayedRule = chosen;
                optionControls.Clear();
                optionFields.Children.Clear();
                if (chosen is not null)
                {
                    AddOptions(chosen);
                }
            }
            if (chosen is { } rule)
            {
                InspectionOverride? local = Working.CppInspections.Rules.GetValueOrDefault(rule.Id);
                EffectiveInspection effective = InspectionCatalog.Resolve(Working.CppInspections, ProjectInspections).Single(item => item.Rule.Id == rule.Id);
                string compatibility = rule.MinimumCpp == 0 ? "" : $" · C++{rule.MinimumCpp} or later";
                details.Text = $"{rule.Title}\n{rule.Id}\n{rule.Provider}{compatibility}\n\n{(effective.Enabled ? effective.Severity.ToString() : "Off")} · {effective.Origin}";
                enabled.SelectedIndex = local?.Enabled is bool on ? on ? 1 : 2 : 0;
                severity.SelectedIndex = local?.Severity is { } level ? (int)level + 1 : 0;
                enabled.IsEnabled = severity.IsEnabled = true;
                foreach ((string id, (ComboBox Choice, TextBlock Note) controls) in optionControls)
                {
                    controls.Choice.SelectedIndex = local?.Options?.TryGetValue(id, out bool value) == true ? value ? 1 : 2 : 0;
                    string origin = ProjectInspections?.Rules.GetValueOrDefault(rule.Id)?.Options?.ContainsKey(id) == true ? "Project rule"
                        : controls.Choice.SelectedIndex > 0 ? "User rule" : "Default";
                    controls.Note.Text = $"{(effective.Options[id] ? "Enabled" : "Disabled")} · {origin}";
                }
            }
            else
            {
                details.Text = "Select a rule to inspect its effective settings.";
                enabled.IsEnabled = severity.IsEnabled = false;
            }
            updating = false;
        }

        void AddOptions(InspectionRule rule)
        {
            foreach (InspectionOption option in rule.Options)
            {
                ComboBox choice = new() { ItemsSource = new[] { "Use default", "Enabled", "Disabled" } };
                TextBlock note = FormRows.Note("");
                AutomationProperties.SetName(choice, option.Title);
                optionControls.Add(option.Id, (choice, note));
                optionFields.Children.Add(FormRows.Of(option.Title, choice, [note]));
                choice.SelectionChanged += (_, _) =>
                {
                    if (updating || displayedRule != rule)
                    {
                        return;
                    }
                    InspectionOverride local = Working.CppInspections.Rules.GetValueOrDefault(rule.Id) ?? new();
                    ImmutableDictionary<string, bool> options = local.Options ?? ImmutableDictionary<string, bool>.Empty;
                    SetRule(rule, local with { Options = choice.SelectedIndex <= 0 ? options.Remove(option.Id) : options.SetItem(option.Id, choice.SelectedIndex == 1) });
                };
            }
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
