using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Git;

namespace Codalus.Shell.Views;

/// <summary>
/// A row a diff pane draws: its top in the document's coordinates, its height, the pane line it shows, the 0-based
/// line of the pane it is (-1 for a row that isn't the visual line's own text), whether it is that text, and whether
/// it is the CodeLens row above <see cref="Line"/>, which takes that line's fill but is none of its lines: it has no
/// number and no sign.
/// </summary>
internal readonly record struct DiffDrawnRow(double Top, double Height, DiffPaneLine Line, int Index, bool IsText, bool IsLens = false);

/// <summary>
/// The rows a diff pane draws (#86). A composed pane draws one row per line of its text; a live pane (the side the
/// editor owns, whose text is the file's own buffer) also draws the rows the other side needs — alignment gaps, and
/// the inline view's removed lines — above the line they come before. Those rows and a line's CodeLens row are drawn
/// by <see cref="DiffLensGenerator"/> at the end of the line before, so they belong to that line's visual line; the
/// rows above the first line have no line before them and open it instead.
/// </summary>
internal static class DiffPaneRows
{
    /// <summary>The rows <paramref name="visual"/> draws, top to bottom, into <paramref name="into"/>.</summary>
    public static void Collect(TextView view, VisualLine visual, DiffPaneMap pane, List<DiffDrawnRow> into)
    {
        into.Clear();
        var live = pane.Live;
        var first = visual.FirstDocumentLine.LineNumber;
        var last = visual.LastDocumentLine.LineNumber;
        if (!pane.IsLive && (uint)(first - 1) >= (uint)pane.Lines.Count)
        {
            return;
        }

        var texts = visual.TextLines;
        var at = 0;
        var top = visual.VisualTop;
        if (live is not null && first == 1)
        {
            foreach (var above in live.AboveLine(1))
            {
                Add(above.AsLine(), -1, false);
            }
        }

        // The line itself; a run of lines folded away (Summary) is the one row its fold shows in their place.
        var own = pane.LineAt(first - 1);
        Add(last > first ? own with { Kind = 'z' } : own, first - 1, true);
        if (live is not null)
        {
            foreach (var above in live.AboveLine(last + 1))
            {
                Add(above.AsLine(), -1, false);
            }
        }

        // What is left of the visual line is the CodeLens row of the line after it, drawn with that line's fill.
        var next = (uint)last < (uint)pane.Lines.Count ? pane.Lines[last] : default;
        while (at < texts.Count)
        {
            Add(next, -1, false, lens: true);
        }

        void Add(DiffPaneLine line, int index, bool text, bool lens = false)
        {
            if (at >= texts.Count)
            {
                return;
            }

            // As tall as the text view lays the row out: a text line shorter than the editor's line height still takes
            // a whole one, and a fill only as tall as the text left a gap between one line's and the next's.
            var height = Math.Max(texts[at++].Height, view.DefaultLineHeight);
            into.Add(new DiffDrawnRow(top, height, line, index, text, lens));
            top += height;
        }
    }

    /// <summary>The row drawn above the pane's 0-based line <paramref name="index"/> (null: the pane starts there).</summary>
    public static DiffPaneLine? Before(DiffPaneMap pane, int index)
    {
        if (pane.Live is not { } live)
        {
            return index > 0 && index <= pane.Lines.Count ? pane.Lines[index - 1] : null;
        }

        return live.AboveLine(index + 1) is { Count: > 0 } above ? above[^1].AsLine()
            : index > 0 && index <= live.Lines.Count ? live.Lines[index - 1]
            : null;
    }

    /// <summary>The row drawn below the pane's 0-based line <paramref name="index"/> (null: the pane ends there).</summary>
    public static DiffPaneLine? After(DiffPaneMap pane, int index)
    {
        if (pane.Live is not { } live)
        {
            return index + 1 < pane.Lines.Count ? pane.Lines[index + 1] : null;
        }

        return live.AboveLine(index + 2) is { Count: > 0 } above ? above[0].AsLine()
            : index + 1 < live.Lines.Count ? live.Lines[index + 1]
            : null;
    }
}

