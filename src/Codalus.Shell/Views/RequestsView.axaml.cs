using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Codalus.Shell.Controls;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Views;

/// <summary>The Requests window (M73): the app's requests, the selected one's commands, and the selected command's text.</summary>
public sealed partial class RequestsView : UserControl, IPaneView
{
    public RequestsView()
    {
        InitializeComponent();

        // Enter on a request goes to the endpoint that handled it; on a command, opens it in a query editor.
        List.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Model is { } model)
            {
                _ = model.GoToEndpointAsync();
                e.Handled = true;
            }
        };
        List.DoubleTapped += (_, _) => _ = Model?.GoToEndpointAsync();
        List.ContextRequested += (_, e) =>
        {
            if (e.Source is Avalonia.StyledElement { DataContext: RequestRow under })
            {
                List.SelectedItem = under;
            }

            if (List.SelectedItem is RequestRow)
            {
                new ContextMenu { ItemsSource = MenuItems() }.Open(List);
                e.Handled = true;
            }
        };
        Commands.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Model is { } model)
            {
                _ = model.OpenCommandAsync();
                e.Handled = true;
            }
        };
        Commands.DoubleTapped += (_, _) => _ = Model?.OpenCommandAsync();
    }

    private RequestsViewModel? Model => DataContext as RequestsViewModel;

    /// <summary>The items of the selected request's menu (tests): its details' buttons.</summary>
    internal List<Control> MenuItems()
    {
        var items = new List<Control>
        {
            MenuEntry.Create(Localizer.Get("requests.goToEndpoint", "Go to Endpoint"), "go-to", click: () => _ = Model?.GoToEndpointAsync()),
            MenuEntry.Create(Localizer.Get("requests.copyAsHttp", "Copy as .http"), "copy", click: () => _ = Model?.CopyAsHttpAsync()),
            MenuEntry.Create(Localizer.Get("requests.copy", "Copy"), "copy", click: () => _ = Model?.CopyAsync()),
        };
        items[0].IsEnabled = Model?.HasEndpoint == true;
        if (SendToAgentActions.IsAvailable)
        {
            items.Add(new Separator());
            items.Add(SendToAgentActions.Item(RequestsViewModel.ToolWindowId));
        }

        return items;
    }

    private void OnSendToAgent(object? sender, RoutedEventArgs e) => _ = SendToAgentActions.Send?.Invoke(RequestsViewModel.ToolWindowId);

    public void FocusPrimary() => List.Focus();

    private void OnClear(object? sender, RoutedEventArgs e) => Model?.Clear();

    private void OnGoToEndpoint(object? sender, RoutedEventArgs e) => _ = Model?.GoToEndpointAsync();

    private void OnCopyAsHttp(object? sender, RoutedEventArgs e) => _ = Model?.CopyAsHttpAsync();

    private void OnCopy(object? sender, RoutedEventArgs e) => _ = Model?.CopyAsync();

    private void OnOpenCommand(object? sender, RoutedEventArgs e) => _ = Model?.OpenCommandAsync();

    private void OnCopyCommand(object? sender, RoutedEventArgs e) => _ = Model?.CopyCommandAsync();
}
