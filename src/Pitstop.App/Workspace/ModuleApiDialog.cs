using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Pitstop.App.ToolWindows;
using Pitstop.Core;
using Pitstop.Modules;
using Pitstop.ProjectSystem;

namespace Pitstop.App.Workspace;

internal sealed class ModuleApiDialog : IdeWindow
{
    private const int MostRows = 2_000;
    private static readonly string[] Kinds = ["All kinds", "Alias template", "Class or struct", "Class template", "Concept",
        "Enumeration", "Function", "Function template", "Namespace", "Namespace alias", "Type alias", "Variable"];
    private readonly TextBox search = SearchBox.Finding("Filter symbols or owning units");
    private readonly ComboBox kind = new FormDropDown { MinWidth = 150 };
    private readonly ComboBox visibility = new FormDropDown { MinWidth = 135 };
    private readonly ListBox list = new() { Name = "ModuleApiSymbols", Classes = { StyleClasses.Tree } };
    private readonly TextBlock status = new() { Name = "ModuleApiStatus", TextWrapping = TextWrapping.Wrap };
    private readonly Button declaration = new() { Content = "Go to Declaration" };
    private readonly Button definition = new() { Content = "Go to Definition" };
    private readonly ModuleWorkspaceSession session;
    private readonly ModuleProvider provider;
    private readonly ModuleSemantics semantics;
    private readonly Func<ModuleUnitSemantics, ModuleSourceRange, bool> navigate;
    private readonly Func<ModuleUnitSemantics, bool> stale;

    internal ModuleApiDialog(ModuleWorkspaceSession session, ModuleProvider provider, ModuleSemantics semantics,
        Func<ModuleUnitSemantics, ModuleSourceRange, bool> navigate, Func<ModuleUnitSemantics, bool> stale)
    {
        this.session = session;
        this.provider = provider;
        this.semantics = semantics;
        this.navigate = navigate;
        this.stale = stale;
        Title = $"Module API · {provider.Name}";
        Width = DialogWidths.Wide;
        Height = 560;
        MinWidth = 590;
        MinHeight = 350;
        FormRows.Scope(this);
        string package = provider.Package is { } owner ? $" · {owner.Name} {owner.Version}" : "";
        NativeConfiguration configuration = semantics.Dependencies.Workspace.Configuration;
        TextBlock context = new()
        {
            Text = $"{provider.Unit.Context.Target ?? provider.Origin.ToString()}{package} · {configuration.Mode} · {configuration.Architecture} · {provider.Unit.Context.Standard}",
            Classes = { StyleClasses.Muted }, TextWrapping = TextWrapping.Wrap,
        };
        kind.ItemsSource = Kinds;
        visibility.ItemsSource = new[] { "All visibility", "Public API", "Internal", "Re-exported", "Unknown" };
        kind.SelectedIndex = 0;
        visibility.SelectedIndex = 0;
        ReusedRows.Use(list, Row);
        ToolFlow.SetFills(search, new ToolLayout.Fills(170));
        ToolFlow filters = new() { Spacing = Gaps.Small, Children = { search, kind, visibility } };
        status.Classes.Add(StyleClasses.Muted);
        status.Classes.Add(StyleClasses.Caption);
        StackPanel header = new() { Spacing = Gaps.Small, Margin = new Thickness(0, 0, 0, Gaps.Normal), Children = { context, filters, status } };
        DockPanel main = new() { Margin = new Thickness(Gaps.Normal), Children = { header, list } };
        DockPanel.SetDock(header, Dock.Top);
        ToolFlow actions = new() { Spacing = Gaps.Small, Margin = new Thickness(0, Gaps.Normal, 0, 0), Children = { declaration, definition } };
        Button performance = new() { Content = "Inspect Performance" };
        performance.Click += (_, _) =>
        {
            if (Current)
            {
                Close();
                PerformanceRequested?.Invoke(this, EventArgs.Empty);
            }
        };
        actions.Children.Add(performance);
        if (ModuleApiChanges.Compare(session.PreviousSemantics, semantics, provider) is { HasChanges: true } changes)
        {
            Button impact = new() { Content = "Observed API Changes" };
            impact.Click += (_, _) => ShowChanges(changes);
            actions.Children.Add(impact);
        }
        DockPanel.SetDock(actions, Dock.Bottom);
        main.Children.Insert(1, actions);
        Content = DialogFooter.Page(main, DialogFooter.Bar(DialogFooter.Listed(DialogFooter.Cancel(Close, "Close"))));
        search.TextChanged += (_, _) => Filter();
        kind.SelectionChanged += (_, _) => Filter();
        visibility.SelectionChanged += (_, _) => Filter();
        list.SelectionChanged += (_, _) => Buttons();
        ListKeys.Act(list, new ListActs { Open = OpenDeclaration, Source = OpenDeclaration });
        ListKeys.Search(search, list, OpenDeclaration);
        declaration.Click += (_, _) => OpenDeclaration();
        definition.Click += (_, _) => OpenDefinitions();
        session.Changed += Changed;
        Closed += (_, _) => session.Changed -= Changed;
        Filter();
    }

