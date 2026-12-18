using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>
/// The Database Explorer (ADR 0037). Double-click (or Enter) on a table or view shows its data; on a routine, a query
/// that calls it. The context menu comes from the menu registry (<see cref="ContextMenuLocation"/>, with the
/// <c>dataNodeKind</c> context key).
/// </summary>
public sealed partial class DatabaseExplorerView : UserControl, IPaneView
{
    public const string ContextMenuLocation = "dataExplorer/context";

    public DatabaseExplorerView()
    {
        InitializeComponent();
        // The second press of a double-click, on its way down: the tree's item takes the double-click itself, to expand or
        // collapse, and a table has columns, so its data never opened (found by hand). A node that opens something keeps
        // its expansion (the item's DoubleTapped still comes, after the press, and is undone); the others, and the
        // expander's arrow, still expand and collapse.
        Tree.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _opened = null;
            if (e.ClickCount == 2 && e.GetCurrentPoint(Tree).Properties.IsLeftButtonPressed
                && e.Source is Visual visual && visual.FindAncestorOfType<ToggleButton>(includeSelf: true) is null
                && visual.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext is DbNodeViewModel node)
            {
                Activated?.Invoke(this, node);
                if (Shell?.ActivateDataNode(node) == true)
                {
                    _opened = (node, node.IsExpanded);
                    e.Handled = true;
                }
            }
        }, RoutingStrategies.Tunnel);
        Tree.AddHandler(DoubleTappedEvent, (_, _) =>
        {
            if (_opened is var (node, expanded))
            {
                node.IsExpanded = expanded;
                _opened = null;
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        Tree.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && Tree.SelectedItem is DbNodeViewModel node)
            {
                Activated?.Invoke(this, node);
                Shell?.ActivateDataNode(node);
                e.Handled = true;
            }
        }, RoutingStrategies.Bubble);
        Tree.ContextRequested += OnContextRequested;
    }

    private (DbNodeViewModel Node, bool Expanded)? _opened;

    private ShellHost? Shell => (TopLevel.GetTopLevel(this) as MainWindow)?.DataContext as ShellHost;

    /// <summary>A node was double-clicked or Enter was pressed on it (raised before the shell's handler).</summary>
    public event EventHandler<DbNodeViewModel>? Activated;

    /// <summary>
    /// The selected row takes the focus, so the arrows go on from it: the tree's own focus went to its first row, under a
    /// connection just saved and selected (found by hand). Its row may not be laid out yet.
    /// </summary>
    public void FocusPrimary()
    {
        if (FocusSelected())
        {
            return;
        }

        Tree.Focus();
        if (Tree.SelectedItem is not null)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => FocusSelected(), Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    private bool FocusSelected() =>
        Tree.SelectedItem is { } item && Tree.TreeContainerFromItem(item) is TreeViewItem row && row.Focus(NavigationMethod.Directional);

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (Shell is not { } shell || DataContext is not DatabaseExplorerViewModel vm)
        {
            return;
        }

        if (e.Source is Visual visual && visual.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext is DbNodeViewModel node)
        {
            vm.Selected = node;
        }

        if (MenuBuilder.Context(shell, ContextMenuLocation) is not { } menu)
        {
            return;
        }

        menu.Open(Tree);
        e.Handled = true;
    }
}