/// <summary>
/// Draws under a diff pane's code (#86, D45): removed and added lines on their fills (<c>Shell.Diff.Removed.Line</c>,
/// <c>.Added.Line</c>), the changed words of paired lines on a deeper fill with a 1 px border
/// (<c>.Removed.Word</c>, <c>.Added.Word</c>, <c>.WordBorder</c>; High Contrast's fills are the background, so only the
/// borders show), and hatching on filler lines, where the other side has lines (<c>Shell.Diff.Filler</c>).
/// </summary>
internal sealed class DiffRenderer(Control owner, Func<DiffPaneMap> pane, Func<int, IReadOnlyList<(int Start, int Length)>> words, Func<IReadOnlySet<int>?>? outlined = null) : IBackgroundRenderer
{
    private const double HatchSpacing = 6;
    private readonly List<DiffDrawnRow> _rows = [];

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid || textView.Document is null)
        {
            return;
        }

        var current = pane();
        var addedLine = Brush("Shell.Diff.Added.Line");
        var removedLine = Brush("Shell.Diff.Removed.Line");
        var addedWord = Brush("Shell.Diff.Added.Word");
        var removedWord = Brush("Shell.Diff.Removed.Word");
        var addedBorder = Brush("Shell.Diff.Added.WordBorder") is { } a ? new Pen(a, 1) : null;
        var removedBorder = Brush("Shell.Diff.Removed.WordBorder") is { } r ? new Pen(r, 1) : null;
        var hatch = Brush("Shell.Diff.Filler") is { } f ? new Pen(f, 1) : null;
        var fold = Brush("Shell.Border") is { } b ? new Pen(b, 1, new DashStyle([3, 3], 0)) : null;
        var width = textView.Bounds.Width;
        var outline = outlined?.Invoke();
        var outlinePen = outline is { Count: > 0 } && Brush("Shell.Accent") is { } accent ? new Pen(accent, 1) : null;
        var scale = TopLevel.GetTopLevel(textView)?.RenderScaling ?? 1;
        foreach (var visual in textView.VisualLines)
        {
            DiffPaneRows.Collect(textView, visual, current, _rows);
            foreach (var row in _rows)
            {
                var kind = row.Line.Kind;

                // Edges on whole device pixels: a line height that isn't one (a font's, a display's scaling) put each
                // fill's edge part way into a pixel, so two rows' fills each half covered the one they share and a
                // faint line of the background showed between them.
                var edge = Snap(row.Top - textView.VerticalOffset);
                var rect = new Rect(0, edge, width, Snap(row.Top + row.Height - textView.VerticalOffset) - edge);
                Fill(kind, rect, rect.Top + textView.VerticalOffset); // the hatching anchored where the fill is drawn
                if (row.IsText && kind is '-' or '+')
                {
                    foreach (var (start, length) in words(row.Index))
                    {
                        var documentLine = visual.FirstDocumentLine;
                        if (start >= documentLine.Length)
                        {
                            continue;
                        }

                        var segment = new TextSegment { StartOffset = documentLine.Offset + start, Length = Math.Min(length, documentLine.Length - start) };
                        foreach (var box in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                        {
                            var word = new Rect(Math.Floor(box.X) + 0.5, Math.Floor(box.Y) + 0.5, Math.Max(1, Math.Round(box.Width) - 1), Math.Max(1, Math.Round(box.Height) - 1));
                            drawingContext.DrawRectangle(kind == '-' ? removedWord : addedWord, kind == '-' ? removedBorder : addedBorder, word);
                        }
                    }
                }

                if (kind == 'z' && fold is not null)
                {
                    // A folded run (Summary): a thin line above and below its note.
                    drawingContext.DrawLine(fold, new Point(0, Math.Floor(rect.Top) + 0.5), new Point(width, Math.Floor(rect.Top) + 0.5));
                    drawingContext.DrawLine(fold, new Point(0, Math.Floor(rect.Bottom) - 0.5), new Point(width, Math.Floor(rect.Bottom) - 0.5));
                }

                if (outlinePen is null || !outline!.Contains(row.Line.Row) || kind is not ('-' or '+'))
                {
                    continue;
                }

                // The lines a staging button acts on: an outline round them (left and right edges, top and bottom at the run's ends).
                var top = Math.Floor(rect.Top) + 0.5;
                var bottom = top + Math.Round(row.Height) - 1;
                var above = Neighbour(row, -1) is { } before && outline.Contains(before.Row) && before.Kind is '-' or '+';
                var below = Neighbour(row, 1) is { } after && outline.Contains(after.Row) && after.Kind is '-' or '+';
                drawingContext.DrawLine(outlinePen, new Point(0.5, top), new Point(0.5, bottom + 1));
                drawingContext.DrawLine(outlinePen, new Point(width - 0.5, top), new Point(width - 0.5, bottom + 1));
                if (!above)
                {
                    drawingContext.DrawLine(outlinePen, new Point(0.5, top), new Point(width - 0.5, top));
                }

                if (!below)
                {
                    drawingContext.DrawLine(outlinePen, new Point(0.5, bottom), new Point(width - 0.5, bottom));
                }
            }
        }

        double Snap(double y) => Math.Round(y * scale) / scale;

        // The row drawn before (-1) or after (1) a row of the pane's own text; a row above a line has none of its own.
        DiffPaneLine? Neighbour(DiffDrawnRow row, int direction) => !row.IsText ? null
            : direction < 0 ? DiffPaneRows.Before(current, row.Index)
            : DiffPaneRows.After(current, row.Index);

        // A removed or added line's fill, or a filler line's diagonal stripes, anchored to the document so a run of
        // filler lines draws one pattern.
        void Fill(char kind, Rect rect, double visualTop)
        {
            if (kind is '-' or '+')
            {
                drawingContext.DrawRectangle(kind == '-' ? removedLine : addedLine, null, rect);
            }
            else if (kind == 'f' && hatch is not null)
            {
                using (drawingContext.PushClip(rect))
                {
                    var phase = visualTop % HatchSpacing;
                    for (var x = -rect.Height - phase; x < width; x += HatchSpacing)
                    {
                        drawingContext.DrawLine(hatch, new Point(x, rect.Bottom), new Point(x + rect.Height, rect.Top));
                    }
                }
            }
        }
    }

    private IBrush? Brush(string key) => owner.TryFindResource(key, owner.ActualThemeVariant, out var value) && value is IBrush brush ? brush : null;
}