    private void Changed(object? sender, EventArgs e) => Filter();

    internal event EventHandler? PerformanceRequested;
    internal Func<ModuleApiSymbol, bool>? NavigateExportAlias { get; init; }

    private bool Current => ReferenceEquals(session.Semantics, semantics) && WorkspaceTrust.Trusts(semantics.Dependencies.Workspace.Root);

    private void Filter()
    {
        if (!Current)
        {
            status.Text = "Module analysis changed. Reopen the API to inspect the current snapshot.";
            list.ItemsSource = Array.Empty<ModuleApiSymbol>();
            Buttons();
            return;
        }
        string query = search.Text?.Trim() ?? "";
        ModuleApiSymbol[] matches = [.. semantics.Api(provider).Where(entry => (kind.SelectedIndex <= 0 || Equals(kind.SelectedItem, KindOf(entry.Symbol.Kind)))
            && MatchVisibility(entry) && (entry.Symbol.QualifiedName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(entry.DeclarationFile).Contains(query, StringComparison.OrdinalIgnoreCase)
                || entry.Owner.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || entry.Owner.Unit.Context.Target?.Contains(query, StringComparison.OrdinalIgnoreCase) == true
                || entry.Owner.Package?.Name.Contains(query, StringComparison.OrdinalIgnoreCase) == true)).Take(MostRows + 1)];
        ModuleApiSymbol[] shown = [.. matches.Take(MostRows).OrderBy(entry => entry.Symbol.Visibility)
            .ThenBy(entry => entry.Symbol.QualifiedName, StringComparer.Ordinal).ThenBy(entry => entry.Symbol.Signature, StringComparer.Ordinal)];
        list.ItemsSource = shown;
        status.Text = semantics.For(provider.Unit) is not { } evidence ? "Source evidence is unavailable for this module."
            : evidence.Problem ?? (shown.Length == 0 ? "No declarations match this view."
            : matches.Length > MostRows ? $"Showing {Numbers.Said(shown.Length)} declarations. Narrow the filter for more specific results."
            : $"{Numbers.Said(shown.Length)} declarations · Saved sources");
        Buttons();
    }

    private bool MatchVisibility(ModuleApiSymbol entry) => visibility.SelectedIndex switch
    {
        1 => entry.Symbol.Visibility == ModuleSymbolVisibility.Exported,
        2 => entry.Symbol.Visibility == ModuleSymbolVisibility.Internal,
        3 => entry.Reexported,
        4 => entry.Symbol.Visibility == ModuleSymbolVisibility.Unknown,
        _ => true,
    };

    private void Buttons()
    {
        declaration.IsEnabled = Current && list.SelectedItem is ModuleApiSymbol selected && !stale(selected.Source);
        definition.IsEnabled = Current && list.SelectedItem is ModuleApiSymbol entry && semantics.Definitions(entry).Any(item => !stale(item.Source));
        if (Current && list.SelectedItem is ModuleApiSymbol highlighted && stale(highlighted.Source))
        {
            status.Text = "This unit has changed since analysis. Save the source to refresh its declaration locations.";
        }
    }

    private void OpenDeclaration()
    {
        if (Current && list.SelectedItem is ModuleApiSymbol selected)
        {
            if (selected.Symbol.ExternalDeclaration is null)
            {
                GoTo(selected.Source, selected.Symbol.Declaration);
            }
            else if (NavigateExportAlias?.Invoke(selected) == true)
            {
                Close();
            }
            else
            {
                status.Text = "The libc++ source has changed. Refresh module analysis to locate its export.";
            }
        }
    }

