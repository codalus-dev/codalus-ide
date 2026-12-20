using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Codalus.Shell.Controls;

namespace Codalus.Shell.Views;

/// <summary>A layer diagram's view (M78b): the layers, the selected one's properties and what Validate found; see <see cref="LayerDiagramDocument"/>.</summary>
public sealed partial class LayerDiagramView : UserControl, IPaneView
{
    private LayerDiagramDocument? _document;

    public LayerDiagramView()
    {
        InitializeComponent();
        Canvas.RemoveRequested += (_, ids) => _document?.Remove(ids);
        Canvas.NodesMoved += (_, ids) => _document?.Moved(ids);
        Canvas.SelectionChanged += (_, _) =>
        {
            if (_document is not null)
            {
                _document.SelectedId = Canvas.SelectedNode?.Id;
            }
        };
    }

    public void FocusPrimary() => Canvas.Focus();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_document is not null)
        {
            _document.LaidOut -= OnLaidOut;
            _document.SelectionRequested -= OnSelectionRequested;
        }

        _document = DataContext as LayerDiagramDocument;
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

                // Redrawing keeps the selection: the canvas selects the layer again without telling the document.
                if (_document.SelectedId is { } id && !Canvas.Selected.Contains(id))
                {
                    Canvas.Select(id);
                }
            }
        });

    private void OnSelectionRequested(object? sender, string id) => Infrastructure.Ui.Post(() => Canvas.Select(id));

    private void OnZoomToFit(object? sender, RoutedEventArgs e) => Canvas.ZoomToFit();

    private void OnZoomIn(object? sender, RoutedEventArgs e) => Canvas.ZoomBy(1.25);

    private void OnZoomOut(object? sender, RoutedEventArgs e) => Canvas.ZoomBy(1 / 1.25);

    private void OnAddValidation(object? sender, RoutedEventArgs e) => _ = _document?.AddValidationAsync();

    private void OnResultDoubleTapped(object? sender, TappedEventArgs e) => _document?.Open(ResultList.SelectedItem as LayerViolationRow);

    private void OnResultKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _document?.Open(ResultList.SelectedItem as LayerViolationRow);
            e.Handled = true;
        }
    }
}
