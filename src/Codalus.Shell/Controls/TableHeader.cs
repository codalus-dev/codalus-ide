using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Metadata;
using Avalonia.VisualTree;

namespace Codalus.Shell.Controls;

/// <summary>
/// One column of a <see cref="TableHeader"/>: its title, its width in pixels (<see cref="double.NaN"/>, the default for
/// none given: the fill column, which takes what the others leave), and the key the window sorts by when its title is
/// clicked (none: it doesn't sort).
/// </summary>
public sealed class TableColumn
{
    /// <summary>The title (also the column's accessible name and tooltip); an icon column can leave it empty and give <see cref="ToolTip"/>.</summary>
    public string Header { get; set; } = string.Empty;

    /// <summary>The title's tooltip and accessible name when they differ from <see cref="Header"/> (an icon column's).</summary>
    public string? ToolTip { get; set; }

    /// <summary>The width in pixels; NaN for the fill column.</summary>
    public double Width { get; set; } = double.NaN;

    /// <summary>The narrowest a splitter leaves the column.</summary>
    public double MinWidth { get; set; } = 24;

    /// <summary>The sort key: clicking the title sorts by it, again reverses. Null: the column doesn't sort.</summary>
    public string? SortKey { get; set; }

    /// <summary>The column keeps its width: no splitter (an icon column).</summary>
    public bool IsFixed { get; set; }

    /// <summary>Right-aligned title (a number column's).</summary>
    public bool AlignRight { get; set; }
}

