using Avalonia.Headless.XUnit;
using Codalus.Tests;
using Codalus.Workbench.Kubernetes;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Tests;

/// <summary>
/// Kubernetes manifests in the shell (M79b, ADR 0143, D72), against the stand-in kubectl and helm: a manifest's first
/// opening reads its cluster's own schemas, which then check its custom resources; Render opens what Helm rendered as a
/// read-only document whose problems the Error List shows at their templates.
/// </summary>
public sealed class KubernetesManifestShellTests
{
    private static async Task<(ShellFixture Fixture, FakeKubectl Fake)> CreateAsync()
    {
        var f = ShellFixture.Create();
        var fake = new FakeKubectl();
        foreach (var (name, value) in fake.Environment)
        {
            f.Shell.KubectlEnvironment[name] = value;
        }

        var settings = f.Shell.Workbench.Settings;
        await settings.SetAsync(Kubectl.ToolSetting, fake.Setting, SettingScope.User, CancellationToken.None);
        await settings.SetAsync(KubeRender.HelmSetting, fake.Setting + " helm", SettingScope.User, CancellationToken.None);
        await settings.SetAsync(ShellHost.SchemaDownloadSetting, false, SettingScope.User, CancellationToken.None);
        return (f, fake);
    }

    [AvaloniaFact]
    public async Task A_manifests_first_opening_reads_its_clusters_schemas_which_check_its_custom_resources()
    {
        var (f, fake) = await CreateAsync();
        await using var _ = f;
        using var __ = fake;
        var folder = Path.Combine(f.UserData, "manifests");
        Directory.CreateDirectory(folder);
        var widget = Path.Combine(folder, "widget.yaml");
        await File.WriteAllTextAsync(widget, "apiVersion: contoso.example/v1\nkind: Widget\nmetadata:\n  name: w\nspec:\n  size: large\n  colour: red\n");

        // Kubernetes 1.38's bundled schemas don't know the custom resource; kind-dev (the kubeconfig's current context) does.
        await f.Shell.OpenFileAsync(widget);
        await ShellFixture.PumpUntil(() => f.Shell.Languages.Diagnostics.For(widget).Any(d => d.Message.Contains("colour", StringComparison.Ordinal)), seconds: 60,
            describe: () => string.Join(" | ", f.Shell.Languages.Diagnostics.For(widget).Select(d => d.Message)) + "; kubectl ran: " + string.Join(" | ", fake.Commands));
        Assert.Contains(fake.Commands, c => c.Contains("get --raw /openapi/v3", StringComparison.Ordinal) && c.Contains("--context=kind-dev", StringComparison.Ordinal));
        Assert.DoesNotContain(f.Shell.Languages.Diagnostics.For(widget), d => d.Message.Contains("size", StringComparison.Ordinal)); // int-or-string

        // Read once a session: another manifest doesn't read them again.
        var reads = fake.Commands.Count(c => c.EndsWith("get --raw /openapi/v3", StringComparison.Ordinal));
        var second = Path.Combine(folder, "second.yaml");
        await File.WriteAllTextAsync(second, "apiVersion: contoso.example/v1\nkind: Widget\nmetadata:\n  name: x\nspec:\n  shade: blue\n");
        await f.Shell.OpenFileAsync(second);
        await ShellFixture.PumpUntil(() => f.Shell.Languages.Diagnostics.For(second).Any(d => d.Message.Contains("shade", StringComparison.Ordinal)), seconds: 60);
        Assert.Equal(reads, fake.Commands.Count(c => c.EndsWith("get --raw /openapi/v3", StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public async Task Render_opens_what_helm_rendered_read_only_with_its_problems_at_their_templates()
    {
        var (f, fake) = await CreateAsync();
        await using var _ = f;
        using var __ = fake;
        var chart = Path.Combine(f.UserData, "charts", "shop");
        Directory.CreateDirectory(Path.Combine(chart, "templates"));
        await File.WriteAllTextAsync(Path.Combine(chart, "Chart.yaml"), "apiVersion: v2\nname: shop\nversion: 0.1.0\n");
        await File.WriteAllTextAsync(Path.Combine(chart, "values.yaml"), "replicas: 2\n");
        await File.WriteAllTextAsync(Path.Combine(chart, "values-prod.yaml"), "replicas: many\n");
        var deployment = Path.Combine(chart, "templates", "deployment.yaml");
        await File.WriteAllTextAsync(deployment, """
            apiVersion: apps/v1
            kind: Deployment
            metadata:
              name: {{ .Release.Name }}-web
            spec:
              replicas: {{ .Values.replicas }}
              selector:
                matchLabels:
                  app: web
              template:
                metadata:
                  labels:
                    app: web
                spec:
                  containers:
                    - name: web
                      image: contoso/web:1.0
            """.ReplaceLineEndings("\n"));

        // The prod values make replicas a string: the rendered document says so, and the Error List points at the template.
        await f.Shell.RenderKubernetesAsync(Path.Combine(chart, "values-prod.yaml"));
        var editor = f.Shell.ActiveEditor ?? throw new InvalidOperationException("Render opened nothing");
        var rendered = editor.Model.Path!;
        Assert.True(editor.Model.IsReadOnly);
        Assert.Equal("rendered by Helm", editor.Model.ReadOnlyLabel);
        Assert.True(f.Shell.IsKubernetesRender(rendered));
        // Where Apply to Cluster goes: kubectl's current context, read for the message (it said "kubectl's current
        // context", untranslated, when no manifest had been opened yet: QA, M79b).
        Assert.Equal("Helm rendered shop: any problems are listed in the Error List, and Apply to Cluster sends it to kind-dev.", f.Shell.StatusBar.Message);
        Assert.Contains("replicas: many", editor.Model.Text.Text, StringComparison.Ordinal);
        Assert.Contains("# Source: shop/templates/deployment.yaml", editor.Model.Text.Text, StringComparison.Ordinal);
        Assert.Contains(fake.Commands, c => c.StartsWith("helm template shop ", StringComparison.Ordinal) && c.Contains("values-prod.yaml", StringComparison.Ordinal));

        await ShellFixture.PumpUntil(() => f.Shell.ErrorList.LiveRows(ShellHost.HelmErrorSource).Count > 0, seconds: 60,
            describe: () => string.Join(" | ", f.Shell.Languages.Diagnostics.For(rendered).Select(d => d.Message)));
        var row = Assert.Single(f.Shell.ErrorList.LiveRows(ShellHost.HelmErrorSource));
        Assert.Equal(deployment, row.Path);
        Assert.Equal("deployment.yaml", row.File);
        Assert.Equal(6, row.Line); // "  replicas: {{ .Values.replicas }}" in the template
        Assert.Contains("integer", row.Description, StringComparison.Ordinal);
        Assert.Contains("of what Helm rendered", row.Description, StringComparison.Ordinal);
        // The rendered document's own row isn't listed twice.
        Assert.DoesNotContain(f.Shell.ErrorList.Rows, r => r.Path == rendered);

        // Rendered again after a fix: the same document shows the new text, and the problem is gone.
        await File.WriteAllTextAsync(Path.Combine(chart, "values-prod.yaml"), "replicas: 6\n");
        await f.Shell.RenderKubernetesAsync(Path.Combine(chart, "values-prod.yaml"));
        Assert.Same(editor.Model, f.Shell.ActiveEditor?.Model);
        Assert.Contains("replicas: 6", editor.Model.Text.Text, StringComparison.Ordinal);
        await ShellFixture.PumpUntil(() => f.Shell.ErrorList.LiveRows(ShellHost.HelmErrorSource).Count == 0, seconds: 60);

        // Closing it takes its rows with it.
        await File.WriteAllTextAsync(Path.Combine(chart, "values-prod.yaml"), "replicas: many\n");
        await f.Shell.RenderKubernetesAsync(Path.Combine(chart, "values-prod.yaml"));
        await ShellFixture.PumpUntil(() => f.Shell.ErrorList.LiveRows(ShellHost.HelmErrorSource).Count > 0, seconds: 60);
        f.Shell.Layout.CloseDocument(f.Shell.Layout.ActiveDocument!);
        ShellFixture.Pump();
        Assert.Empty(f.Shell.ErrorList.LiveRows(ShellHost.HelmErrorSource));
        Assert.False(f.Shell.IsKubernetesRender(rendered));
    }

    [AvaloniaFact]
    public async Task Helms_error_is_shown_and_opens_nothing()
    {
        var (f, fake) = await CreateAsync();
        await using var _ = f;
        using var __ = fake;
        var chart = Path.Combine(f.UserData, "charts", "broken");
        Directory.CreateDirectory(Path.Combine(chart, "templates"));
        await File.WriteAllTextAsync(Path.Combine(chart, "Chart.yaml"), "apiVersion: v2\nname: broken\nversion: 0.1.0\n");
        await File.WriteAllTextAsync(Path.Combine(chart, "templates", "config.yaml"), "apiVersion: v1\nkind: ConfigMap\ndata:\n  url: {{ .Values.database.url }}\n");

        await f.Shell.RenderKubernetesAsync(chart);
        Assert.Null(f.Shell.ActiveEditor);
        Assert.Contains(f.Shell.Workbench.Notifications.Items, n => n.Message.Contains("Helm couldn't render broken", StringComparison.Ordinal) && n.Message.Contains(".Values.database.url", StringComparison.Ordinal));

        // Anything else says what Render takes.
        await f.Shell.RenderKubernetesAsync(Path.Combine(chart, "templates", "config.yaml"));
        Assert.Contains(f.Shell.Workbench.Notifications.Items, n => n.Message.Contains("Render works on a Helm chart", StringComparison.Ordinal));
    }
}
