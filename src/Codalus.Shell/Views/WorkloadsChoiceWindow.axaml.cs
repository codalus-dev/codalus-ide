using Avalonia.Controls;
using Avalonia.Input;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>
/// Choose Workloads (ADR 0140): after an update from 1.4, or when a version adds workloads. Keys: Tab moves through the
/// cards, the check box and the buttons, Space or Enter presses the focused one (a card checks or clears), Escape skips. The first card has the focus when it opens.
/// </summary>
public sealed partial class WorkloadsChoiceWindow : Window
{
    public WorkloadsChoiceWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!Picker.FocusFirstCard())
            {
                DownloadButton.Focus();
            }
        }, Avalonia.Threading.DispatcherPriority.Loaded);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && DataContext is WorkloadsChoiceViewModel model)
            {
                model.SkipCommand.Execute(null);
                e.Handled = true;
            }
        };
    }
}