/// <summary>
/// A table's column header (1.4): the titles of the <see cref="Columns"/> with a splitter at each one's right edge, and,
/// for a column with a <see cref="TableColumn.SortKey"/>, a click that sorts by it (again: the other way), a ▲ or ▼
/// after the title of the column sorted by. The widths go to <see cref="Target"/> (the list), whose rows lay out their
/// cells with a <see cref="ColumnsPanel"/> that inherits them, so a splitter resizes a column in every row at once; the
/// header lines up with the first row, whatever inset the list and the theme give it. The window binds
/// <see cref="SortKey"/> and <see cref="SortDescending"/> to its view model, which orders its rows by them. Widths and
/// the sort are kept by <see cref="Id"/> in <see cref="TableStates"/> (the shell's state file), for every window of
/// that kind.
/// </summary>
public sealed class TableHeader : Border
{
    public static readonly StyledProperty<string?> SortKeyProperty =
        AvaloniaProperty.Register<TableHeader, string?>(nameof(SortKey), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<bool> SortDescendingProperty =
        AvaloniaProperty.Register<TableHeader, bool>(nameof(SortDescending), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<Control?> TargetProperty =
        AvaloniaProperty.Register<TableHeader, Control?>(nameof(Target));

    public static readonly StyledProperty<System.Collections.IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<TableHeader, System.Collections.IEnumerable?>(nameof(ItemsSource));

    public static readonly DirectProperty<TableHeader, double> TableWidthProperty =
        AvaloniaProperty.RegisterDirect<TableHeader, double>(nameof(TableWidth), h => h.TableWidth);

    /// <summary>The narrowest the fill column gets before the table, in a scroll viewer, scrolls sideways.</summary>
    public const double MinFillWidth = 200;

    /// <summary>
    /// A sorting title's look: flat on the header, whatever the theme's buttons look like (their raised face and
    /// borders took the theme's style over the header's); <c>Cell</c> takes the pointer-over and pressed tints.
    /// </summary>
    private static readonly Avalonia.Controls.Templates.FuncControlTemplate<Button> s_columnTemplate = new((button, _) => new Avalonia.Controls.Presenters.ContentPresenter
    {
        Name = "Cell",
        [!Avalonia.Controls.Presenters.ContentPresenter.ContentProperty] = button[!ContentControl.ContentProperty],
        [!Avalonia.Controls.Presenters.ContentPresenter.PaddingProperty] = button[!PaddingProperty],
        [!Avalonia.Controls.Presenters.ContentPresenter.HorizontalContentAlignmentProperty] = button[!ContentControl.HorizontalContentAlignmentProperty],
        [!Avalonia.Controls.Presenters.ContentPresenter.VerticalContentAlignmentProperty] = button[!ContentControl.VerticalContentAlignmentProperty],
    });

    private readonly ColumnsPanel _panel = new();
    private readonly List<TextBlock> _glyphs = [];
    private IReadOnlyList<double> _widths = [];
    private double _tableWidth;
    private bool _built;
    private Control? _alignedTo;

    public TableHeader()
    {
        Classes.Add("gridHeader");
        Classes.Add("tableHeader");
        Child = _panel;
        _panel.AddHandler(Thumb.DragDeltaEvent, (_, e) =>
        {
            if (e.Source is Thumb { Tag: int column })
            {
                Resize(column, e.Vector.X);
                e.Handled = true;
            }
        });
        _panel.AddHandler(Thumb.DragCompletedEvent, (_, _) => Save());
    }

    /// <summary>Styled as a Border: <c>Border.gridHeader</c> and <c>Border.tableHeader</c> match only that type, not a subclass.</summary>
    protected override Type StyleKeyOverride => typeof(Border);

    /// <summary>The key widths and the sort are kept by, the window's kind (<c>errorList</c>, <c>modules</c>…).</summary>
    public string Id { get; set; } = string.Empty;

    [Content]
    public AvaloniaList<TableColumn> Columns { get; } = [];

    /// <summary>The list whose rows' <see cref="ColumnsPanel"/>s take the widths.</summary>
    public Control? Target
    {
        get => GetValue(TargetProperty);
        set => SetValue(TargetProperty, value);
    }

    /// <summary>
    /// The rows, when the header sorts them itself: <see cref="Target"/> (an <see cref="ItemsControl"/>) shows them,
    /// sorted by <see cref="SortKey"/> through each row's <see cref="ISortableRow"/>. Unset: the window sorts its rows
    /// from <see cref="SortKey"/> (the Error List, whose rows are grouped off the UI thread).
    /// </summary>
    public System.Collections.IEnumerable? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    /// <summary>The column the rows are sorted by (its <see cref="TableColumn.SortKey"/>); null: the window's own order.</summary>
    public string? SortKey
    {
        get => GetValue(SortKeyProperty);
        set => SetValue(SortKeyProperty, value);
    }

    public bool SortDescending
    {
        get => GetValue(SortDescendingProperty);
        set => SetValue(SortDescendingProperty, value);
    }

    /// <summary>The columns' widths (the fill column's NaN), as the rows get them.</summary>
    public IReadOnlyList<double> Widths => _widths;

    /// <summary>The fixed columns' widths and the fill column's minimum: the table's width before it scrolls sideways.</summary>
    public double TableWidth
    {
        get => _tableWidth;
        private set => SetAndRaise(TableWidthProperty, ref _tableWidth, value);
    }

    /// <summary>The widths of a table with <paramref name="columns"/>, as their defaults give them.</summary>
    public static double[] DefaultWidths(IReadOnlyList<TableColumn> columns) => [.. columns.Select(c => c.Width)];

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_built)
        {
            _built = true;
            Build();
            Restore(TableStates.Get(Id));
        }

        Follow(Target);
        s_widthsChanged += OnWidthsShared;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        s_widthsChanged -= OnWidthsShared;
        Follow(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TargetProperty)
        {
            if (change.OldValue is Control old)
            {
                old.ClearValue(ColumnsPanel.WidthsProperty);
                old.ClearValue(ColumnsPanel.FixedProperty);
            }

            if (_built)
            {
                Follow(Target);
                Apply(_widths, share: false);
            }

            ShowItems();
        }
        else if (change.Property == SortKeyProperty || change.Property == SortDescendingProperty)
        {
            UpdateGlyphs();
            ShowItems();
        }
        else if (change.Property == ItemsSourceProperty)
        {
            ShowItems();
        }
    }

    /// <summary>
    /// Sorts by <paramref name="key"/>: ascending, or the other way when it already sorts by it. Saved with the widths.
    /// </summary>
    public void SortBy(string key)
    {
        SortDescending = SortKey == key && !SortDescending;
        SortKey = key;
        Save();
    }

