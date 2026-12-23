using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Controls;

/// <summary>A member's row in a class shape: its text (name, and type when shown), its icon, and how it's drawn.</summary>
public sealed class ClassMemberVisual(string id, string name, string text, string icon)
{
    public string Id { get; } = id;

    /// <summary>The member's name alone (what an inline rename starts with).</summary>
    public string Name { get; } = name;

    public string Text { get; } = text;

    public string Icon { get; } = icon;

    /// <summary>Drawn in italics, as UML draws abstract members.</summary>
    public bool IsAbstract { get; init; }

    public string? Tip { get; init; }
}

/// <summary>A group of a shape's members (Fields, Properties, Methods, Events, Nested Types, Values), which collapses.</summary>
public sealed class ClassCompartmentVisual(string id, string title, bool collapsed, IReadOnlyList<ClassMemberVisual> members)
{
    /// <summary>The <c>.cd</c> name of the compartment (<c>Fields</c>, <c>Properties</c>…).</summary>
    public string Id { get; } = id;

    public string Title { get; } = title;

    public bool Collapsed { get; } = collapsed;

    public IReadOnlyList<ClassMemberVisual> Members { get; } = members;
}

/// <summary>A type's shape on a class diagram: its header (name, what it is), its compartments, the interfaces of its lollipop.</summary>
public sealed class ClassShapeVisual(string id, string label, string keyword, string icon)
{
    /// <summary>The type's full name, as the <c>.cd</c> file names it.</summary>
    public string Id { get; } = id;

    public string Label { get; } = label;

    /// <summary>The line under the name: <c>Class</c>, <c>Abstract Class</c>, a delegate's signature…</summary>
    public string Keyword { get; } = keyword;

    /// <summary>The type's icon kind; its color tints the header.</summary>
    public string Icon { get; } = icon;

    /// <summary>The box: <see cref="Rect.Height"/> is computed from the compartments (<see cref="ClassDiagramCanvas.HeightOf"/>).</summary>
    public Rect Box { get; set; }

    public bool Collapsed { get; init; }

    /// <summary>The type is only in metadata: drawn dashed, and its code can't change.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>The solution doesn't have the type (any more): drawn with the error color.</summary>
    public bool Missing { get; init; }

    public IReadOnlyList<ClassCompartmentVisual> Compartments { get; init; } = [];

    /// <summary>The interfaces it implements that aren't on the diagram, on its lollipop.</summary>
    public IReadOnlyList<string> Lollipop { get; init; } = [];

    public string? Tip { get; init; }
}

/// <summary>
/// A line between two shapes: <c>Inheritance</c> (to the base class), <c>Realization</c> (to an interface), <c>Association</c>
/// (a field or property of the other type, <see cref="MemberId"/>) or <c>Collection</c> (one holding a collection of it).
/// </summary>
public sealed class ClassLineVisual(string from, string to, string kind)
{
    public string From { get; } = from;

    public string To { get; } = to;

    public string Kind { get; } = kind;

    /// <summary>The association's member name, written by its arrow.</summary>
    public string? Label { get; init; }

    public string? MemberId { get; init; }
}

/// <summary>What's at a point of the diagram: a shape and its part, a member, a compartment's header, or a line.</summary>
public sealed record ClassDiagramHit(string? Shape, string? Member, string? Compartment, ClassDiagramHitPart Part, ClassLineVisual? Line = null);

public enum ClassDiagramHitPart
{
    None,
    Header,
    Chevron,
    CompartmentHeader,
    Member,
    Body,
    ResizeEdge,
    Line,
}

/// <summary>
/// The Class Designer's diagram (M78c, D71): types as shapes with compartments, inheritance, interface and association
/// lines, on a canvas that pans and zooms. Shapes are selected, moved and resized with the mouse or the keyboard; the
/// document handles what the events ask for (go to code, rename, collapse, remove, connect).
/// </summary>
public sealed class ClassDiagramCanvas : Control
{
    public const double HeaderHeight = 42;
    public const double CompartmentHeight = 20;
    public const double RowHeight = 20;
    public const double BottomPadding = 6;
    public const double IconSize = 16;
    public const double MinShapeWidth = 120;

    private readonly List<ClassShapeVisual> _shapes = [];
    private readonly Dictionary<string, ClassShapeVisual> _byId = new(StringComparer.Ordinal);
    private readonly List<ClassLineVisual> _lines = [];
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private string? _selectedMember;
    private double _zoom = 1;
    private Vector _offset = new(24, 24);
    private bool _fitted;
    private Point? _pressed;
    private Point _last;
    private bool _panning;
    private bool _dragging;
    private string? _resizing;
    private string? _pressedShape;
    private string? _connectFrom;
    private Point _pointer;
    private ClassLineVisual? _hoverLine;
    private string? _hoverShape;
    private string? _connectKind;

    static ClassDiagramCanvas()
    {
        FocusableProperty.OverrideDefaultValue<ClassDiagramCanvas>(true);
        ClipToBoundsProperty.OverrideDefaultValue<ClassDiagramCanvas>(true);
    }

