using Codalus.Shell.Controls;
using Avalonia.Controls;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Views;

/// <summary>The Work Items window (ADR 0031): double-click opens one in the browser.</summary>
public sealed partial class WorkItemsView : UserControl, IPaneView
{
    public WorkItemsView()
    {
        InitializeComponent();
        HandButton.Click += (_, _) => _ = HandToAgentActions.Hand?.Invoke(WorkItemsViewModel.ToolWindowId);
        AttachedToVisualTree += (_, _) => HandButton.IsVisible = HandToAgentActions.IsAvailable;
        List.SelectionChanged += (_, _) =>
        {
            HandButton.IsVisible = HandToAgentActions.IsAvailable;
            if (DataContext is WorkItemsViewModel vm)
            {
                vm.SelectedRows = [.. (List.SelectedItems?.OfType<WorkItemRow>() ?? []).OrderBy(vm.Rows.IndexOf)];
            }
        };
        List.ContextRequested += (_, e) =>
        {
            if (DataContext is WorkItemsViewModel { HasSelection: true } vm)
            {
                var menu = new ContextMenu();
                foreach (var item in MenuItems(vm))
                {
                    menu.Items.Add(item);
                }

                MenuEntry.OpenRowMenu(menu, List, e);
            }
        };
        List.DoubleTapped += (_, _) => (DataContext as WorkItemsViewModel)?.OpenCommand.Execute(null);
    }

    internal static List<Control> MenuItems(WorkItemsViewModel vm)
    {
        var items = new List<Control>
        {
            MenuEntry.Create(Localizer.Get("workItems.openInBrowser", "Open in Browser"), "link-external", click: () => vm.OpenCommand.Execute(null)),
            MenuEntry.Create(Localizer.Get("workItems.mentionInCommitMessage", "Mention in Commit Message"), "edit", click: () => vm.MentionCommand.Execute(null)),
        };
        if (HandToAgentActions.IsAvailable)
        {
            items.Add(new Separator());
            items.Add(HandToAgentActions.Item(WorkItemsViewModel.ToolWindowId));
        }

        return items;
    }

    public void FocusPrimary() => List.Focus();
}
