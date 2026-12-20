using Codalus.Workbench.Components;
using Codalus.Workbench.Localization;

namespace Codalus.Shell;

// The workloads (issue #821, ADR 0140): parts of the IDE only some users need (Data, .NET MAUI, Profiling, Godot, T4
// text templates, the Windows desktop designers), which packages don't carry. Each is a component of ADR 0119's kind,
// downloaded once from this version's release: picked at setup, from Tools → Components, or at the first use of a
// feature that needs it, after one question.
public sealed partial class ShellHost
{
    private readonly Lock _workloadsLock = new();

    /// <summary>The workloads declined at their question in this session: not asked again until the next start.</summary>
    private readonly HashSet<string> _declinedWorkloads = new(StringComparer.Ordinal);

    /// <summary>The downloads in progress, one per workload, so two features that need one share its download.</summary>
    private readonly Dictionary<string, Task> _workloadDownloads = new(StringComparer.Ordinal);

    /// <summary>Hands the hosts' lookups this installation's downloads, and asks for a workload before its feature starts.</summary>
    private void InitializeWorkloads()
    {
        Workloads.Downloads = Downloads;
        Workloads.Ensure = EnsureWorkloadAsync;
    }

    /// <summary>
    /// Takes back the workloads' statics this shell set, unless another shell set them since: <see cref="Workloads.Ensure"/>
    /// calls this shell and the downloads' consent asks it, so they held a disposed shell (ShellCollectionTests, PR 841's
    /// run 50623724733).
    /// </summary>
    private void ReleaseWorkloads()
    {
        Workloads.Ensure = Unless(Workloads.Ensure);
        if (_downloads is { } downloads && ReferenceEquals(Workloads.Downloads, downloads))
        {
            Workloads.Downloads = null;
        }
    }

    /// <summary>
    /// At a start that has no workload choices yet (ADR 0140): a folder used by an earlier version, whose IDE carried every
    /// workload, agrees to them all and downloads them in the background without asking (1.4 can't fetch them before its
    /// update's restart); a new folder agrees to none (the setup records its picks). Nothing for a build that carries
    /// every workload, or offers none.
    /// </summary>
    private void ChooseWorkloadsAtFirstStart()
    {
        var offered = Workloads.ForThisOs.Where(w => !Workloads.IsInstalled(w) && Workloads.IsOffered(w.Id)).ToList();
        if (offered.Count == 0)
        {
            return;
        }

        List<string> agreed;
        lock (_workloadsLock)
        {
            if (WorkloadChoices.Read(Paths.State) is not null)
            {
                return;
            }

            agreed = _usedBefore ? [.. offered.Select(w => w.Id)] : [];
            try
            {
                WorkloadChoices.Write(Paths.State, agreed);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Workbench.Log.AppendLine($"[workloads] couldn't record the workloads' choice: {ex.Message}");
                return;
            }
        }

        Workbench.Log.AppendLine(agreed.Count == 0
            ? "[workloads] First start: no workload downloaded yet (each is asked for at its first use)."
            : $"[workloads] A folder of an earlier version: downloading every workload it had ({string.Join(", ", agreed)}).");
        foreach (var id in agreed)
        {
            _ = DownloadWorkloadAsync(id);
        }
    }