/// <summary>A "+" or "−" beside added and removed lines, so a diff doesn't rely on color alone.</summary>
internal sealed class DiffSignMargin(Func<DiffPaneMap> pane) : AvaloniaEdit.Editing.AbstractMargin
{
    private readonly List<DiffDrawnRow> _rows = [];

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
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override Size MeasureOverride(Size availableSize) => new(14, 0);

    public override void Render(DrawingContext context)
    {
        var current = pane();
        if (TextView is not { VisualLinesValid: true } view)
        {
            return;
        }

        var fallback = GetValue(Avalonia.Controls.Documents.TextElement.ForegroundProperty) ?? Brushes.Gray;
        var added = this.TryFindResource("Shell.Diff.Added.Foreground", ActualThemeVariant, out var a) && a is IBrush addedBrush ? addedBrush : fallback;
        var removed = this.TryFindResource("Shell.Diff.Removed.Foreground", ActualThemeVariant, out var r) && r is IBrush removedBrush ? removedBrush : fallback;
        var typeface = new Typeface(GetValue(Avalonia.Controls.Documents.TextElement.FontFamilyProperty));
        var size = GetValue(Avalonia.Controls.Documents.TextElement.FontSizeProperty);
        foreach (var (top, sign) in Drawn(view, current, _rows))
        {
            var text = new FormattedText(sign == '+' ? "+" : "−", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, sign == '+' ? added : removed);
            context.DrawText(text, new Point(2, top - view.VerticalOffset));
        }
    }

    /// <summary>
    /// The signs drawn, top to bottom: each one's row's top in the document's coordinates and the line's kind. A
    /// CodeLens row has none, though it takes the fill of its line (tests too).
    /// </summary>
    internal static IEnumerable<(double Top, char Sign)> Drawn(TextView view, DiffPaneMap pane, List<DiffDrawnRow> rows)
    {
        foreach (var line in view.VisualLines)
        {
            DiffPaneRows.Collect(view, line, pane, rows);
            foreach (var row in rows)
            {
                if (!row.IsLens && row.Line.Kind is '+' or '-')
                {
                    yield return (row.Top, row.Line.Kind);
                }
            }
        }
    }

    /// <summary>The signs drawn (tests).</summary>
    internal IReadOnlyList<(double Top, char Sign)> DrawnSigns() => TextView is { VisualLinesValid: true } view ? [.. Drawn(view, pane(), [])] : [];
}

/// <summary>
/// A diff pane's line numbers (#86): each side counts its own file's lines (blank on filler rows, which the editor's
/// own margin would count), and the inline view has two columns, the old file's then the new file's. The caret's line
/// is bold, and an accent bar at the left marks the change at the caret, the one F8 and the staging commands act on.
/// </summary>
internal sealed class DiffLineNumberMargin(Func<DiffPaneMap> pane, Func<DiffChange?> currentChange) : AvaloniaEdit.Editing.AbstractMargin
{
    private const double BarWidth = 3;
    private readonly List<DiffDrawnRow> _rows = [];
    private double _digitWidth = 8;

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

