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

            // The website's picture: the pods with the crashing one, picked in the tree, and what Describe says of it.
            var tree = window.GetVisualDescendants().OfType<KubernetesView>().First().GetVisualDescendants().OfType<Avalonia.Controls.TreeView>().First();
            tree.SelectedItem = vm.Kind;
            vm.Selected = vm.Resources.First(r => r.IsFailed);
            vm.Tab = 0;
            await WaitAsync(() => vm.Describe.Length > 0, "the crashing pod is described", 30).ConfigureAwait(true);
            await WebsiteScreenshotAsync("smoke-test-kubernetes-pods.png", Codalus.Shell.ViewModels.KubernetesViewModel.ToolWindowId, 0.7, wide: true).ConfigureAwait(true);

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

    /// <summary>
    /// M79c's smoke step: Attach Debugger on a pod whose image has no shell (the stand-in cluster's chiseled api pod):
    /// the debug container's confirmation, <c>kubectl debug --target --profile=general</c>, and the processes it shares
    /// in the picker, named after the app's container. The stand-in's exec runs the scripts here with <c>sh</c>.
    /// </summary>
    private async Task KubernetesDebugStepAsync()
    {
        var kubectl = await BuildStandInKubectlAsync().ConfigureAwait(true);
        var cluster = Path.Combine(Work, "kubectl-debug-cluster.json");
        File.Copy(Path.Combine(Path.GetDirectoryName(kubectl)!, "cluster.json"), cluster, overwrite: true);
        var log = Path.Combine(Work, "kubectl-debug-commands.log");
        var settings = shell.Workbench.Settings;
        var vm = shell.KubernetesWindow;
        shell.KubectlEnvironment["CODALUS_FAKE_KUBECTL_CLUSTER"] = cluster;
        shell.KubectlEnvironment["CODALUS_FAKE_KUBECTL_LOG"] = log;
        Task? attach = null;
        try
        {
            await settings.SetAsync(Kubectl.ToolSetting, "dotnet \"" + kubectl + "\"", SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await shell.ShowKubernetesAsync().ConfigureAwait(true);
            vm.Context = "kind-dev";
            await WaitAsync(() => !vm.IsBusy && vm.Resources.Count > 0, () => $"the current context's resources are listed ({vm.Status})", 60).ConfigureAwait(true);
            vm.Kind = vm.Groups.SelectMany(g => g.Kinds).Single(k => k.Kind.Resource == "pods");
            await WaitAsync(() => !vm.IsBusy && vm.Resources.Any(r => r.Name == "api-58f6c9d7b-k4w2n"), () => $"the pods are listed ({vm.Status})").ConfigureAwait(true);
            vm.Selected = vm.Resources.Single(r => r.Name == "api-58f6c9d7b-k4w2n");
            Check(vm.IsPod, "Attach Debugger is offered for a pod");

            attach = vm.AttachDebuggerAsync();
            await WaitAsync(() => shell.Dialogs.IsOpen, () => "the debug container is asked for (" + string.Join(" | ", shell.Workbench.Notifications.Items.Select(n => n.Message)) + ")", 60).ConfigureAwait(true);
            Check(shell.Dialogs.Message.Contains(KubeDebug.DefaultImage, StringComparison.Ordinal), "the confirmation names the debug image: " + shell.Dialogs.Message);
            await SettleAsync().ConfigureAwait(true);
            Screenshot("smoke-test-kubernetes-debug-container.png");
            shell.Dialogs.Accept();

            await WaitAsync(() => shell.Palette.IsOpen && shell.Palette.Rows.Count > 0, () => "the debug container's processes are listed (" + string.Join(" | ", shell.Workbench.Notifications.Items.Select(n => n.Message)) + ")", 60).ConfigureAwait(true);
            Check(shell.Palette.Placeholder.Contains("pod api-58f6c9d7b-k4w2n/api (kind-dev)", StringComparison.Ordinal), "the picker names the pod and the app's container: " + shell.Palette.Placeholder);
            var debug = File.ReadAllLines(log).SingleOrDefault(l => l.Contains(" debug ", StringComparison.Ordinal)) ?? string.Empty;
            Check(debug.Contains("--target=api", StringComparison.Ordinal) && debug.Contains("--profile=general", StringComparison.Ordinal), "kubectl debug shares the app's processes with ptrace: " + debug);
            await SettleAsync().ConfigureAwait(true);
            Screenshot("smoke-test-kubernetes-attach.png");
        }
        finally
        {
            if (shell.Palette.IsOpen)
            {
                shell.Palette.Cancel();
            }

            if (shell.Dialogs.IsOpen)
            {
                shell.Dialogs.Cancel();
            }

            if (attach is not null)
            {
                await attach.ConfigureAwait(true);
            }

            shell.KubectlEnvironment.Clear();
            await settings.SetAsync(Kubectl.ToolSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            shell.Layout.CloseToolWindow(Codalus.Shell.ViewModels.KubernetesViewModel.ToolWindowId);
        }
    }

    /// <summary>
    /// M79b's smoke step: a custom resource checked against the cluster's own schemas, read through the stand-in kubectl's
    /// <c>get --raw</c>; and Render, the stand-in's <c>helm template</c> opened read-only with its problem at its template
    /// in the Error List. The markup host's bundled Kubernetes schemas and its YAML documents run as shipped.
    /// </summary>
    private async Task KubernetesManifestsStepAsync()
    {
        var kubectl = await BuildStandInKubectlAsync().ConfigureAwait(true);
        var cluster = Path.Combine(Work, "kubectl-manifests-cluster.json");
        File.Copy(Path.Combine(Path.GetDirectoryName(kubectl)!, "cluster.json"), cluster, overwrite: true);
        var settings = shell.Workbench.Settings;
        var vm = shell.KubernetesWindow;
        shell.KubectlEnvironment["CODALUS_FAKE_KUBECTL_CLUSTER"] = cluster;
        var tool = "dotnet \"" + kubectl + "\"";
        var folder = Path.Combine(Work, "kubernetes-manifests");
        Directory.CreateDirectory(folder);
        try
        {
            await settings.SetAsync(Kubectl.ToolSetting, tool, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(KubeRender.HelmSetting, tool + " helm", SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            vm.Context = "kind-dev"; // the cluster that has the custom resource
            await WaitAsync(() => !vm.IsBusy, () => $"the Kubernetes window has read kind-dev ({vm.Status})", 60).ConfigureAwait(true);

            // A custom resource only the cluster knows: its schemas are read when the manifest opens, then it's checked.
            var widget = Path.Combine(folder, "widget.yaml");
            await File.WriteAllTextAsync(widget, "apiVersion: contoso.example/v1\nkind: Widget\nmetadata:\n  name: front-door\nspec:\n  size: large\n  colour: red\n").ConfigureAwait(true);
            await shell.OpenFileAsync(widget).ConfigureAwait(true);
            await WaitAsync(() => shell.Languages.Diagnostics.For(widget).Any(d => d.Message.Contains("colour", StringComparison.Ordinal)),
                () => "the cluster's Widget schema flags the unknown field (" + string.Join(" | ", shell.Languages.Diagnostics.For(widget).Select(d => d.Message)) + ")", 90).ConfigureAwait(true);
            Check(!shell.Languages.Diagnostics.For(widget).Any(d => d.Message.Contains("size", StringComparison.Ordinal)), "the cluster's int-or-string field takes a string");

            // Render: a chart with the production values, whose replicas aren't a number.
            var chart = Path.Combine(folder, "shop");
            Directory.CreateDirectory(Path.Combine(chart, "templates"));
            await File.WriteAllTextAsync(Path.Combine(chart, "Chart.yaml"), "apiVersion: v2\nname: shop\nversion: 0.1.0\n").ConfigureAwait(true);
            await File.WriteAllTextAsync(Path.Combine(chart, "values.yaml"), "replicas: 2\n").ConfigureAwait(true);
            await File.WriteAllTextAsync(Path.Combine(chart, "values-prod.yaml"), "replicas: many\n").ConfigureAwait(true);
            var template = Path.Combine(chart, "templates", "deployment.yaml");
            await File.WriteAllTextAsync(template, "apiVersion: apps/v1\nkind: Deployment\nmetadata:\n  name: {{ .Release.Name }}-web\nspec:\n  replicas: {{ .Values.replicas }}\n  selector:\n    matchLabels:\n      app: web\n  template:\n    metadata:\n      labels:\n        app: web\n    spec:\n      containers:\n        - name: web\n          image: contoso/web:1.0\n").ConfigureAwait(true);
            await shell.RenderKubernetesAsync(Path.Combine(chart, "values-prod.yaml")).ConfigureAwait(true);
            Check(shell.ActiveEditor is { Model.IsReadOnly: true } rendered && shell.IsKubernetesRender(rendered.Model.Path!), "what Helm rendered opens read-only");
            await WaitAsync(() => shell.ErrorList.LiveRows(ShellHost.HelmErrorSource).Any(r => r.Path == template && r.Line == 6),
                () => "the Error List shows the rendered problem at its template (" + string.Join(" | ", shell.ErrorList.LiveRows(ShellHost.HelmErrorSource).Select(r => $"{r.File}:{r.Line} {r.Description}")) + ")", 90).ConfigureAwait(true);
            shell.Layout.ShowToolWindow(ViewModels.ErrorListViewModel.ToolWindowId, focus: false);
            await SettleAsync().ConfigureAwait(true);
            Screenshot("smoke-test-kubernetes-render.png");
        }
        finally
        {
            shell.KubectlEnvironment.Clear();
            await settings.SetAsync(Kubectl.ToolSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(KubeRender.HelmSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            shell.Layout.CloseDocuments([.. shell.Layout.Documents]);
        }
    }

    private Task<string> BuildStandInKubectlAsync() => BuildStandInAsync("kubectl", "Codalus.Kubectl.Fake");

    /// <summary>Builds a stand-in tool (tests/&lt;project&gt;) from the repository into the work folder and returns its assembly.</summary>
    private async Task<string> BuildStandInAsync(string tool, string name)
    {
        var project = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(samples))!, "tests", name, name + ".csproj");
        Check(File.Exists(project), $"the stand-in {tool}'s project is at {project}");
        var output = Path.Combine(Work, tool + "-stand-in");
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
            throw new SmokeFailure($"Building the stand-in {tool} took over 5 minutes.");
        }

        var dll = Path.Combine(output, $"codalus-fake-{tool}.dll");
        Check(process.ExitCode == 0 && File.Exists(dll), $"the stand-in {tool} builds (exit {process.ExitCode}): {await stdout.ConfigureAwait(true)}{await stderr.ConfigureAwait(true)}");
        return dll;
    }
}
