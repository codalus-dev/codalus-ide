using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Tests;
using Codalus.Workbench.Ai.Ide;
using Codalus.Workbench.Kubernetes;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Tests;

/// <summary>
/// The Kubernetes window in the shell (M79a, ADR 0143, D72), against the stand-in kubectl and its cluster: the contexts
/// and resources listed, the production guard (a red banner, and every change asks for the context's name), Apply to
/// Cluster (the cluster's dry run and its diff before anything changes), and the agents' tools (reads with secrets
/// redacted; changes asked every time, a production context's with its name).
/// </summary>
public sealed class KubernetesShellTests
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
        return (f, fake);
    }

    private static async Task ListAsync(KubernetesViewModel vm, string resource)
    {
        vm.Kind = vm.Groups.SelectMany(g => g.Kinds).Single(k => k.Kind.Resource == resource);
        await ShellFixture.PumpUntil(() => !vm.IsBusy && vm.Resources.Count > 0 && vm.Resources.All(r => r.Resource.Kind.Resource == resource), describe: () => $"status {vm.Status}");
    }

    private static async Task SelectAsync(KubernetesViewModel vm, string name)
    {
        vm.Selected = vm.Resources.Single(r => r.Name == name);
        await ShellFixture.PumpUntil(() => vm.Describe.Length > 0);
    }

    private static Task<IdeToolResult> CallAsync(ShellFixture f, string tool, string json) =>
        f.Shell.IdeToolAsync(tool, JsonElement.Parse(json), "Claude", CancellationToken.None);

    private static void Click(DialogViewModel dialogs, string label) =>
        Assert.Single(dialogs.Buttons, b => b.Label == label).Command.Execute(null);

    /// <summary>
    /// A window loaded with no usable kubectl ("kubectl wasn't found", or another kubectl's empty kubeconfig) loads again
    /// when <c>kubernetes.kubectl</c> changes, without a Refresh: the smoke test's gallery opened it with the runner's
    /// own kubectl first, and its Kubernetes step then waited on a window that never read the stand-in (Linux CI, run
    /// 50815230798). A user who sets the path after the window said kubectl wasn't found sees the same.
    /// </summary>
    [AvaloniaFact]
    public async Task Changing_the_kubectl_setting_loads_the_window_again()
    {
        var f = ShellFixture.Create();
        await using var _ = f;
        var fake = new FakeKubectl();
        foreach (var (name, value) in fake.Environment)
        {
            f.Shell.KubectlEnvironment[name] = value;
        }

        await f.Shell.Workbench.Settings.SetAsync(Kubectl.ToolSetting, "codalus-no-such-kubectl", SettingScope.User, CancellationToken.None);
        await f.Shell.ShowKubernetesAsync();
        var vm = f.Shell.KubernetesWindow;
        await ShellFixture.PumpUntil(() => !vm.IsBusy && vm.Status?.Contains(Kubectl.ToolSetting, StringComparison.Ordinal) == true, describe: () => $"status {vm.Status}");
        Assert.Empty(vm.Resources);

        await f.Shell.Workbench.Settings.SetAsync(Kubectl.ToolSetting, fake.Setting, SettingScope.User, CancellationToken.None);
        await ShellFixture.PumpUntil(() => !vm.IsBusy && vm.Resources.Count > 0, describe: () => $"status {vm.Status}");
        Assert.Equal("kind-dev", vm.Context);
    }

    /// <summary>
    /// The kinds' tree trims a long kind (PersistentVolumeClaim) to its column, with the resource in the tooltip: it
    /// scrolled sideways, so the name was cut at the column's edge with no ellipsis (QA, M79a).
    /// </summary>
    [AvaloniaFact]
    public async Task The_kinds_tree_trims_its_rows_instead_of_scrolling_sideways()
    {
        var (f, fake) = await OpenAsync();
        await using var _ = f;
        using var __ = fake;
        var tool = f.Shell.Layout.ShowToolWindow(KubernetesViewModel.ToolWindowId, focus: false) ?? throw new InvalidOperationException("no Kubernetes window");
        var window = new Avalonia.Controls.Window { Width = 900, Height = 900, Content = new Avalonia.Controls.ContentControl { Content = tool } };
        window.Show();
        try
        {
            await ShellFixture.PumpUntil(() => window.GetVisualDescendants().OfType<Avalonia.Controls.TreeViewItem>().Count() > 10);
            ShellFixture.Pump();
            ShellFixture.Pump();
            var tree = window.GetVisualDescendants().OfType<Avalonia.Controls.TreeView>().Single(t => t.Name == "KindTree");
            Assert.DoesNotContain(tree.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>(), p => p.CanHorizontallyScroll);
            var problems = PolishTests.Clipped(tree).ToList();
            Assert.True(problems.Count == 0, "Text cut off in the kinds' tree:\n" + string.Join('\n', problems));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_window_lists_the_current_contexts_resources_and_their_health()
    {
        var (f, fake) = await OpenAsync();
        await using var _ = f;
        using var __ = fake;
        var vm = f.Shell.KubernetesWindow;

        Assert.Equal(["kind-dev", "prod-westeurope", "offline"], vm.Contexts);
        Assert.Equal("kind-dev", vm.Context);
        Assert.Equal("shop", vm.Namespace);
        Assert.False(vm.IsProduction);

        await ListAsync(vm, "pods");
        var worker = vm.Resources.Single(r => r.Name.StartsWith("worker-", StringComparison.Ordinal));
        Assert.True(worker.IsFailed);
        Assert.Contains("CrashLoopBackOff", worker.Detail, StringComparison.Ordinal);
        Assert.True(vm.Resources.Single(r => r.Name == "postgres-0").IsOk);

        await ListAsync(vm, "deployments");
        Assert.Equal(["web", "worker"], vm.Resources.Select(r => r.Name).Order(StringComparer.Ordinal));

        // Nothing selected: the details say what to do. Nothing matches the filter, or nothing of the kind: the list
        // says so itself, not the window's status line above everything (QA, M79a).
        Assert.NotNull(vm.DetailsPlaceholder);
        vm.Filter = "zzz";
        Assert.Empty(vm.Resources);
        Assert.Contains("zzz", vm.ListMessage, StringComparison.Ordinal);
        Assert.Null(vm.Status);
        vm.Filter = string.Empty;
        Assert.Null(vm.ListMessage);
        vm.Selected = vm.Resources[0];
        Assert.Null(vm.DetailsPlaceholder);
        vm.Kind = vm.Groups.SelectMany(g => g.Kinds).Single(k => k.Kind.Resource == "daemonsets");
        await ShellFixture.PumpUntil(() => !vm.IsBusy && vm.ListMessage is not null, describe: () => $"status {vm.Status}");
        Assert.Equal("No DaemonSet in shop.", vm.ListMessage);
        Assert.Null(vm.Status);
        await ListAsync(vm, "deployments");
        Assert.Null(vm.ListMessage);

        // A custom resource's kind comes from the cluster's CRDs.
        Assert.Contains(vm.Groups.Single(g => g.Category == KubeKinds.CustomResources).Kinds, k => k.Kind.Kind == "Certificate");

        // A context that doesn't answer says so, and why.
        vm.Context = "offline";
        await ShellFixture.PumpUntil(() => !vm.IsBusy && vm.Status is not null);
        Assert.Contains("Unable to connect to the server", vm.Status, StringComparison.Ordinal);
        Assert.Empty(vm.Resources);

        // Nothing of the last context stays behind: its namespace in the title, its "none" in the list (QA, M79a).
        Assert.Null(vm.Namespace);
        Assert.Equal("Deployment", vm.KindTitle);
        Assert.Null(vm.ListMessage);
    }

    [AvaloniaFact]
    public async Task A_secrets_yaml_is_shown_redacted()
    {
        var (f, fake) = await OpenAsync();
        await using var _ = f;
        using var __ = fake;
        var vm = f.Shell.KubernetesWindow;
        await ListAsync(vm, "secrets");
        await SelectAsync(vm, "orders-db");
        vm.Tab = 1;
        await ShellFixture.PumpUntil(() => vm.Yaml.Length > 0);
        Assert.Contains("(redacted)", vm.Yaml, StringComparison.Ordinal);
        var secret = fake.Find("Secret", "orders-db")!;
        foreach (var (_, value) in secret["data"]!.AsObject())
        {
            Assert.DoesNotContain((string)value!, vm.Yaml, StringComparison.Ordinal);
        }
    }

    [AvaloniaFact]
    public async Task A_delete_asks_first_with_cancel_as_the_default()
    {
        var (f, fake) = await OpenAsync();
        await using var _ = f;
        using var __ = fake;
        var vm = f.Shell.KubernetesWindow;
        await ListAsync(vm, "deployments");
        await SelectAsync(vm, "worker");

        var deleting = vm.DeleteAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        Assert.False(f.Shell.Dialogs.HasInput); // not production: no name to type
        ShellFixture.ConfirmDanger(f.Shell.Dialogs);
        await deleting;
        await ShellFixture.PumpUntil(() => !vm.IsBusy && vm.Resources.All(r => r.Name != "worker"));
        Assert.Null(fake.Find("Deployment", "worker"));
    }

    [AvaloniaFact]
    public async Task A_production_context_shows_a_banner_and_every_change_asks_for_its_name()
    {
        var (f, fake) = await OpenAsync("prod-westeurope");
        await using var _ = f;
        using var __ = fake;
        var vm = f.Shell.KubernetesWindow;
        vm.Context = "prod-westeurope";
        await ShellFixture.PumpUntil(() => !vm.IsBusy && vm.Resources.Count > 0);
        Assert.True(vm.IsProduction);
        Assert.Contains("prod-westeurope", vm.ProductionBanner, StringComparison.Ordinal);

        await ListAsync(vm, "deployments");
        await SelectAsync(vm, "web");
        var dialogs = f.Shell.Dialogs;

        // Scale: the number first, then the context's name.
        var scaling = vm.ScaleAsync();
        await ShellFixture.PumpUntil(() => dialogs.IsOpen);
        dialogs.InputText = "3";
        dialogs.Accept();
        await ShellFixture.PumpUntil(() => dialogs.IsOpen && dialogs.Icon == "shield");
        Assert.True(dialogs.HasInput);

        // Enter with a wrong name changes nothing: the dialog stays, and says what to type.
        dialogs.InputText = "prod";
        dialogs.Accept();
        Assert.True(dialogs.IsOpen);
        Assert.Contains("prod-westeurope", dialogs.Error, StringComparison.Ordinal);

        dialogs.InputText = "prod-westeurope";
        dialogs.Accept();
        await scaling;
        await ShellFixture.PumpUntil(() => (int?)fake.Find("Deployment", "web", "prod")?["spec"]?["replicas"] == 3);

        // Marking the context as production is the user's setting; unmarking it takes the banner away.
        await vm.ToggleProductionAsync();
        await ShellFixture.PumpUntil(() => !vm.IsProduction);
        Assert.Empty(f.Shell.Workbench.Settings.GetStrings(Kubectl.ProductionContextsSetting));
    }

    [AvaloniaFact]
    public async Task Apply_to_cluster_shows_the_clusters_dry_run_and_changes_nothing_until_confirmed()
    {
        var (f, fake) = await OpenAsync();
        await using var _ = f;
        using var __ = fake;
        var vm = f.Shell.KubernetesWindow;
        await ListAsync(vm, "deployments");
        await SelectAsync(vm, "web");

        await vm.EditAsync();
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Model.Path.EndsWith("deployment-web.yaml", StringComparison.Ordinal) == true);
        var editor = f.Shell.ActiveEditor!;
        var yaml = editor.Model.Text.Text;
        Assert.Contains("replicas: 2", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("managedFields", yaml, StringComparison.Ordinal);
        var changed = yaml.Replace("replicas: 2", "replicas: 4", StringComparison.Ordinal);

        // Rejected: the dry run ran, nothing was applied.
        var applying = f.Shell.ApplyManifestAsync(editor.Model.Path, changed);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen, describe: () => string.Join(" | ", f.Shell.Workbench.Notifications.Items.Select(n => n.Message)) + " | " + f.Shell.StatusBar.DisplayMessage + " | " + string.Join(" | ", fake.Commands));
        Assert.Contains("Deployment web (shop)", f.Shell.Dialogs.Message, StringComparison.Ordinal);

        // No box of changes over the diff it opened (QA, M79a: the box filled the dialog and hid the diff).
        Assert.Empty(f.Shell.Dialogs.Changes);
        Assert.Contains(fake.Commands, c => c.Contains("--dry-run=server", StringComparison.Ordinal));
        f.Shell.Dialogs.Cancel();
        Assert.False(await applying);
        Assert.Equal(2, (int?)fake.Find("Deployment", "web")!["spec"]!["replicas"]);

        // Confirmed: applied to the context and namespace the YAML came from.
        applying = f.Shell.ApplyManifestAsync(editor.Model.Path, changed);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        Click(f.Shell.Dialogs, "Apply");
        Assert.True(await applying);
        Assert.Equal(4, (int?)fake.Find("Deployment", "web")!["spec"]!["replicas"]);
        Assert.Contains(fake.Commands, c => c.Contains(" apply ", StringComparison.Ordinal) && !c.Contains("--dry-run", StringComparison.Ordinal) && c.Contains("--context=kind-dev", StringComparison.Ordinal) && c.Contains("--namespace=shop", StringComparison.Ordinal));

        // The same manifest again: nothing to apply, and nothing asked.
        Assert.False(await f.Shell.ApplyManifestAsync(editor.Model.Path, changed));
        Assert.False(f.Shell.Dialogs.IsOpen);
    }

    [AvaloniaFact]
    public async Task Agents_read_without_asking_and_never_see_a_secrets_values()
    {
        var (f, fake) = await OpenAsync();
        await using var _ = f;
        using var __ = fake;

        var contexts = await CallAsync(f, "kubernetes_contexts", "{}");
        Assert.False(contexts.IsError, contexts.Text);
        Assert.Contains("kind-dev", contexts.Text, StringComparison.Ordinal);

        var pods = await CallAsync(f, "kubernetes_list", """{"kind":"pods"}""");
        Assert.False(pods.IsError, pods.Text);
        Assert.Contains("CrashLoopBackOff", pods.Text, StringComparison.Ordinal);

        var logs = await CallAsync(f, "kubernetes_logs", """{"pod":"worker-5f7b9c-h7r2q","previous":true}""");
        Assert.False(logs.IsError, logs.Text);

        var secret = await CallAsync(f, "kubernetes_get", """{"kind":"secrets","name":"orders-db"}""");
        Assert.False(secret.IsError, secret.Text);
        Assert.Contains("(redacted)", secret.Text, StringComparison.Ordinal);
        foreach (var (_, value) in fake.Find("Secret", "orders-db")!["data"]!.AsObject())
        {
            Assert.DoesNotContain((string)value!, secret.Text, StringComparison.Ordinal);
        }

        Assert.False(f.Shell.Dialogs.IsOpen);
    }

    [AvaloniaFact]
    public async Task An_agents_change_is_asked_every_time_whatever_the_ide_actions_setting_says()
    {
        var (f, fake) = await OpenAsync("prod-westeurope");
        await using var _ = f;
        using var __ = fake;
        await f.Shell.Workbench.Settings.SetAsync(IdeTools.ActionsSetting, "allow", SettingScope.User, CancellationToken.None);
        var dialogs = f.Shell.Dialogs;

        // Rejected: nothing changes, and the agent is told not to try again.
        var call = CallAsync(f, "kubernetes_scale", """{"context":"kind-dev","namespace":"shop","kind":"deployments","name":"web","replicas":0}""");
        await ShellFixture.PumpUntil(() => dialogs.IsOpen);
        Assert.Equal("Reject", Assert.Single(dialogs.Buttons, b => b.IsDefault).Label);
        Assert.DoesNotContain(dialogs.Buttons, b => b.Label == "Always Allow in This Workspace");
        Click(dialogs, "Reject");
        var result = await call;
        Assert.True(result.IsError);
        Assert.Equal(2, (int?)fake.Find("Deployment", "web")!["spec"]!["replicas"]);

        // An apply shows what it changes, from the cluster's dry run.
        var manifest = JsonSerializer.Serialize("apiVersion: v1\nkind: ConfigMap\nmetadata:\n  name: feature-flags\ndata:\n  checkout: \"on\"\n", Codalus.Shell.Docking.ShellJsonContext.Default.String);
        call = CallAsync(f, "kubernetes_apply", "{\"context\":\"kind-dev\",\"namespace\":\"shop\",\"manifest\":" + manifest + "}");
        await ShellFixture.PumpUntil(() => dialogs.IsOpen);
        Assert.Contains(dialogs.Details, d => d.Text.Contains("ConfigMap feature-flags", StringComparison.Ordinal));
        Assert.Contains(dialogs.Details, d => d.Text.Contains("checkout", StringComparison.Ordinal));
        Click(dialogs, "Allow");
        Assert.False((await call).IsError);
        Assert.NotNull(fake.Find("ConfigMap", "feature-flags"));

        // Allowed for this chat: the next change to the same context runs without asking.
        call = CallAsync(f, "kubernetes_restart", """{"context":"kind-dev","namespace":"shop","kind":"deployments","name":"web"}""");
        await ShellFixture.PumpUntil(() => dialogs.IsOpen);
        Click(dialogs, "Allow for This Chat");
        Assert.False((await call).IsError);
        var scaled = await CallAsync(f, "kubernetes_scale", """{"context":"kind-dev","namespace":"shop","kind":"deployments","name":"web","replicas":1}""");
        Assert.False(scaled.IsError, scaled.Text);
        Assert.False(dialogs.IsOpen);
        Assert.Equal(1, (int?)fake.Find("Deployment", "web")!["spec"]!["replicas"]);

        // A production context: asked every time, for its name, and never for the chat.
        call = CallAsync(f, "kubernetes_scale", """{"context":"prod-westeurope","namespace":"shop","kind":"deployments","name":"web","replicas":2}""");
        await ShellFixture.PumpUntil(() => dialogs.IsOpen);
        Assert.DoesNotContain(dialogs.Buttons, b => b.Label == "Allow for This Chat");
        dialogs.InputText = "prod-westeurope";
        Click(dialogs, "Allow");
        Assert.False((await call).IsError);
        Assert.Equal(2, (int?)fake.Find("Deployment", "web", "prod")!["spec"]!["replicas"]);
    }
}
