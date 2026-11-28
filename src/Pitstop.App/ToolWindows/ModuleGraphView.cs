using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Pitstop.Core;
using Pitstop.Modules;
using Line = Avalonia.Controls.Shapes.Line;

namespace Pitstop.App.ToolWindows;

public sealed class ModuleGraphView : DockPanel
{
    private readonly ComboBox modules = new FormDropDown();
    private readonly TextBox search = SearchBox.Finding("Filter modules or targets");
    private readonly CheckBox external = new() { Content = "External and standard library" };
    private readonly CheckBox transitive = new() { Content = "Transitive" };
    private readonly CheckBox reexports = new() { Content = "Re-exports only" };
    private readonly TextBlock status = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, TextWrapping = TextWrapping.Wrap };
    private readonly EmptyState empty = new("No compilation units match the current filters.");
    private readonly Canvas diagram = new();
    private readonly ScrollViewer scroll;
    private readonly ScaleTransform zoom = new(1, 1);
    private ModuleWorkspace? graph;
    internal ModuleSemantics? Semantics { get; set; }
    internal bool ReexportsOnly { set => reexports.IsChecked = value; }
    private TranslationUnit? document;
    private Point? drag;
    private Vector dragOffset;

    public ModuleGraphView()
    {
        ToolFlow.SetFills(search, new ToolLayout.Fills(160));
        ToolFlow.SetFills(modules, new ToolLayout.Fills(170, 300));
        AutomationProperties.SetName(modules, "Compilation unit");
        ToolFlow tools = new() { Spacing = Gaps.Small, Children = { search, modules,
            ToolButtons.Of(IconKeys.ZoomOut, "Zoom out", () => Scale(0.8)),
            ToolButtons.Of(IconKeys.ActualSize, "Reset zoom", () => zoom.ScaleX = zoom.ScaleY = 1),
            ToolButtons.Of(IconKeys.ZoomIn, "Zoom in", () => Scale(1.25)),
        } };
        ToolFlow filters = new() { Spacing = Gaps.Normal, Children = { external, transitive, reexports } };
        StackPanel header = new() { Margin = new Thickness(Gaps.Normal, Gaps.Small), Spacing = Gaps.Small, Children = { tools, filters, status } };
        Children.Add(ToolBars.Top(header));
        scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = new LayoutTransformControl { LayoutTransform = zoom, Child = diagram },
        };
        Children.Add(new Panel { Children = { scroll, empty } });
        modules.SelectionChanged += (_, _) => Draw();
        search.TextChanged += (_, _) => Offer(modules.SelectedItem as Choice);
        external.IsCheckedChanged += (_, _) => Offer(modules.SelectedItem as Choice);
        transitive.IsCheckedChanged += (_, _) => Draw();
        reexports.IsCheckedChanged += (_, _) => Draw();
        scroll.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(scroll).Properties.IsMiddleButtonPressed)
            {
                drag = e.GetPosition(scroll);
                dragOffset = scroll.Offset;
                e.Pointer.Capture(scroll);
            }
        };
        scroll.PointerMoved += (_, e) =>
        {
            if (drag is { } start)
            {
                scroll.Offset = dragOffset + (start - e.GetPosition(scroll));
            }
        };
        scroll.PointerReleased += (_, args) =>
        {
            if (drag is not null)
            {
                drag = null;
                args.Pointer.Capture(null);
            }
        };
    }

    public event EventHandler<string>? GoTo;

    internal void Show(ModuleWorkspace? snapshot, string state, ModuleProvider? focus = null, TranslationUnit? activeDocument = null)
    {
        graph = snapshot;
        document = activeDocument;
        reexports.IsEnabled = Semantics is not null;
        status.Text = state;
        Choice? selected = focus is not null ? new(focus.Unit, focus) : activeDocument is not null ? new(activeDocument, null) : modules.SelectedItem as Choice;
        if (focus is { Origin: not ModuleOrigin.Workspace })
        {
            external.IsChecked = true;
        }
        Offer(selected);
    }

    private void Offer(Choice? wanted)
    {
        string query = search.Text?.Trim() ?? string.Empty;
        IEnumerable<Choice> available = graph is null ? [] : graph.Providers
            .Where(provider => external.IsChecked == true || provider.Origin == ModuleOrigin.Workspace)
            .Select(provider => new Choice(provider.Unit, provider));
        if (document is { } active && graph?.Providers.Any(provider => provider.Unit.Id == active.Id) == false)
        {
            available = available.Prepend(new(active, null));
        }
        Choice[] items = [.. available.Where(item => item.ToString().Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.Unit.Context.Target, StringComparer.Ordinal).ThenBy(item => item.Name, StringComparer.Ordinal)];
        modules.ItemsSource = items;
        modules.SelectedItem = items.FirstOrDefault(item => wanted is not null && (wanted.Provider is null || item.Provider?.Identity == wanted.Provider.Identity)
            && item.Unit.Context == wanted.Unit.Context && PathNames.Same(item.Unit.Source, wanted.Unit.Source)) ?? items.FirstOrDefault();
        Draw();
    }

    private void Draw()
    {
        diagram.Children.Clear();
        empty.IsVisible = graph is not null && modules.SelectedItem is null;
        if (graph is not { } snapshot || modules.SelectedItem is not Choice chosen)
        {
            return;
        }
        TranslationUnit root = chosen.Unit;
        bool all = transitive.IsChecked == true;
        ILookup<int, ModuleProvider> providers = snapshot.Providers.ToLookup(provider => provider.Unit.Id);
        bool exportOnly = reexports.IsEnabled && reexports.IsChecked == true;
        IEnumerable<ModuleDependency> direct = exportOnly && Semantics is { } evidence ? evidence.Reexports(root) : snapshot.Imports(root);
        Item[] dependencies = exportOnly && all && Semantics is { } exports && chosen.Provider is { } module
            ? [.. exports.ReexportedProviders(module).Where(provider => Shown(provider.Unit)).Select(provider => ItemOf(provider.Unit) with { Detail = "Re-export" })]
            : all && !exportOnly ? [.. snapshot.Reachable(root, consumers: false).Where(Shown).Select(ItemOf)]
            : [.. direct.Where(edge => edge.Provider is null || Shown(edge.Provider.Unit)).Select(edge => edge.Provider is { } provider
                ? ItemOf(provider.Unit) with { Detail = $"{ItemOf(provider.Unit).Detail} · {Relationship(edge)}" }
                : new Item(edge.Name, edge.Resolution.ToString(), null))];
        IEnumerable<ModuleDependency> incoming = exportOnly && Semantics is { } semantic ? snapshot.Consumers(root).Where(edge => semantic.Reexports(edge.Consumer).Contains(edge))
            : snapshot.Consumers(root);
        Item[] consumers = [.. (all && !exportOnly ? snapshot.Reachable(root, consumers: true) : incoming.Select(edge => edge.Consumer))
            .Where(Shown).DistinctBy(unit => unit.Id).Select(ItemOf)];
        int rows = Math.Max(dependencies.Length, consumers.Length);
        diagram.Width = 810;
        diagram.Height = Math.Max(140, 100 + Math.Min(rows, 150) * 48);
        Label(exportOnly ? "Re-exported modules" : all ? "Transitive dependencies" : "Direct dependencies", 20);
        Label(snapshot.IsCyclic(root) ? "Selected unit · dependency cycle" : "Selected compilation unit", 285);
        Label(exportOnly ? "Direct re-exporters" : all ? "Potential transitive impact" : "Direct consumers", 550);
        Node(ItemOf(root), 285, 56, selected: true);
        Column(dependencies, 20, fromLeft: true);
        Column(consumers, 550, fromLeft: false);

        Item ItemOf(TranslationUnit unit) => new(providers[unit.Id].FirstOrDefault()?.Name ?? Path.GetFileName(unit.Source),
            unit.Context.Target ?? "Unknown target", unit.Source);

        bool Shown(TranslationUnit unit) => external.IsChecked == true || PathNames.Within(unit.Source, snapshot.Workspace.Root);

        string Relationship(ModuleDependency edge) => Semantics?.For(edge.Consumer) is { } unit
            ? unit.Directives.FirstOrDefault(item => item.Kind is ModuleDirectiveKind.Import or ModuleDirectiveKind.Reexport
                && ModuleSemantics.ResolveName(unit.ModuleName, item.Name!) == edge.Name)?.Kind switch
            {
                ModuleDirectiveKind.Reexport => "Re-export",
                ModuleDirectiveKind.Import => "Import",
                _ => unit.DirectivesComplete ? "Compiler dependency" : "Dependency",
            } : "Dependency";

        void Column(Item[] items, int x, bool fromLeft)
        {
            if (items.Length == 0)
            {
                Label(fromLeft ? "None in this view" : "No consumers in this view", x, 56, muted: true);
            }
            for (int index = 0; index < Math.Min(150, items.Length); index++)
            {
                int y = 56 + index * 48;
                if (!all)
                {
                    Line line = new() { StartPoint = new Point(fromLeft ? 250 : 515, fromLeft ? y + 18 : 74),
                        EndPoint = new Point(fromLeft ? 285 : 550, fromLeft ? 74 : y + 18), StrokeThickness = 1 };
                    line.Bind(Line.StrokeProperty, line.GetResourceObservable(TokenKeys.TextMuted));
                    diagram.Children.Insert(0, line);
                }
                Node(items[index], x, y);
            }
            if (items.Length > 150)
            {
                Label($"Showing 150 of {Numbers.Said(items.Length)}", x, 56 + 150 * 48);
            }
        }
    }

    private void Label(string text, int x, int y = 16, bool muted = false)
    {
        TextBlock label = new() { Text = text };
        label.Classes.Add(muted ? StyleClasses.Muted : StyleClasses.PaneTitle);
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        diagram.Children.Add(label);
    }

    private void Node(Item item, int x, int y, bool selected = false)
    {
        TextBlock detail = new() { Text = item.Detail, Classes = { StyleClasses.Caption }, TextTrimming = TextTrimming.CharacterEllipsis };
        detail.Classes.Set(StyleClasses.Muted, !selected);
        Button node = new() { Width = 230, Height = 38, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsEnabled = item.Source is not null, Content = new StackPanel
            {
                Children = { new TextBlock { Text = item.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                    detail },
            } };
        node.Classes.Set(StyleClasses.Primary, selected);
        AutomationProperties.SetName(node, item.Name);
        ToolTip.SetTip(node, item.Source ?? item.Detail);
        node.Click += (_, _) => GoTo?.Invoke(this, item.Source!);
        Canvas.SetLeft(node, x);
        Canvas.SetTop(node, y);
        diagram.Children.Add(node);
    }

    private void Scale(double factor) => zoom.ScaleX = zoom.ScaleY = Math.Clamp(zoom.ScaleX * factor, 0.5, 2);

    private sealed record Item(string Name, string Detail, string? Source);

    private sealed record Choice(TranslationUnit Unit, ModuleProvider? Provider)
    {
        public string Name => Provider?.Name ?? Path.GetFileName(Unit.Source);
        public override string ToString() => $"{Name} · {Unit.Context.Target ?? Provider?.Origin.ToString() ?? "Unknown target"}";
    }
}
