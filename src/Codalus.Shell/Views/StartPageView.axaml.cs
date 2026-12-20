using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace Codalus.Shell.Views;

/// <summary>
/// The Start page's view (1.5). Its columns follow its width: three when wide (Open recent, Get started and Customize,
/// What's new, Tip and Learn), two when the editor area is narrower (the last two under each other), and one below
/// <see cref="NarrowWidth"/>, where the page scrolls as a whole. Keys: Alt+S searches the recent list, Escape clears the
/// search.
/// </summary>
public sealed partial class StartPageView : UserControl, Controls.IPaneView
{
    /// <summary>Under this width the page is one column.</summary>
    internal const double NarrowWidth = 760;

    /// <summary>From this width the page has three columns.</summary>
    internal const double WideWidth = 1180;

    private Mode _mode = Mode.Wide;

    private ViewModels.StartPageViewModel? _model;

    public StartPageView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_model is not null)
        {
            _model.PropertyChanged -= OnModelChanged;
        }

        _model = DataContext as ViewModels.StartPageViewModel;
        if (_model is not null)
        {
            _model.PropertyChanged += OnModelChanged;
        }
    }

    /// <summary>
    /// The last entry removed from the list (Delete, Remove from List): the list goes, and the keyboard goes to the
    /// first tile rather than nowhere (QA).
    /// </summary>
    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModels.StartPageViewModel.HasRecent) && _model is { HasRecent: false })
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (Recent.IsKeyboardFocusWithin || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null)
                {
                    FirstTile()?.Focus(NavigationMethod.Tab);
                }
            });
        }
    }

    private Button? FirstTile() => TileList.GetVisualDescendants().OfType<Button>().FirstOrDefault();

    internal enum Mode
    {
        Wide,
        Medium,
        Narrow,
    }

    /// <summary>The columns as they're arranged now (tests).</summary>
    internal Mode Layout => _mode;

    /// <summary>The recent list (tests, and Alt+S).</summary>
    internal RecentListView RecentList => Recent;

    /// <summary>
    /// Where the keyboard lands when the page is shown: the recent list's search, so typing finds a solution at once;
    /// with nothing opened yet, the first tile (<see cref="Controls.PaneHost"/>'s rule, when this focuses nothing).
    /// </summary>
    public void FocusPrimary()
    {
        if (DataContext is ViewModels.StartPageViewModel { HasRecent: true })
        {
            Recent.FocusSearch();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.S when e.KeyModifiers == KeyModifiers.Alt && Recent.IsEffectivelyVisible:
                Recent.FocusSearch();
                e.Handled = true;
                break;
            case Key.Escape when Recent.Search.IsKeyboardFocusWithin && Recent.Search.Text is { Length: > 0 }:
                Recent.Search.Text = string.Empty;
                e.Handled = true;
                break;
        }

        base.OnKeyDown(e);
    }

    private void Arrange(double width)
    {
        var mode = width < NarrowWidth ? Mode.Narrow : width < WideWidth ? Mode.Medium : Mode.Wide;
        if (width <= 0 || mode == _mode)
        {
            return;
        }

        _mode = mode;
        Side.Children.Remove(NewsPanel);
        NewsHost.Children.Remove(NewsPanel);
        var columns = Columns.ColumnDefinitions;
        switch (mode)
        {
            case Mode.Wide:
                NewsHost.Children.Add(NewsPanel);
                SetColumns(columns, new GridLength(36), new GridLength(300), new GridLength(36), new GridLength(320));
                Place(SideScroll, 0, 2);
                NewsScroll.IsVisible = true;
                break;
            case Mode.Medium:
                Side.Children.Add(NewsPanel);
                SetColumns(columns, new GridLength(32), new GridLength(320), new GridLength(0), new GridLength(0));
                Place(SideScroll, 0, 2);
                NewsScroll.IsVisible = false;
                break;
            case Mode.Narrow:
                Side.Children.Add(NewsPanel);
                SetColumns(columns, new GridLength(0), new GridLength(0), new GridLength(0), new GridLength(0));
                Place(SideScroll, 1, 0);
                NewsScroll.IsVisible = false;
                break;
        }

        // One column scrolls as a whole, the recent list at most 420 px tall; the others scroll each column on its own.
        var narrow = mode == Mode.Narrow;
        Scroll.VerticalScrollBarVisibility = narrow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        SideScroll.VerticalScrollBarVisibility = narrow ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        SideScroll.Margin = narrow ? new Thickness(0, 22, 0, 0) : default;
        Recent.Entries.MaxHeight = narrow ? 420 : double.PositiveInfinity;
        Page.Margin = narrow ? new Thickness(20, 20, 20, 0) : new Thickness(40, 26, 40, 0);
        if (TileList.ItemsPanelRoot is UniformGrid tiles)
        {
            tiles.Columns = narrow ? 2 : 1;
        }
    }

    private static void SetColumns(ColumnDefinitions columns, GridLength gap1, GridLength side, GridLength gap2, GridLength news)
    {
        columns[1].Width = gap1;
        columns[2].Width = side;
        columns[3].Width = gap2;
        columns[4].Width = news;
    }

    private static void Place(Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
    }
}
