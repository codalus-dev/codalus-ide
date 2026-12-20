using Avalonia.Controls;
using Avalonia.Input;
using Codalus.Shell.Controls;

namespace Codalus.Shell.Views;

/// <summary>
/// The start window (M38). Keys: Alt+S searches, Escape continues without code; the recent list's own keys are
/// <see cref="RecentListView"/>'s.
/// </summary>
public sealed partial class StartWindow : Window
{
    public StartWindow()
    {
        InitializeComponent();
        CreateIcon.Content = CommandIcons.Create("templates.newProject");
        OpenIcon.Content = CommandIcons.Create("workbench.openSolution");
        FolderIcon.Content = CommandIcons.Create("workbench.openFolder");
        CloneIcon.Content = CommandIcons.Create("git.clone");
        Opened += (_, _) => Recent.Search.Focus();
    }

    /// <summary>The main window's notifications and in-window dialogs, drawn over this window while it's open.</summary>
    internal CompanionOverlays? Overlays { get; set; }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Overlays is { IsModalOpen: true })
        {
            base.OnKeyDown(e); // a dialog over the start window takes the keys: Escape cancels it, not the window
            return;
        }

        switch (e.Key)
        {
            case Key.S when e.KeyModifiers == KeyModifiers.Alt:
                Recent.FocusSearch();
                e.Handled = true;
                break;
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
        }

        base.OnKeyDown(e);
    }
}
