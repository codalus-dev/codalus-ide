using Avalonia.Controls;
using Avalonia.Data;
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
            // Enter commits the box as leaving it does (its binding updates on losing the focus); the focus stays, so
            // the next change can follow. (QA: the list can't take the focus, so moving it there committed nothing.)
            BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateSource();
            if (column == "NewName")
            {
                // The add row goes back to its prompt: its binding doesn't take the view model's cleared name while it
                // updates it, and leaving the box would add the member a second time.
                box.Text = string.Empty;
            }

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
