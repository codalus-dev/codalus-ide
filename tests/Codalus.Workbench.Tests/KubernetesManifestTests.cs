using Codalus.Tests;
using Codalus.Workbench.Kubernetes;

namespace Codalus.Workbench.Tests;

/// <summary>
/// Kubernetes manifests (M79b, ADR 0143): what Render renders (a chart, a values file, a kustomization), Helm and
/// Kustomize through the stand-in tools, Helm's <c># Source:</c> comments back to the templates, and a cluster's own
/// schemas read with <c>kubectl get --raw</c> into the cache.
/// </summary>
public sealed class KubernetesManifestTests : IDisposable
{
    private readonly FakeKubectl _fake = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-kube-render-" + Guid.NewGuid().ToString("N")[..8]);

    public KubernetesManifestTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        _fake.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private Kubectl NewKubectl() => WithEnvironment(new Kubectl(_fake.Tool));

    private Kubectl NewHelm() => WithEnvironment(KubeRender.Helm(_fake.Setting + " helm"));

    private Kubectl WithEnvironment(Kubectl tool)
    {
        foreach (var (name, value) in _fake.Environment)
        {
            tool.Environment[name] = value;
        }

        return tool;
    }

    private string Chart()
    {
        var chart = Path.Combine(_root, "charts", "Web Shop");
        Directory.CreateDirectory(Path.Combine(chart, "templates"));
        File.WriteAllText(Path.Combine(chart, "Chart.yaml"), "apiVersion: v2\nname: shop\nversion: 0.1.0\n");
        File.WriteAllText(Path.Combine(chart, "values.yaml"), "replicas: 2\nimage:\n  tag: \"1.0\"\n");
        File.WriteAllText(Path.Combine(chart, "values-prod.yaml"), "replicas: 6\n");
        File.WriteAllText(Path.Combine(chart, "templates", "deployment.yaml"), """
            apiVersion: apps/v1
            kind: Deployment
            metadata:
              name: {{ .Release.Name }}-web
              namespace: {{ .Release.Namespace }}
            spec:
              replicas: {{ .Values.replicas }}
              template:
                spec:
                  containers:
                    - name: web
                      image: contoso/web:{{ .Values.image.tag }}
            """.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(chart, "templates", "service.yaml"), "apiVersion: v1\nkind: Service\nmetadata:\n  name: {{ .Chart.Name }}\nspec:\n  ports:\n    - port: 80\n");
        return chart;
    }

    [Fact]
    public void Render_takes_a_charts_folder_its_chart_and_values_files_and_kustomizations()
    {
        var chart = Chart();
        Assert.Equal(new KubeRenderTarget(chart, true, null), KubeRender.TargetFor(chart));
        Assert.Equal(new KubeRenderTarget(chart, true, null), KubeRender.TargetFor(Path.Combine(chart, "Chart.yaml")));
        Assert.Equal(new KubeRenderTarget(chart, true, null), KubeRender.TargetFor(Path.Combine(chart, "values.yaml"))); // Helm reads it anyway
        var prod = Path.Combine(chart, "values-prod.yaml");
        Assert.Equal(new KubeRenderTarget(chart, true, prod), KubeRender.TargetFor(prod));
        Assert.Null(KubeRender.TargetFor(Path.Combine(chart, "templates", "deployment.yaml")));
        Assert.Null(KubeRender.TargetFor(Path.Combine(chart, "templates")));

        var overlay = Path.Combine(_root, "overlay");
        Directory.CreateDirectory(overlay);
        File.WriteAllText(Path.Combine(overlay, "kustomization.yaml"), "resources: []\n");
        Assert.Equal(new KubeRenderTarget(overlay, false, null), KubeRender.TargetFor(overlay));
        Assert.Equal(new KubeRenderTarget(overlay, false, null), KubeRender.TargetFor(Path.Combine(overlay, "kustomization.yaml")));

        // A values file outside a chart is any YAML file.
        Assert.Null(KubeRender.TargetFor(Path.Combine(overlay, "values.yaml")));
        Assert.Equal("web-shop", KubeRender.ReleaseName("Web Shop"));
    }

    [Fact]
    public async Task A_chart_renders_with_its_values_then_the_picked_file_and_its_lines_point_at_their_templates()
    {
        var chart = Chart();
        var ct = TestContext.Current.CancellationToken;
        var rendered = await KubeRender.RenderAsync(new KubeRenderTarget(chart, true, Path.Combine(chart, "values-prod.yaml")), NewHelm(), NewKubectl(), "shop", ct);

        Assert.Contains("name: web-shop-web", rendered, StringComparison.Ordinal);
        Assert.Contains("namespace: shop", rendered, StringComparison.Ordinal);
        Assert.Contains("replicas: 6", rendered, StringComparison.Ordinal); // the picked file over values.yaml
        Assert.Contains("image: contoso/web:1.0", rendered, StringComparison.Ordinal);
        Assert.Contains(_fake.Commands, c => c.StartsWith("helm template web-shop ", StringComparison.Ordinal) && c.Contains("--values", StringComparison.Ordinal) && c.Contains("--namespace shop", StringComparison.Ordinal));

        var sources = KubeRender.Sources(rendered);
        Assert.Equal(["shop/templates/deployment.yaml", "shop/templates/service.yaml"], sources.Select(s => s.Template));
        var lines = rendered.Split('\n');
        var replicas = Array.FindIndex(lines, l => l.Contains("replicas:", StringComparison.Ordinal));
        var port = Array.FindIndex(lines, l => l.Contains("port: 80", StringComparison.Ordinal));
        Assert.Equal(Path.Combine(chart, "templates", "deployment.yaml"), KubeRender.TemplateAt(sources, chart, replicas));
        Assert.Equal(Path.Combine(chart, "templates", "service.yaml"), KubeRender.TemplateAt(sources, chart, port));
        Assert.Null(KubeRender.TemplateAt(sources, chart, 0)); // the first "---", before any template
    }

