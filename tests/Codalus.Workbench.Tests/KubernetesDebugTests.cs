using Codalus.Tests;
using Codalus.Workbench.Debugging.Remote;
using Codalus.Workbench.Kubernetes;

namespace Codalus.Workbench.Tests;

/// <summary>
/// Debugging in a pod (M79c, ADR 0143) against the stand-in kubectl: the container's check (a shell and tar, or a
/// debug container), the debug container <c>kubectl debug --target</c> adds and its reuse, and the commands the
/// debugger runs through. The attach itself, from a debug container, is RemoteTests' (two local containers).
/// </summary>
public sealed class KubernetesDebugTests : IDisposable
{
    private readonly FakeKubectl _fake = new();

    public void Dispose() => _fake.Dispose();

    private Kubectl NewKubectl()
    {
        var kubectl = new Kubectl(_fake.Tool);
        foreach (var (name, value) in _fake.Environment)
        {
            kubectl.Environment[name] = value;
        }

        return kubectl;
    }

    private KubernetesPodTarget Pod(string pod, string container) =>
        new(_fake.Tool, "kind-dev", "shop", pod, container) { KubectlEnvironment = new Dictionary<string, string>(_fake.Environment) };

    private async Task<KubeResource> PodResourceAsync(string name) =>
        (await NewKubectl().ListAsync("kind-dev", "shop", KubeKinds.Find("pods")!, TestContext.Current.CancellationToken)).Single(p => p.Name == name);

    [Fact]
    public void A_pods_container_is_reached_through_kubectl_exec_in_its_context_and_namespace()
    {
        var (program, arguments) = new KubernetesPodTarget(["kubectl"], "kind-dev", "shop", "web-7d9c8b6f4-x2k8p", "web").Shell("echo hi");
        Assert.Equal("kubectl", program);
        Assert.Equal(["--context=kind-dev", "--namespace=shop", "exec", "-i", "web-7d9c8b6f4-x2k8p", "--container=web", "--", "sh", "-c", "echo hi"], arguments);
        var target = new KubernetesPodTarget(["wsl", "-d", "Ubuntu", "--exec", "kubectl"], null, "shop", "web-7d9c8b6f4-x2k8p", "web");
        Assert.Equal("wsl", target.Shell("true").Program);
        Assert.Equal("pod web-7d9c8b6f4-x2k8p/web", target.Display);
        Assert.Equal("/tmp/.codalus/netcoredbg", target.DebuggerHome);
        Assert.Equal(string.Empty, target.AdapterPrelude);
        Assert.Equal("exec /tmp/.codalus/netcoredbg/3/netcoredbg", target.DebuggerCommand("/tmp/.codalus/netcoredbg/3/netcoredbg"));
    }

    [Fact]
    public void From_a_debug_container_the_debugger_runs_in_the_apps_root_and_is_named_after_the_apps_container()
    {
        var target = new KubernetesPodTarget(["kubectl"], "kind-dev", "shop", "api-58f6c9d7b-k4w2n", "codalus-debug-a1b2c") { DebugContainerFor = "api" };
        Assert.Equal("pod api-58f6c9d7b-k4w2n/api (kind-dev)", target.Display);
        Assert.Contains("--container=codalus-debug-a1b2c", target.Shell("true").Arguments);

        var shared = target with { SharedProcess = 7, Home = "/proc/7/root/tmp/.codalus/netcoredbg" };
        Assert.Equal("exec chroot /proc/7/root /tmp/.codalus/netcoredbg/3/netcoredbg", shared.DebuggerCommand("/proc/7/root/tmp/.codalus/netcoredbg/3/netcoredbg"));
        Assert.Contains("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1", shared.AdapterPrelude, StringComparison.Ordinal);
        Assert.Equal(shared.Display, target.Display);

        // The adapter's command line: the prelude, then the debugger in the app's root, through the debug container.
        var adapter = RemoteShell.Adapter(shared, "/proc/7/root/tmp/.codalus/netcoredbg/3/netcoredbg");
        Assert.Equal("export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1; exec chroot /proc/7/root /tmp/.codalus/netcoredbg/3/netcoredbg --interpreter=vscode", adapter.Arguments[^1]);
    }

    [Fact]
    public async Task A_container_with_a_shell_is_ready_and_one_without_needs_a_debug_container()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in kubectl's exec runs sh here (Linux and macOS).");
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(KubeDebugReadiness.Ready, await KubeDebug.CheckAsync(Pod("web-7d9c8b6f4-x2k8p", "web"), ct));
        Assert.Equal(KubeDebugReadiness.NeedsDebugContainer, await KubeDebug.CheckAsync(Pod("api-58f6c9d7b-k4w2n", "api"), ct));