        InvalidateMeasure();
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    /// <summary>The digits of the largest line number a column shows.</summary>
    private int Digits()
    {
        var current = pane();
        var max = 1;
        foreach (var line in current.Lines)
        {
            max = Math.Max(max, Math.Max(line.OldLine, line.NewLine));
        }

        foreach (var rows in current.Live?.Above.Values ?? [])
        {
            foreach (var row in rows)
            {
                max = Math.Max(max, Math.Max(row.OldLine, row.NewLine));
            }
        }

        return Math.Max(2, max.ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
    }

    private Typeface Typeface => new(GetValue(Avalonia.Controls.Documents.TextElement.FontFamilyProperty));

    private double FontSize => GetValue(Avalonia.Controls.Documents.TextElement.FontSizeProperty);

    protected override Size MeasureOverride(Size availableSize)
    {
        _digitWidth = new FormattedText("9", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface, FontSize, Brushes.Black).WidthIncludingTrailingWhitespace;
        var columns = Side == DiffPaneSide.Inline ? 2 : 1;
        return new Size(BarWidth + 4 + (columns * ((Digits() * _digitWidth) + 8)), 0);
    }

    /// <summary>The panes' texts changed: the width follows the largest number.</summary>
    public void Refresh()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    private DiffPaneSide Side => pane().Side;

    public override void Render(DrawingContext context)
    {
        var current = pane();
        if (TextView is not { VisualLinesValid: true } view)
        {
            return;
        }

        var foreground = this.TryFindResource("Shell.Editor.LineNumbers", ActualThemeVariant, out var f) && f is IBrush numbers ? numbers : Brushes.Gray;
        var accent = this.TryFindResource("Shell.Accent", ActualThemeVariant, out var a) && a is IBrush accentBrush ? accentBrush : Brushes.SteelBlue;
        var caretLine = CaretLine?.Invoke() ?? -1;
        var change = currentChange();
        var side = Side;
        var columnWidth = (Digits() * _digitWidth) + 8;
        foreach (var visual in view.VisualLines)
        {
            DiffPaneRows.Collect(view, visual, current, _rows);
            foreach (var row in _rows)
            {
                var top = row.Top - view.VerticalOffset;
                if (change is { } c && c.Contains(row.Line.Row) && row.Line.Kind is not 'z')
                {
                    context.DrawRectangle(accent, null, new Rect(0, top, BarWidth, row.Height));
                }

                var bold = row.IsText && row.Index + 1 == caretLine;
                var (oldNumber, newNumber) = NumbersOf(side, row);
                if (side == DiffPaneSide.Inline)
                {
                    Number(oldNumber, 0);
                    Number(newNumber, 1);
                }
                else
                {
                    Number(Math.Max(oldNumber, newNumber), 0);
                }

                void Number(int number, int column)
                {
                    if (number <= 0)
                    {
                        return;
                    }

                    var text = new FormattedText(
                        number.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        bold ? new Typeface(Typeface.FontFamily, weight: FontWeight.Bold) : Typeface, FontSize, foreground);
                    var right = BarWidth + 4 + ((column + 1) * columnWidth) - 8;
                    context.DrawText(text, new Point(right - text.WidthIncludingTrailingWhitespace, top));
                }
            }
        }
    }

    /// <summary>
    /// A row's old and new numbers, 0 for none: none on a CodeLens row, which takes the fill of the line below it but
    /// isn't that line (its number showed twice, on the row and on the line).
    /// </summary>
    private static (int Old, int New) NumbersOf(DiffPaneSide side, DiffDrawnRow row) => row.IsLens ? (0, 0) : DiffPane.Numbers(side, row.Line);

    /// <summary>The numbers drawn, top to bottom: each row's top in the document's coordinates and its old and new numbers, rows with none left out (tests).</summary>
    internal IReadOnlyList<(double Top, int Old, int New)> DrawnNumbers()
    {
        if (TextView is not { VisualLinesValid: true } view)
        {
            return [];
        }

        var side = Side;
        var drawn = new List<(double Top, int Old, int New)>();
        var rows = new List<DiffDrawnRow>();
        foreach (var visual in view.VisualLines)
        {
            DiffPaneRows.Collect(view, visual, pane(), rows);
            foreach (var row in rows)
            {
                var (oldNumber, newNumber) = NumbersOf(side, row);
                if (side != DiffPaneSide.Inline)
                {
                    (oldNumber, newNumber) = (0, Math.Max(oldNumber, newNumber));
                }

                if (oldNumber > 0 || newNumber > 0)
                {
                    drawn.Add((row.Top, oldNumber, newNumber));
                }
            }
        }

        return drawn;
    }

    /// <summary>The caret's 1-based line, bold.</summary>
    public Func<int>? CaretLine { get; set; }
}

/// <summary>
/// The staging column (D45 questions 4 and 5): between the line numbers and the signs, so it never covers code, each
/// change gets its buttons at its first row in view, Stage and Discard (working tree) or Unstage (staged). The buttons
/// aren't tab stops: the keyboard reaches the same commands through the code's context menu. Hovering one outlines the
/// lines it acts on, and its tooltip names them.
/// </summary>
internal sealed class DiffStagingMargin : Canvas, ITextViewConnect
{
    private const double ButtonSize = 18;
    private readonly Func<DiffPaneMap> _pane;
    private readonly Func<IReadOnlyList<DiffChange>> _changes;
    private readonly IReadOnlyList<(DiffAction Action, string Icon)> _actions;
    private readonly Func<DiffChange, DiffAction, string> _tooltip;
    private readonly Action<DiffChange, DiffAction> _click;
    private readonly Action<DiffChange?, DiffAction> _hover;
    private readonly List<(DiffChange Change, DiffAction Action, Button Button)> _buttons = [];
    private readonly List<DiffDrawnRow> _rows = [];
    private TextView? _textView;
    private double _height;