    private void OpenDefinitions()
    {
        if (!Current || list.SelectedItem is not ModuleApiSymbol selected)
        {
            return;
        }
        (ModuleUnitSemantics Source, ModuleSourceRange Range)[] choices = [.. semantics.Definitions(selected).Where(item => !stale(item.Source))];
        if (choices.Length == 1)
        {
            GoTo(choices[0].Source, choices[0].Range);
        }
        else if (choices.Length > 1)
        {
            ContextMenu menu = new() { ItemsSource = choices.Select(item => MenuChoice.Of(
                Path.GetRelativePath(semantics.Dependencies.Workspace.Root, item.Source.Unit.Source), false, () => GoTo(item.Source, item.Range))).ToArray() };
            menu.Open(definition);
        }
    }

    private void GoTo(ModuleUnitSemantics source, ModuleSourceRange range)
    {
        if (navigate(source, range))
        {
            Close();
        }
        else
        {
            status.Text = "The declaration locations are out of date. Save the source and wait for the module analysis.";
        }
    }

    private void ShowChanges(ModuleApiChanges changes)
    {
        if (!Current)
        {
            return;
        }
        IEnumerable<string> edits = changes.Added.Select(symbol => $"+ {symbol.QualifiedName} {symbol.Signature}")
            .Concat(changes.Removed.Select(symbol => $"− {symbol.QualifiedName} {symbol.Signature}"))
            .Concat(changes.AddedReexports.Select(name => $"+ Re-export {name}"))
            .Concat(changes.RemovedReexports.Select(name => $"− Re-export {name}"));
        string root = semantics.Dependencies.Workspace.Root;
        string[] consumers = [.. semantics.Dependencies.Consumers(provider.Unit).Select(edge => edge.Consumer.Source)
            .Where(path => PathNames.Within(path, root)).Distinct(PathNames.Comparer).Take(100).Select(path => Path.GetRelativePath(root, path))];
        ReportWindow dialog = new() { Title = "Observed Module API Changes", Width = 660, Height = 420 };
        TextBox report = new()
        {
            IsReadOnly = true, AcceptsReturn = true, Margin = new Thickness(Gaps.Normal), Classes = { StyleClasses.Code },
            Text = $"{changes.Before.ToLocalTime():g} → {changes.After.ToLocalTime():g}\n\n{string.Join('\n', edits.Take(300))}"
                + (consumers.Length == 0 ? "" : $"\n\nDirect consumers\n{string.Join('\n', consumers)}"),
        };
        dialog.Content = DialogFooter.Page(report, DialogFooter.Bar(DialogFooter.Listed(DialogFooter.Cancel(dialog.Close, "Close"))));
        IdeErrors.Observe(dialog.ShowDialog(this));
    }

    private sealed class ReportWindow : IdeWindow;

    private static Control Row()
    {
        TextBlock name = new() { TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock signature = new()
        {
            [Grid.ColumnProperty] = 1,
            Classes = { StyleClasses.Code }, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        TextBlock origin = new()
        {
            [Grid.RowProperty] = 1, [Grid.ColumnSpanProperty] = 2, Classes = { StyleClasses.Muted, StyleClasses.Caption },
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid row = new()
        {
            Margin = new Thickness(0, Gaps.Tight),
            ColumnDefinitions = new ColumnDefinitions("3*,2*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = Gaps.Normal,
            Children = { name, signature, origin },
        };
        return row.Showing<ModuleApiSymbol>(entry =>
        {
            ModuleSymbol symbol = entry.Symbol;
            string from = entry.Reexported ? $"Re-exported from {entry.Owner.Name}" : symbol.Visibility.ToString();
            name.Text = symbol.QualifiedName;
            signature.Text = symbol.Signature;
            origin.Text = $"{from} · {KindOf(symbol.Kind)} · {Path.GetFileName(entry.DeclarationFile)}";
            ToolTip.SetTip(row, symbol.Signature is { Length: > 0 } text ? $"{symbol.QualifiedName} · {text}" : symbol.QualifiedName);
        });
    }

    private static string KindOf(string kind) => kind switch
    {
        "NamespaceDecl" => "Namespace",
        "NamespaceAliasDecl" => "Namespace alias",
        "FunctionDecl" => "Function",
        "FunctionTemplateDecl" => "Function template",
        "CXXRecordDecl" => "Class or struct",
        "ClassTemplateDecl" => "Class template",
        "EnumDecl" => "Enumeration",
        "ConceptDecl" => "Concept",
        "VarDecl" => "Variable",
        "TypeAliasDecl" => "Type alias",
        "TypeAliasTemplateDecl" => "Alias template",
        _ => "Declaration",
    };
}