        // A container that isn't there is kubectl's error, not a debug container.
        var missing = await Assert.ThrowsAsync<KubectlException>(() => KubeDebug.CheckAsync(Pod("web-7d9c8b6f4-x2k8p", "nginx"), ct));
        Assert.Contains("container not found (\"nginx\")", missing.Message, StringComparison.Ordinal);
        Assert.Contains("pod web-7d9c8b6f4-x2k8p/nginx", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_image_without_a_shell_is_told_by_the_runtimes_words()
    {
        Assert.True(KubeDebug.NoShell("OCI runtime exec failed: exec failed: unable to start container process: exec: \"sh\": executable file not found in $PATH: unknown"));
        Assert.True(KubeDebug.NoShell("error: Internal error occurred: error executing command in container: failed to exec in container: sh: no such file or directory"));
        Assert.False(KubeDebug.NoShell("error: unable to upgrade connection: pod does not exist"));
        Assert.False(KubeDebug.NoShell("Error from server (Forbidden): pods \"web\" is forbidden: User \"dev\" cannot create resource \"pods/exec\""));
    }

    [Fact]
    public async Task A_debug_container_shares_the_apps_processes_and_is_used_again()
    {
        var ct = TestContext.Current.CancellationToken;
        var kubectl = NewKubectl();
        var pod = await PodResourceAsync("api-58f6c9d7b-k4w2n");
        var name = await KubeDebug.DebugContainerAsync(kubectl, "kind-dev", pod, "api", KubeDebug.Image(null), null, ct);
        Assert.StartsWith(KubeDebug.ContainerPrefix, name, StringComparison.Ordinal);
        var debug = Assert.Single(_fake.Commands, c => c.Contains(" debug ", StringComparison.Ordinal));
        Assert.Contains("--context=kind-dev", debug, StringComparison.Ordinal);
        Assert.Contains("--namespace=shop", debug, StringComparison.Ordinal);
        Assert.Contains("--target=api", debug, StringComparison.Ordinal);
        Assert.Contains("--profile=general", debug, StringComparison.Ordinal);
        Assert.Contains("--image=" + KubeDebug.DefaultImage, debug, StringComparison.Ordinal);
        Assert.EndsWith("-- sleep infinity", debug, StringComparison.Ordinal);

        // Ephemeral containers stay until the pod is recreated: the next attach takes the running one.
        Assert.Equal(name, await KubeDebug.DebugContainerAsync(kubectl, "kind-dev", pod, "api", KubeDebug.Image(null), null, ct));
        Assert.Single(_fake.Commands, c => c.Contains(" debug ", StringComparison.Ordinal));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(KubeDebugReadiness.Ready, await KubeDebug.CheckAsync(Pod("api-58f6c9d7b-k4w2n", name), ct));
        }
    }

    [Fact]
    public async Task A_debug_image_that_doesnt_pull_names_the_setting()
    {
        var ct = TestContext.Current.CancellationToken;
        var pod = await PodResourceAsync("api-58f6c9d7b-k4w2n");
        var failure = await Assert.ThrowsAsync<KubectlException>(() => KubeDebug.DebugContainerAsync(NewKubectl(), "kind-dev", pod, "api", "contoso/missing:1", null, ct));
        Assert.Contains("ErrImagePull", failure.Message, StringComparison.Ordinal);
        Assert.Contains(KubeDebug.ImageSetting, failure.Message, StringComparison.Ordinal);

        // It isn't taken again: a new one is added, of the image now set.
        var name = await KubeDebug.DebugContainerAsync(NewKubectl(), "kind-dev", pod, "api", KubeDebug.Image("  "), null, ct);
        Assert.Equal(2, _fake.Commands.Count(c => c.Contains(" debug ", StringComparison.Ordinal)));
        Assert.Contains(name, _fake.Commands.Last(c => c.Contains(" debug ", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_target_container_that_isnt_in_the_pod_is_kubectls_error()
    {
        var pod = await PodResourceAsync("api-58f6c9d7b-k4w2n");
        var failure = await Assert.ThrowsAsync<KubectlException>(() => KubeDebug.DebugContainerAsync(NewKubectl(), "kind-dev", pod, "web", KubeDebug.DefaultImage, null, TestContext.Current.CancellationToken));
        Assert.Contains("target container \"web\" not found", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task From_a_debug_container_the_process_is_made_ready_in_its_own_root()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "A process's root is in /proc on Linux.");
        var home = Path.Combine(Path.GetTempPath(), "codalus-pod-home-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var target = Pod("api-58f6c9d7b-k4w2n", "codalus-debug-a1b2c") with { DebugContainerFor = "api", Home = home };
            await KubeDebug.DebugContainerAsync(NewKubectl(), "kind-dev", await PodResourceAsync("api-58f6c9d7b-k4w2n"), "api", KubeDebug.DefaultImage, null, TestContext.Current.CancellationToken);
            target = target with { Container = _fake.Find("Pod", "api-58f6c9d7b-k4w2n")!["spec"]!["ephemeralContainers"]![0]!["name"]!.GetValue<string>() };

            // The stand-in's exec runs here: this test's own process is "the app".
            var self = Environment.ProcessId;
            var ready = (KubernetesPodTarget)await target.ForProcessAsync(new RemoteProcess(self, "dotnet", "dotnet test", true), TestContext.Current.CancellationToken);
            Assert.Equal(self, ready.SharedProcess);
            Assert.Equal($"/proc/{self}/root{home}", ready.DebuggerHome);
            Assert.True(Directory.Exists(home));

            // A process that isn't there says so.
            var gone = await Assert.ThrowsAsync<InvalidOperationException>(() => target.ForProcessAsync(new RemoteProcess(int.MaxValue, "dotnet", "dotnet", true), TestContext.Current.CancellationToken));
            Assert.Contains("aren't readable", gone.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(home))
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }
}
