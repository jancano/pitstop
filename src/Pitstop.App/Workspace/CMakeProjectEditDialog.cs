using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Pitstop.CMake;
using Pitstop.Core;
using Pitstop.Modules;

namespace Pitstop.App.Workspace;

internal enum CMakeEditOperation { Target, Dependency, RemoveDependency, CSource, CppSource, Header, Module, Partition, Implementation }

internal sealed class CMakeProjectEditDialog : IdeWindow
{
    private readonly ComboBox operation = new FormDropDown { Name = "CMakeEditOperation" };
    private readonly ComboBox target = new FormDropDown { Name = "CMakeEditTarget" };
    private readonly ComboBox choice = new FormDropDown { Name = "CMakeEditChoice" };
    private readonly ComboBox visibility = new FormDropDown { Name = "CMakeEditVisibility" };
    private readonly TextBox name = new() { Name = "CMakeEditName" };
    private readonly TextBox partition = new() { Name = "CMakeEditPartition" };
    private readonly TextBox file = new() { Name = "CMakeEditFile" };
    private readonly TextBox preview = new() { Name = "CMakeEditPreview", AcceptsReturn = true, MinHeight = 62,
        TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Code } };
    private readonly TextBlock sourceLabel = new();
    private readonly TextBox sourcePreview = new() { AcceptsReturn = true, IsReadOnly = true, MinHeight = 76, Classes = { StyleClasses.Code } };
    private readonly TextBlock status = new() { Name = "CMakeEditStatus", TextWrapping = TextWrapping.Wrap };
    private readonly Button submit = DialogFooter.Default("Preview Changes");
    private readonly CMakeWorkspace workspace;
    private readonly ModuleWorkspace? modules;
    private readonly Func<string, int?> documentVersion;
    private readonly (CMakeEditOperation Operation, string Label)[] choices =
    [
        (CMakeEditOperation.Target, "Add Target"),
        (CMakeEditOperation.Dependency, "Add Target Dependency"),
        (CMakeEditOperation.RemoveDependency, "Remove Managed Dependency"),
        (CMakeEditOperation.CSource, "Add C Source File"),
        (CMakeEditOperation.CppSource, "Add C++ Source File"),
        (CMakeEditOperation.Header, "Add Header"),
        (CMakeEditOperation.Module, "Add Module Interface"),
        (CMakeEditOperation.Partition, "Add Module Partition"),
        (CMakeEditOperation.Implementation, "Add Module Implementation Unit"),
    ];
    private CMakeProjectChange? current;
    private int? version;

    internal CMakeProjectEditDialog(CMakeWorkspace workspace, ModuleWorkspace? modules, CMakeTarget? selected,
        CMakeEditOperation initial, Func<string, int?> documentVersion)
    {
        this.workspace = workspace;
        this.modules = modules;
        this.documentVersion = documentVersion;
        Title = "CMake Project Changes";
        Width = DialogWidths.Form;
        Height = 530;
        FormRows.Scope(this);
        StackPanel rows = new() { Margin = new Thickness(Gaps.Normal), Spacing = FormRows.Between };
        operation.ItemsSource = choices.Select(item => item.Label).ToArray();
        operation.SelectedIndex = Array.FindIndex(choices, entry => entry.Operation == initial);
        target.ItemsSource = workspace.Targets.Where(item => item.Kind is "EXECUTABLE" or "STATIC_LIBRARY" or "SHARED_LIBRARY" or "OBJECT_LIBRARY")
            .Select(item => item.Name).ToArray();
        target.SelectedItem = selected?.Name;
        if (target.SelectedIndex < 0)
        {
            target.SelectedIndex = 0;
        }
        rows.Children.Add(FormRows.Of("Change", operation));
        Control targetRow = FormRows.Of("Target", target);
        Control optionsRow = FormRows.Of("Kind or dependency", choice);
        Control visibilityRow = FormRows.Of("Dependency visibility", visibility);
        Control nameRow = FormRows.Of("Target or module name", name);
        Control partitionRow = FormRows.Of("Partition name", partition);
        Control fileRow = FormRows.Of("New source path", file);
        foreach (Control row in new[] { targetRow, optionsRow, visibilityRow, nameRow, partitionRow, fileRow, status, preview, sourceLabel, sourcePreview })
        {
            rows.Children.Add(row);
        }
        visibility.ItemsSource = new[] { "PRIVATE", "PUBLIC", "INTERFACE" };
        visibility.SelectedIndex = 0;
        file.PlaceholderText = "Relative to the target directory";
        operation.SelectionChanged += (_, _) => UpdateFields();
        target.SelectionChanged += (_, _) => UpdateFields();
        choice.SelectionChanged += (_, _) =>
        {
            fileRow.IsVisible = Kind is not (CMakeEditOperation.Dependency or CMakeEditOperation.RemoveDependency)
                && (Kind != CMakeEditOperation.Target || !Equals(choice.SelectedItem, "INTERFACE"));
            Reset();
        };
        visibility.SelectionChanged += (_, _) => Reset();
        foreach (TextBox field in new[] { name, partition, file })
        {
            field.TextChanged += (_, _) => Reset();
        }
        submit.Click += (_, _) => IdeErrors.Observe(SubmitAsync());
        Content = DialogFooter.Page(new ScrollViewer { Content = rows }, DialogFooter.OkCancel(submit, Close));
        UpdateFields();

        void UpdateFields()
        {
            targetRow.IsVisible = Kind != CMakeEditOperation.Target;
            optionsRow.IsVisible = Kind is CMakeEditOperation.Target or CMakeEditOperation.Dependency or CMakeEditOperation.RemoveDependency or CMakeEditOperation.Partition;
            visibilityRow.IsVisible = Kind == CMakeEditOperation.Dependency;
            nameRow.IsVisible = Kind is CMakeEditOperation.Target or CMakeEditOperation.Module or CMakeEditOperation.Partition or CMakeEditOperation.Implementation;
            partitionRow.IsVisible = Kind == CMakeEditOperation.Partition;
            choice.ItemsSource = Kind switch
            {
                CMakeEditOperation.Target => new[] { "EXECUTABLE", "STATIC", "SHARED", "INTERFACE" },
                CMakeEditOperation.Partition => new[] { "Interface partition", "Internal partition" },
                CMakeEditOperation.Dependency => workspace.Targets.Where(item => item.Name != (string?)target.SelectedItem
                    && item.Kind is "STATIC_LIBRARY" or "SHARED_LIBRARY" or "OBJECT_LIBRARY" or "INTERFACE_LIBRARY")
                    .Select(item => item.Name).ToArray(),
                CMakeEditOperation.RemoveDependency => workspace.DependenciesOf(target.SelectedItem as string ?? ""),
                _ => Array.Empty<string>(),
            };
            choice.SelectedIndex = 0;
            fileRow.IsVisible = Kind is not (CMakeEditOperation.Dependency or CMakeEditOperation.RemoveDependency)
                && (Kind != CMakeEditOperation.Target || !Equals(choice.SelectedItem, "INTERFACE"));
            Reset();
        }
    }

    private CMakeEditOperation Kind => operation.SelectedIndex >= 0 ? choices[operation.SelectedIndex].Operation : CMakeEditOperation.Target;

    private void Reset()
    {
        current = null;
        preview.IsVisible = sourceLabel.IsVisible = sourcePreview.IsVisible = false;
        status.Text = null;
        submit.Content = "Preview Changes";
    }

    private async Task SubmitAsync()
    {
        try
        {
            if (current is { Proposed: not null } approved)
            {
                if (documentVersion(approved.Script) != version)
                {
                    Reset();
                    status.Text = "The CMake document changed after review.";
                    return;
                }
                Close(new CMakeReviewedChange(approved, version));
                return;
            }
            if (current is not null)
            {
                if (Clipboard is { } clipboard)
                {
                    await clipboard.SetTextAsync(preview.Text ?? "");
                    status.Text = "Copied the proposal. Review it in the CMake editor before configuring the project.";
                }
                return;
            }
            CMakeProjectChange plan = Plan();
            current = plan;
            version = documentVersion(plan.Script);
            string relative = Path.GetRelativePath(workspace.Root, plan.Script);
            preview.Text = plan.Addition;
            preview.IsVisible = true;
            preview.IsReadOnly = plan.Proposed is not null;
            if (plan.NewFile is { } path)
            {
                sourceLabel.Text = $"New file · {Path.GetRelativePath(workspace.Root, path)}";
                sourcePreview.Text = plan.Content;
                sourceLabel.IsVisible = sourcePreview.IsVisible = true;
            }
            status.Text = plan.IsRemoval ? $"Remove this Pitstop-managed command from {relative}."
                : plan.Proposed is null ? $"Proposed change for {relative}. Review its placement after the target declaration."
                : $"Insert in {relative} at the Pitstop membership marker.";
            submit.Content = plan.Proposed is null ? "Copy Proposal" : "Apply and Configure";
        }
        catch (Exception error) when (error is CMakeException or ArgumentException or IOException or UnauthorizedAccessException or UntrustedFolderException)
        {
            status.Text = error.Message;
        }
    }

    private CMakeProjectChange Plan()
    {
        string newPath = file.Text?.Trim() ?? "";
        string given = name.Text?.Trim() ?? "";
        if (Kind == CMakeEditOperation.Target)
        {
            return CMakeProjectEdits.AddTarget(workspace, given, choice.SelectedItem as string ?? "", newPath);
        }
        CMakeTarget selected = SelectedTarget(target);
        if (Kind == CMakeEditOperation.Dependency)
        {
            return CMakeProjectEdits.AddDependency(workspace, selected, SelectedTarget(choice), visibility.SelectedItem as string ?? "");
        }
        if (Kind == CMakeEditOperation.RemoveDependency)
        {
            return CMakeProjectEdits.RemoveManagedDependency(workspace, selected, SelectedTarget(choice));
        }
        if (Kind is CMakeEditOperation.CSource or CMakeEditOperation.CppSource or CMakeEditOperation.Header)
        {
            CMakeSourceKind source = Kind == CMakeEditOperation.CSource ? CMakeSourceKind.C
                : Kind == CMakeEditOperation.CppSource ? CMakeSourceKind.Cpp : CMakeSourceKind.Header;
            return CMakeProjectEdits.AddSource(workspace, selected, newPath, source, source == CMakeSourceKind.Header ? "#pragma once\n" : "");
        }
        if (modules is null || !ReferenceEquals(modules.Workspace, workspace) || !modules.IsComplete)
        {
            throw new CMakeException("Wait for the current CMake module index before changing module membership.");
        }
        ModuleProvider[] existing = [.. modules.Named(given).Where(provider => provider.Unit.Context.Target == selected.Name).Take(2)];
        string suffix = partition.Text?.Trim() ?? "";
        if (Kind == CMakeEditOperation.Module ? modules.Named(given).Any()
            : existing is not [ModuleProvider { Kind: ModuleUnitKind.PrimaryInterface }]
                || Kind == CMakeEditOperation.Partition && modules.Named(given + ":" + suffix).Any(provider => provider.Unit.Context.Target == selected.Name))
        {
            throw new CMakeException("The module or partition conflicts with an evaluated provider, or the selected target does not own its interface.");
        }
        (ModuleUnitKind module, CMakeSourceKind fileKind) = Kind switch
        {
            CMakeEditOperation.Module => (ModuleUnitKind.PrimaryInterface, CMakeSourceKind.ModuleInterface),
            CMakeEditOperation.Implementation => (ModuleUnitKind.Implementation, CMakeSourceKind.Implementation),
            _ when choice.SelectedIndex == 1 => (ModuleUnitKind.InternalPartition, CMakeSourceKind.InternalPartition),
            _ => (ModuleUnitKind.InterfacePartition, CMakeSourceKind.InterfacePartition),
        };
        return CMakeProjectEdits.AddSource(workspace, selected, newPath, fileKind, ModuleCreation.Source(given, suffix, module, importStandardLibrary: false));
    }

    private CMakeTarget SelectedTarget(ComboBox field) => workspace.Targets.FirstOrDefault(item => item.Name == (string?)field.SelectedItem)
        ?? throw new CMakeException("Select an evaluated CMake target.");
}

internal sealed record CMakeReviewedChange(CMakeProjectChange Plan, int? ScriptVersion);
