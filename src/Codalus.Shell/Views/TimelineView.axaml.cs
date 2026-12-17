using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>The Timeline (M67b): the recorded calls around the method shown; selecting one enters the recording there.</summary>
public sealed partial class TimelineView : UserControl, IPaneView
{
    private TimelineViewModel? _model;

    /// <summary>
    /// A row had the keyboard focus and nothing else took it since: selecting a call rebuilds the rows around it, and the
    /// focused row went with them, so the arrow keys went nowhere (1.4 hand checks). The selected row takes it back.
    /// </summary>
    private bool _rowHadFocus;

    public TimelineView()
    {
        InitializeComponent();
        ShownTracker.Track(this); // read at a stop only while shown

        // Enter on the selected call shows it again (after Step Forward moved away from it, say).
        List.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && DataContext is TimelineViewModel model && List.SelectedItem is TimelineRow row)
            {
                _ = model.ShowAsync(row);
                e.Handled = true;
            }
        };
        List.GotFocus += (_, _) => _rowHadFocus = true;
        List.LostFocus += (_, _) => Dispatcher.UIThread.Post(() => _rowHadFocus = List.IsKeyboardFocusWithin || FocusedElement() is null);
    }

    public void FocusPrimary() => Search.Focus();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_model is not null)
        {
            _model.Rows.CollectionChanged -= OnRowsChanged;
        }

        _model = DataContext as TimelineViewModel;
        if (_model is not null)
        {
            _model.Rows.CollectionChanged += OnRowsChanged;
        }
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_rowHadFocus && !List.IsKeyboardFocusWithin && FocusedElement() is null && List.ItemCount > 0)
            {
                List.ContainerFromIndex(Math.Max(0, List.SelectedIndex))?.Focus(NavigationMethod.Directional);
            }
        }, DispatcherPriority.Background);

    private IInputElement? FocusedElement() => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
}
