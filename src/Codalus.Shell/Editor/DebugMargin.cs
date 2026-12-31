using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Debugging;

namespace Codalus.Shell.Editor;

/// <summary>
/// Colors of the debugger's editor adornments: the theme's breakpoint glyph, breakpoint line and current statement line
/// (<c>Shell.Editor.Breakpoint</c>, <c>.Breakpoint.Line</c>, <c>Shell.Editor.CurrentStatement</c>, M45), and the arrow.
/// </summary>
internal static class DebugColors
{
    private static readonly IBrush s_breakpoint = new ImmutableSolidColorBrush(Color.FromRgb(0xE5, 0x14, 0x00));
    private static readonly IBrush s_breakpointLine = new ImmutableSolidColorBrush(Color.FromArgb(0x40, 0xE5, 0x14, 0x00));
    private static readonly IBrush s_currentLine = new ImmutableSolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xCC, 0x00));
    private static readonly Dictionary<Color, IPen> s_outlines = [];
    public static readonly IBrush Current = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xCC, 0x00));
    public static readonly IPen ArrowOutline = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0x80, 0x60, 0x00)), 1);

    public static IBrush Breakpoint(Control control) => Find(control, "Shell.Editor.Breakpoint") ?? s_breakpoint;

    public static IBrush BreakpointLine(Control control) => Find(control, "Shell.Editor.Breakpoint.Line") ?? s_breakpointLine;

    public static IBrush CurrentLine(Control control) => Find(control, "Shell.Editor.CurrentStatement") ?? s_currentLine;

    /// <summary>The statement of a recorded call shown by Step Back (M67a): not where the program is.</summary>
    public static IBrush RecordedLine(Control control) => Find(control, "Shell.Editor.RecordedStatement") ?? s_recordedLine;

    public static readonly IBrush Recorded = new ImmutableSolidColorBrush(Color.FromRgb(0x9B, 0x7B, 0xE0));
    public static readonly IPen RecordedOutline = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0x4B, 0x2E, 0x83)), 1);
    private static readonly IBrush s_recordedLine = new ImmutableSolidColorBrush(Color.FromArgb(0x55, 0x9B, 0x7B, 0xE0));

    /// <summary>The breakpoint glyph's outline, in its color.</summary>
    public static IPen Outline(Control control)
    {
        var color = (Breakpoint(control) as ISolidColorBrush)?.Color ?? Colors.Red;
        if (!s_outlines.TryGetValue(color, out var pen))
        {
            pen = new ImmutablePen(new ImmutableSolidColorBrush(color), 1.5);
            s_outlines[color] = pen;
        }

        return pen;
    }

    private static IBrush? Find(Control control, string key) =>
        control.TryFindResource(key, control.ActualThemeVariant, out var value) ? value as IBrush : null;
}

/// <summary>
/// The breakpoint margin (ADR 0007): a filled circle per breakpoint, hollow when disabled or not verified by the
/// debugger, a diamond for logpoints, a dot inside for conditions and hit counts; an arrow on the current statement.
/// Clicking toggles a breakpoint; Ctrl+click runs to the line while paused (Run to Click); dragging the arrow to another
/// line sets the next statement there; right-clicking a breakpoint opens its menu; the pointer over a line without one
/// shows a faint breakpoint where a click puts one. With
/// <paramref name="relocate"/>, breakpoints follow edits to the document.
/// </summary>
public sealed class BreakpointMargin : AbstractMargin
{
    private const double Size = 16;

    private readonly Func<string> _path;
    private readonly BreakpointStore _store;
    private readonly Func<int?> _currentLine;
    private readonly bool _relocate;
    private readonly Dictionary<int, TextAnchor> _anchors = [];
    private TextDocument? _document;
    private int? _hoverLine;

    /// <summary>The arrow's line while it is being dragged (pressed on it), and where the pointer has taken it.</summary>
    private int? _dragFrom;
    private int? _dragTo;
    private bool _dragged;

