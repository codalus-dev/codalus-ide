using System.Globalization;
using System.Text.Json.Nodes;
using Codalus.Workbench.Debugging.Remote;
using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Kubernetes;

/// <summary>
/// A container of a pod to debug in (M79c, ADR 0143), through <c>kubectl exec -i</c>: the debugger is copied into
/// it as into any container (a tar stream to <c>sh</c>), lists its processes from <c>/proc</c> and speaks DAP over
/// the exec's stdin and stdout. <see cref="DebugContainerFor"/> names the container whose processes it debugs when
/// this is a debug container that <c>kubectl debug --target</c> added beside it (an image without a shell).
/// </summary>
public sealed record KubernetesPodTarget(IReadOnlyList<string> Tool, string? Context, string Namespace, string Pod, string Container) : RemoteTarget
{
    /// <summary>The app's container, when <see cref="RemoteTarget"/> is a debug container that shares its processes; else null.</summary>
    public string? DebugContainerFor { get; init; }

    /// <summary>
    /// The process debugged from a debug container (set by <see cref="ForProcessAsync"/>). The debugger runs in that
    /// process's own root (<c>chroot /proc/&lt;id&gt;/root</c>), where the paths the runtime reports (its assemblies,
    /// its debugging libraries) and its pipes in <c>/tmp</c> and <c>/dev/shm</c> are where it says: a link into
    /// <c>/proc/&lt;id&gt;/root</c> isn't enough, as resolving it gives <c>/</c>. It's copied into that root's <c>/tmp</c>.
    /// </summary>
    public int? SharedProcess { get; init; }

    /// <summary>kubectl's variables (the stand-in's cluster in tests; a kubeconfig elsewhere).</summary>
    public IReadOnlyDictionary<string, string> KubectlEnvironment { get; init; } = new Dictionary<string, string>();

    public override string Display =>
        $"pod {Pod}/{DebugContainerFor ?? Container}" + (Context is { Length: > 0 } ? $" ({Context})" : string.Empty);

    public override IReadOnlyDictionary<string, string>? Variables => KubectlEnvironment;

    public override (string Program, IReadOnlyList<string> Arguments) Shell(string script) =>
        (Tool[0], [.. Tool.Skip(1), .. Kubectl.Scope(Context, Namespace), "exec", "-i", Pod, "--container=" + Container, "--", "sh", "-c", script]);

    /// <summary>In a pod, <c>HOME</c> may be unset or read-only: the debugger goes to <c>/tmp</c>, as in a container.</summary>
    protected override string DefaultHome => "/tmp/.codalus/netcoredbg";

    /// <summary>The shared process's root, as the debug container sees it; null in the app's own container.</summary>
    private string? Root => SharedProcess is { } id ? "/proc/" + id.ToString(CultureInfo.InvariantCulture) + "/root" : null;

    /// <summary>
    /// In the app's root, the debug container's variables aren't the app's: the debugger's own runtime runs without ICU,
    /// which the app's image may not have.
    /// </summary>
    public override string AdapterPrelude => Root is null ? string.Empty : "export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1; ";

    public override string DebuggerCommand(string path) =>
        Root is { } root && path.StartsWith(root + "/", StringComparison.Ordinal)
            ? "exec chroot " + root + " " + Build.WslLaunch.ShellQuote(path[root.Length..])
            : base.DebuggerCommand(path);

    public override async Task<RemoteTarget> ForProcessAsync(RemoteProcess process, CancellationToken cancellationToken)
    {
        if (DebugContainerFor is null)
        {
            return this;
        }

        var root = "/proc/" + process.Id.ToString(CultureInfo.InvariantCulture) + "/root";
        var home = root + DebuggerHome;
        var result = await RemoteShell.RunAsync(this, KubeDebug.ReadyScript(root, home), cancellationToken).ConfigureAwait(false);
        return result.Output.Contains("codalus-ready", StringComparison.Ordinal)
            ? this with { SharedProcess = process.Id, Home = home }
            : throw new InvalidOperationException(Localizer.Format(
                "msg.kubernetes.debugContainerCantReach",
                "The debug container can't run the debugger beside process {0}: {1}",
                process.Id.ToString(CultureInfo.InvariantCulture),
                RemoteShell.Trim(result.Error + result.Output)));
    }
}

