using System.Diagnostics;
using System.Text.Json;
using Avalonia.VisualTree;
using Codalus.Platform;
using Codalus.Shell.Views;
using Codalus.Workbench.Kubernetes;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// M79a's smoke step: the Kubernetes window (ADR 0143) in the app as it ships, on the tests' stand-in kubectl
/// (tests/Codalus.Kubectl.Fake) and its cluster file, built from the repository by the step and run by <c>dotnet</c>: no
/// cluster, no network. The kubectl client's JSON, the YAML writer and the window's compiled bindings run Native AOT here.
/// </summary>
internal sealed partial class SmokeTest
{
    private async Task KubernetesStepAsync()
    {
        var kubectl = await BuildStandInKubectlAsync().ConfigureAwait(true);
        var cluster = Path.Combine(Work, "kubectl-cluster.json");
        File.Copy(Path.Combine(Path.GetDirectoryName(kubectl)!, "cluster.json"), cluster, overwrite: true);
        var settings = shell.Workbench.Settings;
        var vm = shell.KubernetesWindow;
        shell.KubectlEnvironment["CODALUS_FAKE_KUBECTL_CLUSTER"] = cluster;
        shell.KubectlEnvironment["CODALUS_FAKE_KUBECTL_LOG"] = Path.Combine(Work, "kubectl-commands.log");
        try
        {
            await settings.SetAsync(Kubectl.ToolSetting, "dotnet \"" + kubectl + "\"", SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await shell.ShowKubernetesAsync().ConfigureAwait(true);
            await WaitAsync(() => window.GetVisualDescendants().OfType<KubernetesView>().Any(), "the Kubernetes window opens").ConfigureAwait(true);
            await WaitAsync(() => !vm.IsBusy && vm.Resources.Count > 0, () => $"the current context's resources are listed ({vm.Status})", 60).ConfigureAwait(true);
            Check(vm.Context == "kind-dev" && vm.Namespace == "shop", $"kubectl's current context and its namespace are shown ({vm.Context}, {vm.Namespace})");

            // Pods with their health, and a pod's followed log.
            vm.Kind = vm.Groups.SelectMany(g => g.Kinds).Single(k => k.Kind.Resource == "pods");
            await WaitAsync(() => !vm.IsBusy && vm.Resources.Count > 0 && vm.Resources.All(r => r.Resource.Kind.IsPod), () => $"the pods are listed ({vm.Status})").ConfigureAwait(true);
            Check(vm.Resources.Any(r => r.IsFailed && r.Detail.Contains("CrashLoopBackOff", StringComparison.Ordinal)), "a crashing pod says so, in red");
            vm.Selected = vm.Resources.First(r => r.Name.StartsWith("web-", StringComparison.Ordinal));
            vm.Tab = 2;
            await WaitAsync(() => vm.Logs.Contains("follow line", StringComparison.Ordinal), () => $"the pod's log is followed ({vm.Logs.Length} characters)", 30).ConfigureAwait(true);
            Screenshot("smoke-test-kubernetes.png");

            // A resource's YAML, written by the IDE from kubectl's JSON (no managedFields).
            vm.Kind = vm.Groups.SelectMany(g => g.Kinds).Single(k => k.Kind.Resource == "deployments");
            await WaitAsync(() => !vm.IsBusy && vm.Resources.Any(r => r.Name == "web"), "the deployments are listed").ConfigureAwait(true);
            vm.Selected = vm.Resources.Single(r => r.Name == "web");
            vm.Tab = 1;
            await WaitAsync(() => vm.Yaml.Contains("kind: Deployment", StringComparison.Ordinal), () => $"the deployment's YAML shows ({vm.Yaml.Length} characters)").ConfigureAwait(true);
            Check(!vm.Yaml.Contains("managedFields", StringComparison.Ordinal), "the YAML leaves managedFields out");

            // A production context: the red banner.
            vm.Context = "prod-westeurope";
            await WaitAsync(() => !vm.IsBusy && vm.Resources.Count > 0, () => $"the production context's resources are listed ({vm.Status})").ConfigureAwait(true);
            await vm.ToggleProductionAsync().ConfigureAwait(true);
            await WaitAsync(() => vm.IsProduction, "the context is marked as production").ConfigureAwait(true);
            await SettleAsync().ConfigureAwait(true);
            Screenshot("smoke-test-kubernetes-production.png");
            await vm.ToggleProductionAsync().ConfigureAwait(true);
            await WaitAsync(() => !vm.IsProduction, "the context isn't production any more").ConfigureAwait(true);
        }
        finally
        {
            vm.StopFollowing();
            shell.KubectlEnvironment.Clear();
            await settings.SetAsync(Kubectl.ToolSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(Kubectl.ProductionContextsSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            shell.Layout.CloseToolWindow(Codalus.Shell.ViewModels.KubernetesViewModel.ToolWindowId);
        }
    }

    /// <summary>Builds the stand-in kubectl from the repository into the work folder and returns its assembly.</summary>
    private async Task<string> BuildStandInKubectlAsync()
    {
        var project = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(samples))!, "tests", "Codalus.Kubectl.Fake", "Codalus.Kubectl.Fake.csproj");
        Check(File.Exists(project), $"the stand-in kubectl's project is at {project}");
        var output = Path.Combine(Work, "kubectl-stand-in");
        var start = new ProcessStartInfo("dotnet", ["build", project, "-c", "Release", "-o", output, "-nologo", "-v", "q"])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        ToolTelemetry.OptOut(start.Environment); // ADR 0098: no telemetry from the tools the IDE runs
        using var process = Process.Start(start) ?? throw new SmokeFailure("dotnet build didn't start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            ProcessTree.Kill(process);
            throw new SmokeFailure("Building the stand-in kubectl took over 5 minutes.");
        }

        var dll = Path.Combine(output, "codalus-fake-kubectl.dll");
        Check(process.ExitCode == 0 && File.Exists(dll), $"the stand-in kubectl builds (exit {process.ExitCode}): {await stdout.ConfigureAwait(true)}{await stderr.ConfigureAwait(true)}");
        return dll;
    }
}
