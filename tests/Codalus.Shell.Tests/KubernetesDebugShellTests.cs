using System.Text.Json;
using Avalonia.Headless.XUnit;
using Codalus.Shell.ViewModels;
using Codalus.Tests;
using Codalus.Workbench.Kubernetes;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Tests;

/// <summary>
/// Attach Debugger in a pod (M79c, ADR 0143), in the shell, against the stand-in kubectl: from the Kubernetes window
/// and from Debug → Attach to a process on…; a container with a shell goes straight to its processes, one without gets
/// a debug container after a confirmation (a production context's asks for its name), and the next attach uses it
/// again. The stand-in's exec runs here, so the process picker lists this machine's processes; the attach itself, from
/// a debug container, is RemoteTests' (two local containers).
/// </summary>
public sealed class KubernetesDebugShellTests
{
    private static async Task<(ShellFixture Fixture, FakeKubectl Fake)> OpenAsync(params string[] production)
    {
        var f = ShellFixture.Create();
        var fake = new FakeKubectl();
        foreach (var (name, value) in fake.Environment)
        {
            f.Shell.KubectlEnvironment[name] = value;
        }

        await f.Shell.Workbench.Settings.SetAsync(Kubectl.ToolSetting, fake.Setting, SettingScope.User, CancellationToken.None);
        if (production.Length > 0)
        {
            await f.Shell.Workbench.Settings.SetAsync(Kubectl.ProductionContextsSetting, JsonSerializer.SerializeToElement(production, Codalus.Shell.Docking.ShellJsonContext.Default.StringArray), SettingScope.User, CancellationToken.None);
        }

        await f.Shell.ShowKubernetesAsync();
        var vm = f.Shell.KubernetesWindow;
        await ShellFixture.PumpUntil(() => !vm.IsBusy && vm.Resources.Count > 0, describe: () => $"status {vm.Status}");
        vm.Kind = vm.Groups.SelectMany(g => g.Kinds).Single(k => k.Kind.Resource == "pods");
        await ShellFixture.PumpUntil(() => !vm.IsBusy && vm.Resources.Count > 0 && vm.Resources.All(r => r.Resource.Kind.IsPod), describe: () => $"status {vm.Status}");
        return (f, fake);
    }

    private static string Describe(ShellFixture f, FakeKubectl fake) =>
        string.Join(" | ", f.Shell.Workbench.Notifications.Items.Select(n => n.Message)) + " | " + f.Shell.StatusBar.DisplayMessage + " | " + string.Join(" | ", fake.Commands);

    private static int DebugCommands(FakeKubectl fake) => fake.Commands.Count(c => c.Contains(" debug ", StringComparison.Ordinal));

    [AvaloniaFact]
    public async Task A_pod_without_a_shell_gets_a_debug_container_once_and_its_processes_are_listed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in kubectl's exec runs sh here (Linux and macOS).");
        var (f, fake) = await OpenAsync();
        await using var _ = f;
        using var __ = fake;
        var vm = f.Shell.KubernetesWindow;
        vm.Selected = vm.Resources.Single(r => r.Name == "api-58f6c9d7b-k4w2n");
        Assert.True(vm.IsPod);

