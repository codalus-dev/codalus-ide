using Avalonia;
using Avalonia.Controls;

namespace Codalus.Shell.Controls;

/// <summary>
/// A row of columns whose widths are shared by every row and the header (the References window, 0.6; every table since
/// 1.4 through <see cref="TableHeader"/>): set <see cref="WidthsProperty"/> once on the list and each row's panel inherits
/// it. The fill column, the one whose width is <see cref="double.NaN"/> (else the first), takes the width the others
/// leave (down to <see cref="MinFirstWidth"/>); the others are the widths given, in pixels, so dragging a header's
/// splitter resizes a column in every row at once (<see cref="Resize"/>). A child sits in <see cref="ColumnProperty"/> and spans
/// <see cref="ColumnSpanProperty"/> columns.
/// </summary>
public sealed class ColumnsPanel : Panel
{
    /// <summary>The narrowest the fill column gets.</summary>
    public const double MinFirstWidth = 120;

    public static readonly AttachedProperty<IReadOnlyList<double>?> WidthsProperty =
        AvaloniaProperty.RegisterAttached<ColumnsPanel, Control, IReadOnlyList<double>?>("Widths", inherits: true);

    /// <summary>The columns that keep their width when a row is too narrow for them all (an icon's, a check box's).</summary>
    public static readonly AttachedProperty<IReadOnlyList<bool>?> FixedProperty =
        AvaloniaProperty.RegisterAttached<ColumnsPanel, Control, IReadOnlyList<bool>?>("Fixed", inherits: true);

    public static readonly AttachedProperty<int> ColumnProperty =
        AvaloniaProperty.RegisterAttached<ColumnsPanel, Control, int>("Column");

    public static readonly AttachedProperty<int> ColumnSpanProperty =
        AvaloniaProperty.RegisterAttached<ColumnsPanel, Control, int>("ColumnSpan", 1);

    static ColumnsPanel()
    {
        AffectsMeasure<ColumnsPanel>(WidthsProperty, FixedProperty);
        AffectsParentMeasure<ColumnsPanel>(ColumnProperty, ColumnSpanProperty);
    }

    public static IReadOnlyList<double>? GetWidths(Control control) => control.GetValue(WidthsProperty);

    public static void SetWidths(Control control, IReadOnlyList<double>? value) => control.SetValue(WidthsProperty, value);

    public static IReadOnlyList<bool>? GetFixed(Control control) => control.GetValue(FixedProperty);

    public static void SetFixed(Control control, IReadOnlyList<bool>? value) => control.SetValue(FixedProperty, value);

    public static int GetColumn(Control control) => control.GetValue(ColumnProperty);

    public static void SetColumn(Control control, int value) => control.SetValue(ColumnProperty, value);

    public static int GetColumnSpan(Control control) => control.GetValue(ColumnSpanProperty);

    public static void SetColumnSpan(Control control, int value) => control.SetValue(ColumnSpanProperty, value);