    public DiffStagingMargin(Func<DiffPaneMap> pane, Func<IReadOnlyList<DiffChange>> changes, IReadOnlyList<(DiffAction Action, string Icon)> actions,
        Func<DiffChange, DiffAction, string> tooltip, Action<DiffChange, DiffAction> click, Action<DiffChange?, DiffAction> hover)
    {
        _pane = pane;
        _changes = changes;
        _actions = actions;
        _tooltip = tooltip;
        _click = click;
        _hover = hover;
        Width = (actions.Count * (ButtonSize + 2)) + 4;
        ClipToBounds = true;
    }

    /// <summary>The buttons shown now (tests): each change's, at its first row in view.</summary>
    public IReadOnlyList<(DiffChange Change, DiffAction Action, Button Button)> Buttons => [.. _buttons.Where(b => b.Button.IsVisible)];

    /// <summary>The changes moved: a pair of buttons for each.</summary>
    public void Rebuild()
    {
        Children.Clear();
        _buttons.Clear();
        foreach (var change in _changes())
        {
            foreach (var (action, icon) in _actions)
            {
                var button = new Button { Width = ButtonSize, Height = ButtonSize, MinWidth = 0, MinHeight = 0, Padding = default, Focusable = false, IsTabStop = false };
                button.Classes.AddRange(["toolbar", "icon"]);
                ButtonIcon.SetKind(button, icon);
                var (c, a) = (change, action);
                button.Click += (_, _) => _click(c, a);
                button.PointerEntered += (_, _) =>
                {
                    var tip = _tooltip(c, a);
                    ToolTip.SetTip(button, tip);
                    Avalonia.Automation.AutomationProperties.SetName(button, tip);
                    _hover(c, a);
                };
                button.PointerExited += (_, _) => _hover(null, a);
                Avalonia.Automation.AutomationProperties.SetName(button, _tooltip(c, a));
                _buttons.Add((change, action, button));
                Children.Add(button);
            }
        }

        Reposition();
    }

    /// <summary>While git runs, the buttons wait.</summary>
    public void SetBusy(bool busy)
    {
        foreach (var (_, _, button) in _buttons)
        {
            button.IsEnabled = !busy;
        }
    }

    void ITextViewConnect.AddToTextView(TextView textView)
    {
        _textView = textView;
        textView.VisualLinesChanged += OnVisualLinesChanged;
        textView.ScrollOffsetChanged += OnVisualLinesChanged;
    }

