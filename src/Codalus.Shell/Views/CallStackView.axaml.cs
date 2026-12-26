using Avalonia.Controls;
using Avalonia.Input;
using Codalus.Shell.Controls;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Views;

/// <summary>The Call Stack window: double-click or Enter selects a frame and opens its source.</summary>
public sealed partial class CallStackView : UserControl, IPaneView
{
    public CallStackView()
    {
        InitializeComponent();
        List.DoubleTapped += (_, _) => Activate();
        List.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Activate();
                e.Handled = true;
            }
        };
        List.ContextRequested += (_, e) =>
        {
            if (e.Source is Avalonia.StyledElement { DataContext: FrameRow under })
            {
                List.SelectedItem = under;
            }

            if (List.SelectedItem is FrameRow row)
            {
                new ContextMenu { ItemsSource = MenuItems(row) }.Open(List);
                e.Handled = true;
            }
        };
    }

    /// <summary>The items of a frame's menu (tests).</summary>
    internal List<Control> MenuItems(FrameRow row)
    {
        var items = new List<Control>
        {
            MenuEntry.Create(Localizer.Get("callStack.goToFrame", "Go to Frame"), "go-to", click: Activate),
            MenuEntry.Create(Localizer.Get("callStack.copy", "Copy Call Stack"), "copy", click: Copy),
        };
        items[0].IsEnabled = !row.IsExternalCode;
        if (SendToAgentActions.IsAvailable)
        {
            items.Add(new Separator());
            items.Add(SendToAgentActions.Item(CallStackViewModel.ToolWindowId));
        }

        return items;
    }

    private void Copy()
    {
        if (DataContext is CallStackViewModel vm && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            _ = SafeClipboard.TrySetTextAsync(clipboard, string.Join(Environment.NewLine, vm.Frames.Select(f => (f.Name + "  " + f.Location).TrimEnd())));
        }
    }

    private void Activate()
    {
        if (DataContext is CallStackViewModel vm && List.SelectedItem is FrameRow row)
        {
            _ = vm.ActivateAsync(row);
        }
    }

    public void FocusPrimary() => List.Focus();
}
