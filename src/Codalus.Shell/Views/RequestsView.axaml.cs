using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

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

    public void FocusPrimary() => List.Focus();

    private void OnClear(object? sender, RoutedEventArgs e) => Model?.Clear();

    private void OnGoToEndpoint(object? sender, RoutedEventArgs e) => _ = Model?.GoToEndpointAsync();

    private void OnCopyAsHttp(object? sender, RoutedEventArgs e) => _ = Model?.CopyAsHttpAsync();

    private void OnCopy(object? sender, RoutedEventArgs e) => _ = Model?.CopyAsync();

    private void OnOpenCommand(object? sender, RoutedEventArgs e) => _ = Model?.OpenCommandAsync();

    private void OnCopyCommand(object? sender, RoutedEventArgs e) => _ = Model?.CopyCommandAsync();
}