    /// <summary>
    /// Moves the splitter at the right edge of <paramref name="column"/> by <paramref name="delta"/> pixels, the edge
    /// following the pointer and the columns after it moving with it (<see cref="ColumnsPanel.Resize"/>): left of the
    /// fill column, the fill column takes the difference; right of it, the row's end (the last column first); the fill
    /// column's own moves the next column's left edge.
    /// </summary>
    public void Resize(int column, double delta) =>
        Apply(ColumnsPanel.Resize(_widths, column, delta, i => Columns[i].MinWidth, FixedColumns()));

    /// <summary>Back to the columns' own widths and no sort (the window's own order).</summary>
    public void Reset()
    {
        Apply(DefaultWidths(Columns));
        SortKey = null;
        SortDescending = false;
        Save();
    }

    private void Build()
    {
        _panel.Children.Clear();
        _glyphs.Clear();
        for (var i = 0; i < Columns.Count; i++)
        {
            var column = Columns[i];
            var title = new TextBlock
            {
                Text = column.Header,
                HorizontalAlignment = column.AlignRight ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            };
            var glyph = new TextBlock { Classes = { "sortGlyph" }, Tag = column.SortKey };
            DockPanel.SetDock(glyph, column.AlignRight ? Avalonia.Controls.Dock.Left : Avalonia.Controls.Dock.Right);
            _glyphs.Add(glyph);
            var content = new DockPanel { Children = { glyph, title } };
            if (column.AlignRight)
            {
                title.TextAlignment = Avalonia.Media.TextAlignment.Right;
            }

            Control cell;
            var name = column.ToolTip ?? column.Header;
            if (column.SortKey is { } key)
            {
                var button = new Button
                {
                    Classes = { "tableColumn" },
                    Content = content,
                    Template = s_columnTemplate,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    MinHeight = 0,
                    MinWidth = 0,
                    Padding = new Thickness(4, 0), // as a row's cell insets its text (TextBlock.tableCell)
                };
                button.Click += (_, e) =>
                {
                    SortBy(key);
                    e.Handled = true;
                };
                AutomationProperties.SetName(button, name);
                cell = button;
            }
            else
            {
                cell = new Border { Classes = { "tableColumn" }, Child = content };
                AutomationProperties.SetName(cell, name);
            }

            if (name.Length > 0)
            {
                ToolTip.SetTip(cell, name);
            }

            var host = new Panel { Children = { cell } };
            if (ColumnsPanel.CanResize(DefaultWidths(Columns), i, FixedColumns()))
            {
                host.Children.Add(new Thumb { Classes = { "columnSplitter" }, Tag = i });
            }

            ColumnsPanel.SetColumn(host, i);
            _panel.Children.Add(host);
        }

        Apply(DefaultWidths(Columns), share: false);
        UpdateGlyphs();
    }

    private bool[] FixedColumns() => [.. Columns.Select(c => c.IsFixed)];

    /// <summary>Gives <see cref="Target"/> the rows, sorted when a column is sorted by.</summary>
    private void ShowItems()
    {
        if (ItemsSource is not { } source || Target is not ItemsControl list)
        {
            return;
        }

        var selected = (list as Avalonia.Controls.Primitives.SelectingItemsControl)?.SelectedItem;
        (list.ItemsSource as SortedItems)?.Dispose();
        list.ItemsSource = SortKey is { } key ? new SortedItems(source, key, SortDescending) : source;
        if (selected is not null && list is Avalonia.Controls.Primitives.SelectingItemsControl selecting)
        {
            selecting.SelectedItem = selected;
        }
    }

    private void UpdateGlyphs()
    {
        foreach (var glyph in _glyphs)
        {
            glyph.Text = glyph.Tag is string key && key == SortKey ? SortDescending ? "▼" : "▲" : string.Empty;
        }
    }

    private void Apply(IReadOnlyList<double> widths, bool share = true)
    {
        _widths = widths;
        var fixedColumns = FixedColumns();
        ColumnsPanel.SetWidths(_panel, widths);
        ColumnsPanel.SetFixed(_panel, fixedColumns);
        if (Target is { } target)
        {
            ColumnsPanel.SetWidths(target, widths);
            ColumnsPanel.SetFixed(target, fixedColumns);
        }

        TableWidth = widths.Where(w => !double.IsNaN(w)).Sum() + (widths.Any(double.IsNaN) ? MinFillWidth : 0);
        if (share && _built && Id.Length > 0)
        {
            s_widthsChanged?.Invoke(this, widths);
        }
    }