    /// <summary>The column that takes the width the others leave: the first whose width is NaN, else the first.</summary>
    public static int FillColumn(IReadOnlyList<double> widths)
    {
        for (var i = 0; i < widths.Count; i++)
        {
            if (double.IsNaN(widths[i]))
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>
    /// The widths after the splitter at <paramref name="column"/>'s right edge moves <paramref name="delta"/> pixels,
    /// the edge following the pointer and the columns after it moving with it. Left of the fill column, the column
    /// widens or narrows and the fill column takes the difference. Right of it, the fill column can't (widening a column
    /// there narrowed the fill column, so the columns before it slid left under a splitter that stayed put, and the
    /// splitter, measuring from itself, ran away from the pointer): the row's end gives the width, the last column that
    /// isn't <paramref name="fixedColumns"/> narrowing first, then the one before it, and takes back what a narrowed
    /// column gives. The fill column's own splitter moves the next column's left edge, narrowing or widening it. None
    /// goes under <paramref name="minWidth"/>, where the edge stops; a splitter with nothing to resize
    /// (<see cref="CanResize"/>) leaves the widths as they are.
    /// </summary>
    public static double[] Resize(IReadOnlyList<double> widths, int column, double delta, Func<int, double> minWidth, IReadOnlyList<bool>? fixedColumns = null)
    {
        var result = widths.ToArray();
        if (!CanResize(widths, column, fixedColumns))
        {
            return result;
        }

        var fill = FillColumn(widths);
        if (column < fill)
        {
            result[column] = Math.Max(minWidth(column), result[column] + delta);
            return result;
        }

        var after = Enumerable.Range(column + 1, result.Length - column - 1).Where(i => !double.IsNaN(result[i]) && !IsFixedColumn(fixedColumns, i)).ToList();
        if (column == fill)
        {
            // The next column's left edge: it narrows as the fill column widens, down to its minimum, and widens back.
            result[after[0]] = Math.Max(minWidth(after[0]), result[after[0]] - delta);
        }
        else if (delta > 0)
        {
            // Wider: the columns after it keep their widths as far as the row's end lets them, the last giving first.
            var given = 0.0;
            for (var i = after.Count - 1; i >= 0 && given < delta; i--)
            {
                var take = Math.Min(delta - given, Math.Max(0, result[after[i]] - minWidth(after[i])));
                result[after[i]] -= take;
                given += take;
            }

            result[column] += given;
        }
        else
        {
            // Narrower, down to its minimum: the last column takes what it gives.
            var width = Math.Max(minWidth(column), result[column] + delta);
            result[after[^1]] += result[column] - width;
            result[column] = width;
        }

        return result;
    }

    /// <summary>
    /// Whether <paramref name="column"/>'s splitter resizes anything (<see cref="Resize"/>): a column left of the fill
    /// column always does; the fill column and those after it need a column after them that isn't fixed to give or
    /// take the width (the last one's right edge is the row's).
    /// </summary>
    public static bool CanResize(IReadOnlyList<double> widths, int column, IReadOnlyList<bool>? fixedColumns = null)
    {
        if (column < 0 || column >= widths.Count || IsFixedColumn(fixedColumns, column))
        {
            return false;
        }

        var fill = FillColumn(widths);
        if (column < fill)
        {
            return true;
        }

        if (column != fill && double.IsNaN(widths[column]))
        {
            return false;
        }

        for (var i = column + 1; i < widths.Count; i++)
        {
            if (!double.IsNaN(widths[i]) && !IsFixedColumn(fixedColumns, i))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsFixedColumn(IReadOnlyList<bool>? fixedColumns, int i) => fixedColumns is not null && i < fixedColumns.Count && fixedColumns[i];

    /// <summary>
    /// The columns' left edges and widths for a row <paramref name="width"/> wide; the <paramref name="fixedColumns"/>
    /// keep their widths when the others shrink.
    /// </summary>
    public static (double Left, double Width)[] Layout(IReadOnlyList<double> widths, double width, IReadOnlyList<bool>? fixedColumns = null)
    {
        var columns = new (double Left, double Width)[widths.Count];
        var fill = FillColumn(widths);
        bool IsFixed(int i) => fixedColumns is not null && i < fixedColumns.Count && fixedColumns[i];
        var others = 0.0;
        var fixedWidth = 0.0;
        for (var i = 0; i < widths.Count; i++)
        {
            if (i != fill && !double.IsNaN(widths[i]))
            {
                if (IsFixed(i))
                {
                    fixedWidth += widths[i];
                }
                else
                {
                    others += widths[i];
                }
            }
        }

        var own = widths.Count > 0 && !double.IsNaN(widths[fill]) ? widths[fill] : 0;
        var first = double.IsInfinity(width) ? Math.Max(MinFirstWidth, own) : Math.Max(MinFirstWidth, width - others - fixedWidth);

        // Too narrow for every column: the fill column keeps its minimum (or 40% of a row narrower still), the fixed ones
        // their widths, and the others share the rest in proportion, as the classic IDE squeezes its columns, so none
        // runs past the row's edge.
        var scale = 1.0;
        if (!double.IsInfinity(width) && first + others + fixedWidth > width)
        {
            first = Math.Min(MinFirstWidth, width * 0.4);
            scale = others > 0 ? Math.Max(0, width - first - fixedWidth) / others : 0;
        }

        var left = 0.0;
        for (var i = 0; i < widths.Count; i++)
        {
            columns[i] = (left, i == fill ? first : double.IsNaN(widths[i]) ? 0 : IsFixed(i) ? widths[i] : widths[i] * scale);
            left += columns[i].Width;
        }

        return columns;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var columns = Layout(GetWidths(this) ?? [availableSize.Width], availableSize.Width, GetFixed(this));
        var height = 0.0;
        foreach (var child in Children)
        {
            var (_, width) = Cell(columns, child);
            child.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        var total = columns.Length == 0 ? 0 : columns[^1].Left + columns[^1].Width;
        return new Size(double.IsInfinity(availableSize.Width) ? total : Math.Min(total, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var columns = Layout(GetWidths(this) ?? [finalSize.Width], finalSize.Width, GetFixed(this));
        foreach (var child in Children)
        {
            var (left, width) = Cell(columns, child);
            child.Arrange(new Rect(left, 0, width, finalSize.Height));
        }

        return finalSize;
    }

    private static (double Left, double Width) Cell((double Left, double Width)[] columns, Control child)
    {
        if (columns.Length == 0)
        {
            return (0, 0);
        }

        var column = Math.Clamp(GetColumn(child), 0, columns.Length - 1);
        var last = Math.Clamp(column + Math.Max(1, GetColumnSpan(child)) - 1, column, columns.Length - 1);
        return (columns[column].Left, columns[last].Left + columns[last].Width - columns[column].Left);
    }
}