    public ClassDiagramCanvas()
    {
        AutomationProperties.SetName(this, Localizer.Get("classDiagram.diagram", "Class diagram"));
    }

    public event EventHandler? SelectionChanged;

    /// <summary>Go to the code of a shape or a member (a double click, <c>Enter</c>).</summary>
    public event EventHandler<ClassDiagramHit>? ActivateRequested;

    /// <summary>Rename the selected shape or member in place (<c>F2</c>).</summary>
    public event EventHandler<ClassDiagramHit>? RenameRequested;

    /// <summary>Take the selected shapes off the diagram (<c>Delete</c>).</summary>
    public event EventHandler<IReadOnlyList<string>>? RemoveRequested;

    /// <summary>Collapse or expand a shape (its chevron, <c>+</c>, <c>-</c>).</summary>
    public event EventHandler<string>? ToggleShapeRequested;

    /// <summary>Collapse or expand a compartment (its header): the shape and the compartment's id.</summary>
    public event EventHandler<(string Shape, string Compartment)>? ToggleCompartmentRequested;

    /// <summary>The user moved or resized shapes: their ids.</summary>
    public event EventHandler<IReadOnlyList<string>>? ShapesMoved;

    /// <summary>The Toolbox's Inheritance or Association joined two shapes: its kind, from, to.</summary>
    public event EventHandler<(string Kind, string From, string To)>? ConnectRequested;

    /// <summary>Connecting ended without a line (Esc, a click on nothing).</summary>
    public event EventHandler? ConnectCancelled;

    public IReadOnlyList<ClassShapeVisual> Shapes => _shapes;

    public IReadOnlyList<ClassLineVisual> Lines => _lines;

    public IReadOnlyCollection<string> Selected => _selected;

    public ClassShapeVisual? SelectedShape => _selected.Count == 1 && _byId.TryGetValue(_selected.First(), out var shape) ? shape : null;

    /// <summary>The selected member of <see cref="SelectedShape"/>, or null when the shape itself is selected.</summary>
    public string? SelectedMember => SelectedShape is null ? null : _selectedMember;

    public double Zoom => _zoom;

    /// <summary>
    /// The Toolbox's Inheritance or Association while it's armed: a press on one shape, then on another, joins them;
    /// null when nothing's armed.
    /// </summary>
    public string? ConnectKind
    {
        get => _connectKind;
        set
        {
            _connectKind = value;
            _connectFrom = null;
            Cursor = value is null ? Cursor.Default : new Cursor(StandardCursorType.Cross);
            InvalidateVisual();
        }
    }

    /// <summary>A shape's height for its compartments: the header alone when it's collapsed.</summary>
    public static double HeightOf(ClassShapeVisual shape)
    {
        if (shape.Collapsed)
        {
            return HeaderHeight;
        }

        var height = HeaderHeight;
        foreach (var compartment in shape.Compartments)
        {
            height += CompartmentHeight + (compartment.Collapsed ? 0 : compartment.Members.Count * RowHeight);
        }

        return height + BottomPadding;
    }

    /// <summary>The shape's box where it is: at least the smallest width, and as high as its compartments (<see cref="HeightOf"/>).</summary>
    public static Rect BoxOf(ClassShapeVisual shape) =>
        new(shape.Box.X, shape.Box.Y, Math.Max(MinShapeWidth, shape.Box.Width), HeightOf(shape));

