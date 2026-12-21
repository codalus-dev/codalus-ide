using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>
/// The Kubernetes window (M79a): the toolbar and the row menu act on the selected resource; Enter or a double-click
/// on a resource opens its YAML in the editor; Delete deletes it (asked first).
/// </summary>
public sealed partial class KubernetesView : UserControl, IPaneView
{
    public KubernetesView()
    {
        InitializeComponent();
        Controls.FollowTail.Attach(LogText); // a followed log keeps its newest line in view (M34a)
        KubernetesViewModel? Vm() => DataContext as KubernetesViewModel;
        Refresh.Click += (_, _) => _ = Vm()?.RefreshAsync();
        EmptyRefresh.Click += (_, _) => _ = Vm()?.RefreshAsync();
        Edit.Click += (_, _) => _ = Vm()?.EditAsync();
        Apply.Click += (_, _) => _ = Vm()?.ApplyAsync();
        Shell.Click += (_, _) => Vm()?.OpenShell();
        Attach.Click += (_, _) => _ = Vm()?.AttachDebuggerAsync();
        Forward.Click += (_, _) => _ = Vm()?.PortForwardAsync();
        Scale.Click += (_, _) => _ = Vm()?.ScaleAsync();
        Restart.Click += (_, _) => _ = Vm()?.RestartAsync();
        Cordon.Click += (_, _) => _ = Vm()?.CordonAsync();
        Delete.Click += (_, _) => _ = Vm()?.DeleteAsync();
        Production.Click += (_, _) =>
        {
            // The view model decides (a setting); the button shows what it decided.
            Production.IsChecked = Vm()?.IsProduction;
            _ = ToggleProductionAsync();
        };
        MenuEdit.Click += (_, _) => _ = Vm()?.EditAsync();
        MenuShell.Click += (_, _) => Vm()?.OpenShell();
        MenuAttach.Click += (_, _) => _ = Vm()?.AttachDebuggerAsync();
        MenuForward.Click += (_, _) => _ = Vm()?.PortForwardAsync();
        MenuScale.Click += (_, _) => _ = Vm()?.ScaleAsync();
        MenuRestart.Click += (_, _) => _ = Vm()?.RestartAsync();
        MenuCordon.Click += (_, _) => _ = Vm()?.CordonAsync();
        MenuDelete.Click += (_, _) => _ = Vm()?.DeleteAsync();
        MenuCopy.Click += (_, _) =>
        {
            if (Vm()?.Selected is { } row && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                _ = Infrastructure.SafeClipboard.TrySetTextAsync(clipboard, row.Name);
            }
        };
        KindTree.SelectionChanged += (_, _) =>
        {
            if (KindTree.SelectedItem is KubeKindRow kind && Vm() is { } vm)
            {
                vm.Kind = kind;
            }
        };
        ResourceList.DoubleTapped += (_, _) => _ = Vm()?.EditAsync();
        ResourceList.KeyDown += (_, e) =>
        {
            if (Vm() is not { } vm || vm.Selected is null)
            {
                return;
            }

            if (e.Key == Key.Enter)
            {
                _ = vm.EditAsync();
                e.Handled = true;
            }
            else if (e.Key == Key.Delete)
            {
                _ = vm.DeleteAsync();
                e.Handled = true;
            }
        };
        FilterBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && ResourceList.ItemCount > 0)
            {
                ResourceList.SelectedIndex = Math.Max(ResourceList.SelectedIndex, 0);
                ResourceList.ContainerFromIndex(ResourceList.SelectedIndex)?.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && Vm() is { Filter.Length: > 0 } vm)
            {
                vm.Filter = string.Empty;
                e.Handled = true;
            }
        };
        DataContextChanged += (_, _) => SyncKindSelection();
    }

    private async Task ToggleProductionAsync()
    {
        if (DataContext is KubernetesViewModel vm)
        {
            await vm.ToggleProductionAsync().ConfigureAwait(true);
            Production.IsChecked = vm.IsProduction;
        }
    }

    /// <summary>The tree shows the kind the window lists.</summary>
    private void SyncKindSelection()
    {
        if (DataContext is KubernetesViewModel { Kind: { } kind })
        {
            KindTree.SelectedItem = kind;
        }
    }

    private void OnOpenForward(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: KubePortForwardRow row } && DataContext is KubernetesViewModel vm)
        {
            vm.OpenForward(row);
        }
    }

    private void OnStopForward(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: KubePortForwardRow row } && DataContext is KubernetesViewModel vm)
        {
            vm.StopForward(row);
        }
    }

    /// <summary>
    /// Loads the window the first time it is shown, however it was (its command, its View menu entry, a restored layout).
    /// </summary>
    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ = (DataContext as KubernetesViewModel)?.EnsureLoadedAsync();
    }

    public void FocusPrimary()
    {
        if (ResourceList.ItemCount > 0)
        {
            ResourceList.Focus();
        }
        else
        {
            ContextBox.Focus();
        }
    }
}
