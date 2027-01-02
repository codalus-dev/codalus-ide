using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Codalus.Shell.Controls;

namespace Codalus.Shell.Views;

/// <summary>
/// Floating windows (tabs dragged out of the main window) are part of the IDE: the key bindings, the mouse's back and
/// forward buttons and the focused view's context work in them too. What the commands open over the editor (the palette,
/// Code Search, Find and Replace, dialogs) is drawn in the main window, which comes forward for it and gives the floating
/// window its place back once that closes.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The floating window the user was in when something opened over the main window.</summary>
    private Window? _floatingBefore;

    private bool _overlayWasOpen;

    private bool IsOverlayOpen => IsModalOpen || _shell.Palette.IsOpen || (_shell.CodeSearch.IsOpen && !_shell.CodeSearch.IsDocked) || _shell.FindReplace.IsOpen;

    private void SetUpFloatingWindows()
    {
        _shell.Layout.FloatingWindowShown += (_, window) => Adopt(window);
        Activated += (_, _) => OnActivated(this);
        foreach (var source in new System.ComponentModel.INotifyPropertyChanged[] { _shell.Dialogs, _shell.PluginDialogs, _shell.ConnectAgent, _shell.Feedback, _shell.Palette, _shell.CodeSearch, _shell.FindReplace })
        {
            source.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == "IsOpen")
                {
                    ComeForward();
                }
            };
        }
    }

    private void Adopt(Window window)
    {
        window.AddHandler(KeyDownEvent, (_, e) => DispatchKey(e), RoutingStrategies.Tunnel);
        window.AddHandler(KeyUpEvent, OnPreviewKeyUp, RoutingStrategies.Tunnel);
        window.AddHandler(PointerPressedEvent, OnMouseNavigation, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(GotFocusEvent, (_, e) => OnFocusChanged(e.Source as Visual), RoutingStrategies.Bubble, handledEventsToo: true);
        window.Activated += (_, _) => OnActivated(window);
    }

    /// <summary>Each window keeps its own focused element: going to another window changes the focused view without a focus event.</summary>
    private void OnActivated(Window window)
    {
        if (window.FocusManager?.GetFocusedElement() is Visual focused)
        {
            OnFocusChanged(focused);
        }
    }

    private void ComeForward()
    {
        var open = IsOverlayOpen;
        if (open == _overlayWasOpen || _shell.OverlayWindow is not null)
        {
            return;
        }

        _overlayWasOpen = open;
        if (open)
        {
            _floatingBefore = _shell.Layout.FloatingHosts.FirstOrDefault(w => w.IsActive);
            if (_floatingBefore is not null)
            {
                Activate();
            }
        }
        else if (_floatingBefore is { } window)
        {
            _floatingBefore = null;

            // After what the command does: a file it opened in the main window keeps the focus there (FocusDockableSoon).
            if (IsActive && window.IsVisible)
            {
                window.Activate();
            }
        }
    }

    /// <summary>The panes of every window, the main one's first, each window's in reading order.</summary>
    private List<PaneHost> VisiblePanes() => [.. PaneHost.VisiblePanes(this), .. _shell.Layout.FloatingHosts.SelectMany(PaneHost.VisiblePanes)];

    /// <summary>The pane with the keyboard: the active window's.</summary>
    private PaneHost? FocusedPane() =>
        PaneHost.Of((_shell.Layout.FloatingHosts.FirstOrDefault(w => w.IsActive) ?? this).FocusManager?.GetFocusedElement() as Visual);

    /// <summary>Brings the pane's window forward when another of the IDE's windows has the keyboard, never from another program.</summary>
    private void ActivateWindowOf(PaneHost pane)
    {
        if (TopLevel.GetTopLevel(pane) is Window { IsActive: false } window && (IsActive || _shell.Layout.FloatingHosts.Any(w => w.IsActive)))
        {
            window.Activate();
        }
    }
}
