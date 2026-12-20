using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Codalus.Workbench.Components;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// M76's smoke step (ADR 0140): Tools → Workloads and Components in the shipped app. A package that downloads its workloads
/// lists them as cards on its Workloads tab; the smallest one that isn't here is clicked and applied, downloads in the background (from
/// <c>CODALUS_COMPONENTS_SOURCE</c> in CI, as the release isn't out yet), and its host is then found in the download. A
/// build that carries every workload (a source build, <c>dotnet publish</c>) has no cards, and opens on Individual components.
/// </summary>
internal sealed partial class SmokeTest
{
    private async Task WorkloadsStepAsync()
    {
        var wasOpen = shell.Layout.IsVisible(ShellHost.ComponentsWindow);
        await shell.Workbench.Commands.ExecuteAsync("components.show", CancellationToken.None).ConfigureAwait(true);
        await WaitAsync(() => shell.Layout.IsVisible(ShellHost.ComponentsWindow), "Tools → Workloads and Components opens").ConfigureAwait(true);
        await shell.RefreshComponentsAsync().ConfigureAwait(true);

        var offered = Workloads.Offered;
        await WaitAsync(() => window.GetVisualDescendants().OfType<ShellHost.ComponentsView>().Any(), "the window's view shows").ConfigureAwait(true);
        var view = window.GetVisualDescendants().OfType<ShellHost.ComponentsView>().Single();
        Check(view.Tabs.SelectedIndex == (offered.Count > 0 ? 0 : 1), "it opens on Workloads where the package downloads them, else on Individual components");
        var cards = shell.WorkloadPicker.Cards.ToList();
        Check(cards.Count == offered.Count, $"a card per workload the package downloads ({cards.Count} cards, {offered.Count} workloads)");
        if (offered.Count == 0)
        {
            shell.Workbench.Log.AppendLine("[smoke] shell.workloads: this build carries every workload, so nothing is downloaded.");
        }
        else if (offered.Where(w => !Workloads.IsInstalled(w)).OrderBy(w => Workloads.DownloadSize(w.Id)).FirstOrDefault() is { } workload)
        {
            var card = cards.Single(c => c.Id == workload.Id);
            Check(!card.IsChecked, $"{workload.Name} isn't downloaded, so its card is clear");
            Check(!view.Apply.IsEnabled, "Apply Changes waits for a change");

            // Its card, clicked as a user would: the toggle on the window, not the model.
            await RenderedAsync().ConfigureAwait(true);
            var toggle = view.Picker.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.DataContext == card && b.Classes.Contains("workloadCard"));
            toggle.IsChecked = true;
            Check(card.IsChecked && view.Apply.IsEnabled && shell.WorkloadPicker.Details.Any(d => d.Title == workload.Name),
                "the checked card is listed in the details pane, and Apply Changes can apply it");
            await RenderedAsync().ConfigureAwait(true);
            Screenshot("workloads-window.png");
            view.Apply.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(() => Workloads.IsInstalled(workload), $"the {workload.Name} workload downloads", 180).ConfigureAwait(true);
            var host = Workloads.HostFolder(workload.Folders[0]);
            Check(Directory.Exists(host) && !host.StartsWith(AppContext.BaseDirectory, StringComparison.Ordinal), $"its host is found in the download ({host})");
            Check(WorkloadChoices.Read(shell.Paths.State)?.Contains(workload.Id) == true, "the workload is kept as chosen");
            await WaitAsync(() => card.IsHere && card.IsChecked && !card.IsDownloading, "its card says it's downloaded").ConfigureAwait(true);
        }
        else
        {
            shell.Workbench.Log.AppendLine("[smoke] shell.workloads: every workload is downloaded already.");
        }

        await RenderedAsync().ConfigureAwait(true);
        Screenshot("workloads-window-applied.png");
        if (!wasOpen)
        {
            shell.Layout.CloseToolWindow(ShellHost.ComponentsWindow);
        }
    }
}
