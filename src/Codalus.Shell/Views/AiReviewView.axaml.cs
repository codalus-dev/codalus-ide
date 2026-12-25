using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Views;

/// <summary>An AI review's comments (M94): Enter or a double-click opens one's diff, Delete dismisses it, and its menu has it all.</summary>
public sealed partial class AiReviewView : UserControl, IPaneView
{
    public AiReviewView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Watch(IsLoaded ? ViewModel : null);
        Loaded += (_, _) => Watch(ViewModel);
        Unloaded += (_, _) => Watch(null);
        List.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        List.DoubleTapped += (_, e) =>
        {
            if (e.Source is Avalonia.Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            {
                ViewModel?.OpenCommand.Execute(null);
            }
        };
        List.ContextRequested += (_, e) =>
        {
            if (ViewModel is { Selected: not null } vm)
            {
                Menu(vm).Open(List);
                e.Handled = true;
            }
        };
    }

    private AiReviewViewModel? ViewModel => DataContext as AiReviewViewModel;

    private AiReviewViewModel? _watched;

    private void Watch(AiReviewViewModel? viewModel)
    {
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _watched = viewModel;
        if (viewModel is not null)
        {
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    /// <summary>
    /// The comments came: the keyboard goes to the first, when it's still here (on the empty list, or on the Stop or
    /// Review Again button that went away) and not in another window.
    /// </summary>
    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AiReviewViewModel.IsRunning) || _watched is not { IsRunning: false })
        {
            return;
        }

        Infrastructure.Ui.Post(() =>
        {
            if (IsEffectivelyVisible && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is var focused
                && (focused is null or TopLevel || focused is Avalonia.Visual element && (element == this || this.IsVisualAncestorOf(element))))
            {
                UpdateLayout(); // the rows' containers
                FocusPrimary();
            }
        });
    }

    public void FocusPrimary()
    {
        if (List.ItemCount > 0)
        {
            List.SelectedIndex = Math.Max(0, List.SelectedIndex);
            if (List.ContainerFromIndex(List.SelectedIndex) is { } item)
            {
                item.Focus();
                return;
            }
        }

        List.Focus();
    }

    /// <summary>A comment's menu: what its buttons and keys do, and Copy.</summary>
    internal ContextMenu Menu(AiReviewViewModel vm)
    {
        var comment = vm.Selected!;
        MenuItem Item(string header, string icon, Action run, bool enabled = true, KeyGesture? gesture = null)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, InputGesture = gesture, Icon = new Icon { Kind = icon } };
            item.Click += (_, _) => run();
            return item;
        }

        return new ContextMenu
        {
            ItemsSource = new Control[]
            {
                Item(Localizer.Get("aiReview.open", "Open Changes"), "compare", () => vm.OpenCommand.Execute(comment), gesture: new KeyGesture(Key.Enter)),
                Item(Localizer.Get("aiReview.fix", "Fix with AI"), "sparkle", () => vm.FixCommand.Execute(comment), vm.FixCommand.CanExecute(comment)),
                Item(Localizer.Get("aiReview.dismiss", "Dismiss"), "close", () => vm.DismissCommand.Execute(comment), gesture: new KeyGesture(Key.Delete)),
                new Separator(),
                Item(Localizer.Get("aiReview.copy", "Copy"), "copy", () => Copy($"{comment.Location}: {comment.Text}")),
            },
        };
    }

    private void Copy(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            _ = Infrastructure.SafeClipboard.TrySetTextAsync(clipboard, text);
        }
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { Selected: not null } vm || e.Source is Button || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            vm.OpenCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            vm.DismissCommand.Execute(null);
            FocusPrimary(); // the row with the focus is gone
            e.Handled = true;
        }
    }
}