    [Fact]
    public async Task Helms_own_message_says_what_failed_and_a_missing_helm_says_where_to_set_it()
    {
        var chart = Chart();
        File.WriteAllText(Path.Combine(chart, "templates", "config.yaml"), "apiVersion: v1\nkind: ConfigMap\ndata:\n  url: {{ .Values.database.url }}\n");
        var ct = TestContext.Current.CancellationToken;
        var failed = await Assert.ThrowsAsync<KubectlException>(() => KubeRender.RenderAsync(new KubeRenderTarget(chart, true, null), NewHelm(), NewKubectl(), null, ct));
        Assert.Contains("shop/templates/config.yaml:4", failed.Message, StringComparison.Ordinal);
        Assert.Contains(".Values.database.url", failed.Message, StringComparison.Ordinal);

        var missing = await Assert.ThrowsAsync<KubectlException>(() => KubeRender.RenderAsync(new KubeRenderTarget(chart, true, null), KubeRender.Helm("codalus-no-such-helm"), NewKubectl(), null, ct));
        Assert.Contains("Helm wasn't found", missing.Message, StringComparison.Ordinal);
        Assert.Contains(KubeRender.HelmSetting, missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_kustomization_renders_with_kubectl_kustomize()
    {
        var overlay = Path.Combine(_root, "overlay");
        Directory.CreateDirectory(overlay);
        File.WriteAllText(Path.Combine(overlay, "kustomization.yaml"), "namePrefix: dev-\nresources:\n  - web.yaml\n  - db.yaml\n");
        File.WriteAllText(Path.Combine(overlay, "web.yaml"), "apiVersion: v1\nkind: Service\nmetadata:\n  name: web\n");
        File.WriteAllText(Path.Combine(overlay, "db.yaml"), "apiVersion: v1\nkind: Service\nmetadata:\n  name: db\n");
        var ct = TestContext.Current.CancellationToken;

        var rendered = await KubeRender.RenderAsync(new KubeRenderTarget(overlay, false, null), NewHelm(), NewKubectl(), "shop", ct);
        Assert.Contains("name: dev-web", rendered, StringComparison.Ordinal);
        Assert.Contains("name: dev-db", rendered, StringComparison.Ordinal);
        Assert.Contains(_fake.Commands, c => c.StartsWith("kustomize ", StringComparison.Ordinal));
        Assert.Empty(KubeRender.Sources(rendered));

        File.Delete(Path.Combine(overlay, "db.yaml"));
        var failed = await Assert.ThrowsAsync<KubectlException>(() => KubeRender.RenderAsync(new KubeRenderTarget(overlay, false, null), NewHelm(), NewKubectl(), null, ct));
        Assert.Contains("db.yaml", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_clusters_schemas_are_read_into_its_own_cache_folder_and_kept_when_it_cant_be_read()
    {
        var cache = Path.Combine(_root, "cache");
        var ct = TestContext.Current.CancellationToken;
        Assert.False(KubeOpenApi.IsCached(cache, "kind-dev"));

        Assert.Equal(1, await KubeOpenApi.FetchAsync(NewKubectl(), cache, "kind-dev", ct));
        var folder = KubeOpenApi.FolderFor(cache, "kind-dev");
        Assert.True(KubeOpenApi.IsCached(cache, "kind-dev"));
        var document = Assert.Single(Directory.GetFiles(folder));
        Assert.Equal("apis__contoso.example__v1.json", Path.GetFileName(document));
        Assert.Contains("example.contoso.v1.Widget", File.ReadAllText(document), StringComparison.Ordinal);
        Assert.Contains(_fake.Commands, c => c.Contains("get --raw /openapi/v3/apis/contoso.example/v1?hash=5F2A", StringComparison.Ordinal) && c.Contains("--context=kind-dev", StringComparison.Ordinal));
        Assert.DoesNotContain(_fake.Commands, c => c.Contains(".well-known", StringComparison.Ordinal)); // only the API groups

        // A cluster that can't be read leaves what was read before.
        _fake.Edit(c => c["clusters"]!["kind-dev"]!["unreachable"] = true);
        await Assert.ThrowsAsync<KubectlException>(() => KubeOpenApi.FetchAsync(NewKubectl(), cache, "kind-dev", ct));
        Assert.True(File.Exists(document));
        Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(folder)!)); // no half-read folder left behind

        // A cluster that serves no schemas (older than 1.27) says so.
        var none = await Assert.ThrowsAsync<KubectlException>(() => KubeOpenApi.FetchAsync(NewKubectl(), cache, "prod-westeurope", ct));
        Assert.Contains("1.27", none.Message, StringComparison.Ordinal);
    }
}