    /// <summary>
    /// The headers shown with the same <see cref="Id"/> (Git Changes' staged and unstaged lists, two References
    /// windows) take each other's widths as a splitter moves.
    /// </summary>
    private static event Action<TableHeader, IReadOnlyList<double>>? s_widthsChanged;

    private void OnWidthsShared(TableHeader from, IReadOnlyList<double> widths)
    {
        if (from != this && from.Id == Id && widths.Count == Columns.Count)
        {
            Apply(widths, share: false);
        }
    }

    /// <summary>Sets <paramref name="column"/>'s width (not the fill column's), down to its minimum, as its splitter would.</summary>
    public void SetWidth(int column, double width)
    {
        if (column >= 0 && column < _widths.Count && !double.IsNaN(_widths[column]))
        {
            var widths = _widths.ToArray();
            widths[column] = Math.Max(Columns[column].MinWidth, width);
            Apply(widths);
        }
    }

    private void Restore(TableState? state)
    {
        if (state is null)
        {
            return;
        }

        if (state.Widths is { } saved && saved.Count == Columns.Count)
        {
            var widths = DefaultWidths(Columns);
            for (var i = 0; i < widths.Length; i++)
            {
                if (!double.IsNaN(widths[i]) && !Columns[i].IsFixed && saved[i] is >= 8 and <= 2000)
                {
                    widths[i] = Math.Max(Columns[i].MinWidth, saved[i]);
                }
            }

            Apply(widths, share: false);
        }

        if (state.Sort is { } sort && Columns.Any(c => c.SortKey == sort))
        {
            SortKey = sort;
            SortDescending = state.Descending;
        }
    }

    private void Save()
    {
        if (Id.Length > 0)
        {
            TableStates.Set(Id, new TableState([.. _widths.Select(w => double.IsNaN(w) ? 0 : Math.Round(w))], SortKey, SortDescending));
        }
    }

    // ------------------------------------------------------------------ alignment

    private void Follow(Control? target)
    {
        if (_alignedTo is { } old)
        {
            old.LayoutUpdated -= OnTargetLayoutUpdated;
            old.RemoveHandler(RequestBringIntoViewEvent, OnTargetBringIntoView);
        }

        _alignedTo = target;
        if (target is not null)
        {
            target.LayoutUpdated += OnTargetLayoutUpdated;
            target.AddHandler(RequestBringIntoViewEvent, OnTargetBringIntoView);
        }
    }

    /// <summary>
    /// A row that's selected or focused comes into view up and down only: in a table wider than its pane, the pane
    /// scrolled sideways to the row's end, away from the first column. What's inside a row (an editor in a cell) still
    /// scrolls to where it is.
    /// </summary>
    private void OnTargetBringIntoView(object? sender, RequestBringIntoViewEventArgs e)
    {
        if (e.TargetObject is ListBoxItem or TreeViewItem && e.TargetObject is Visual row
            && Target?.FindAncestorOfType<ScrollViewer>() is { Content: Visual table } pane && row.TranslatePoint(default, table) is { } start)
        {
            e.TargetRect = new Rect(Math.Clamp(pane.Offset.X - start.X, 0, Math.Max(0, row.Bounds.Width)), e.TargetRect.Y, 0, e.TargetRect.Height);
        }
    }

    private void OnTargetLayoutUpdated(object? sender, EventArgs e) => Align();

    /// <summary>Lines the header's columns up with the first row's, whatever inset the list and the theme give the rows.</summary>
    private void Align()
    {
        if (Target is not { } target || target.GetVisualDescendants().OfType<ColumnsPanel>().FirstOrDefault(p => p.IsEffectivelyVisible && p.Bounds.Width > 0) is not { } row
            || row.TranslatePoint(default, this) is not { } at)
        {
            return;
        }

        var padding = new Thickness(Math.Max(0, at.X), 0, Math.Max(0, Bounds.Width - at.X - row.Bounds.Width), 0);
        if (Padding != padding)
        {
            Padding = padding;
        }
    }
}
