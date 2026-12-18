using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>
/// A history: a double-click or Enter on a commit opens its details (a tab), as View Commit Details on its menu does;
/// Ctrl+click and Shift+click select several commits (Compare Commits on the menu); a section's chevron collapses and
/// expands it; scrolling near the end loads more; Enter in Filter History filters at once.
/// </summary>
public sealed partial class GitHistoryView : UserControl, IPaneView
{
    public GitHistoryView()
    {
        InitializeComponent();
        List.DoubleTapped += (_, e) =>
        {
            if (e.Source is Avalonia.Visual visual && Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Button>(visual, includeSelf: true) is null && ViewModel is { Selected: not null } vm)
            {
                _ = vm.OpenSelectedAsync();
                e.Handled = true;
            }
        };
        List.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        List.SelectionChanged += (_, _) =>
        {
            if (ViewModel is { } vm && List.SelectedItems is { } items)
            {
                vm.SelectedRows = [.. items.OfType<GitCommitRow>()];
            }
        };
        FilterBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && ViewModel is { } vm)
            {
                _ = vm.ReloadAsync();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        List.AddHandler(ScrollViewer.ScrollChangedEvent, (_, e) =>
        {
            if (e.Source is ScrollViewer viewer && viewer.Offset.Y + viewer.Viewport.Height >= viewer.Extent.Height - 400 && ViewModel is { } vm)
            {
                _ = vm.LoadMoreAsync();
            }
        });
        CommitMenu.Opening += (_, e) => e.Cancel = ViewModel?.Selected is null;

        // The graph's column is as wide as its lanes: set when the header lays out its columns (restored widths
        // included) and when the lanes change.
        Header.PropertyChanged += (_, e) =>
        {
            if (e.Property == TableHeader.TableWidthProperty)
            {
                FitGraph();
            }
        };
        DataContextChanged += (_, _) =>
        {
            if (_watched is { } old)
            {
                old.PropertyChanged -= OnViewModelChanged;
            }

            _watched = ViewModel;
            if (_watched is { } vm)
            {
                vm.PropertyChanged += OnViewModelChanged;
            }

            FitGraph();
        };
    }

    private GitHistoryViewModel? _watched;

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GitHistoryViewModel.GraphWidth))
        {
            FitGraph();
        }
    }

    /// <summary>The graph column's width: the view model's, at least its 44 px.</summary>
    private void FitGraph()
    {
        if (ViewModel is { } vm && Header.Widths.Count > GraphColumn && Math.Max(44, vm.GraphWidth) is var width && Header.Widths[GraphColumn] != width)
        {
            Header.SetWidth(GraphColumn, width);
        }
    }

    /// <summary>The graph's column in the header.</summary>
    internal const int GraphColumn = 1;

    private GitHistoryViewModel? ViewModel => DataContext as GitHistoryViewModel;

    public void FocusPrimary() => List.Focus();

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter when vm.Selected is not null:
                _ = vm.OpenSelectedAsync();
                e.Handled = true;
                break;
        }
    }

    private void OnRefresh(object? sender, RoutedEventArgs e) => _ = ViewModel?.ReloadAsync();

    private void OnToggleSection(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: GitHistorySection section } && ViewModel is { } vm)
        {
            vm.Toggle(section);
            e.Handled = true;
        }
    }

    private void OnLink(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: GitHistoryLink link } && ViewModel is { } vm)
        {
            _ = vm.RunLinkAsync(link);
            e.Handled = true;
        }
    }

    private void OnCompareCommits(object? sender, RoutedEventArgs e) => _ = ViewModel?.CompareSelectedAsync();

    private void OnCompareWithPrevious(object? sender, RoutedEventArgs e) => _ = ViewModel?.CompareWithPreviousAsync();

    private void OnCommitAction(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string action } && ViewModel is { } vm)
        {
            _ = vm.RunAsync(action);
        }
    }
}
