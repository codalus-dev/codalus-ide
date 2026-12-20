using Codalus.Workbench.Components;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// M76's smoke step (ADR 0140): Tools → Workloads and Components in the shipped app. A package that downloads its workloads
/// lists them as boxes; the smallest one that isn't here is checked and applied, downloads in the background (from
/// <c>CODALUS_COMPONENTS_SOURCE</c> in CI, as the release isn't out yet), and its host is then found in the download. A
/// build that carries every workload (a source build, <c>dotnet publish</c>) shows no boxes.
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
        var boxes = shell.ComponentsRoot().Children!.Where(c => c.Kind == "checkbox").ToList();
        Check(boxes.Count == offered.Count, $"a box per workload the package downloads ({boxes.Count} boxes, {offered.Count} workloads)");
        if (offered.Count == 0)
        {
            shell.Workbench.Log.AppendLine("[smoke] shell.workloads: this build carries every workload, so nothing is downloaded.");
        }
        else if (offered.Where(w => !Workloads.IsInstalled(w)).OrderBy(w => Workloads.DownloadSize(w.Id)).FirstOrDefault() is { } workload)
        {
            var box = boxes.Single(b => b.Id!.StartsWith($"workload:{workload.Id}:", StringComparison.Ordinal));
            Check(box.Checked == false, $"{workload.Name} isn't downloaded, so its box is clear");
            await shell.OnComponentsEventAsync(box.Id!, "change", null, value: "true").ConfigureAwait(true);
            await RenderedAsync().ConfigureAwait(true);
            Screenshot("workloads-window.png");
            await shell.OnComponentsEventAsync("applyWorkloads", "click", null).ConfigureAwait(true);
            await WaitAsync(() => Workloads.IsInstalled(workload), $"the {workload.Name} workload downloads", 180).ConfigureAwait(true);
            var host = Workloads.HostFolder(workload.Folders[0]);
            Check(Directory.Exists(host) && !host.StartsWith(AppContext.BaseDirectory, StringComparison.Ordinal), $"its host is found in the download ({host})");
            Check(WorkloadChoices.Read(shell.Paths.State)?.Contains(workload.Id) == true, "the workload is kept as chosen");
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
