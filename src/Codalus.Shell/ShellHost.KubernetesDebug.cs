using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Debugging.Remote;
using Codalus.Workbench.Kubernetes;
using Codalus.Workbench.Localization;

namespace Codalus.Shell;

/// <summary>
/// Debugging .NET in a pod (M79c, ADR 0143): Attach Debugger on a pod in the Kubernetes window, and the Kubernetes pod
/// kind of Debug → Attach to a process on…. The debugger runs in the pod's container over <c>kubectl exec</c>, or, for
/// an image without a shell or tar, in a debug container that shares its processes (<c>kubectl debug --target</c>).
/// </summary>
public sealed partial class ShellHost
{
    /// <summary>
    /// Attaches to a .NET process in <paramref name="pod"/>'s <paramref name="container"/>; each that's null is picked
    /// (the pod from the Kubernetes window's context and namespace, else kubectl's current context).
    /// </summary>
    public async Task<bool> AttachToPodAsync(string? context, KubeResource? pod, string? container)
    {
        if (Debugger.IsActive && !Debugger.CanAddLaunch)
        {
            StatusBar.ShowMessage(Localizer.Get("msg.debugSessions.aDebugSessionIsAlreadyRunning", "A debug session is already running."), TimeSpan.FromSeconds(4));
            return false;
        }

        var kubectl = Kubectl;
        using var cancel = new CancellationTokenSource();
        KubernetesPodTarget target;
        try
        {
            if (context is null || pod is null)
            {
                (context, pod) = await PickPodAsync(kubectl, context).ConfigureAwait(true);
                if (context is null || pod is null)
                {
                    return false;
                }
            }

            container ??= await PickPodContainerAsync(pod).ConfigureAwait(true);
            if (container is null)
            {
                return false;
            }

            target = new KubernetesPodTarget(kubectl.Tool, context, pod.Namespace ?? "default", pod.Name, container)
            {
                KubectlEnvironment = new Dictionary<string, string>(kubectl.Environment, StringComparer.Ordinal),
            };
            var task = Workbench.Progress.Begin(Localizer.Format("msg.kubernetes.checkingContainer", "Checking {0}…", target.Display), "Kubernetes", cancel.Cancel);
            KubeDebugReadiness readiness;
            try
            {
                readiness = await KubeDebug.CheckAsync(target, cancel.Token).ConfigureAwait(true);
            }
            finally
            {
                task.End();
            }

            // A debug container added before for this container is used again without asking: it's in the pod already.
            var existing = readiness == KubeDebugReadiness.NeedsDebugContainer
                ? await KubeDebug.ExistingAsync(kubectl, context, pod, container, cancel.Token).ConfigureAwait(true)
                : null;
            if (existing is not null)
            {
                DebugLog.AppendLine(Localizer.Format("msg.kubernetes.usingDebugContainer", "Debugging {0} from its debug container {1}.", container, existing));
                target = target with { Container = existing, DebugContainerFor = container };
            }
            else if (readiness == KubeDebugReadiness.NeedsDebugContainer)
            {
                var image = KubeDebug.Image(Workbench.Settings.GetString(KubeDebug.ImageSetting));
                if (!await ConfirmKubernetesChangeAsync(
                    context,
                    Localizer.Format("msg.kubernetes.addDebugContainerTitle", "Add a Debug Container to {0}?", pod.Name),
                    Localizer.Format(
                        "msg.kubernetes.addDebugContainerMessage",
                        "{0}'s image has no shell or tar for the debugger. A debug container of {1} can run it beside {0}, sharing its processes. It stays in the pod until the pod is recreated, and later attaches use it again.",
                        container,
                        image),
                    Localizer.Get("msg.kubernetes.addDebugContainer", "Add Debug Container"),
                    danger: false,
                    details: null).ConfigureAwait(true))
                {
                    return false;
                }

                task = Workbench.Progress.Begin(Localizer.Format("msg.kubernetes.startingDebugContainer", "Starting a debug container in {0}…", pod.Name), "Kubernetes", cancel.Cancel);
                string name;
                try
                {
                    name = await KubeDebug.DebugContainerAsync(kubectl, context, pod, container, image, new Progress<string>(line => DebugLog.AppendLine(line)), cancel.Token).ConfigureAwait(true);
                }
                finally
                {
                    task.End();
                }

                DebugLog.AppendLine(Localizer.Format("msg.kubernetes.usingDebugContainer", "Debugging {0} from its debug container {1}.", container, name));
                target = target with { Container = name, DebugContainerFor = container };
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is KubectlException or InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.kubernetes.couldntAttach", "Couldn't attach the debugger in {0}: {1}", pod?.Name ?? context ?? "Kubernetes", ex.Message));
            return false;
        }

        return await AttachToRemoteAsync(target, processName: null).ConfigureAwait(true);
    }

    /// <summary>The pods of the Kubernetes window's context and namespace (else kubectl's current context, every namespace), the running ones, to pick one.</summary>
    private async Task<(string? Context, KubeResource? Pod)> PickPodAsync(Kubectl kubectl, string? context)
    {
        var window = KubernetesWindow;
        var ns = context is null ? window.NamespaceScope : null;
        context ??= window.Context ?? (await kubectl.ConfigAsync(CancellationToken.None).ConfigureAwait(true)).Current;
        if (context is null)
        {
            Workbench.Notifications.Error(Localizer.Get("msg.kubernetes.noContextToDebug", "There is no Kubernetes context to debug in: your kubeconfig has none. Add one, or set 'kubernetes.kubectl' to the kubectl that has it."));
            return (null, null);
        }

        var listing = Localizer.Format("msg.kubernetes.listingPods", "Listing the pods of {0}…", context);
        StatusBar.ShowMessage(listing, TimeSpan.FromSeconds(10));
        IReadOnlyList<KubeResource> pods;
        try
        {
            pods = await kubectl.ListAsync(context, ns, KubeKinds.BuiltIn.First(k => k.IsPod), CancellationToken.None).ConfigureAwait(true);
        }
        finally
        {
            // Listed (or failed): the message would otherwise stay under the picker for its whole timeout.
            if (StatusBar.Message == listing)
            {
                StatusBar.ClearMessage();
            }
        }

        var running = pods.Where(p => p.Status.StartsWith("Running", StringComparison.Ordinal)).ToList();
        if (running.Count == 0)
        {
            StatusBar.ShowMessage(
                ns is null
                    ? Localizer.Format("msg.kubernetes.noRunningPods", "No pod is running in {0}.", context)
                    : Localizer.Format("msg.kubernetes.noRunningPodsIn", "No pod is running in {0} ({1}).", ns, context),
                TimeSpan.FromSeconds(5));
            return (null, null);
        }

        var items = running.Select(p => new QuickPickItem(p.Name)
        {
            Tag = p,
            Detail = string.Join(" · ", new[] { p.Namespace, string.Join(", ", p.Containers), p.Status }.Where(s => s is { Length: > 0 })),
        }).ToList();
        return await Palette.ShowAsync(items, Localizer.Format("msg.kubernetes.attachInAPod", "Attach to a process in a pod of {0}", context)).ConfigureAwait(true) is { Tag: KubeResource picked }
            ? (context, picked)
            : (null, null);
    }

    /// <summary>The pod's only container, else the one picked.</summary>
    private async Task<string?> PickPodContainerAsync(KubeResource pod)
    {
        switch (pod.Containers.Count)
        {
            case 0:
                throw new KubectlException(Localizer.Format("msg.kubernetes.podHasNoContainers", "{0} has no containers.", pod.Name));
            case 1:
                return pod.Containers[0];
        }

        var items = pod.Containers.Select(c => new QuickPickItem(c) { Tag = c }).ToList();
        return await Palette.ShowAsync(items, Localizer.Format("msg.kubernetes.pickContainer", "The container of {0} to debug in", pod.Name)).ConfigureAwait(true) is { Tag: string container }
            ? container
            : null;
    }
}
