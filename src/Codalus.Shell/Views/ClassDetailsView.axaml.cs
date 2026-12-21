using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>
/// Class Details (M78c): Enter commits a box (the code changes as it's left), Esc puts back what the code has, and a row
/// that takes the focus selects its member on the diagram; a double-click on a row's icon goes to its code.
/// </summary>
public sealed partial class ClassDetailsView : UserControl, IPaneView
{
    public ClassDetailsView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    public void FocusPrimary() => List.Focus();

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is not TextBox box || box.Tag is not string column)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            // Leaving the box commits it (its binding updates on losing the focus): the list takes the focus.
            List.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            box.Text = (column, box.DataContext) switch
            {
                ("Name", ClassDetailsRowViewModel row) => row.Name,
                ("Type", ClassDetailsRowViewModel row) => row.Type,
                ("Summary", ClassDetailsRowViewModel row) => row.Summary,
                _ => string.Empty,
            };
            List.Focus();
            e.Handled = true;
        }
    }

    private void OnRowGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is Control { Tag: ClassDetailsRowViewModel row } && !row.IsSelected)
        {
            row.Select();
        }
    }

    private void OnIconDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: ClassDetailsRowViewModel row })
        {
            row.Open();
        }
    }
}
