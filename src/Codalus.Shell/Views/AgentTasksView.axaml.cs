using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Codalus.Shell.Controls;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.Terminal;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>
/// The Agents window (M89, ADR 0158): the tasks beside the selected one's console and changes; in a narrow window the list
/// is above, and the console and the changes take turns.
/// </summary>
public sealed partial class AgentTasksView : UserControl, IPaneView
{
    /// <summary>The narrowest window with the list beside the task.</summary>
    private const double MinWidthForSides = 560;

    /// <summary>The narrowest window that shows the changes beside the console.</summary>
    private const double MinWidthForChanges = 860;

    private AgentTasksViewModel? _viewModel;
    private bool? _sides;
    private bool? _both;

    public AgentTasksView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Arrange();
        Switch.SelectionChanged += (_, _) => ShowPanes();
        ChangeList.DoubleTapped += (_, _) => OpenChange();
        ChangeList.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None })
            {
                OpenChange();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        PromptBox.AddHandler(KeyDownEvent, (_, e) => Submit(e, _viewModel?.CreateCommand), RoutingStrategies.Tunnel);
        MessageBox.AddHandler(KeyDownEvent, (_, e) => Submit(e, _viewModel is { HasConflicts: false } vm ? vm.FinishMergeCommand : null), RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _viewModel is { Page: not AgentTasksPage.Task } vm && vm.CancelCommand.CanExecute(null))
            {
                vm.CancelCommand.Execute(null);
                e.Handled = true;
            }
        });
        Arrange();
    }

    /// <summary>The selected task's terminal (tests).</summary>
    internal TerminalControl Terminal => Console.Terminal;

    public void FocusPrimary() => Dispatcher.UIThread.Post(() =>
    {
        if (_viewModel is { ShowsNew: true })
        {
            PromptBox.Focus();
        }
        else if (_viewModel is { Items.Count: > 0 })
        {
            TaskList.Focus(NavigationMethod.Tab);
        }
        else
        {
            NewButton.Focus();
        }
    });

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelChanged;
        }

        _viewModel = DataContext as AgentTasksViewModel;
        Console.Appearance = _viewModel?.Appearance;
        Console.OpenLink = _viewModel?.OpenLink;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelChanged;
            ShowSession();
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AgentTasksViewModel.Selected) or nameof(AgentTasksViewModel.HasConsole):
                ShowSession();
                break;
            case nameof(AgentTasksViewModel.Page) when _viewModel!.Page == AgentTasksPage.New:
                Dispatcher.UIThread.Post(() => PromptBox.Focus());
                break;
            case nameof(AgentTasksViewModel.Page) when _viewModel!.Page == AgentTasksPage.Merge:
                Dispatcher.UIThread.Post(() => MessageBox.Focus());
                break;
        }
    }

    private void ShowSession()
    {
        var session = _viewModel?.Selected?.Session;
        if (Console.Session != session)
        {
            Console.Session = session;
        }
    }

    private void OpenChange()
    {
        if (ChangeList.SelectedItem is AgentTaskChangeViewModel change && _viewModel is { } vm)
        {
            _ = vm.OpenChangeAsync(change);
        }
    }

    /// <summary>Ctrl+Enter (Cmd+Enter) in a box of several lines does its form's main thing.</summary>
    private static void Submit(KeyEventArgs e, RelayCommand? command)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) && command?.CanExecute(null) == true)
        {
            command.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>The columns or rows that fit. Built again only when that changes, so a splitter's place stays.</summary>
    private void Arrange()
    {
        var sides = Bounds.Width is 0 or >= MinWidthForSides;
        if (sides != _sides)
        {
            _sides = sides;
            (Body.ColumnDefinitions, Body.RowDefinitions) = sides
                ? (new ColumnDefinitions("240,Auto,*"), new RowDefinitions())
                : (new ColumnDefinitions(), new RowDefinitions("Auto,Auto,*"));
            if (sides)
            {
                Body.ColumnDefinitions[0].MinWidth = 120;
                Body.ColumnDefinitions[2].MinWidth = 240;
            }
            else
            {
                Body.RowDefinitions[0].MaxHeight = 120;
            }

            Place(ListSplitter, 1, sides);
            Place(Detail, 2, sides);
            (ListSplitter.ResizeDirection, ListSplitter.Width, ListSplitter.Height) = sides ? (GridResizeDirection.Columns, 5.0, double.NaN) : (GridResizeDirection.Rows, double.NaN, 1.0);
            ListSplitter.IsEnabled = sides;
        }

        var both = Bounds.Width is 0 or >= MinWidthForChanges;
        if (both != _both)
        {
            _both = both;
            Panes.ColumnDefinitions = both ? new ColumnDefinitions("*,Auto,260") : new ColumnDefinitions();
            if (both)
            {
                Panes.ColumnDefinitions[0].MinWidth = 240;
                Panes.ColumnDefinitions[2].MinWidth = 120;
            }

            Grid.SetColumn(ChangesSplitter, both ? 1 : 0);
            Grid.SetColumn(ChangesSide, both ? 2 : 0);
            ChangesSplitter.Width = 5;
            ShowPanes();
        }
    }

    private static void Place(Control control, int index, bool sides)
    {
        Grid.SetColumn(control, sides ? index : 0);
        Grid.SetRow(control, sides ? 0 : index);
    }

    private void ShowPanes()
    {
        var both = _both != false;
        Switch.IsVisible = !both;
        ChangesHeader.IsVisible = both;
        ChangesSplitter.IsVisible = both;
        ConsoleSide.IsVisible = both || Switch.SelectedIndex != 1;
        ChangesSide.IsVisible = both || Switch.SelectedIndex == 1;
    }
}