    public BreakpointMargin(Func<string> path, BreakpointStore store, Func<int?> currentLine, bool relocate)
    {
        _path = path;
        _store = store;
        _currentLine = currentLine;
        _relocate = relocate;
        Cursor = new Cursor(StandardCursorType.Hand);
        store.Changed += OnStoreChanged;
        store.StatesChanged += OnStoreChanged;

        // The press opened the breakpoint's menu: the right button's release asks for the editor's too, over it.
        AddHandler(ContextRequestedEvent, (_, e) =>
        {
            if (ShowMenu is not null && TextView is { } view && e.TryGetPosition(view, out var point) && LineAt(point.Y + view.VerticalOffset) is { } number && _store.At(_path(), number) is not null)
            {
                e.Handled = true;
            }
        });
    }

    /// <summary>Whether the current statement is a recorded call's (Step Back, M67a): its arrow is drawn in the recording's color.</summary>
    public Func<bool>? Recorded { get; init; }

    /// <summary>Run to Click: runs to the line, or returns null when that isn't possible now (the program isn't paused).</summary>
    public Func<int, Task?>? RunToLine { get; init; }

    /// <summary>Whether the arrow can be dragged now: the next statement of the stopped thread can be set.</summary>
    public Func<bool>? CanMoveCurrentStatement { get; init; }

    /// <summary>Set Next Statement to a line: the arrow was dragged there.</summary>
    public Func<int, Task>? MoveCurrentStatement { get; init; }

    /// <summary>The line the arrow is being dragged to (one-based, tests); null when it isn't being dragged.</summary>
    internal int? DragTarget => _dragFrom is not null && _dragged ? _dragTo : null;

    /// <summary>Opens the context menu of the breakpoint on a line.</summary>
    public Action<int, Avalonia.Controls.Control>? ShowMenu { get; init; }

    /// <summary>Stops listening to the store (the editor closed).</summary>
    public void Detach()
    {
        _store.Changed -= OnStoreChanged;
        _store.StatesChanged -= OnStoreChanged;
        if (_document is not null)
        {
            _document.Changed -= OnDocumentChanged;
        }
    }

