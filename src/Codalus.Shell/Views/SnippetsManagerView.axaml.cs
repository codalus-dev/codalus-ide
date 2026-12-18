using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

public sealed partial class SnippetsManagerView : LoadingView
{
    public SnippetsManagerView()
    {
        InitializeComponent();

        // Space on a row turns its snippet off or on (the list box would only select it again); the check boxes aren't Tab stops.
        List.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && e.Source is ListBoxItem && DataContext is SnippetsManagerViewModel vm)
            {
                vm.ToggleSelected();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }
}
