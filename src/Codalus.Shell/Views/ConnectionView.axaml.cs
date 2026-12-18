using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>Add or edit a database connection (ADR 0037).</summary>
public sealed partial class ConnectionView : UserControl, IPaneView
{
    public ConnectionView()
    {
        InitializeComponent();
        // Another engine replaces the Authentication box's items: the box clears its selection, and the binding's read of
        // the engine's method lands while the box is still updating, so the box stayed empty (found by hand: SQL Server's
        // form switched to DynamoDB). It's selected again once the box is done.
        AuthenticationBox.SelectionChanged += (_, _) =>
        {
            if (AuthenticationBox.SelectedItem is null)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (AuthenticationBox.SelectedItem is null && DataContext is ConnectionFormViewModel { AuthenticationDisplay: { } method }
                        && AuthenticationBox.Items.Contains(method))
                    {
                        AuthenticationBox.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, method);
                    }
                });
            }
        };

        // Test Connection's or Save's answer is under the buttons, below the fold of a long form (an SSH tunnel's): it's
        // scrolled into view when it changes (found by hand: "Connected: PostgreSQL 17" showed only after scrolling).
        ResultText.PropertyChanged += (_, e) =>
        {
            if ((e.Property == TextBlock.TextProperty || e.Property == IsVisibleProperty) && ResultText is { IsVisible: true, Text.Length: > 0 })
            {
                Dispatcher.UIThread.Post(() => ResultText.BringIntoView(), DispatcherPriority.Loaded);
            }
        };
    }

    public void FocusPrimary() => EngineBox.Focus();
}