    private void OnStoreChanged(object? sender, string? path)
    {
        if (path is null || Workbench.Projects.SolutionService.PathComparer.Equals(path, _path()))
        {
            Ui.Post(() =>
            {
                RebuildAnchors();
                InvalidateVisual();
                TextView?.InvalidateLayer(KnownLayer.Background);
            });
        }
    }

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null)
        {
            oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
        }

        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null)
        {
            newTextView.VisualLinesChanged += OnVisualLinesChanged;
        }

        InvalidateVisual();
    }

    protected override void OnDocumentChanged(TextDocument? oldDocument, TextDocument? newDocument)
    {
        if (oldDocument is not null)
        {
            oldDocument.Changed -= OnDocumentChanged;
        }

        base.OnDocumentChanged(oldDocument, newDocument);
        _document = newDocument;
        if (newDocument is not null && _relocate)
        {
            newDocument.Changed += OnDocumentChanged;
        }

        RebuildAnchors();
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    private void RebuildAnchors()
    {
        _anchors.Clear();
        if (!_relocate || _document is not { } document)
        {
            return;
        }

        foreach (var breakpoint in _store.For(_path()))
        {
            if (breakpoint.Line >= 1 && breakpoint.Line <= document.LineCount)
            {
                var anchor = document.CreateAnchor(document.GetLineByNumber(breakpoint.Line).Offset);
                anchor.MovementType = AnchorMovementType.BeforeInsertion;
                anchor.SurviveDeletion = true;
                _anchors[breakpoint.Line] = anchor;
            }
        }
    }

    /// <summary>Breakpoints move with their lines (and stay on the line that survives a deletion).</summary>
    private void OnDocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (_anchors.Count == 0 || _anchors.All(a => a.Value.Line == a.Key))
        {
            return;
        }

        var map = _anchors.ToDictionary(a => a.Key, a => a.Value.Line);
        _store.Relocate(_path(), line => map.TryGetValue(line, out var moved) ? moved : line);
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, 0);

    /// <summary>The line under the pointer (one-based, tests).</summary>
    internal int? HoverLine => _hoverLine;

    /// <summary>
    /// The one-based line at a y position (the text view's document coordinates): a CodeLens row, which ends the line
    /// before it, belongs to the declaration below it.
    /// </summary>
    private int? LineAt(double y)
    {
        if (TextView?.GetVisualLineFromVisualTop(y) is not { } line)
        {
            return null;
        }

        var below = line.TextLines.Count > 1 && line.GetTextLineByVisualYPosition(y) != line.TextLines[0];
        var number = below ? line.LastDocumentLine.LineNumber + 1 : line.FirstDocumentLine.LineNumber;
        return number <= (_document?.LineCount ?? number) ? number : null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var line = TextView is { } view ? LineAt(e.GetPosition(view).Y + view.VerticalOffset) : null;
        if (_dragFrom is { } from)
        {
            if (line != _dragTo)
            {
                _dragTo = line;
                _dragged |= line != from;
                InvalidateVisual();
            }

            return;
        }

        if (line != _hoverLine)
        {
            _hoverLine = line;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragFrom is not { } from)
        {
            return;
        }

        var to = _dragTo;
        var dragged = _dragged;
        EndDrag();
        e.Pointer.Capture(null);
        e.Handled = true;
        if (!dragged)
        {
            // Pressed and released on the arrow's line: a click, which toggles its breakpoint.
            _store.Toggle(_path(), from);
        }
        else if (to is { } line && line != from)
        {
            MoveCurrentStatement?.Invoke(line);
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    private void EndDrag()
    {
        if (_dragFrom is null)
        {
            return;
        }

        _dragFrom = null;
        _dragTo = null;
        _dragged = false;
        Cursor = new Cursor(StandardCursorType.Hand);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoverLine is not null)
        {
            _hoverLine = null;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var view = TextView;
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (view is null || !view.VisualLinesValid)
        {
            return;
        }

        var breakpoints = _store.For(_path()).ToDictionary(b => b.Line);
        var current = _currentLine();
        foreach (var line in view.VisualLines)
        {
            var number = line.FirstDocumentLine.LineNumber;
            var top = line.GetTextLineVisualYPosition(line.TextLines[0], VisualYPosition.LineTop) - view.VerticalOffset;
            var height = line.GetTextLineVisualYPosition(line.TextLines[0], VisualYPosition.LineBottom) - view.VerticalOffset - top;
            var center = new Point(Size / 2, top + (height / 2));
            var radius = Math.Min(Size, height) / 2 - 2;
            if (number == _hoverLine && _dragFrom is null && !breakpoints.ContainsKey(number))
            {
                // Where a click puts a breakpoint.
                using (context.PushOpacity(0.35))
                {
                    context.DrawEllipse(DebugColors.Breakpoint(this), null, center, radius, radius);
                }
            }

            if (breakpoints.TryGetValue(number, out var breakpoint))
            {
                var verified = _store.StateOf(breakpoint)?.Verified ?? true;
                var filled = breakpoint.Enabled && verified;
                if (breakpoint.IsSnapshotPoint)
                {
                    // A camera (M68b): its body, its viewfinder on top, and a lens.
                    var body = new Rect(center.X - radius, center.Y - (radius * 0.55), radius * 2, radius * 1.4);
                    var finder = new Rect(center.X - (radius * 0.45), center.Y - (radius * 0.9), radius * 0.9, radius * 0.4);
                    var fill = filled ? DebugColors.Breakpoint(this) : null;
                    context.DrawRectangle(fill, DebugColors.Outline(this), finder);
                    context.DrawRectangle(fill, DebugColors.Outline(this), body, radius * 0.25, radius * 0.25);
                    context.DrawEllipse(filled ? Brushes.White : null, DebugColors.Outline(this), new Point(center.X, center.Y + (radius * 0.15)), radius * 0.38, radius * 0.38);
                }
                else if (breakpoint.IsLogpoint)
                {
                    var diamond = new PolylineGeometry(
                        [new Point(center.X, center.Y - radius), new Point(center.X + radius, center.Y), new Point(center.X, center.Y + radius), new Point(center.X - radius, center.Y)],
                        isFilled: true);
                    context.DrawGeometry(filled ? DebugColors.Breakpoint(this) : null, DebugColors.Outline(this), diamond);
                }
                else
                {
                    context.DrawEllipse(filled ? DebugColors.Breakpoint(this) : null, DebugColors.Outline(this), center, radius, radius);
                }

                if (!breakpoint.IsSnapshotPoint && (breakpoint.Condition is not null || breakpoint.HitCondition is not null))
                {
                    context.DrawEllipse(Brushes.White, null, center, radius / 3, radius / 3);
                }
            }

            if (number == current)
            {
                var recorded = Recorded?.Invoke() == true;
                context.DrawGeometry(recorded ? DebugColors.Recorded : DebugColors.Current, recorded ? DebugColors.RecordedOutline : DebugColors.ArrowOutline, Arrow(center.Y));
            }

            if (number == DragTarget && number != current)
            {
                // Where the dragged arrow goes: the next statement once it's dropped.
                using (context.PushOpacity(0.5))
                {
                    context.DrawGeometry(DebugColors.Current, DebugColors.ArrowOutline, Arrow(center.Y));
                }
            }
        }
    }

    private static PolylineGeometry Arrow(double y) => new(
        [new Point(2, y - 4), new Point(8, y - 4), new Point(8, y - 7), new Point(14, y), new Point(8, y + 7), new Point(8, y + 4), new Point(2, y + 4)],
        isFilled: true);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var properties = e.GetCurrentPoint(this).Properties;
        if (TextView is not { } view || !(properties.IsLeftButtonPressed || properties.IsRightButtonPressed))
        {
            return;
        }

        if (LineAt(e.GetPosition(view).Y + view.VerticalOffset) is not { } number)
        {
            return;
        }

        if (properties.IsRightButtonPressed)
        {
            if (_store.At(_path(), number) is not null && ShowMenu is { } menu)
            {
                menu(number, this);
                e.Handled = true;
            }

            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && RunToLine?.Invoke(number) is not null)
        {
            e.Handled = true;
            return;
        }

        if (number == _currentLine() && MoveCurrentStatement is not null && CanMoveCurrentStatement?.Invoke() == true)
        {
            // The arrow: dragged, it sets the next statement where it's dropped; released where it was, it's a click.
            _dragFrom = number;
            _dragTo = number;
            _dragged = false;
            _hoverLine = null;
            Cursor = new Cursor(StandardCursorType.DragMove);
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
            return;
        }

        _store.Toggle(_path(), number);
        e.Handled = true;
    }
}

/// <summary>
/// Line backgrounds: breakpoints (red) and the current statement (yellow, drawn last so it wins; violet for a recorded
/// call's, M67a).
/// </summary>
public sealed class DebugLineRenderer(Func<string> path, BreakpointStore store, Func<int?> currentLine, Func<bool>? recorded = null) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid)
        {
            return;
        }

        var lines = store.For(path()).Where(b => b.Enabled && !b.IsLogpoint && !b.IsSnapshotPoint).Select(b => b.Line).ToHashSet();
        var current = currentLine();
        if (lines.Count == 0 && current is null)
        {
            return;
        }

        foreach (var line in textView.VisualLines)
        {
            var number = line.FirstDocumentLine.LineNumber;
            var brush = number == current ? (recorded?.Invoke() == true ? DebugColors.RecordedLine(textView) : DebugColors.CurrentLine(textView)) : lines.Contains(number) ? DebugColors.BreakpointLine(textView) : null;
            if (brush is null)
            {
                continue;
            }

            var top = line.VisualTop - textView.VerticalOffset;
            drawingContext.DrawRectangle(brush, null, new Rect(0, top, textView.Bounds.Width, EditorInsights.CodeHeight(line)));
        }
    }
}