    void ITextViewConnect.RemoveFromTextView(TextView textView)
    {
        textView.VisualLinesChanged -= OnVisualLinesChanged;
        textView.ScrollOffsetChanged -= OnVisualLinesChanged;
        _textView = null;
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => Reposition();

    protected override Size ArrangeOverride(Size finalSize)
    {
        _height = finalSize.Height;
        Reposition();
        return base.ArrangeOverride(finalSize);
    }

    /// <summary>Each change's buttons at its first row in view (a change that starts above the view: its first visible row).</summary>
    private void Reposition()
    {
        if (_textView is not { Document: not null } view)
        {
            return;
        }

        var lineHeight = view.DefaultLineHeight;
        var height = Math.Max(_height, Bounds.Height);
        var tops = new Dictionary<int, double>();
        if (view.VisualLinesValid)
        {
            var pane = _pane();
            foreach (var visual in view.VisualLines)
            {
                DiffPaneRows.Collect(view, visual, pane, _rows);
                foreach (var row in _rows)
                {
                    if (row.Line.Kind is not 'z')
                    {
                        tops.TryAdd(row.Line.Row, row.Top);
                    }
                }
            }
        }

        foreach (var (change, action, button) in _buttons)
        {
            var top = double.NaN;
            for (var row = change.FirstRow; row <= change.LastRow; row++)
            {
                if (tops.TryGetValue(row, out var found))
                {
                    top = found - view.ScrollOffset.Y;
                    break;
                }
            }

            if (double.IsNaN(top))
            {
                button.IsVisible = false;
                continue;
            }

            button.IsVisible = top + lineHeight > 0 && top < height;
            var index = 0;
            for (var k = 0; k < _actions.Count; k++)
            {
                if (_actions[k].Action == action)
                {
                    index = k;
                }
            }

            SetLeft(button, 2 + (index * (ButtonSize + 2)));
            SetTop(button, top + Math.Max(0, (lineHeight - ButtonSize) / 2));
        }
    }
}

/// <summary>A folded run's line (Summary) in muted text, so it reads as a note, not code.</summary>
internal sealed class FoldLineColorizer(Control owner, Func<DiffPaneMap> pane) : DocumentColorizingTransformer
{
    protected override void ColorizeLine(DocumentLine line)
    {
        var current = pane();
        var lines = current.Lines;
        if (!current.IsLive && (uint)(line.LineNumber - 1) < (uint)lines.Count && lines[line.LineNumber - 1].Kind == 'z' && line.Length > 0
            && owner.TryFindResource("Shell.MutedForeground", owner.ActualThemeVariant, out var value) && value is IBrush brush)
        {
            ChangeLinePart(line.Offset, line.EndOffset, element =>
            {
                element.TextRunProperties.SetForegroundBrush(brush);
                element.TextRunProperties.SetTypeface(new Typeface(element.TextRunProperties.Typeface.FontFamily, FontStyle.Italic));
            });
        }
    }
}

/// <summary>
/// A CodeLens row of a diff pane: the indentation that lines it up with its line's code, its titles (empty while its
/// lenses wait for their counts, or on the other side's blank row), and what a click on it runs. An AI review's
/// comment on the line (M94) is one too, above its CodeLens, in the color of its severity.
/// </summary>
internal sealed record DiffLensRow(string Indent, string Text, Action? Click, string Brush = "Shell.Editor.CodeLens.Foreground")
{
    /// <summary>The other side's row opposite a lens: as tall, empty, not a link.</summary>
    public static DiffLensRow Blank { get; } = new(string.Empty, string.Empty, null);
}

/// <summary>
/// The rows a diff pane draws besides its text. A line's CodeLens row (the maintainer's report: CodeLens didn't show
/// in a diff) goes after the end of the line before, as the editor shows it (<see cref="Editor.EditorInsights"/>): a
/// line break, its indentation, the titles smaller and muted in the UI's font, so the line itself keeps its height;
/// the first line's titles go at its end. Side by side, the other side gets a blank row at the same place, as tall, so
/// the sides stay row by row aligned. A live pane (the side the editor owns, whose text is the file's own buffer) also
/// draws the rows the other side needs there: the alignment gaps the composed pane has as filler lines, and the inline
/// view's removed lines. <paramref name="rowsAbove"/> gives the comments and the CodeLens row above a 0-based pane line;
/// <paramref name="above"/> the rows above a 1-based line (none on a composed pane), and <paramref name="colors"/> the
/// colors of a removed line's code.
/// </summary>
internal sealed class DiffLensGenerator(TextView view, Func<int, IReadOnlyList<DiffLensRow>> rowsAbove, Func<int, IReadOnlyList<DiffAbove>>? above = null, Func<DiffAbove, IReadOnlyList<(int Start, int Length, IBrush Brush)>>? colors = null) : VisualLineElementGenerator
{
    public override int GetFirstInterestedOffset(int startOffset)
    {
        // The rows above the first line open it: there is no line before them to end.
        var first = CurrentContext.VisualLine.FirstDocumentLine;
        if (first.LineNumber == 1 && startOffset <= first.Offset && Above(1).Count > 0)
        {
            return first.Offset;
        }

        var line = CurrentContext.VisualLine.LastDocumentLine;
        return startOffset <= line.EndOffset && (AtEnd(line).Count > 0 || Below(line).Count > 0 || Above(line.LineNumber + 1).Count > 0) ? line.EndOffset : -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        var line = CurrentContext.Document.GetLineByOffset(offset);
        var opening = line.LineNumber == 1 && offset == line.Offset ? Above(1) : [];
        var ends = offset == line.EndOffset;
        var atEnd = ends ? AtEnd(line) : [];
        var next = ends ? Above(line.LineNumber + 1) : [];
        var below = ends ? Below(line) : [];
        return opening.Count == 0 && next.Count == 0 && atEnd.Count == 0 && below.Count == 0
            ? null
            : new DiffLensRowElement(view, opening, atEnd, next, below, Brush, colors);
    }