    public static FormattedText Text(string text, IBrush brush, bool bold = false, bool italic = false, double size = 12) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, italic ? FontStyle.Italic : FontStyle.Normal, bold ? FontWeight.SemiBold : FontWeight.Normal), size, brush)
        {
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };

    /// <summary>The width a shape needs for its name (the classic IDE's default is 1.5 inches; the name may need more).</summary>
    public static double WidthFor(string label) => Math.Ceiling(Text(label, Brushes.Black, bold: true).Width) + IconSize + 44;

    /// <summary>Shows the diagram; <paramref name="fit"/> zooms it to the view, else the view stays where it was.</summary>
    public void SetDiagram(IEnumerable<ClassShapeVisual> shapes, IEnumerable<ClassLineVisual> lines, bool fit)
    {
        _shapes.Clear();
        _byId.Clear();
        foreach (var shape in shapes)
        {
            shape.Box = BoxOf(shape);
            _shapes.Add(shape);
            _byId[shape.Id] = shape;
        }

        _lines.Clear();
        _lines.AddRange(lines.Where(l => _byId.ContainsKey(l.From) && _byId.ContainsKey(l.To)));
        var before = _selected.Count;
        _selected.RemoveWhere(id => !_byId.ContainsKey(id));
        if (SelectedShape is not { } selected || _selectedMember is null || !selected.Compartments.Any(c => c.Members.Any(m => m.Id == _selectedMember)))
        {
            _selectedMember = null;
        }

        _hoverLine = null;
        _hoverShape = null;
        if (fit)
        {
            FitReadable();
        }

        if (before != _selected.Count)
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        InvalidateVisual();
    }

    /// <summary>Selects a shape (and one of its members), or nothing; <paramref name="add"/> keeps the others.</summary>
    public void Select(string? shape, string? member = null, bool add = false)
    {
        if (!add)
        {
            _selected.Clear();
        }

        _selectedMember = null;
        if (shape is not null && _byId.TryGetValue(shape, out var visual))
        {
            _selected.Add(shape);
            _selectedMember = add ? null : member;
            BringIntoView(member is not null && RowBox(visual, member) is { } row ? row : visual.Box);
        }

        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>
    /// The smallest zoom an automatic fit goes to (opening a diagram, resizing it): below it a shape's text can't be read,
    /// so a big diagram opens at this zoom from its top left and scrolls, as the classic IDE's opens at 100 % (QA at 200 %
    /// scale: a fit to the view drew every name a few pixels high). Zoom to Fit still shows all of it.
    /// </summary>
    public const double ReadableZoom = 0.75;

    private double _fitMinimum = 0.1;

    /// <summary>Zooms the whole diagram into the view (Zoom to Fit, Ctrl+0).</summary>
    public void ZoomToFit() => Fit(0.1);

    /// <summary>Fits the diagram to the view, but no smaller than <see cref="ReadableZoom"/>: the fit made on its own.</summary>
    public void FitReadable() => Fit(ReadableZoom);

    private void Fit(double minimum)
    {
        _fitted = true;
        _fitMinimum = minimum;
        if (_shapes.Count == 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            _zoom = 1;
            _offset = new Vector(24, 24);
            InvalidateVisual();
            return;
        }

        var extent = Extent();
        _zoom = Math.Clamp(Math.Min((Bounds.Width - 48) / Math.Max(1, extent.Width), (Bounds.Height - 48) / Math.Max(1, extent.Height)), minimum, 1);
        // Centered where it fits; from its top left where it doesn't, so the start of the diagram shows.
        var x = extent.Width * _zoom <= Bounds.Width - 48 ? (Bounds.Width - (extent.Width * _zoom)) / 2 : 24;
        var y = extent.Height * _zoom <= Bounds.Height - 48 ? (Bounds.Height - (extent.Height * _zoom)) / 2 : 24;
        _offset = new Vector(x - (extent.X * _zoom), y - (extent.Y * _zoom));
        InvalidateVisual();
    }

    public void ZoomBy(double factor, Point? around = null)
    {
        var at = around ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var world = ToWorld(at);
        _fitted = false;
        _zoom = Math.Clamp(_zoom * factor, 0.1, 4);
        _offset = new Vector(at.X - (world.X * _zoom), at.Y - (world.Y * _zoom));
        InvalidateVisual();
    }

    /// <summary>Where the shapes are, with room for their lollipops.</summary>
    private Rect Extent()
    {
        var boxes = _shapes.Select(s => s.Lollipop.Count > 0 ? s.Box.Union(LollipopBox(s)) : s.Box).ToList();
        return boxes.Count == 0 ? default : boxes.Aggregate((a, b) => a.Union(b));
    }

    /// <summary>A point of the view in the diagram's coordinates (pixels at 100 %).</summary>
    public Point ToWorld(Point screen) => new((screen.X - _offset.X) / _zoom, (screen.Y - _offset.Y) / _zoom);

    public Rect ToScreen(Rect world) => new((world.X * _zoom) + _offset.X, (world.Y * _zoom) + _offset.Y, world.Width * _zoom, world.Height * _zoom);

    /// <summary>Where the empty part of the view is, in the diagram's coordinates: the place for a new shape added without a point.</summary>
    public Point FreeSpot()
    {
        if (_shapes.Count == 0)
        {
            return ToWorld(new Point(32, 32));
        }

        var extent = Extent();
        return new Point(extent.Right + 40, extent.Y);
    }

    private void BringIntoView(Rect world)
    {
        if (Bounds.Width <= 0)
        {
            return;
        }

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

    /// <summary>The box of a member's row, or null when it's hidden in a collapsed compartment or shape.</summary>
    public static Rect? RowBox(ClassShapeVisual shape, string member)
    {
        if (shape.Collapsed)
        {
            return null;
        }

        var y = shape.Box.Y + HeaderHeight;
        foreach (var compartment in shape.Compartments)
        {
            y += CompartmentHeight;
            if (compartment.Collapsed)
            {
                continue;
            }

            foreach (var row in compartment.Members)
            {
                if (row.Id == member)
                {
                    return new Rect(shape.Box.X, y, shape.Box.Width, RowHeight);
                }

                y += RowHeight;
            }
        }

        return null;
    }

    /// <summary>Where a shape's or a member's name is drawn, in the view's coordinates (an inline rename's box).</summary>
    public Rect? LabelRect(string shape, string? member)
    {
        if (!_byId.TryGetValue(shape, out var visual))
        {
            return null;
        }

        var world = member is null
            ? new Rect(visual.Box.X + IconSize + 10, visual.Box.Y + 4, Math.Max(40, visual.Box.Width - IconSize - 34), 20)
            : RowBox(visual, member) is { } row ? new Rect(row.X + IconSize + 12, row.Y, Math.Max(40, row.Width - IconSize - 16), RowHeight) : (Rect?)null;
        return world is { } box ? ToScreen(box) : null;
    }

    /// <summary>What's at a point of the view.</summary>
    public ClassDiagramHit HitAt(Point screen)
    {
        var world = ToWorld(screen);
        for (var i = _shapes.Count - 1; i >= 0; i--)
        {
            var shape = _shapes[i];
            if (!shape.Box.Inflate(new Thickness(0, 0, 4, 0)).Contains(world))
            {
                continue;
            }

            if (world.X >= shape.Box.Right - 4)
            {
                return new ClassDiagramHit(shape.Id, null, null, ClassDiagramHitPart.ResizeEdge);
            }

            if (world.Y < shape.Box.Y + HeaderHeight)
            {
                return new ClassDiagramHit(shape.Id, null, null, world.X >= shape.Box.Right - 22 && world.Y < shape.Box.Y + 22 ? ClassDiagramHitPart.Chevron : ClassDiagramHitPart.Header);
            }

            if (shape.Collapsed)
            {
                return new ClassDiagramHit(shape.Id, null, null, ClassDiagramHitPart.Body);
            }

            var y = shape.Box.Y + HeaderHeight;
            foreach (var compartment in shape.Compartments)
            {
                if (world.Y < y + CompartmentHeight)
                {
                    return new ClassDiagramHit(shape.Id, null, compartment.Id, ClassDiagramHitPart.CompartmentHeader);
                }

                y += CompartmentHeight;
                if (compartment.Collapsed)
                {
                    continue;
                }

                foreach (var member in compartment.Members)
                {
                    if (world.Y < y + RowHeight)
                    {
                        return new ClassDiagramHit(shape.Id, member.Id, compartment.Id, ClassDiagramHitPart.Member);
                    }

                    y += RowHeight;
                }
            }

            return new ClassDiagramHit(shape.Id, null, null, ClassDiagramHitPart.Body);
        }

        return LineAt(screen) is { } line ? new ClassDiagramHit(null, line.MemberId, null, ClassDiagramHitPart.Line, line) : new ClassDiagramHit(null, null, null, ClassDiagramHitPart.None);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetCurrentPoint(this);
        var hit = HitAt(point.Position);
        if (point.Properties.IsRightButtonPressed)
        {
            if (hit.Shape is not null && (!_selected.Contains(hit.Shape) || _selectedMember != hit.Member))
            {
                Select(hit.Shape, hit.Member);
            }

            return;
        }

        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (_connectKind is not null)
        {
            Connect(hit.Shape);
            e.Handled = true;
            return;
        }

        if (hit.Shape is { } shape && e.ClickCount == 2 && hit.Part is ClassDiagramHitPart.Header or ClassDiagramHitPart.Member or ClassDiagramHitPart.Body)
        {
            ActivateRequested?.Invoke(this, hit);
            e.Handled = true;
            return;
        }

        if (hit.Shape is { } toggled && e.ClickCount == 1 && hit.Part == ClassDiagramHitPart.Chevron)
        {
            Select(toggled);
            ToggleShapeRequested?.Invoke(this, toggled);
            e.Handled = true;
            return;
        }

        if (hit.Shape is { } owner && e.ClickCount == 1 && hit.Part == ClassDiagramHitPart.CompartmentHeader && hit.Compartment is { } compartment)
        {
            Select(owner);
            ToggleCompartmentRequested?.Invoke(this, (owner, compartment));
            e.Handled = true;
            return;
        }

        var add = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (hit.Shape is null)
        {
            if (!add)
            {
                Select(null);
            }

            _panning = true;
        }
        else if (hit.Part == ClassDiagramHitPart.ResizeEdge)
        {
            _resizing = hit.Shape;
            Select(hit.Shape);
        }
        else if (add && _selected.Contains(hit.Shape))
        {
            _selected.Remove(hit.Shape);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
        }
        else if (!_selected.Contains(hit.Shape) || _selectedMember != hit.Member)
        {
            Select(hit.Shape, add ? null : hit.Member, add);
        }

        _pressedShape = hit.Shape;
        _pressed = point.Position;
        _last = point.Position;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    /// <summary>The armed Inheritance or Association: the first shape pressed is where it starts, the second where it ends.</summary>
    private void Connect(string? shape)
    {
        if (shape is null)
        {
            ConnectKind = null;
            ConnectCancelled?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (_connectFrom is null)
        {
            _connectFrom = shape;
            Select(shape);
            InvalidateVisual();
            return;
        }

        var (kind, from) = (_connectKind!, _connectFrom);
        ConnectKind = null;
        if (from != shape)
        {
            ConnectRequested?.Invoke(this, (kind, from, shape));
        }
        else
        {
            ConnectCancelled?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        _pointer = position;
        if (_connectFrom is not null)
        {
            InvalidateVisual();
        }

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

            if (_resizing is { } resized && _byId.TryGetValue(resized, out var shape))
            {
                var right = ToWorld(position).X;
                shape.Box = new Rect(shape.Box.X, shape.Box.Y, Math.Max(MinShapeWidth, right - shape.Box.X), shape.Box.Height);
                _dragging = true;
                InvalidateVisual();
                return;
            }

            if (!_dragging && _pressedShape is not null && (Math.Abs(position.X - pressed.X) > 4 || Math.Abs(position.Y - pressed.Y) > 4))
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

        var hit = HitAt(position);
        Cursor = _connectKind is not null ? new Cursor(StandardCursorType.Cross)
            : hit.Part == ClassDiagramHitPart.ResizeEdge ? new Cursor(StandardCursorType.SizeWestEast)
            : Cursor.Default;
        var line = hit.Line;
        if (!ReferenceEquals(line, _hoverLine) || hit.Shape != _hoverShape)
        {
            _hoverLine = line;
            _hoverShape = hit.Shape;
            ToolTip.SetTip(this, line is not null ? LineTip(line) : TipOf(hit));
            InvalidateVisual();
        }
    }

    private string? TipOf(ClassDiagramHit hit) =>
        hit.Shape is { } id && _byId.TryGetValue(id, out var shape)
            ? hit.Member is { } member ? shape.Compartments.SelectMany(c => c.Members).FirstOrDefault(m => m.Id == member)?.Tip : shape.Tip
            : null;

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragging)
        {
            ShapesMoved?.Invoke(this, _resizing is { } resized ? [resized] : [.. _selected]);
        }

        _pressed = null;
        _panning = false;
        _dragging = false;
        _resizing = null;
        _pressedShape = null;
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
        if (_fitted && e.PreviousSize.Width > 0 && _shapes.Count > 0)
        {
            Fit(_fitMinimum);
        }
    }

    /// <summary>The keys the canvas takes before the window's key bindings (the zoom keys: Ctrl+Minus is Navigate Backward).</summary>
    public static bool TakesKey(KeyEventArgs e) =>
        (e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == KeyModifiers.Meta)
        && e.Key is Key.Add or Key.OemPlus or Key.Subtract or Key.OemMinus or Key.D0 or Key.NumPad0;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var selected = SelectedShape;
        switch (e.Key)
        {
            case Key.Escape when _connectKind is not null:
                ConnectKind = null;
                ConnectCancelled?.Invoke(this, EventArgs.Empty);
                break;
            case Key.Enter when _connectKind is not null && selected is not null:
                Connect(selected.Id);
                break;
            case Key.Enter or Key.F12 when selected is not null:
                ActivateRequested?.Invoke(this, new ClassDiagramHit(selected.Id, _selectedMember, null, _selectedMember is null ? ClassDiagramHitPart.Header : ClassDiagramHitPart.Member));
                break;
            case Key.F2 when selected is not null:
                RenameRequested?.Invoke(this, new ClassDiagramHit(selected.Id, _selectedMember, null, _selectedMember is null ? ClassDiagramHitPart.Header : ClassDiagramHitPart.Member));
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
            case Key.Add or Key.OemPlus when selected is { Collapsed: true }:
                ToggleShapeRequested?.Invoke(this, selected.Id);
                break;
            case Key.Subtract or Key.OemMinus when selected is { Collapsed: false }:
                ToggleShapeRequested?.Invoke(this, selected.Id);
                break;
            case Key.Delete when _selected.Count > 0 && _selectedMember is null:
                RemoveRequested?.Invoke(this, [.. _selected]);
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down when control && _selected.Count > 0:
                MoveSelected(e.Key switch
                {
                    Key.Left => new Vector(-8, 0),
                    Key.Right => new Vector(8, 0),
                    Key.Up => new Vector(0, -8),
                    _ => new Vector(0, 8),
                });
                ShapesMoved?.Invoke(this, [.. _selected]);
                break;
            case Key.Up or Key.Down when selected is not null && StepThroughMembers(selected, e.Key == Key.Down):
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down:
                SelectToward(e.Key);
                break;
            case Key.Home:
                Select(FirstInReadingOrder()?.Id);
                break;
            case Key.A when control:
                _selected.Clear();
                _selected.UnionWith(_shapes.Select(n => n.Id));
                _selectedMember = null;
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

    /// <summary>
    /// Up and Down go through the selected shape's shown members (its header first); false at either end, where they
    /// go on to the nearest shape that way.
    /// </summary>
    private bool StepThroughMembers(ClassShapeVisual shape, bool down)
    {
        if (shape.Collapsed)
        {
            return false;
        }

        List<string?> rows = [null, .. shape.Compartments.Where(c => !c.Collapsed).SelectMany(c => c.Members).Select(m => (string?)m.Id)];
        var at = rows.IndexOf(_selectedMember);
        var next = at + (down ? 1 : -1);
        if (at < 0 || next < 0 || next >= rows.Count)
        {
            return false;
        }

        Select(shape.Id, rows[next]);
        return true;
    }

    private ClassShapeVisual? FirstInReadingOrder() => _shapes.OrderBy(n => Math.Round(n.Box.Y)).ThenBy(n => n.Box.X).FirstOrDefault();

    private void SelectToward(Key key)
    {
        if (SelectedShape is not { } from)
        {
            Select(FirstInReadingOrder()?.Id);
            return;
        }

        var center = from.Box.Center;
        ClassShapeVisual? best = null;
        var bestScore = double.MaxValue;
        foreach (var shape in _shapes.Where(n => n != from))
        {
            var d = shape.Box.Center - center;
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
                (best, bestScore) = (shape, score);
            }
        }

        if (best is not null)
        {
            Select(best.Id);
        }
    }

    private void MoveSelected(Vector delta)
    {
        foreach (var id in _selected)
        {
            var shape = _byId[id];
            shape.Box = shape.Box.Translate(delta);
        }

        InvalidateVisual();
    }

    // ------------------------------------------------------------------ lines

    /// <summary>
    /// A line's route: from the side of one shape that faces the other to the facing side of the other, straight down or
    /// across when they overlap that way, else with one bend.
    /// </summary>
    private IReadOnlyList<Point> RouteOf(ClassLineVisual line)
    {
        var (from, to) = (_byId[line.From].Box, _byId[line.To].Box);
        if (line.Kind is "Association" or "Collection")
        {
            // From the member's row, sideways, as the classic IDE draws associations.
            var start = line.MemberId is { } member && RowBox(_byId[line.From], member) is { } row ? row.Center.Y : from.Y + (HeaderHeight / 2);
            var right = to.Center.X >= from.Center.X;
            var a = new Point(right ? from.Right : from.X, start);
            if (to.Y <= start && start <= to.Bottom)
            {
                return [a, new Point(right ? to.X : to.Right, start)];
            }

            var x = Math.Clamp(a.X + (right ? 1 : -1) * 24, Math.Min(a.X, to.Center.X), Math.Max(a.X, to.Center.X));
            x = to.X <= x && x <= to.Right ? x : to.Center.X;
            return [a, new Point(x, start), new Point(x, start < to.Y ? to.Y : to.Bottom)];
        }

        // Inheritance: from the top of the derived type to the bottom of its base (or the facing sides when they're side by side).
        if (to.Bottom <= from.Y || from.Bottom <= to.Y)
        {
            var up = to.Bottom <= from.Y;
            var a = new Point(from.Center.X, up ? from.Y : from.Bottom);
            var b = new Point(Math.Clamp(from.Center.X, to.X + 12, to.Right - 12), up ? to.Bottom : to.Y);
            if (Math.Abs(a.X - b.X) < 1)
            {
                return [a, b];
            }

            var middle = (a.Y + b.Y) / 2;
            b = new Point(to.Center.X, b.Y);
            return [a, new Point(a.X, middle), new Point(b.X, middle), b];
        }

        var leftward = to.Right <= from.X;
        var y = Math.Clamp(from.Center.Y, to.Y + 12, to.Bottom - 12);
        return [new Point(leftward ? from.X : from.Right, from.Center.Y), new Point(leftward ? to.Right : to.X, y)];
    }

    private ClassLineVisual? LineAt(Point screen)
    {
        var world = ToWorld(screen);
        var tolerance = 5 / _zoom;
        foreach (var line in _lines)
        {
            var route = RouteOf(line);
            for (var i = 1; i < route.Count; i++)
            {
                if (Distance(world, route[i - 1], route[i]) <= tolerance)
                {
                    return line;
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

    private string LineTip(ClassLineVisual line)
    {
        var (from, to) = (_byId[line.From].Label, _byId[line.To].Label);
        return line.Kind switch
        {
            "Inheritance" => Localizer.Format("classDiagram.tip.inherits", "{0} inherits from {1}", from, to),
            "Realization" => Localizer.Format("classDiagram.tip.implements", "{0} implements {1}", from, to),
            "Collection" => Localizer.Format("classDiagram.tip.collection", "{0}.{1} holds a collection of {2}", from, line.Label, to),
            _ => Localizer.Format("classDiagram.tip.association", "{0}.{1} is a {2}", from, line.Label, to),
        };
    }

    // ------------------------------------------------------------------ drawing

    private IBrush Brush(string key, IBrush fallback) => this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    /// <summary>The theme's brush for an icon kind's palette color (a class's blue, an interface's…), for the header's tint.</summary>
    private IBrush KindBrush(string kind, IBrush fallback) =>
        CommandIcons.DefaultColorOf(kind) is { } color && this.TryFindResource("Shell.Icon." + char.ToUpperInvariant(color[0]) + color[1..], ActualThemeVariant, out var token) && token is IBrush brush
            ? brush
            : fallback;

    private static Rect LollipopBox(ClassShapeVisual shape) =>
        new(shape.Box.X, shape.Box.Y - 22 - ((shape.Lollipop.Count - 1) * 16), Math.Max(80, shape.Box.Width), 22 + ((shape.Lollipop.Count - 1) * 16));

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
        var highContrast = Theming.ThemeService.IsHighContrast(ActualThemeVariant);
        if (_shapes.Count == 0)
        {
            return;
        }

        using (context.PushTransform(Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(_offset.X, _offset.Y)))
        {
            foreach (var line in _lines)
            {
                DrawLine(context, line, highContrast ? foreground : line.Kind is "Inheritance" or "Realization" ? Brush("Shell.Icon.Purple", muted) : Brush("Shell.Icon.Blue", muted), background, foreground);
            }

            foreach (var shape in _shapes)
            {
                DrawShape(context, shape, foreground, muted, border, panel, accent, selection, error, background, highContrast);
            }

            // The Toolbox's line being drawn: from the first shape to the pointer.
            if (_connectFrom is { } from && _byId.TryGetValue(from, out var start))
            {
                context.DrawLine(new Pen(accent, 1.5, new DashStyle([4, 3], 0)), start.Box.Center, ToWorld(_pointer));
            }
        }

        if (IsFocused && SelectedShape is { } focused)
        {
            var box = _selectedMember is { } member && RowBox(focused, member) is { } row ? row : focused.Box;
            context.DrawRectangle(null, new Pen(accent, 1, new DashStyle([2, 2], 0)), ToScreen(box).Inflate(2), 4, 4);
        }
    }

    private void DrawLine(DrawingContext context, ClassLineVisual line, IBrush color, IBrush background, IBrush foreground)
    {
        var hot = ReferenceEquals(line, _hoverLine) || _selected.Contains(line.From) || _selected.Contains(line.To);
        var width = hot ? 2 : 1.2;
        var pen = new Pen(color, width, line.Kind == "Realization" ? new DashStyle([4, 3], 0) : null, PenLineCap.Flat, PenLineJoin.Round);
        var route = RouteOf(line);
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
        var (a, b) = (route[^2], route[^1]);
        switch (line.Kind)
        {
            case "Inheritance" or "Realization":
                // UML's hollow triangle.
                Triangle(context, background, new Pen(color, width), a, b, 12);
                break;
            case "Collection":
                OpenArrow(context, new Pen(color, width), a, b, 9);
                OpenArrow(context, new Pen(color, width), a, b - Unit(a, b) * 6, 9);
                break;
            default:
                OpenArrow(context, new Pen(color, width), a, b, 9);
                break;
        }

        if (line.Label is { Length: > 0 } label)
        {
            var text = Text(label, foreground, size: 11);
            var u = Unit(a, b);
            var at = b - (u * 14);
            var place = Math.Abs(u.X) > Math.Abs(u.Y)
                ? new Point(u.X > 0 ? at.X - text.Width : at.X, at.Y - text.Height - 2)
                : new Point(at.X + 4, u.Y > 0 ? at.Y - text.Height : at.Y);
            context.DrawText(text, place);
        }
    }

    private static Vector Unit(Point a, Point b)
    {
        var d = b - a;
        var length = Math.Sqrt((d.X * d.X) + (d.Y * d.Y));
        return length < 1e-6 ? new Vector(1, 0) : d / length;
    }

    private static void Triangle(DrawingContext context, IBrush fill, Pen pen, Point from, Point to, double size)
    {
        var u = Unit(from, to);
        var n = new Vector(-u.Y, u.X);
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(to, true);
            g.LineTo(to - (u * size) + (n * size * 0.55));
            g.LineTo(to - (u * size) - (n * size * 0.55));
            g.EndFigure(true);
        }

        context.DrawGeometry(fill, pen, geometry);
    }

    private static void OpenArrow(DrawingContext context, Pen pen, Point from, Point to, double size)
    {
        var u = Unit(from, to);
        var n = new Vector(-u.Y, u.X);
        context.DrawLine(pen, to, to - (u * size) + (n * size * 0.5));
        context.DrawLine(pen, to, to - (u * size) - (n * size * 0.5));
    }

    private void DrawShape(DrawingContext context, ClassShapeVisual shape, IBrush foreground, IBrush muted, IBrush border, IBrush panel, IBrush accent, IBrush selection, IBrush error, IBrush background, bool highContrast)
    {
        var box = shape.Box;
        var selected = _selected.Contains(shape.Id);
        var tint = highContrast ? border : KindBrush(shape.Icon, accent);

        // The lollipop: the interfaces implemented that aren't on the diagram, over the shape's top left.
        if (shape.Lollipop.Count > 0 && !shape.Collapsed)
        {
            var center = new Point(box.X + 18, box.Y - 12);
            context.DrawLine(new Pen(tint, 1.2), center + new Vector(0, 5), new Point(center.X, box.Y));
            context.DrawEllipse(background, new Pen(tint, 1.2), center, 5, 5);
            for (var i = 0; i < shape.Lollipop.Count; i++)
            {
                var text = Text(shape.Lollipop[i], muted, size: 11);
                context.DrawText(text, new Point(center.X + 10, center.Y - (text.Height / 2) - (i * 16)));
            }
        }

        var stroke = shape.Missing ? error : selected && _selectedMember is null ? accent : border;
        var pen = new Pen(stroke, selected || shape.Missing ? 2 : 1, shape.ReadOnly || shape.Missing ? new DashStyle([3, 2], 0) : null);
        context.DrawRectangle(panel, null, box, 6, 6);

        // The header, tinted with the type's color, and the chevron that collapses the shape.
        using (context.PushClip(new RoundedRect(box, 6)))
        {
            using (context.PushOpacity(highContrast ? 0 : 0.16))
            {
                context.FillRectangle(tint, new Rect(box.X, box.Y, box.Width, HeaderHeight));
            }

            if (selected && _selectedMember is null)
            {
                using (context.PushOpacity(0.5))
                {
                    context.FillRectangle(selection, new Rect(box.X, box.Y, box.Width, HeaderHeight));
                }
            }
        }

        DrawIcon(context, shape.Icon, new Rect(box.X + 8, box.Y + 6, IconSize, IconSize), foreground);
        var name = Text(shape.Label, shape.Missing ? error : foreground, bold: true);
        name.MaxTextWidth = Math.Max(1, box.Width - IconSize - 40);
        context.DrawText(name, new Point(box.X + IconSize + 14, box.Y + 5));
        var keyword = Text(shape.Keyword, muted, size: 11);
        keyword.MaxTextWidth = Math.Max(1, box.Width - IconSize - 22);
        context.DrawText(keyword, new Point(box.X + IconSize + 14, box.Y + 23));
        Chevron(context, muted, new Point(box.Right - 13, box.Y + 13), shape.Collapsed, doubled: true);

        if (!shape.Collapsed)
        {
            var y = box.Y + HeaderHeight;
            foreach (var compartment in shape.Compartments)
            {
                context.DrawLine(new Pen(border, 1), new Point(box.X, y), new Point(box.Right, y));
                Chevron(context, muted, new Point(box.X + 10, y + (CompartmentHeight / 2)), compartment.Collapsed, doubled: false);
                var title = Text(compartment.Title, muted, bold: true, size: 11);
                title.MaxTextWidth = Math.Max(1, box.Width - 26);
                context.DrawText(title, new Point(box.X + 20, y + ((CompartmentHeight - title.Height) / 2)));
                y += CompartmentHeight;
                if (compartment.Collapsed)
                {
                    continue;
                }

                foreach (var member in compartment.Members)
                {
                    var row = new Rect(box.X, y, box.Width, RowHeight);
                    if (selected && _selectedMember == member.Id)
                    {
                        context.FillRectangle(selection, row.Deflate(new Thickness(1, 0)));
                    }

                    DrawIcon(context, member.Icon, new Rect(row.X + 10, row.Y + 2, IconSize, IconSize), foreground);
                    var text = Text(member.Text, foreground, italic: member.IsAbstract);
                    text.MaxTextWidth = Math.Max(1, row.Width - IconSize - 18);
                    context.DrawText(text, new Point(row.X + IconSize + 14, row.Y + ((RowHeight - text.Height) / 2)));
                    y += RowHeight;
                }
            }
        }

        context.DrawRectangle(null, pen, box, 6, 6);
    }

    /// <summary>A chevron: <c>▾</c> open, <c>▸</c> closed; doubled (the shape's) points up when open, as the classic IDE's does.</summary>
    private static void Chevron(DrawingContext context, IBrush brush, Point center, bool collapsed, bool doubled)
    {
        var pen = new Pen(brush, 1.4, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        if (doubled)
        {
            // ︽ open (collapses), ︾ collapsed (expands).
            for (var i = 0; i < 2; i++)
            {
                var dy = (i * 4) - 2;
                var tip = collapsed ? 3 : -3;
                context.DrawLine(pen, new Point(center.X - 4, center.Y + dy - (tip / 2.0)), new Point(center.X, center.Y + dy + (tip / 2.0)));
                context.DrawLine(pen, new Point(center.X, center.Y + dy + (tip / 2.0)), new Point(center.X + 4, center.Y + dy - (tip / 2.0)));
            }

            return;
        }

        if (collapsed)
        {
            context.DrawLine(pen, new Point(center.X - 2, center.Y - 4), new Point(center.X + 2, center.Y));
            context.DrawLine(pen, new Point(center.X + 2, center.Y), new Point(center.X - 2, center.Y + 4));
        }
        else
        {
            context.DrawLine(pen, new Point(center.X - 4, center.Y - 2), new Point(center.X, center.Y + 2));
            context.DrawLine(pen, new Point(center.X, center.Y + 2), new Point(center.X + 4, center.Y - 2));
        }
    }

    private void DrawIcon(DrawingContext context, string kind, Rect at, IBrush fallback)
    {
        if (IconSet.GetFilled(kind) is not { } filled)
        {
            return;
        }

        var brush = !Theming.ThemeService.IsHighContrast(ActualThemeVariant) ? KindBrush(kind, fallback) : fallback;
        var scale = at.Width / filled.DesignSize;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(at.X, at.Y)))
        {
            foreach (var layer in filled.Layers)
            {
                context.DrawGeometry(brush, null, layer.Geometry);
            }
        }
    }
}