    /// <summary>
    /// <see cref="Workloads.Ensure"/>: a workload that isn't here, downloaded before its feature starts. One the user agreed
    /// to before downloads without a question; another is asked for once (Download, Always Download, Cancel), and a
    /// Cancel isn't asked again in this session. Returns when it is here, declined or failed: the feature's host lookup
    /// then says which.
    /// </summary>
    private async Task EnsureWorkloadAsync(string id, CancellationToken cancellationToken)
    {
        if (Workloads.Find(id) is not { } workload || Workloads.IsInstalled(workload) || Downloads.Find(Workloads.ComponentId(id)) is not { } asset)
        {
            return;
        }

        Task? running;
        bool agreed;
        lock (_workloadsLock)
        {
            if (_declinedWorkloads.Contains(id))
            {
                return;
            }

            _workloadDownloads.TryGetValue(id, out running);
            agreed = WorkloadChoices.Read(Paths.State)?.Contains(id, StringComparer.Ordinal) == true;
        }

        if (running is null && !agreed && !await AgreeToDownloadAsync([asset], workload.Purpose, cancellationToken).ConfigureAwait(false))
        {
            lock (_workloadsLock)
            {
                _declinedWorkloads.Add(id);
            }

            Workbench.Log.AppendLine($"[workloads] {workload.Name}: not downloaded (declined until the next start).");
            return;
        }

        await (running ?? DownloadWorkloadAsync(id)).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads a workload the user agreed to, with the progress in the status bar's tasks and the Output window; records
    /// the agreement when it is here. A failure is reported, and the workload is asked for again at its next use. Not
    /// cancelled with the feature that asked for it: others may be waiting for the same download.
    /// </summary>
    internal Task DownloadWorkloadAsync(string id)
    {
        lock (_workloadsLock)
        {
            if (_workloadDownloads.TryGetValue(id, out var running))
            {
                return running;
            }

            var task = Task.Run(() => DownloadWorkloadCoreAsync(id));
            _workloadDownloads[id] = task;
            return task;
        }
    }

    private async Task DownloadWorkloadCoreAsync(string id)
    {
        var workload = Workloads.Find(id)!;
        var progress = Workbench.Progress.Begin(Localizer.Format("msg.workloads.downloading", "Downloading the {0} workload", workload.Name), "components");
        try
        {
            await Downloads.EnsureAsync(Workloads.ComponentId(id), new Progress<string>(line =>
            {
                progress.Report(line, null);
                Workbench.Log.AppendLine($"[workloads] {line}");
            }), CancellationToken.None).ConfigureAwait(false);
            lock (_workloadsLock)
            {
                WorkloadChoices.Add(Paths.State, id);
            }

            Workbench.Log.AppendLine($"[workloads] {workload.Name} is downloaded.");
            _ = RefreshComponentsAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            Workbench.Log.AppendLine($"[workloads] {workload.Name} couldn't be downloaded: {ex.Message}");
            Workbench.Notifications.Error(Localizer.Format("msg.workloads.couldNotDownload", "The {0} workload couldn't be downloaded: {1}", workload.Name, ex.Message));
        }
        finally
        {
            progress.End();
            lock (_workloadsLock)
            {
                _workloadDownloads.Remove(id);
            }
        }
    }

    /// <summary>
    /// For a lookup that can't wait (the live agent a run puts into the app): when the workload isn't here but can be
    /// downloaded, its question and download start in the background, for the next run. Always null, the lookup's answer.
    /// </summary>
    private string? WorkloadForNextTime(string id)
    {
        if (Workloads.Find(id) is { } workload && !Workloads.IsInstalled(workload) && Workloads.IsOffered(id))
        {
            _ = Task.Run(() => EnsureWorkloadAsync(id, CancellationToken.None));
        }

        return null;
    }

    /// <summary>
    /// A workload downloaded from Tools → Components (<paramref name="componentId"/> is the window's row id,
    /// <c>codalus-workload-…</c>): kept as agreed to, and no longer declined in this session.
    /// </summary>
    private void AgreedToWorkload(string componentId)
    {
        if (!componentId.StartsWith("codalus-", StringComparison.Ordinal) || Workloads.OfComponent(componentId["codalus-".Length..]) is not { } workload)
        {
            return;
        }

        lock (_workloadsLock)
        {
            _declinedWorkloads.Remove(workload.Id);
            try
            {
                WorkloadChoices.Add(Paths.State, workload.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Workbench.Log.AppendLine($"[workloads] couldn't record {workload.Name}: {ex.Message}");
            }
        }
    }
}