    /// <summary>The first line's own rows (it has no line before it to show them after).</summary>
    private IReadOnlyList<DiffLensRow> AtEnd(DocumentLine line) => line.LineNumber == 1 ? [.. rowsAbove(0).Where(r => r.Text.Length > 0)] : [];

    /// <summary>The next line's rows, after this one's end.</summary>
    private IReadOnlyList<DiffLensRow> Below(DocumentLine line) => line.NextLine is not null ? rowsAbove(line.LineNumber) : [];

    /// <summary>The rows the other side needs above the 1-based line (a live pane); none on a composed pane.</summary>
    private IReadOnlyList<DiffAbove> Above(int line) => above?.Invoke(line) ?? [];

    private IBrush Brush(string key) => view.TryFindResource(key, view.ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;
}

/// <summary>
/// The rows a diff pane's line carries besides its text: the rows the other side needs (a live pane's alignment gaps,
/// and the inline view's removed lines) above the line that follows, the first line's own CodeLens titles at its end,
/// and the next line's CodeLens row. None of it is part of the text and no caret stops in it. A row is a zero-width
/// space in the code's font, so it is exactly as tall as a line of code; the CodeLens titles are smaller, in the UI's
/// font.
/// </summary>
internal sealed class DiffLensRowElement : VisualLineElement, Editor.IRowsUnderLine
{
    private const string ZeroWidthSpace = "​";
    private readonly TextView _view;
    private readonly IReadOnlyList<DiffLensRow> _atEnd;
    private readonly IReadOnlyList<DiffLensRow> _below;
    private readonly int _opening;
    private readonly List<(string Text, IBrush? Brush, bool Small, bool Ui, bool Break)> _runs;
    private readonly int _lead;
    private readonly int _break;

    public DiffLensRowElement(
        TextView view,
        IReadOnlyList<DiffAbove> opening,
        IReadOnlyList<DiffLensRow> atEnd,
        IReadOnlyList<DiffAbove> above,
        IReadOnlyList<DiffLensRow> below,
        Func<string, IBrush> brush,
        Func<DiffAbove, IReadOnlyList<(int Start, int Length, IBrush Brush)>>? colors)
        : this(view, atEnd, below, opening.Count, Runs(opening, atEnd, above, below, brush, colors))
    {
        // The opening rows' columns: each row's text (a gap's zero-width space) and its break.
        _lead = opening.Sum(row => Math.Max(1, row.Text.Length) + 1);
    }

    private DiffLensRowElement(TextView view, IReadOnlyList<DiffLensRow> atEnd, IReadOnlyList<DiffLensRow> below, int opening, List<(string Text, IBrush? Brush, bool Small, bool Ui, bool Break)> runs)
        : base(Math.Max(1, runs.Sum(r => r.Break ? 1 : r.Text.Length)), 0)
    {
        _view = view;
        _atEnd = atEnd;
        _below = below;
        _opening = opening;
        _runs = runs;

        // The line's text sits after the opening rows' breaks; a break after it starts the rows under the line.
        var column = 0;
        var breaks = 0;
        _break = -1;
        foreach (var run in runs)
        {
            if (run.Break && breaks++ >= opening)
            {
                _break = column;
                break;
            }

            column += run.Break ? 1 : run.Text.Length;
        }
    }

    /// <summary>The visual column of the line break after the line's text (and the first line's titles), or -1.</summary>
    public int BreakColumn => _break < 0 ? -1 : VisualColumn + _break;

