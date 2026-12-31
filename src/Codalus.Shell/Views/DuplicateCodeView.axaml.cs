using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Views;

/// <summary>
/// Duplicate Code (M86): double-click or Enter goes to a place, Left/Right collapse and expand. The list is a
/// <see cref="TreeRowsList"/>: a tree to a screen reader (M57).
/// </summary>
public sealed partial class DuplicateCodeView : UserControl, IPaneView
{
    /// <summary>The width from which the selected place is right of the list: at the bottom of the window, where this window opens, there's no height for it under the list.</summary>
    private const double WideFrom = 640;

    /// <summary>The height from which a narrower window (docked at a side) has it under the list. Neither: the list alone.</summary>
    private const double TallFrom = 360;

    public static readonly StyledProperty<bool> HasRoomForDetailsProperty = AvaloniaProperty.Register<DuplicateCodeView, bool>(nameof(HasRoomForDetails), true);

    private Place _details;

    private enum Place
    {
        None,
        Right,
        Under,
    }

    public DuplicateCodeView()
    {
        InitializeComponent();
        Arrange(Place.Right);
        SizeChanged += (_, e) =>
        {
            var place = e.NewSize.Width >= WideFrom ? Place.Right : e.NewSize.Height >= TallFrom ? Place.Under : Place.None;
            if (place != _details)
            {
                Arrange(place);
            }
        };
        List.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        List.ExpandRow = (row, expanded) => ViewModel?.SetExpanded((DuplicateRowViewModel)row, expanded); // a screen reader's, as Left and Right
        List.DoubleTapped += (_, e) =>
        {
            if (RowAt(e.Source) is not null && !IsChevron(e.Source))
            {
                _ = ViewModel?.OpenSelectedAsync();
            }
        };
        CompareButton.Click += (_, _) => Compare();
        List.AddHandler(ContextRequestedEvent, OnContextRequested);
        List.Tapped += (_, e) =>
        {
            if (RowAt(e.Source) is { } row && IsChevron(e.Source))
            {
                ViewModel?.SetExpanded(row, !row.IsExpanded);
            }
        };
    }

    /// <summary>Whether the window is large enough for the selected place next to the list.</summary>
    public bool HasRoomForDetails
    {
        get => GetValue(HasRoomForDetailsProperty);
        set => SetValue(HasRoomForDetailsProperty, value);
    }

    private void Arrange(Place details)
    {
        _details = details;
        Body.ColumnDefinitions = details == Place.Right ? new ColumnDefinitions("3*,4,2*") : [];
        Body.RowDefinitions = details == Place.Under ? new RowDefinitions("3*,4,2*") : [];
        Splitter.ResizeDirection = details == Place.Under ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        HasRoomForDetails = details != Place.None;
        foreach (var (control, at) in new (Control, int)[] { (Splitter, 1), (Details, 2) })
        {
            Grid.SetColumn(control, details == Place.Right ? at : 0);
            Grid.SetRow(control, details == Place.Under ? at : 0);
        }
    }

    private DuplicateCodeViewModel? ViewModel => DataContext as DuplicateCodeViewModel;

    public void FocusPrimary()
    {
        if (ViewModel is { HasRows: true } vm && vm.Rows.Count > 0)
        {
            vm.Selected ??= vm.Rows[0];
            if (List.ContainerFromItem(vm.Selected) is { } container && container.Focus())
            {
                return;
            }
        }

        if (ViewModel is { HasRows: true })
        {
            List.Focus();
        }
        else
        {
            SolutionButton.Focus(); // nothing found yet: Enter searches
        }
    }

    /// <summary>Compare: at once with two places, else a menu of the others.</summary>
    private void Compare()
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (vm.Others.Count < 2)
        {
            _ = vm.CompareAsync();
            return;
        }

        var menu = new ContextMenu();
        AddOthers(menu.Items, vm);
        menu.Open(CompareButton);
    }

    private static void AddOthers(ItemCollection items, DuplicateCodeViewModel vm)
    {
        foreach (var other in vm.Others.Take(30))
        {
            var entry = MenuEntry.Create(string.Empty, "compare", click: () => _ = vm.CompareAsync(other));
            ToolTip.SetTip(entry, DuplicateCodeViewModel.Name(other));
            entry.Header = new TextBlock { Text = DuplicateCodeViewModel.Name(other), MaxWidth = 360, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis }; // not a header with access keys: names have underscores
            items.Add(entry);
        }
    }

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (ViewModel is not { } vm || (RowAt(e.Source) ?? vm.Selected) is not { } row)
        {
            return;
        }

        vm.Selected = row;
        var menu = new ContextMenu();
        menu.Items.Add(MenuEntry.Create(Localizer.Get("duplicateCode.open", "Go to Code"), "go-to", click: () => _ = vm.OpenSelectedAsync()));
        var compare = MenuEntry.Create(Localizer.Get("duplicateCode.compareWith", "Compare With"), "compare");
        AddOthers(compare.Items, vm);
        menu.Items.Add(compare);
        menu.Items.Add(MenuEntry.Create(Localizer.Get("duplicateCode.extract", "Extract Method…"), "method", click: () => _ = vm.ExtractAsync()));
        menu.Open(List);
        e.Handled = true;
    }

    private static DuplicateRowViewModel? RowAt(object? source) =>
        (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as DuplicateRowViewModel;

    private static bool IsChevron(object? source) =>
        (source as Visual)?.FindAncestorOfType<Border>(includeSelf: true) is { } border && border.Classes.Contains("chevron");

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { Selected: { } row } vm || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter or Key.F12:
                _ = vm.OpenSelectedAsync();
                break;
            case Key.Right when row.HasChildren && !row.IsExpanded:
                vm.SetExpanded(row, true);
                break;
            case Key.Left when row.HasChildren && row.IsExpanded:
                vm.SetExpanded(row, false);
                break;
            default:
                return;
        }

        e.Handled = true;
        if (vm.Selected is { } selected)
        {
            List.ContainerFromItem(selected)?.Focus();
        }
    }
}
