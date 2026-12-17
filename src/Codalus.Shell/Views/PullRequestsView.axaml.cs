using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>The Pull Requests window (ADR 0031): the list, and the selected one's description and review threads.</summary>
public sealed partial class PullRequestsView : UserControl, IPaneView
{
    private PullRequestsViewModel? _viewModel;

    /// <summary>The list's and the details' shares of the height, kept while the details are hidden (the splitter changes them).</summary>
    private GridLength _listHeight = new(1, GridUnitType.Star);
    private GridLength _detailsHeight = new(2, GridUnitType.Star);

    public PullRequestsView()
    {
        InitializeComponent();
        List.DoubleTapped += (_, _) => _viewModel?.CheckOutCommand.Execute(null);
        List.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _viewModel is { HasSelection: true } vm)
            {
                vm.OpenInBrowserCommand.Execute(null);
                e.Handled = true;
            }
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.DescriptionChanged -= OnDescriptionChanged;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as PullRequestsViewModel;
        if (_viewModel is not null)
        {
            _viewModel.DescriptionChanged += OnDescriptionChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            OnDescriptionChanged(this, EventArgs.Empty);
        }

        UpdateDetailsRow();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PullRequestsViewModel.HasDetails))
        {
            UpdateDetailsRow();
        }
    }

    /// <summary>The list takes the whole height until a pull request's details show below it.</summary>
    private void UpdateDetailsRow()
    {
        var list = Panes.RowDefinitions[0];
        var details = Panes.RowDefinitions[2];
        if (_viewModel is { HasDetails: true })
        {
            if (details.Height.Value == 0)
            {
                list.Height = _listHeight;
                details.Height = _detailsHeight;
            }
        }
        else if (details.Height.Value > 0)
        {
            _listHeight = list.Height;
            _detailsHeight = details.Height;
            list.Height = new GridLength(1, GridUnitType.Star);
            details.Height = new GridLength(0, GridUnitType.Pixel);
        }
    }

    private void OnDescriptionChanged(object? sender, EventArgs e)
    {
        if (_viewModel is { } vm)
        {
            DescriptionHost.Content = vm.HasDescription ? MarkdownRenderer.Render(vm.Description, vm.OpenLink) : null;
        }
    }

    private void OnOpenThread(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } vm && sender is Button { DataContext: ReviewThreadRow row })
        {
            vm.OpenThread(row);
        }
    }

    public void FocusPrimary() => List.Focus();
}
