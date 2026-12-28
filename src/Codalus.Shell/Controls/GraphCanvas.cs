using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Codalus.Workbench.CodeMaps;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Controls;

/// <summary>A node as the graph draws it: its box on the canvas, whether it's a group, what it can do.</summary>
public sealed class GraphNodeVisual(string id, string label, string icon, string? category)
{
    public string Id { get; } = id;

    public string Label { get; } = label;

    /// <summary>The icon kind (<c>symbol-class</c>, <c>namespace</c>, …).</summary>
    public string Icon { get; } = icon;

    public string? Category { get; } = category;

    public Rect Box { get; set; }

    /// <summary>An expanded group: drawn as a frame with a header, its children inside.</summary>
    public bool IsOpenGroup { get; init; }

    /// <summary>Whether it can be expanded or collapsed (its chevron).</summary>
    public bool CanToggle { get; init; }

    public bool External { get; init; }

    public string? Parent { get; init; }

    /// <summary>Something's wrong with it (a layer whose code breaks the diagram, M78b): drawn with the error color.</summary>
    public bool Problem { get; init; }

    /// <summary>Something to look at (a package in several versions, M87): drawn with the warning color.</summary>
    public bool Warning { get; init; }

    /// <summary>What its tooltip says, or null for none.</summary>
    public string? Tip { get; init; }
}

/// <summary>A link as the graph draws it: its route, its category's color, a width for how many dependencies it stands for.</summary>
public sealed class GraphLinkVisual(string source, string target, string category, int count, IReadOnlyList<Point> route)
{
    public string Source { get; } = source;

    public string Target { get; } = target;

    public string Category { get; } = category;

    public int Count { get; } = count;

    /// <summary>The route the layout gave; empty or stale once an end moved, then drawn straight.</summary>
    public IReadOnlyList<Point> Route { get; set; } = route;

    public bool Straight { get; set; } = route.Count < 2;

    /// <summary>Every category of the dependencies it stands for, with their counts, the drawn one first.</summary>
    public IReadOnlyList<(string Category, int Count)> Categories { get; init; } = [(category, count)];

    /// <summary>An arrowhead at both ends (a layer diagram's bidirectional dependency, M78b).</summary>
    public bool BothWays { get; init; }

    /// <summary>What its tooltip says instead of its categories, or null.</summary>
    public string? Tip { get; init; }
}

/// <summary>
/// The graph of a code map (M78a, ADR 0142): groups, nodes and links on a canvas that pans and zooms; nodes are
/// selected, moved, expanded and collapsed with the mouse or the keyboard. The document lays it out and handles what
/// the events ask for.
/// </summary>
public sealed class GraphCanvas : Control
{
    public const double NodeHeight = 28;
    public const double HeaderHeight = 26;
    public const double IconSize = 16;
    public const double Chevron = 14;
    public const double MaxLabelWidth = 320;

    private readonly List<GraphNodeVisual> _nodes = [];
    private readonly Dictionary<string, GraphNodeVisual> _byId = new(StringComparer.Ordinal);
    private readonly List<GraphLinkVisual> _links = [];
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private double _zoom = 1;
    private Vector _offset = new(16, 16);

    // The view is fitted to the graph and the user hasn't zoomed or panned since: a new size fits it again, so a
    // narrower window or the layer diagram's results don't leave the graph out of view (QA M78b).
    private bool _fitted;
    private Point? _pressed;
    private Point _last;
    private bool _panning;
    private bool _dragging;
    private string? _pressedNode;
    private GraphLinkVisual? _hoverLink;
    private GraphNodeVisual? _hoverNode;

    static GraphCanvas()
    {
        FocusableProperty.OverrideDefaultValue<GraphCanvas>(true);
        ClipToBoundsProperty.OverrideDefaultValue<GraphCanvas>(true);
    }

    public GraphCanvas()
    {
        AutomationProperties.SetName(this, Localizer.Get("codeMap.graph", "Code map"));
    }

    /// <summary>Expand or collapse a group (its chevron, <c>+</c>, <c>-</c>).</summary>
    public event EventHandler<string>? ToggleRequested;

