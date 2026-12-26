using Avalonia.Controls;
using Avalonia.Input;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>The Tunnels window (M102): the solution's tunnels and the addresses open through them.</summary>
public sealed partial class TunnelsView : UserControl, IPaneView
{
    public TunnelsView()
    {
        InitializeComponent();
        TunnelsViewModel? Vm() => DataContext as TunnelsViewModel;
        New.Click += (_, _) => _ = Vm()?.CreateAsync();
        First.Click += (_, _) => _ = Vm()?.CreateAsync();
        Use.Click += (_, _) =>
        {
            Vm()?.ToggleUse();
            Use.IsChecked = Vm()?.IsUsed; // the click toggled it by itself
        };
        UseItem.Click += (_, _) => Vm()?.ToggleUse();
        Services.Click += (_, _) => _ = Vm()?.ChooseServicesAsync();
        ServicesItem.Click += (_, _) => _ = Vm()?.ChooseServicesAsync();
        Expose.Click += (_, _) => _ = Vm()?.ExposeAsync();
        ExposeItem.Click += (_, _) => _ = Vm()?.ExposeAsync();
        Copy.Click += (_, _) => _ = Vm()?.CopyAsync();
        CopyItem.Click += (_, _) => _ = Vm()?.CopyAsync();
        Browse.Click += (_, _) => Vm()?.Browse();
        BrowseItem.Click += (_, _) => Vm()?.Browse();
        Stop.Click += (_, _) => Vm()?.Stop();
        StopItem.Click += (_, _) => Vm()?.Stop();
        Delete.Click += (_, _) => _ = Vm()?.DeleteAsync();
        DeleteItem.Click += (_, _) => _ = Vm()?.DeleteAsync();
        List.DoubleTapped += (_, _) => Default();
        List.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Default();
                e.Handled = true;
            }
            else if (e.Key == Key.Delete)
            {
                // On an open address Delete closes that one, not the tunnel with all it has open.
                if (Vm() is { HasOpen: true } open)
                {
                    open.Stop();
                }
                else
                {
                    _ = Vm()?.DeleteAsync();
                }

                e.Handled = true;
            }
        };

        void Default()
        {
            if (Vm() is { HasOpen: true } open)
            {
                open.Browse();
            }
            else
            {
                Vm()?.ToggleUse();
            }
        }
    }

    public void FocusPrimary()
    {
        if (List.IsVisible)
        {
            List.Focus();
        }
        else
        {
            (First.IsVisible ? First : New).Focus();
        }
    }
}