    /// <summary>The runs the element draws, in order: a break starts the next row.</summary>
    private static List<(string Text, IBrush? Brush, bool Small, bool Ui, bool Break)> Runs(
        IReadOnlyList<DiffAbove> opening,
        IReadOnlyList<DiffLensRow> atEnd,
        IReadOnlyList<DiffAbove> above,
        IReadOnlyList<DiffLensRow> below,
        Func<string, IBrush> brush,
        Func<DiffAbove, IReadOnlyList<(int Start, int Length, IBrush Brush)>>? colors)
    {
        var runs = new List<(string Text, IBrush? Brush, bool Small, bool Ui, bool Break)>();
        foreach (var row in opening)
        {
            Row(row);
            Break();
        }

        foreach (var row in atEnd)
        {
            Add("    " + row.Text, brush(row.Brush), small: true, ui: false);
        }

        foreach (var row in above)
        {
            Break();
            Row(row);
        }

        foreach (var row in below)
        {
            Break();
            Add(ZeroWidthSpace + row.Indent, brush(row.Brush), small: false, ui: false);
            Add(row.Text.Length > 0 ? row.Text : " ", brush(row.Brush), small: true, ui: true);
        }

        return runs;

        void Row(DiffAbove row)
        {
            // A gap is empty; the inline view's removed line shows its text, colored as the code it is.
            if (row.Text.Length == 0)
            {
                Add(ZeroWidthSpace, null, small: false, ui: false);
                return;
            }

            var at = 0;
            foreach (var (start, length, color) in colors?.Invoke(row) ?? [])
            {
                if (start < at || start >= row.Text.Length)
                {
                    continue;
                }

                var end = Math.Min(row.Text.Length, start + length);
                Add(row.Text[at..start], null, small: false, ui: false);
                Add(row.Text[start..end], color, small: false, ui: false);
                at = end;
            }

            Add(row.Text[at..], null, small: false, ui: false);
        }

        void Add(string text, IBrush? foreground, bool small, bool ui)
        {
            if (text.Length > 0)
            {
                runs.Add((text, foreground, small, ui, false));
            }
        }

        void Break() => runs.Add((string.Empty, null, false, false, true));
    }

    public override Avalonia.Media.TextFormatting.TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
    {
        var at = startVisualColumn - VisualColumn;
        foreach (var run in _runs)
        {
            var length = run.Break ? 1 : run.Text.Length;
            if (at < length)
            {
                return run.Break ? new Avalonia.Media.TextFormatting.TextEndOfLine(1) : Run(run.Text[at..], run.Brush, run.Small, run.Ui);
            }

            at -= length;
        }

        return Run(" ", null, small: false, ui: false);
    }

    private Avalonia.Media.TextFormatting.TextCharacters Run(string text, IBrush? foreground, bool small, bool ui)
    {
        var properties = new VisualLineElementTextRunProperties(TextRunProperties);
        if (foreground is not null)
        {
            properties.SetForegroundBrush(foreground);
        }

        if (ui)
        {
            properties.SetTypeface(new Typeface(FontFamily.Default));
        }

        if (small)
        {
            properties.SetFontRenderingEmSize(TextRunProperties.FontRenderingEmSize * 0.9);
        }

        return new Avalonia.Media.TextFormatting.TextCharacters(text, properties);
    }

    /// <summary>
    /// The element's one caret stop is the line's own: after the rows that open the first line, else the element's start
    /// (the line's end). Without it, the line's end was the end of the visual line, after the rows under it: End went to
    /// the end of the next line's CodeLens row (issue 693).
    /// </summary>
    public override bool HandlesLineBorders => true;

    // The line's start or end offset's column is that stop too, so the caret is drawn there, not after the rows (issue 694).
    public override int GetVisualColumn(int relativeTextOffset) => VisualColumn + _lead;

    public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode)
    {
        var stop = VisualColumn + _lead;
        return direction == LogicalDirection.Forward ? (visualColumn < stop ? stop : -1) : (visualColumn > stop ? stop : -1);
    }

    public override bool IsWhitespace(int visualColumn) => false;

    /// <summary>The click of the pointer's row: the first line's own (its first), or a comment or CodeLens row below the line.</summary>
    private Action? ClickAt(Avalonia.Input.PointerEventArgs e)
    {
        var y = e.GetPosition(_view).Y + _view.ScrollOffset.Y;
        if (_view.GetVisualLineFromVisualTop(y) is not { } visualLine)
        {
            return null;
        }

        var row = visualLine.TextLines.IndexOf(visualLine.GetTextLineByVisualYPosition(y));
        var below = row - (visualLine.TextLines.Count - _below.Count);
        return below >= 0 && _below.Count > 0 ? _below[below].Click
            : row == _opening ? _atEnd.Select(r => r.Click).FirstOrDefault(c => c is not null)
            : null;
    }

    protected override void OnQueryCursor(Avalonia.Input.PointerEventArgs e)
    {
        if (ClickAt(e) is not null && e.Source is Avalonia.Input.InputElement element)
        {
            element.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
            e.Handled = true;
        }
    }

    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(null).Properties.IsLeftButtonPressed && ClickAt(e) is { } click)
        {
            click();
            e.Handled = true;
        }
    }
}