    /// <summary>Go to a node's code (a double click, <c>Enter</c>).</summary>
    public event EventHandler<string>? ActivateRequested;

    /// <summary>Take the selected nodes off the map (<c>Delete</c>).</summary>
    public event EventHandler<IReadOnlyList<string>>? RemoveRequested;

    public event EventHandler? SelectionChanged;

    /// <summary>The user moved nodes: their ids, with what's in them.</summary>
    public event EventHandler<IReadOnlyList<string>>? NodesMoved;

    public IReadOnlyList<GraphNodeVisual> Nodes => _nodes;

    public IReadOnlyList<GraphLinkVisual> Links => _links;

    public IReadOnlyCollection<string> Selected => _selected;

    public GraphNodeVisual? SelectedNode => _selected.Count == 1 && _byId.TryGetValue(_selected.First(), out var node) ? node : null;

    public double Zoom => _zoom;

    /// <summary>The label's typeface and size, for measuring before a layout.</summary>
    public static FormattedText Text(string text, IBrush brush, bool bold = false) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold) : new Typeface(FontFamily.Default), 12, brush)
        {
            MaxTextWidth = MaxLabelWidth,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };

    /// <summary>A node's size for its label: icon, label and, for what can expand, the chevron.</summary>
    public static Size Measure(string label, bool canToggle, bool group)
    {
        var text = Text(label, Brushes.Black, group);
        return new Size(Math.Ceiling(text.Width) + IconSize + 20 + (canToggle ? Chevron + 4 : 0), group ? HeaderHeight : NodeHeight);
    }

    /// <summary>Shows a laid-out graph; <paramref name="fit"/> zooms it to the view, else the view stays where it was.</summary>
    public void SetGraph(IEnumerable<GraphNodeVisual> nodes, IEnumerable<GraphLinkVisual> links, bool fit)
    {
        _nodes.Clear();
        _byId.Clear();

        // Groups first, so what's in them draws on top.
        foreach (var node in nodes.OrderBy(n => Depth(n, nodes)))
        {
            _nodes.Add(node);
            _byId[node.Id] = node;
        }

        _links.Clear();
        _links.AddRange(links.Where(l => _byId.ContainsKey(l.Source) && _byId.ContainsKey(l.Target)));
        _selected.RemoveWhere(id => !_byId.ContainsKey(id));
        _hoverLink = null;
        _hoverNode = null;

        // The tooltip was of a node or link that's no longer under the pointer; the next move finds what is.
        ToolTip.SetIsOpen(this, false);
        ToolTip.SetTip(this, null);
        if (fit)
        {
            ZoomToFit();
        }

        InvalidateVisual();
    }

    private static int Depth(GraphNodeVisual node, IEnumerable<GraphNodeVisual> all)
    {
        var parents = all.Where(n => n.Parent is not null).ToDictionary(n => n.Id, n => n.Parent, StringComparer.Ordinal);
        var depth = 0;
        for (var at = node.Parent; at is not null && depth < 64; at = parents.GetValueOrDefault(at))
        {
            depth++;
        }

        return depth;
    }

    public void Select(string? id, bool add = false)
    {
        if (!add)
        {
            _selected.Clear();
        }

        if (id is not null && _byId.TryGetValue(id, out var node))
        {
            _selected.Add(id);
            BringIntoView(node.Box);
        }

        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>Low enough for Zoom to Fit to show all of a solution of hundreds of projects and packages, laid out as one wide strip.</summary>
    private const double MinimumZoom = 0.01;

    public void ZoomToFit()
    {
        _fitted = true;
        if (_nodes.Count == 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            _zoom = 1;
            _offset = new Vector(16, 16);
            InvalidateVisual();
            return;
        }

        var extent = Extent();
        _zoom = Math.Clamp(Math.Min((Bounds.Width - 32) / Math.Max(1, extent.Width), (Bounds.Height - 32) / Math.Max(1, extent.Height)), MinimumZoom, 1);
        _offset = new Vector(((Bounds.Width - (extent.Width * _zoom)) / 2) - (extent.X * _zoom), ((Bounds.Height - (extent.Height * _zoom)) / 2) - (extent.Y * _zoom));
        InvalidateVisual();
    }

    public void ZoomBy(double factor, Point? around = null)
    {
        var at = around ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var world = ToWorld(at);
        _fitted = false;
        _zoom = Math.Clamp(_zoom * factor, MinimumZoom, 4);
        _offset = new Vector(at.X - (world.X * _zoom), at.Y - (world.Y * _zoom));
        InvalidateVisual();
    }

    private Rect Extent()
    {
        var boxes = _nodes.Select(n => n.Box).ToList();
        return boxes.Count == 0 ? default : boxes.Aggregate((a, b) => a.Union(b));
    }

    private Point ToWorld(Point screen) => new((screen.X - _offset.X) / _zoom, (screen.Y - _offset.Y) / _zoom);

    internal Rect ToScreen(Rect world) => new(world.X * _zoom + _offset.X, world.Y * _zoom + _offset.Y, world.Width * _zoom, world.Height * _zoom);

    private void BringIntoView(Rect world)
    {
        var box = ToScreen(world);
        double dx = 0, dy = 0;
        if (box.Right > Bounds.Width - 8)
        {
            dx = Bounds.Width - 8 - box.Right;
        }

        if (box.X + dx < 8)
        {
            dx = 8 - box.X;
        }

        if (box.Bottom > Bounds.Height - 8)
        {
            dy = Bounds.Height - 8 - box.Bottom;
        }

        if (box.Y + dy < 8)
        {
            dy = 8 - box.Y;
        }

        _offset += new Vector(dx, dy);
    }

    /// <summary>The innermost node at a point on the canvas (screen coordinates).</summary>
    public GraphNodeVisual? NodeAt(Point screen)
    {
        var world = ToWorld(screen);
        for (var i = _nodes.Count - 1; i >= 0; i--)
        {
            var node = _nodes[i];
            if (node.IsOpenGroup ? new Rect(node.Box.X, node.Box.Y, node.Box.Width, HeaderHeight).Contains(world) || node.Box.Contains(world) : node.Box.Contains(world))
            {
                // A group's body is under its children: they were checked first (drawn later).
                return node;
            }
        }

        return null;
    }

    private bool OnChevron(GraphNodeVisual node, Point screen)
    {
        if (!node.CanToggle)
        {
            return false;
        }

        var world = ToWorld(screen);
        var top = node.Box.Y;
        var height = node.IsOpenGroup ? HeaderHeight : node.Box.Height;
        return new Rect(node.Box.X, top, Chevron + 8, height).Contains(world);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetCurrentPoint(this);
        var node = NodeAt(point.Position);
        if (point.Properties.IsRightButtonPressed)
        {
            if (node is not null && !_selected.Contains(node.Id))
            {
                Select(node.Id);
            }

            return;
        }

        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (node is not null && e.ClickCount == 2 && !OnChevron(node, point.Position))
        {
            ActivateRequested?.Invoke(this, node.Id);
            e.Handled = true;
            return;
        }

        if (node is not null && OnChevron(node, point.Position) && e.ClickCount == 1)
        {
            Select(node.Id);
            ToggleRequested?.Invoke(this, node.Id);
            e.Handled = true;
            return;
        }

        var add = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (node is null)
        {
            if (!add)
            {
                Select(null);
            }

            _panning = true;
        }
        else if (add && _selected.Contains(node.Id))
        {
            _selected.Remove(node.Id);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
        }
        else if (!_selected.Contains(node.Id))
        {
            Select(node.Id, add);
        }

        _pressedNode = node?.Id;
        _pressed = point.Position;
        _last = point.Position;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        if (_pressed is { } pressed)
        {
            var delta = position - _last;
            _last = position;
            if (_panning)
            {
                _offset += delta;
                _fitted = false;
                InvalidateVisual();
                return;
            }

            if (!_dragging && _pressedNode is not null && (Math.Abs(position.X - pressed.X) > 4 || Math.Abs(position.Y - pressed.Y) > 4))
            {
                _dragging = true;
                delta = position - pressed;
            }

            if (_dragging)
            {
                MoveSelected(new Vector(delta.X / _zoom, delta.Y / _zoom));
            }

            return;
        }

        var hover = LinkAt(position);
        var node = hover is null ? NodeAt(position) : null;
        if (!ReferenceEquals(hover, _hoverLink) || !ReferenceEquals(node, _hoverNode))
        {
            _hoverLink = hover;
            _hoverNode = node;
            ToolTip.SetTip(this, hover is not null ? LinkTip(hover) : node?.Tip);
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragging)
        {
            NodesMoved?.Invoke(this, [.. Moving()]);
        }

        _pressed = null;
        _panning = false;
        _dragging = false;
        _pressedNode = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta))
        {
            ZoomBy(e.Delta.Y > 0 ? 1.15 : 1 / 1.15, e.GetPosition(this));
        }
        else
        {
            // A plain wheel scrolls, as a document does; Shift scrolls sideways.
            var step = 48 * (e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X);
            _offset += e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.Y == 0 ? new Vector(step, 0) : new Vector(0, step);
            _fitted = false;
            InvalidateVisual();
        }

        e.Handled = true;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_fitted && e.PreviousSize.Width > 0 && _nodes.Count > 0)
        {
            ZoomToFit();
        }
    }

    /// <summary>
    /// The zoom keys, which the canvas takes before the window's key bindings: Ctrl+0 starts chords there and Ctrl+Minus
    /// is Navigate Backward (QA M78b).
    /// </summary>
    public bool TakesKey(KeyEventArgs e) =>
        (e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == KeyModifiers.Meta)
        && e.Key is Key.Add or Key.OemPlus or Key.Subtract or Key.OemMinus or Key.D0 or Key.NumPad0;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var selected = SelectedNode;
        switch (e.Key)
        {
            case Key.Enter when selected is not null:
                ActivateRequested?.Invoke(this, selected.Id);
                break;
            case Key.Add or Key.OemPlus when control:
                ZoomBy(1.25);
                break;
            case Key.Subtract or Key.OemMinus when control:
                ZoomBy(1 / 1.25);
                break;
            case Key.D0 or Key.NumPad0 when control:
                ZoomToFit();
                break;
            case Key.Add or Key.OemPlus when selected is { CanToggle: true, IsOpenGroup: false }:
                ToggleRequested?.Invoke(this, selected.Id);
                break;
            case Key.Subtract or Key.OemMinus when selected is { CanToggle: true, IsOpenGroup: true }:
                ToggleRequested?.Invoke(this, selected.Id);
                break;
            case Key.Delete when _selected.Count > 0:
                RemoveRequested?.Invoke(this, [.. _selected]);
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down:
                SelectToward(e.Key);
                break;
            case Key.Home:
                Select(FirstInReadingOrder()?.Id);
                break;
            case Key.A when control:
                _selected.Clear();
                _selected.UnionWith(_nodes.Select(n => n.Id));
                SelectionChanged?.Invoke(this, EventArgs.Empty);
                InvalidateVisual();
                break;
            case Key.Escape when _selected.Count > 0:
                Select(null);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>The top-left node, where the keyboard starts (the nodes' order is their ids', which puts Externals first).</summary>
    private GraphNodeVisual? FirstInReadingOrder() => _nodes.OrderBy(n => Math.Round(n.Box.Y)).ThenBy(n => n.Box.X).FirstOrDefault();

    /// <summary>The arrow keys: the nearest node that way, else the top-left one.</summary>
    private void SelectToward(Key key)
    {
        if (SelectedNode is not { } from)
        {
            Select(FirstInReadingOrder()?.Id);
            return;
        }

        var center = from.Box.Center;
        GraphNodeVisual? best = null;
        var bestScore = double.MaxValue;
        foreach (var node in _nodes.Where(n => n != from))
        {
            var d = node.Box.Center - center;
            var (along, across) = key switch
            {
                Key.Left => (-d.X, d.Y),
                Key.Right => (d.X, d.Y),
                Key.Up => (-d.Y, d.X),
                _ => (d.Y, d.X),
            };
            if (along <= 1)
            {
                continue;
            }

            var score = along + (Math.Abs(across) * 2);
            if (score < bestScore)
            {
                (best, bestScore) = (node, score);
            }
        }

        if (best is not null)
        {
            Select(best.Id);
        }
    }

    private HashSet<string> Moving()
    {
        var moving = new HashSet<string>(_selected, StringComparer.Ordinal);
        bool more;
        do
        {
            more = false;
            foreach (var node in _nodes.Where(n => n.Parent is { } parent && moving.Contains(parent) && !moving.Contains(n.Id)))
            {
                moving.Add(node.Id);
                more = true;
            }
        }
        while (more);

        return moving;
    }

    private void MoveSelected(Vector delta)
    {
        var moving = Moving();
        foreach (var id in moving)
        {
            var node = _byId[id];
            node.Box = node.Box.Translate(delta);
        }

        foreach (var link in _links.Where(l => moving.Contains(l.Source) || moving.Contains(l.Target)))
        {
            link.Straight = true;
        }

        // A group grows around a child moved past its edge.
        foreach (var group in _nodes.Where(n => n.IsOpenGroup && !moving.Contains(n.Id)).Reverse())
        {
            var inside = _nodes.Where(n => n.Parent == group.Id).Select(n => n.Box).ToList();
            if (inside.Count > 0)
            {
                var needed = inside.Aggregate((a, b) => a.Union(b)).Inflate(new Thickness(SimpleGraphLayout.Padding, HeaderHeight + SimpleGraphLayout.Padding, SimpleGraphLayout.Padding, SimpleGraphLayout.Padding));
                group.Box = group.Box.Union(needed);
            }
        }

        InvalidateVisual();
    }

    private IReadOnlyList<Point> RouteOf(GraphLinkVisual link)
    {
        if (!link.Straight && link.Route.Count >= 2)
        {
            return link.Route;
        }

        var (from, to) = (_byId[link.Source].Box, _byId[link.Target].Box);
        return [.. SimpleGraphLayout.Straight(new DgmlBounds(from.X, from.Y, from.Width, from.Height), new DgmlBounds(to.X, to.Y, to.Width, to.Height)).Select(p => new Point(p.X, p.Y))];
    }

    private GraphLinkVisual? LinkAt(Point screen)
    {
        var world = ToWorld(screen);
        var tolerance = 5 / _zoom;
        foreach (var link in _links)
        {
            var route = RouteOf(link);
            for (var i = 1; i < route.Count; i++)
            {
                if (Distance(world, route[i - 1], route[i]) <= tolerance)
                {
                    return link;
                }
            }
        }

        return null;
    }

    private static double Distance(Point p, Point a, Point b)
    {
        var ab = b - a;
        var length = (ab.X * ab.X) + (ab.Y * ab.Y);
        var t = length == 0 ? 0 : Math.Clamp((((p.X - a.X) * ab.X) + ((p.Y - a.Y) * ab.Y)) / length, 0, 1);
        var closest = a + (ab * t);
        var d = p - closest;
        return Math.Sqrt((d.X * d.X) + (d.Y * d.Y));
    }

    private string LinkTip(GraphLinkVisual link) => link.Tip ??
        Localizer.Format("codeMap.linkTip", "{0} → {1}: {2} ({3})", _byId[link.Source].Label, _byId[link.Target].Label,
            string.Join(", ", link.Categories.Select(c => link.Categories.Count > 1 ? $"{CategoryLabel(c.Category)} {c.Count}" : CategoryLabel(c.Category))), link.Count);

    /// <summary>A link category's name, as the legend shows it.</summary>
    public static string CategoryLabel(string category) => category switch
    {
        "Calls" => Localizer.Get("codeMap.category.calls", "Calls"),
        "InheritsFrom" => Localizer.Get("codeMap.category.inheritsFrom", "Inherits From"),
        "Implements" => Localizer.Get("codeMap.category.implements", "Implements"),
        "References" => Localizer.Get("codeMap.category.references", "References"),
        "Dependency" => Localizer.Get("layerDiagram.category.dependency", "Dependency"),
        "Bidirectional" => Localizer.Get("layerDiagram.category.bidirectional", "Bidirectional Dependency"),
        "Violation" => Localizer.Get("layerDiagram.category.violation", "Not Allowed"),
        DependencyGraph.ProjectReference => Localizer.Get("dependencyGraph.category.project", "Project Reference"),
        DependencyGraph.PackageReference => Localizer.Get("dependencyGraph.category.package", "Package Reference"),
        DependencyGraph.PackageDependency => Localizer.Get("dependencyGraph.category.dependency", "Package's Dependency"),
        DependencyGraph.CyclicReference => Localizer.Get("dependencyGraph.category.cycle", "Cycle"),
        "" => Localizer.Get("codeMap.category.link", "Link"),
        _ => category,
    };

    /// <summary>A link category's color, as a theme token family (<c>Shell.Icon.Green</c>, …).</summary>
    public static string CategoryColor(string category) => category switch
    {
        "Calls" => "Green",
        "InheritsFrom" => "Purple",
        "Implements" => "Blue",
        "References" or "Dependency" or "Bidirectional" or DependencyGraph.PackageDependency => "Outline",
        DependencyGraph.ProjectReference => "Green",
        DependencyGraph.PackageReference => "Blue",
        "Violation" or DependencyGraph.CyclicReference => "Red",
        _ => "Orange",
    };

    /// <summary>
    /// A link category's dashes (in line widths; null: solid). Implements is dashed in every theme; in a high-contrast
    /// theme, where every link takes the foreground color, each category has its own pattern so the legend still tells
    /// them apart.
    /// </summary>
    public static double[]? CategoryDashes(string category, bool highContrast) => category switch
    {
        "Implements" => [4, 3],
        _ when !highContrast => null,
        "References" => null,
        "Calls" => [1, 2],
        "InheritsFrom" => [8, 3],
        "Dependency" or "Bidirectional" or DependencyGraph.ProjectReference => null,
        DependencyGraph.PackageReference => [8, 3],
        DependencyGraph.PackageDependency => [1, 2],
        "Violation" or DependencyGraph.CyclicReference => [2, 2],
        _ => [6, 2, 1, 2],
    };

    private IBrush Brush(string key, IBrush fallback) => this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    public override void Render(DrawingContext context)
    {
        var background = Brush("Shell.Editor.Background", Brushes.White);
        context.FillRectangle(background, new Rect(Bounds.Size));
        var foreground = Brush("Shell.Foreground", Brushes.Black);
        var muted = Brush("Shell.MutedForeground", Brushes.Gray);
        var border = Brush("Shell.Border", Brushes.Gray);
        var panel = Brush("Shell.Panel", Brushes.WhiteSmoke);
        var accent = Brush("Shell.Accent", Brushes.SteelBlue);
        var selection = Brush("Shell.Selection.Inactive", Brushes.LightSteelBlue);
        var error = Brush("Shell.Error", Brushes.Red);
        var warning = Brush("Shell.Warning", Brushes.Goldenrod);
        var highContrast = Theming.ThemeService.IsHighContrast(ActualThemeVariant);

        if (_nodes.Count == 0)
        {
            return;
        }

        using (context.PushTransform(Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(_offset.X, _offset.Y)))
        {
            // Groups' frames, then links, then nodes on top.
            foreach (var group in _nodes.Where(n => n.IsOpenGroup))
            {
                var selected = _selected.Contains(group.Id);
                context.DrawRectangle(panel, new Pen(group.Problem ? error : selected ? accent : border, selected || group.Problem ? 2 : 1), group.Box, 4, 4);
                DrawHeader(context, group, foreground, muted, selected ? selection : null);
            }

            foreach (var link in _links)
            {
                var color = highContrast ? foreground : Brush("Shell.Icon." + CategoryColor(link.Category), muted);
                var hot = ReferenceEquals(link, _hoverLink) || _selected.Contains(link.Source) || _selected.Contains(link.Target);
                var width = Math.Min(4, 1 + Math.Log2(Math.Max(1, link.Count)) * 0.6) + (hot ? 1 : 0);
                var pen = new Pen(color, width, CategoryDashes(link.Category, highContrast) is { } dashes ? new DashStyle(dashes, 0) : null, PenLineCap.Flat, PenLineJoin.Round);
                var route = RouteOf(link);
                if (route.Count < 2)
                {
                    continue;
                }

                var geometry = new StreamGeometry();
                using (var g = geometry.Open())
                {
                    g.BeginFigure(route[0], false);
                    for (var i = 1; i < route.Count; i++)
                    {
                        g.LineTo(route[i]);
                    }

                    g.EndFigure(false);
                }

                context.DrawGeometry(null, pen, geometry);
                Arrow(context, color, route[^2], route[^1], 7 + width);
                if (link.BothWays)
                {
                    Arrow(context, color, route[1], route[0], 7 + width);
                }
            }

            foreach (var node in _nodes.Where(n => !n.IsOpenGroup))
            {
                var selected = _selected.Contains(node.Id);
                context.DrawRectangle(selected ? selection : panel, new Pen(node.Problem ? error : selected ? accent : node.Warning ? warning : border, selected || node.Problem || node.Warning ? 2 : 1, node.External ? new DashStyle([3, 2], 0) : null), node.Box, 4, 4);
                DrawHeader(context, node, foreground, muted, null);
            }
        }

        // The keyboard focus: the selected node's outline, as a list's focused row.
        if (IsFocused && SelectedNode is { } focused)
        {
            context.DrawRectangle(null, new Pen(accent, 1, new DashStyle([2, 2], 0)), ToScreen(focused.Box).Inflate(3), 5, 5);
        }
    }

    private void DrawHeader(DrawingContext context, GraphNodeVisual node, IBrush foreground, IBrush muted, IBrush? fill)
    {
        var height = node.IsOpenGroup ? HeaderHeight : node.Box.Height;
        var header = new Rect(node.Box.X, node.Box.Y, node.Box.Width, height);
        if (fill is not null)
        {
            context.DrawRectangle(fill, null, header.Deflate(1), 3, 3);
        }

        var x = header.X + 6;
        if (node.CanToggle)
        {
            // ▸ collapsed, ▾ expanded.
            var cy = header.Y + (height / 2);
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                if (node.IsOpenGroup)
                {
                    g.BeginFigure(new Point(x + 2, cy - 2), true);
                    g.LineTo(new Point(x + 10, cy - 2));
                    g.LineTo(new Point(x + 6, cy + 3));
                }
                else
                {
                    g.BeginFigure(new Point(x + 3, cy - 4), true);
                    g.LineTo(new Point(x + 8, cy));
                    g.LineTo(new Point(x + 3, cy + 4));
                }

                g.EndFigure(true);
            }

            context.DrawGeometry(muted, null, geometry);
            x += Chevron + 4;
        }

        DrawIcon(context, node.Icon, new Rect(x, header.Y + ((height - IconSize) / 2), IconSize, IconSize), foreground);
        x += IconSize + 6;
        var text = Text(node.Label, node.External ? muted : foreground, node.IsOpenGroup);
        text.MaxTextWidth = Math.Max(1, header.Right - x - 6);
        context.DrawText(text, new Point(x, header.Y + ((height - text.Height) / 2)));
    }

    private void DrawIcon(DrawingContext context, string kind, Rect at, IBrush fallback)
    {
        // "kind@Family" names its color, as an Icon's does; one that doesn't takes its kind's.
        var mark = kind.IndexOf('@', StringComparison.Ordinal);
        var family = mark >= 0 ? kind[(mark + 1)..]
            : CommandIcons.DefaultColorOf(kind) is { } color ? char.ToUpperInvariant(color[0]) + color[1..] : null;
        var brush = family is not null && !Theming.ThemeService.IsHighContrast(ActualThemeVariant)
            && this.TryFindResource("Shell.Icon." + family, ActualThemeVariant, out var token) && token is IBrush colored
            ? colored
            : fallback;
        Icon.Draw(context, this, mark >= 0 ? kind[..mark] : kind, at, brush);
    }

    private static void Arrow(DrawingContext context, IBrush brush, Point from, Point to, double size)
    {
        var d = to - from;
        var length = Math.Sqrt((d.X * d.X) + (d.Y * d.Y));
        if (length < 1e-6)
        {
            return;
        }

        var u = d / length;
        var n = new Vector(-u.Y, u.X);
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(to, true);
            g.LineTo(to - (u * size) + (n * size * 0.45));
            g.LineTo(to - (u * size) - (n * size * 0.45));
            g.EndFigure(true);
        }

        context.DrawGeometry(brush, null, geometry);
    }
}