        var attach = vm.AttachDebuggerAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen, describe: () => Describe(f, fake));
        Assert.Contains("api", f.Shell.Dialogs.Title, StringComparison.Ordinal);
        Assert.Contains(KubeDebug.DefaultImage, f.Shell.Dialogs.Message, StringComparison.Ordinal);
        Assert.Contains("until the pod is recreated", f.Shell.Dialogs.Message, StringComparison.Ordinal);
        Assert.False(f.Shell.Dialogs.HasInput); // not production: no name to type
        f.Shell.Dialogs.Accept();

        // The debug container runs: the processes it shares are listed, named after the app's container.
        await ShellFixture.PumpUntil(() => f.Shell.Palette.IsOpen, describe: () => Describe(f, fake));
        Assert.Contains("pod api-58f6c9d7b-k4w2n/api (kind-dev)", f.Shell.Palette.Placeholder, StringComparison.Ordinal);
        Assert.Equal(1, DebugCommands(fake));
        var debug = fake.Commands.Single(c => c.Contains(" debug ", StringComparison.Ordinal));
        Assert.Contains("--target=api", debug, StringComparison.Ordinal);
        Assert.Contains("--profile=general", debug, StringComparison.Ordinal);
        f.Shell.Palette.Cancel();
        await attach;

        // The next attach takes the same debug container, without asking again.
        attach = vm.AttachDebuggerAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Palette.IsOpen, describe: () => Describe(f, fake));
        Assert.False(f.Shell.Dialogs.IsOpen);
        Assert.Equal(1, DebugCommands(fake));
        f.Shell.Palette.Cancel();
        await attach;
    }

    [AvaloniaFact]
    public async Task A_debug_container_in_a_production_context_asks_for_its_name()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in kubectl's exec runs sh here (Linux and macOS).");
        var (f, fake) = await OpenAsync("kind-dev");
        await using var _ = f;
        using var __ = fake;
        var vm = f.Shell.KubernetesWindow;
        vm.Selected = vm.Resources.Single(r => r.Name == "api-58f6c9d7b-k4w2n");
        var attach = vm.AttachDebuggerAsync();
        var dialogs = f.Shell.Dialogs;
        await ShellFixture.PumpUntil(() => dialogs.IsOpen && dialogs.Icon == "shield", describe: () => Describe(f, fake));
        Assert.True(dialogs.HasInput);
        dialogs.Accept(); // nothing typed: refused, still open
        Assert.True(dialogs.IsOpen);
        dialogs.Cancel();
        await attach;
        Assert.Equal(0, DebugCommands(fake));
        Assert.False(f.Shell.Palette.IsOpen);
    }

    [AvaloniaFact]
    public async Task Attach_to_a_process_on_a_Kubernetes_pod_picks_the_pod_then_its_container()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in kubectl's exec runs sh here (Linux and macOS).");
        var (f, fake) = await OpenAsync();
        await using var _ = f;
        using var __ = fake;
        var attach = f.Shell.AttachToRemoteProcessAsync();
        var palette = f.Shell.Palette;
        await ShellFixture.PumpUntil(() => palette.IsOpen && palette.Rows.Any(r => r.Item.Tag is "kubernetes"));
        palette.Accept(palette.Rows.Single(r => r.Item.Tag is "kubernetes"));

        // The window's context and namespace; only running pods (the crash-looping worker isn't).
        await ShellFixture.PumpUntil(() => palette.IsOpen && palette.Rows.Any(r => r.Label == "api-58f6c9d7b-k4w2n"), describe: () => Describe(f, fake));
        Assert.Contains("kind-dev", palette.Placeholder, StringComparison.Ordinal);
        Assert.Equal(["api-58f6c9d7b-k4w2n", "postgres-0", "web-7d9c8b6f4-q9m4z", "web-7d9c8b6f4-x2k8p"], palette.Rows.Select(r => r.Label));
        Assert.Contains("web, metrics", palette.Rows.Single(r => r.Label == "web-7d9c8b6f4-x2k8p").Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Listing the pods", f.Shell.StatusBar.Message ?? "", StringComparison.Ordinal);
        palette.Accept(palette.Rows.Single(r => r.Label == "web-7d9c8b6f4-x2k8p"));

        // Two containers: which one. Its image has a shell: no debug container, its processes straight away.
        await ShellFixture.PumpUntil(() => palette.IsOpen && palette.Rows.Any(r => r.Label == "metrics"), describe: () => Describe(f, fake));
        palette.Accept(palette.Rows.Single(r => r.Label == "web"));
        await ShellFixture.PumpUntil(() => palette.IsOpen && palette.Placeholder.Contains("pod web-7d9c8b6f4-x2k8p/web (kind-dev)", StringComparison.Ordinal), describe: () => Describe(f, fake));
        Assert.False(f.Shell.Dialogs.IsOpen);
        Assert.Equal(0, DebugCommands(fake));
        Assert.Contains(fake.Commands, c => c.Contains("exec -i web-7d9c8b6f4-x2k8p --container=web -- sh -c", StringComparison.Ordinal));
        Assert.DoesNotContain("Listing the processes", f.Shell.StatusBar.Message ?? "", StringComparison.Ordinal);
        palette.Cancel();
        await attach;
    }

    [AvaloniaFact]
    public async Task A_debug_image_that_doesnt_pull_says_which_setting_to_change()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in kubectl's exec runs sh here (Linux and macOS).");
        var (f, fake) = await OpenAsync();
        await using var _ = f;
        using var __ = fake;
        await f.Shell.Workbench.Settings.SetAsync(KubeDebug.ImageSetting, JsonSerializer.SerializeToElement("contoso/missing:1", Codalus.Shell.Docking.ShellJsonContext.Default.String), SettingScope.User, CancellationToken.None);
        var vm = f.Shell.KubernetesWindow;
        vm.Selected = vm.Resources.Single(r => r.Name == "api-58f6c9d7b-k4w2n");
        var attach = vm.AttachDebuggerAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen, describe: () => Describe(f, fake));
        Assert.Contains("contoso/missing:1", f.Shell.Dialogs.Message, StringComparison.Ordinal);
        f.Shell.Dialogs.Accept();
        await attach;
        var error = Assert.Single(f.Shell.Workbench.Notifications.Items, n => n.Message.Contains("ErrImagePull", StringComparison.Ordinal));
        Assert.Contains(KubeDebug.ImageSetting, error.Message, StringComparison.Ordinal);
        Assert.False(f.Shell.Palette.IsOpen);
    }
}
