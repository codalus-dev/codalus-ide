using Avalonia.Controls;
using Avalonia.Input;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>
/// The recent list (the start window's, M38, and the Start page's, 1.5): the search box over the entries in their groups.
/// Keys: Down moves from the search box into the list, Enter opens the selected entry (or the first match from the search
/// box), Delete removes it from the list. Alt+S (focusing the search) and Escape are the host's.
/// </summary>
public sealed partial class RecentListView : UserControl
{
    public RecentListView()
    {
        InitializeComponent();
        List.DoubleTapped += (_, _) => OpenSelected();
    }

    private RecentListViewModel? Model => DataContext as RecentListViewModel;

    /// <summary>The search box (Alt+S, and the start window's first focus).</summary>
    public TextBox Search => SearchBox;

    /// <summary>The list of entries.</summary>
    public ListBox Entries => List;

    /// <summary>Focuses the search box with its text selected.</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when SearchBox.IsFocused && Model?.FirstEntry is { } first:
                first.OpenCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Enter when List.IsKeyboardFocusWithin && e.KeyModifiers == KeyModifiers.None:
                OpenSelected();
                e.Handled = true;
                break;
            case Key.Down when SearchBox.IsFocused && Model?.FirstEntry is { } entry:
                Model.Selected = entry;
                (List.ContainerFromItem(entry) as Control)?.Focus();
                e.Handled = true;
                break;
            case Key.Delete when List.IsKeyboardFocusWithin && Model?.Selected is StartEntryRowViewModel row:
                row.RemoveCommand.Execute(null);
                e.Handled = true;
                break;
        }

        base.OnKeyDown(e);
    }

    private void OpenSelected()
    {
        if (Model?.Selected is StartEntryRowViewModel row)
        {
            row.OpenCommand.Execute(null);
        }
    }
}