/// <summary>What a pod's container has for the debugger: a shell and tar (it's copied in), or not (a debug container is needed).</summary>
public enum KubeDebugReadiness
{
    Ready,
    NeedsDebugContainer,
}

/// <summary>Debugging .NET in a pod (M79c, ADR 0143): the container's check, the debug container, and the links it needs.</summary>
public static class KubeDebug
{
    /// <summary>The setting with the debug container's image.</summary>
    public const string ImageSetting = "kubernetes.debugImage";

    /// <summary>
    /// The debug container's image by default: Microsoft's base of .NET's own images, with <c>sh</c>, <c>tar</c> and
    /// glibc for the debugger, on every architecture a cluster runs.
    /// </summary>
    public const string DefaultImage = "mcr.microsoft.com/dotnet/runtime-deps:10.0";

    /// <summary>The prefix of the debug containers the IDE adds; one still running for the same container is used again.</summary>
    public const string ContainerPrefix = "codalus-debug-";

    /// <summary>The image the setting names, else <see cref="DefaultImage"/>.</summary>
    public static string Image(string? setting) => setting?.Trim() is { Length: > 0 } image ? image : DefaultImage;

    /// <summary>
    /// Whether the debugger can run in <paramref name="target"/>'s container: it needs <c>sh</c> to be reached and
    /// <c>tar</c> to be copied in. Throws with kubectl's words when the container can't be reached at all (a pod that
    /// isn't running, a container that isn't there, no right to exec).
    /// </summary>
    public static async Task<KubeDebugReadiness> CheckAsync(KubernetesPodTarget target, CancellationToken cancellationToken)
    {
        var result = await RemoteShell.RunAsync(target, "echo codalus-sh; if command -v tar >/dev/null 2>&1 && command -v gzip >/dev/null 2>&1; then echo codalus-tar; fi", cancellationToken).ConfigureAwait(false);
        if (result.Output.Contains("codalus-sh", StringComparison.Ordinal))
        {
            return result.Output.Contains("codalus-tar", StringComparison.Ordinal) ? KubeDebugReadiness.Ready : KubeDebugReadiness.NeedsDebugContainer;
        }

        return NoShell(result.Error + result.Output)
            ? KubeDebugReadiness.NeedsDebugContainer
            : throw new KubectlException(Localizer.Format("msg.kubernetes.cantReachContainer", "Couldn't reach {0}: {1}", target.Display, new KubectlResult(result.ExitCode, result.Output, result.Error).Message));
    }

    /// <summary>Whether kubectl's error says the image has no <c>sh</c> (containerd's, CRI-O's and Docker's words).</summary>
    public static bool NoShell(string error) =>
        error.Contains("executable file not found", StringComparison.OrdinalIgnoreCase)
        || (error.Contains("no such file or directory", StringComparison.OrdinalIgnoreCase) && error.Contains("sh", StringComparison.Ordinal));

