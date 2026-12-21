using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>
/// Agent Changes (M88, ADR 0144): the agent turns, newest first, each with the files it changed. Double-click (or
/// Enter) on a file opens its review; Keep, Undo and Rewind are on the toolbar.
/// </summary>
public sealed partial class AgentChangesView : UserControl, IPaneView
{
    public AgentChangesView()
    {
        InitializeComponent();
        Tree.DoubleTapped += (_, e) =>
        {
            if (ViewModel is { Selected.File: not null } vm)
            {
                _ = vm.OpenAsync();
                e.Handled = true;
            }
        };
        Tree.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (ViewModel is not { } vm || e.KeyModifiers != KeyModifiers.None)
            {
                return;
            }

            if (e.Key == Key.Enter && vm.OpenCommand.CanExecute(null))
            {
                vm.OpenCommand.Execute(null);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    private AgentChangesViewModel? ViewModel => DataContext as AgentChangesViewModel;

    public void FocusPrimary() => Dispatcher.UIThread.Post(() =>
    {
        if (Tree.SelectedItem is null && ViewModel is { Roots: [var first, ..] } vm)
        {
            vm.Selected = first;
        }

        Tree.Focus(NavigationMethod.Tab);
    });
}
