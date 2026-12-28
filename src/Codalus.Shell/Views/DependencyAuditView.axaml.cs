using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>The dependency audit (M82). It asks for the packages the first time it shows.</summary>
public sealed partial class DependencyAuditView : UserControl, IPaneView
{
    private bool _loaded;

    public DependencyAuditView()
    {
        InitializeComponent();
        SearchBox.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
        List.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
    }

    public void FocusPrimary() => SearchBox.Focus();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_loaded && DataContext is DependencyAuditViewModel viewModel)
        {
            _loaded = true;
            _ = viewModel.LoadAsync();
        }
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && List.ItemCount > 0)
        {
            List.SelectedIndex = Math.Max(0, List.SelectedIndex);
            List.ContainerFromIndex(List.SelectedIndex)?.Focus();
            e.Handled = true;
        }
    }

    /// <summary>Space checks the selected package, without a stop on every row's check box.</summary>
    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.Source is not CheckBox && List.SelectedItem is AuditRowViewModel row)
        {
            row.IsChecked = !row.IsChecked;
            e.Handled = true;
        }
    }
}