    /// <summary>
    /// A debug container beside <paramref name="container"/> that shares its processes: a running one the IDE added
    /// before for it (ephemeral containers stay in a pod until it's recreated), else a new one of
    /// <paramref name="image"/> (<c>kubectl debug --target --profile=general</c>, for ptrace), once it runs. Its name.
    /// </summary>
    public static async Task<string> DebugContainerAsync(Kubectl kubectl, string? context, KubeResource pod, string container, string image, IProgress<string>? progress, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        var json = await kubectl.GetAsync(context, pod, cancellationToken).ConfigureAwait(false);
        if (Running(json, container) is { } existing)
        {
            return existing;
        }

        var name = ContainerPrefix + Guid.NewGuid().ToString("N")[..5];
        progress?.Report(Localizer.Format("msg.kubernetes.addingDebugContainer", "Adding the debug container {0} ({1}) to {2}…", name, image, pod.Name));
        var added = await kubectl.RunAsync(
            [.. Kubectl.Scope(context, pod.Namespace), "debug", pod.Name, "--target=" + container, "--image=" + image, "--profile=general", "--container=" + name, "--", "sleep", "infinity"],
            cancellationToken).ConfigureAwait(false);
        if (!added.Succeeded)
        {
            throw new KubectlException(Localizer.Format("msg.kubernetes.couldntAddDebugContainer", "Couldn't add a debug container to {0}: {1}", pod.Name, added.Message));
        }

        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromMinutes(3));
        while (true)
        {
            json = await kubectl.GetAsync(context, pod, cancellationToken).ConfigureAwait(false);
            switch (State(json, name))
            {
                case ("running", _):
                    return name;
                case ("terminated", var reason):
                    throw new KubectlException(Localizer.Format("msg.kubernetes.debugContainerEnded", "The debug container {0} ended ({1}).", name, reason));
                case ("waiting", var reason) when reason is "ErrImagePull" or "ImagePullBackOff" or "InvalidImageName" or "CreateContainerError":
                    throw new KubectlException(Localizer.Format("msg.kubernetes.debugContainerImage", "The debug container {0} can't start ({1}): check its image, {3}, in the '{2}' setting.", name, reason, ImageSetting, image));
            }

            if (DateTime.UtcNow > until)
            {
                throw new KubectlException(Localizer.Format("msg.kubernetes.debugContainerSlow", "The debug container {0} didn't start in time; 'kubectl describe pod {1}' says why.", name, pod.Name));
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A running debug container the IDE added before for <paramref name="container"/> of <paramref name="pod"/>, or null.</summary>
    public static async Task<string?> ExistingAsync(Kubectl kubectl, string? context, KubeResource pod, string container, CancellationToken cancellationToken) =>
        Running(await kubectl.GetAsync(context, pod, cancellationToken).ConfigureAwait(false), container);

    /// <summary>The name of a running debug container the IDE added for <paramref name="container"/>, or null.</summary>
    public static string? Running(JsonObject pod, string container) =>
        (pod["spec"]?["ephemeralContainers"] as JsonArray)?.OfType<JsonObject>()
            .Where(c => KubeKinds.Str(c["targetContainerName"]) == container && KubeKinds.Str(c["name"]) is { } n && n.StartsWith(ContainerPrefix, StringComparison.Ordinal))
            .Select(c => KubeKinds.Str(c["name"])!)
            .FirstOrDefault(n => State(pod, n).State == "running");

    /// <summary>An ephemeral container's state (<c>running</c>, <c>waiting</c>, <c>terminated</c>, or empty before it has one) and its reason.</summary>
    public static (string State, string Reason) State(JsonObject pod, string name)
    {
        var status = (pod["status"]?["ephemeralContainerStatuses"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(s => KubeKinds.Str(s["name"]) == name);
        if (status?["state"] is not JsonObject state || state.Count == 0)
        {
            return (string.Empty, string.Empty);
        }

        var (key, value) = state.First();
        return (key, KubeKinds.Str(value?["reason"]) ?? string.Empty);
    }

    /// <summary>
    /// The script that checks a debug container can run the debugger in a process's root <paramref name="root"/>:
    /// <c>chroot</c> is there, and the debugger's folder <paramref name="home"/> in the root's <c>/tmp</c> can be written.
    /// </summary>
    public static string ReadyScript(string root, string home) => $$"""
        if [ ! -d "{{root}}/tmp" ]; then echo "its files aren't readable from here, or it has no /tmp" >&2; exit 1; fi
        if ! command -v chroot >/dev/null 2>&1; then echo "the debug image has no chroot: set '{{ImageSetting}}' to one that has" >&2; exit 1; fi
        if ! mkdir -p "{{home}}" 2>/dev/null; then echo "its /tmp is read-only: mount a writable volume there (an emptyDir)" >&2; exit 1; fi
        echo codalus-ready
        """;
}
