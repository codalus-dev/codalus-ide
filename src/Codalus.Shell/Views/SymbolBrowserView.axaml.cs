using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>
/// Class View and the Object Browser: see <see cref="SymbolBrowserViewModel"/>. A type of the solution's code can be
/// dragged onto a class diagram (M78c).
/// </summary>
public sealed partial class SymbolBrowserView : UserControl, IPaneView
{
    private PointerPressedEventArgs? _dragStart;
    private Point _dragOrigin;

    public SymbolBrowserView()
    {
        InitializeComponent();
        Tree.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        Tree.AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
        Tree.AddHandler(PointerReleasedEvent, (_, _) => _dragStart = null, RoutingStrategies.Tunnel);
        Tree.DoubleTapped += (_, _) => Open();
        Tree.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Open();
                e.Handled = true;
            }
        };
    }

    private void Open()
    {
        if (DataContext is SymbolBrowserViewModel vm)
        {
            _ = vm.OpenSelectedAsync();
        }
    }

    public void FocusPrimary() => Tree.Focus();

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _dragStart = e.GetCurrentPoint(Tree).Properties.IsLeftButtonPressed && NodeAt(e.Source) is { Id: { } id } && id.Contains("T:", StringComparison.Ordinal) ? e : null;
        _dragOrigin = e.GetPosition(Tree);
    }

    /// <summary>A type dragged far enough: its project and id go with it, for a class diagram to add.</summary>
    private async void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start || !e.GetCurrentPoint(Tree).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var delta = e.GetPosition(Tree) - _dragOrigin;
        if (Math.Abs(delta.X) < 6 && Math.Abs(delta.Y) < 6)
        {
            return;
        }

        _dragStart = null;
        if (NodeAt(start.Source) is { Id: { } id } node)
        {
            await DragDrop.DoDragDropAsync(start, ClassDiagramView.CreateClassViewDragData(node.Project, id), DragDropEffects.Copy).ConfigureAwait(true);
        }
    }

    private static SymbolBrowserNode? NodeAt(object? source) =>
        (source as Avalonia.Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext as SymbolBrowserNode;
}
