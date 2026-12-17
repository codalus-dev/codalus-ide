using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>Create Pull Request (ADR 0031): title, description, the branch to merge into, draft.</summary>
public sealed partial class CreatePullRequestView : UserControl, IPaneView
{
    private CreatePullRequestViewModel? _viewModel;

    public CreatePullRequestView()
    {
        InitializeComponent();
    }

    public void FocusPrimary()
    {
        if (_viewModel is { HasCreated: true })
        {
            OpenInBrowserButton.Focus();
        }
        else
        {
            TitleBox.Focus();
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as CreatePullRequestViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    /// <summary>Create goes away once the pull request is created: its keyboard focus moves to Open in Browser.</summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CreatePullRequestViewModel.HasCreated) && _viewModel is { HasCreated: true })
        {
            Dispatcher.UIThread.Post(() => OpenInBrowserButton.Focus(), DispatcherPriority.Input);
        }
    }
}
