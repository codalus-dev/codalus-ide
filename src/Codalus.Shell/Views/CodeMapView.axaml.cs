using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Codalus.Shell.Controls;

namespace Codalus.Shell.Views;

/// <summary>A code map's view (M78a): the graph, its toolbar and legend; see <see cref="CodeMapDocument"/>.</summary>
public sealed partial class CodeMapView : UserControl, IPaneView
{
    private CodeMapDocument? _document;

    public CodeMapView()
    {
        InitializeComponent();
        Canvas.ToggleRequested += (_, id) => _ = _document?.ToggleAsync(id);
        Canvas.ActivateRequested += (_, id) => _document?.Activate(id);
        Canvas.RemoveRequested += (_, ids) => _document?.Remove(ids);
        Canvas.NodesMoved += (_, ids) => _document?.Moved(ids);
        Canvas.AddHandler(ContextRequestedEvent, OnContextRequested, RoutingStrategies.Tunnel);
        Canvas.SelectionChanged += (_, _) =>
        {
            if (_document is not null)
            {
                _document.SelectedId = Canvas.SelectedNode?.Id;
            }
        };
    }

    public void FocusPrimary() => Canvas.Focus();

    // Shift+F10 and the Menu key open the menu under the selected node; a right-click opens it at the pointer.
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var node = e.TryGetPosition(Canvas, out _) ? null : Canvas.SelectedNode;
        Menu.Placement = node is null ? PlacementMode.Pointer : PlacementMode.AnchorAndGravity;
        Menu.PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.BottomLeft;
        Menu.PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight;
        Menu.PlacementRect = node is null ? null : Canvas.ToScreen(node.Box);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_document is not null)
        {
            _document.LaidOut -= OnLaidOut;
            _document.SelectionRequested -= OnSelectionRequested;
        }

        _document = DataContext as CodeMapDocument;
        if (_document is not null)
        {
            _document.LaidOut += OnLaidOut;
            _document.SelectionRequested += OnSelectionRequested;
            Canvas.SetGraph(_document.NodeVisuals, _document.LinkVisuals, fit: true);
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);

        // The first layout may land before the view has a size: fit once it has one.
        if (e.PreviousSize.Width <= 0 && Canvas.Nodes.Count > 0)
        {
            Canvas.ZoomToFit();
        }
    }

    private void OnLaidOut(object? sender, bool fit) =>
        Infrastructure.Ui.Post(() =>
        {
            if (_document is not null)
            {
                Canvas.SetGraph(_document.NodeVisuals, _document.LinkVisuals, fit);
                if (_document.SelectedId is { } id)
                {
                    Canvas.Select(id);
                }
            }
        });

    private void OnSelectionRequested(object? sender, string id) => Infrastructure.Ui.Post(() => Canvas.Select(id));

    private void OnZoomToFit(object? sender, RoutedEventArgs e) => Canvas.ZoomToFit();

    private void OnZoomIn(object? sender, RoutedEventArgs e) => Canvas.ZoomBy(1.25);

    private void OnZoomOut(object? sender, RoutedEventArgs e) => Canvas.ZoomBy(1 / 1.25);

    // The legend's swatch takes its category's color from the theme.
    private void OnSwatchLoaded(object? sender, RoutedEventArgs e)
    {
        // The swatch draws a category's line as the map does: its color, or in a high-contrast theme its dashes.
        if (sender is not Line { Tag: string category } swatch)
        {
            return;
        }

        var highContrast = Theming.ThemeService.IsHighContrast(swatch.ActualThemeVariant);
        if (!highContrast && swatch.TryFindResource("Shell.Icon." + GraphCanvas.CategoryColor(category), swatch.ActualThemeVariant, out var value) && value is IBrush brush)
        {
            swatch.Stroke = brush;
        }

        swatch.StrokeDashArray = GraphCanvas.CategoryDashes(category, highContrast) is { } dashes ? new Avalonia.Collections.AvaloniaList<double>(dashes) : null;
    }
}
