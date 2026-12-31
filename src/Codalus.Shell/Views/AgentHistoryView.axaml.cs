using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>
/// Agent History (M92, ADR 0160): the sessions beside the selected one's prompts, files, steps and commits; in a narrow
/// window they're above it. Enter or a double-click opens a file's diff, a commit, a step's file or a turn's steps.
/// </summary>
public sealed partial class AgentHistoryView : UserControl, IPaneView
{
    /// <summary>The narrowest window with the list beside the session.</summary>
    private const double MinWidthForSides = 560;

    private AgentHistoryViewModel? _viewModel;
    private bool? _sides;

    public AgentHistoryView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Arrange();
        RowList.DoubleTapped += (_, e) => Open(e);
        RowList.AddHandler(KeyDownEvent, OnRowKey, RoutingStrategies.Tunnel);
        RowList.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            // The chevron of a turn's steps takes one click, as a tree's.
            if (e.InitialPressMouseButton == MouseButton.Left && e.Source is Icon { DataContext: AgentHistoryRowViewModel { Kind: AgentHistoryRowKind.Steps } row })
            {
                _viewModel?.Toggle(row);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        RowList.ExpandRow = (row, _) => _viewModel?.Toggle((AgentHistoryRowViewModel)row);
        SearchBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is { Key: Key.Down, KeyModifiers: KeyModifiers.None } && SessionList.ItemCount > 0)
            {
                FocusSelected(SessionList);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        SessionList.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None } && RowList.ItemCount > 0)
            {
                FocusSelected(RowList);
                e.Handled = true;
            }
            else if (e is { Key: Key.Delete, KeyModifiers: KeyModifiers.None } && _viewModel is { } vm && vm.DeleteCommand.CanExecute(null))
            {
                vm.DeleteCommand.Execute(null);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        Arrange();
    }

    public void FocusPrimary() => Dispatcher.UIThread.Post(() =>
    {
        if (_viewModel is { HasMessage: false })
        {
            FocusSelected(_viewModel.SelectedRow is null ? SessionList : RowList);
        }
        else
        {
            SearchBox.Focus();
        }
    }, DispatcherPriority.Loaded); // once its rows are there

    /// <summary>The keys go to the list's selected row (its first one without a selection).</summary>
    private static void FocusSelected(ListBox list)
    {
        if (list.SelectedIndex < 0 && list.ItemCount > 0)
        {
            list.SelectedIndex = 0;
        }

        list.ScrollIntoView(list.SelectedIndex);
        if (list.ContainerFromIndex(list.SelectedIndex)?.Focus(NavigationMethod.Tab) != true)
        {
            list.Focus();
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.RevealRequested -= Reveal;
        }

        _viewModel = DataContext as AgentHistoryViewModel;
        if (_viewModel is not null)
        {
            _viewModel.RevealRequested += Reveal;
            if (_viewModel.SelectedRow is { } row)
            {
                Reveal(row); // asked for before the window was open
            }
        }
    }

    /// <summary>Brings a prompt into view, with what its turn did below it as far as there is room.</summary>
    private void Reveal(AgentHistoryRowViewModel row) => Dispatcher.UIThread.Post(() =>
    {
        if (_viewModel?.Rows.LastOrDefault(r => r.Turn == row.Turn) is { } last)
        {
            RowList.ScrollIntoView(last);
            RowList.UpdateLayout();
        }

        RowList.ScrollIntoView(row);
    }, DispatcherPriority.Loaded);

    private void OnRowKey(object? sender, KeyEventArgs e)
    {
        if (_viewModel is not { SelectedRow: { } row } vm)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                Open(e);
                break;
            case Key.Right or Key.Left when e.KeyModifiers == KeyModifiers.None && row.Kind == AgentHistoryRowKind.Steps:
                if (row.IsExpanded == (e.Key == Key.Left))
                {
                    vm.Toggle(row);
                }

                e.Handled = true;
                break;
            case Key.C when e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control):
                vm.CopyCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void Open(RoutedEventArgs e)
    {
        if (_viewModel is { SelectedRow.CanOpen: true } vm)
        {
            _ = vm.OpenAsync();
            e.Handled = true;
        }
    }

    /// <summary>The columns or rows that fit. Built again only when that changes, so the splitter's place stays.</summary>
    private void Arrange()
    {
        var sides = Bounds.Width is 0 or >= MinWidthForSides || Bounds.Width >= Bounds.Height;
        if (sides == _sides)
        {
            return;
        }

        _sides = sides;
        (Body.ColumnDefinitions, Body.RowDefinitions) = sides
            ? (new ColumnDefinitions("2*,4,3*"), new RowDefinitions())
            : (new ColumnDefinitions(), new RowDefinitions("2*,4,3*"));
        if (sides)
        {
            Body.ColumnDefinitions[0].MinWidth = 140;
            Body.ColumnDefinitions[2].MinWidth = 200;
        }
        else
        {
            Body.RowDefinitions[0].MinHeight = 60;
            Body.RowDefinitions[2].MinHeight = 80;
        }

        Place(ListSplitter, 1, sides);
        Place(RowList, 2, sides);
        ListSplitter.ResizeDirection = sides ? GridResizeDirection.Columns : GridResizeDirection.Rows;
        SessionList.BorderThickness = sides ? new Thickness(0, 0, 1, 0) : new Thickness(0, 0, 0, 1);
    }

    private static void Place(Control control, int index, bool sides)
    {
        Grid.SetColumn(control, sides ? index : 0);
        Grid.SetRow(control, sides ? 0 : index);
    }
}
