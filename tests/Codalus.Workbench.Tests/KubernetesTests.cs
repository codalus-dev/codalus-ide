using System.Net.Http;
using System.Text.Json.Nodes;
using Codalus.Tests;
using Codalus.Workbench.Kubernetes;

namespace Codalus.Workbench.Tests;

/// <summary>
/// The Kubernetes window's kubectl (M79a, ADR 0143), against the stand-in kubectl (tests/Codalus.Kubectl.Fake) and
/// its cluster: contexts, lists by kind, a resource's YAML, the apply's server-side dry run and diff, the changes, logs
/// and port forwards; and the YAML the IDE writes.
/// </summary>
public sealed class KubernetesTests : IDisposable
{
    private readonly FakeKubectl _fake = new();

    private Kubectl NewKubectl()
    {
        var kubectl = new Kubectl(_fake.Tool);
        foreach (var (name, value) in _fake.Environment)
        {
            kubectl.Environment[name] = value;
        }

        return kubectl;
    }

    public void Dispose() => _fake.Dispose();

    private static KubeKind Kind(string resource) => KubeKinds.Find(resource)!;

    [Fact]
    public async Task The_contexts_and_the_current_one_come_from_the_kubeconfig()
    {
        var config = await NewKubectl().ConfigAsync(TestContext.Current.CancellationToken);
        Assert.Equal("kind-dev", config.Current);
        Assert.Equal(["kind-dev", "prod-westeurope", "offline"], config.Contexts.Select(c => c.Name));
        Assert.Equal("shop", config.Contexts[0].Namespace);
        Assert.Null(config.Contexts[2].Namespace);
    }

    [Fact]
    public async Task Every_command_names_its_context_and_never_switches_kubectls_current_one()
    {
        var kubectl = NewKubectl();
        var ct = TestContext.Current.CancellationToken;
        var pods = await kubectl.ListAsync("prod-westeurope", "shop", Kind("deployments"), ct);
        Assert.Equal("web", Assert.Single(pods).Name);
        Assert.Equal(6, pods[0].Replicas);
        Assert.All(_fake.Commands.Where(c => !c.StartsWith("config", StringComparison.Ordinal)), c => Assert.Contains("--context=prod-westeurope", c, StringComparison.Ordinal));
        Assert.DoesNotContain(_fake.Commands, c => c.Contains("use-context", StringComparison.Ordinal));
        Assert.Equal("kind-dev", (await kubectl.ConfigAsync(ct)).Current);
    }

    [Fact]
    public async Task Pods_say_whats_wrong_in_a_word_and_workloads_how_many_are_ready()
    {
        var kubectl = NewKubectl();
        var ct = TestContext.Current.CancellationToken;
        var pods = await kubectl.ListAsync("kind-dev", "shop", Kind("pods"), ct);
        var web = pods.Single(p => p.Name == "web-7d9c8b6f4-x2k8p");
        Assert.Equal("Running · 2/2", web.Status);
        Assert.Equal(KubeHealth.Ok, web.Health);
        Assert.Equal(["web", "metrics"], web.Containers);
        Assert.Equal([8080], web.Ports);
        var worker = pods.Single(p => p.Name.StartsWith("worker", StringComparison.Ordinal));
        Assert.Equal("CrashLoopBackOff · 0/1", worker.Status);
        Assert.Equal(KubeHealth.Failed, worker.Health);

        var deployments = await kubectl.ListAsync("kind-dev", "shop", Kind("deployments"), ct);
        Assert.Equal(["2/2 ready", "0/1 ready"], deployments.Select(d => d.Status));
        Assert.Equal([KubeHealth.Ok, KubeHealth.Pending], deployments.Select(d => d.Health));

        var services = await kubectl.ListAsync("kind-dev", "shop", Kind("services"), ct);
        Assert.Equal(["ClusterIP", "ClusterIP 10.96.12.40"], services.Select(s => s.Status));
        Assert.Equal([80], services.Single(s => s.Name == "web").Ports);

        var nodes = await kubectl.ListAsync("kind-dev", "shop", Kind("nodes"), ct);
        Assert.All(nodes, n => Assert.Null(n.Namespace));
        Assert.DoesNotContain(_fake.Commands, c => c.Contains("get nodes", StringComparison.Ordinal) && c.Contains("--namespace", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_namespace_lists_with_all_namespaces_and_custom_resources_come_from_the_clusters_CRDs()
    {
        var kubectl = NewKubectl();
        var ct = TestContext.Current.CancellationToken;
        var all = await kubectl.ListAsync("kind-dev", null, Kind("deployments"), ct);
        Assert.Equal(2, all.Count);
        Assert.Contains(_fake.Commands, c => c.Contains("--all-namespaces", StringComparison.Ordinal));

        var crds = await kubectl.CustomResourceKindsAsync("kind-dev", ct);
        var certificate = Assert.Single(crds);
        Assert.Equal(new KubeKind("certificates.cert-manager.io", "Certificate", KubeKinds.CustomResources, true), certificate);
        var certificates = await kubectl.ListAsync("kind-dev", "shop", certificate, ct);
        Assert.Equal("Ready", Assert.Single(certificates).Status);

        Assert.Equal(["default", "kube-system", "shop"], await kubectl.NamespacesAsync("kind-dev", ct));
    }

    [Fact]
    public async Task A_resources_YAML_leaves_out_managed_fields_and_the_last_applied_copy()
    {
        var kubectl = NewKubectl();
        var ct = TestContext.Current.CancellationToken;
        var web = (await kubectl.ListAsync("kind-dev", "shop", Kind("deployments"), ct)).Single(d => d.Name == "web");
        var yaml = await kubectl.YamlAsync("kind-dev", web, ct);
        Assert.StartsWith("apiVersion: apps/v1\nkind: Deployment\nmetadata:\n  name: web\n  namespace: shop\n", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("managedFields", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain(KubeYaml.LastAppliedAnnotation, yaml, StringComparison.Ordinal);
        Assert.Contains("deployment.kubernetes.io/revision: \"2\"", yaml, StringComparison.Ordinal);
        Assert.Contains("      containers:\n      - name: web\n        image: contoso/web:2.4.1\n        ports:\n        - containerPort: 8080\n", yaml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unreachable_cluster_says_so_in_kubectls_words()
    {
        var ex = await Assert.ThrowsAsync<KubectlException>(() => NewKubectl().ListAsync("offline", null, Kind("pods"), TestContext.Current.CancellationToken));
        Assert.Equal("Unable to connect to the server: dial tcp 10.0.0.1:6443: i/o timeout", ex.Message);
    }

    [Fact]
    public async Task A_missing_kubectl_says_how_to_get_one()
    {
        var kubectl = new Kubectl(["codalus-no-such-kubectl"]);
        var ex = await Assert.ThrowsAsync<KubectlException>(() => kubectl.ConfigAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Install kubectl", ex.Message, StringComparison.Ordinal);
        Assert.Contains(Kubectl.ToolSetting, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_dry_run_shows_what_an_apply_changes_and_changes_nothing()
    {
        var kubectl = NewKubectl();
        var ct = TestContext.Current.CancellationToken;
        const string Manifest = """
            apiVersion: apps/v1
            kind: Deployment
            metadata:
              name: web
            spec:
              replicas: 3
            ---
            apiVersion: v1
            kind: ConfigMap
            metadata:
              name: new-settings
            data:
              MODE: fast
            ---
            apiVersion: v1
            kind: Service
            metadata:
              name: web
            spec:
              type: ClusterIP
            """;
        var changes = await kubectl.DryRunApplyAsync("kind-dev", "shop", Manifest, ct);
        Assert.Equal(["Deployment web (shop)", "ConfigMap new-settings (shop)", "Service web (shop)"], changes.Select(c => c.Display));
        Assert.True(changes[0].Changes);
        Assert.NotNull(changes[0].Before);
        Assert.Contains("replicas: 2", KubeYaml.Write(KubeYaml.ForDiff(changes[0].Before!)), StringComparison.Ordinal);
        Assert.Contains("replicas: 3", KubeYaml.Write(KubeYaml.ForDiff(changes[0].After)), StringComparison.Ordinal);
        Assert.Null(changes[1].Before);
        Assert.True(changes[1].Changes);
        Assert.False(changes[2].Changes);
        Assert.Equal(2, _fake.Find("Deployment", "web")!["spec"]!["replicas"]!.GetValue<int>());
        Assert.Null(_fake.Find("ConfigMap", "new-settings"));

        var output = await kubectl.ApplyAsync("kind-dev", "shop", Manifest, ct);
        Assert.Contains("deployment.apps/web configured", output, StringComparison.Ordinal);
        Assert.Contains("configmap/new-settings created", output, StringComparison.Ordinal);
        Assert.Equal(3, _fake.Find("Deployment", "web")!["spec"]!["replicas"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_manifest_the_cluster_refuses_fails_the_dry_run_with_its_reason()
    {
        var ex = await Assert.ThrowsAsync<KubectlException>(() => NewKubectl().DryRunApplyAsync("kind-dev", "shop", "apiVersion: v1\nkind: Gadget\nmetadata:\n  name: x\n", TestContext.Current.CancellationToken));
        Assert.Contains("no matches for kind \"Gadget\" in version \"v1\"", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_fake.Commands, c => c.Contains("apply", StringComparison.Ordinal) && !c.Contains("--dry-run", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scale_restart_cordon_and_delete_change_the_cluster()
    {
        var kubectl = NewKubectl();
        var ct = TestContext.Current.CancellationToken;
        var web = (await kubectl.ListAsync("kind-dev", "shop", Kind("deployments"), ct)).Single(d => d.Name == "web");
        Assert.Contains("scaled", await kubectl.ScaleAsync("kind-dev", web, 5, ct), StringComparison.Ordinal);
        Assert.Equal(5, _fake.Find("Deployment", "web")!["spec"]!["replicas"]!.GetValue<int>());

        Assert.Contains("restarted", await kubectl.RestartAsync("kind-dev", web, ct), StringComparison.Ordinal);
        Assert.NotNull(_fake.Find("Deployment", "web")!["spec"]!["template"]!["metadata"]!["annotations"]!["kubectl.kubernetes.io/restartedAt"]);

        Assert.Contains("cordoned", await kubectl.CordonAsync("kind-dev", "kind-worker", cordon: true, ct), StringComparison.Ordinal);
        var nodes = await kubectl.ListAsync("kind-dev", null, Kind("nodes"), ct);
        Assert.Equal("Ready, SchedulingDisabled", nodes.Single(n => n.Name == "kind-worker").Status);

        Assert.Contains("deleted", await kubectl.DeleteAsync("kind-dev", web, ct), StringComparison.Ordinal);
        Assert.Null(_fake.Find("Deployment", "web"));
        Assert.Contains(_fake.Commands, c => c.EndsWith("delete deployments web --wait=false", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_followed_log_streams_until_it_is_cancelled()
    {
        var kubectl = NewKubectl();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var lines = new List<string>();
        var followed = new TaskCompletionSource();
        void OnLine(string line)
        {
            lock (lines)
            {
                lines.Add(line);
            }

            if (line.StartsWith("follow line", StringComparison.Ordinal))
            {
                followed.TrySetResult();
            }
        }

        var logs = kubectl.LogsAsync("kind-dev", "shop", "web-7d9c8b6f4-x2k8p", "web", 4, follow: true, previous: false, OnLine, cts.Token);
        await followed.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => logs);
        lock (lines)
        {
            Assert.Equal("info: Microsoft.Hosting.Lifetime[0]", lines[0]);
            Assert.Equal("      GET /orders answered 200 in 12 ms", lines[3]);
        }
    }

    [Fact]
    public async Task A_port_forward_listens_until_it_is_stopped_and_a_taken_port_says_so()
    {
        var kubectl = NewKubectl();
        var ct = TestContext.Current.CancellationToken;
        var service = (await kubectl.ListAsync("kind-dev", "shop", Kind("services"), ct)).Single(s => s.Name == "web");
        using var forwards = new KubePortForwards();
        var forward = await forwards.StartAsync(kubectl, "kind-dev", service, 0, 80, ct);
        Assert.True(forward.LocalPort > 0);
        Assert.StartsWith("localhost:", forward.Display, StringComparison.Ordinal);
        Assert.EndsWith(" → services/web:80 (shop)", forward.Display, StringComparison.Ordinal);
        using (var http = new HttpClient())
        {
            Assert.Equal("fake services/web\n", await http.GetStringAsync(new Uri(forward.Url), ct));
        }

        var taken = await Assert.ThrowsAsync<KubectlException>(() => forwards.StartAsync(kubectl, "kind-dev", service, forward.LocalPort, 80, ct));
        Assert.Contains("address already in use", taken.Message, StringComparison.Ordinal);
        Assert.Single(forwards.Forwards);

        forwards.Stop(forward.Id);
        Assert.Empty(forwards.Forwards);
    }

    [Fact]
    public async Task A_forward_that_ends_by_itself_is_reported_with_kubectls_last_words()
    {
        var kubectl = NewKubectl();
        var ct = TestContext.Current.CancellationToken;
        var service = (await kubectl.ListAsync("kind-dev", "shop", Kind("services"), ct)).Single(s => s.Name == "web");
        // The stand-in's forward loses its pod after a moment, as kubectl's does when the pod is deleted.
        _fake.Edit(c => c["clusters"]!["kind-dev"]!["portForwardEndsAfterMs"] = 1000);
        using var forwards = new KubePortForwards();
        var ended = new TaskCompletionSource<KubePortForwardEndedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        forwards.Ended += (_, e) => ended.TrySetResult(e);
        var forward = await forwards.StartAsync(kubectl, "kind-dev", service, 0, 80, ct);
        var e = await ended.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        Assert.Equal(forward, e.Forward);
        Assert.Equal("lost connection to pod", e.Message);
        Assert.Empty(forwards.Forwards);
    }

    // ------------------------------------------------------------------ YAML

    [Fact]
    public void The_YAML_quotes_what_would_read_back_as_something_else()
    {
        var node = JsonNode.Parse("""
            {"a":"yes","b":"80","c":"1.5","d":"","e":"plain text","f":"key: value","g":"# not a comment","h":true,"i":3,"j":null,
             "k":"-dash","l":"- item","m":"a\"quote","n":"0x1F","o":"~","p":" lead","q":"trail ","r":"*ref","s":"on"}
            """);
        Assert.Equal(
            """
            a: "yes"
            b: "80"
            c: "1.5"
            d: ""
            e: plain text
            f: "key: value"
            g: "# not a comment"
            h: true
            i: 3
            j: null
            k: -dash
            l: "- item"
            m: a"quote
            "n": "0x1F"
            o: "~"
            p: " lead"
            q: "trail "
            r: "*ref"
            s: "on"

            """.ReplaceLineEndings("\n"),
            KubeYaml.Write(node));
    }

    [Fact]
    public void The_YAML_writes_files_as_literal_blocks_and_nests_lists_as_kubectl_does()
    {
        var node = JsonNode.Parse("""
            {"data":{"appsettings.json":"{\n  \"a\": 1\n}\n","script":"echo hi\necho there"},
             "spec":{"containers":[{"name":"web","args":["--port","80"],"env":[]},{"name":"sidecar"}],"matrix":[[1,2],[3]],"empty":{}}}
            """);
        Assert.Equal(
            """
            data:
              appsettings.json: |
                {
                  "a": 1
                }
              script: |-
                echo hi
                echo there
            spec:
              containers:
              - name: web
                args:
                - --port
                - "80"
                env: []
              - name: sidecar
              matrix:
              - - 1
                - 2
              - - 3
              empty: {}

            """.ReplaceLineEndings("\n"),
            KubeYaml.Write(node));
    }

    [Fact]
    public void A_secret_is_redacted_for_agents_with_its_last_applied_copy()
    {
        var secret = JsonNode.Parse("""
            {"kind":"Secret","metadata":{"name":"db","annotations":{"kubectl.kubernetes.io/last-applied-configuration":"{\"data\":{\"password\":\"c2VjcmV0\"}}"}},"data":{"password":"c2VjcmV0"},"stringData":{"token":"abc"}}
            """)!.AsObject();
        var yaml = KubeYaml.Write(KubeYaml.RedactSecret(secret));
        Assert.DoesNotContain("c2VjcmV0", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("abc", yaml, StringComparison.Ordinal);
        Assert.Contains("password: (redacted)", yaml, StringComparison.Ordinal);

        var config = JsonNode.Parse("""{"kind":"ConfigMap","data":{"a":"b"}}""")!.AsObject();
        Assert.Equal(KubeYaml.Write(config), KubeYaml.Write(KubeYaml.RedactSecret(config)));
    }

    [Fact]
    public void An_age_reads_as_kubectl_prints_it()
    {
        var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("45s", KubeKinds.Age(now.AddSeconds(-45), now));
        Assert.Equal("12m", KubeKinds.Age(now.AddMinutes(-12), now));
        Assert.Equal("5h", KubeKinds.Age(now.AddHours(-5.5), now));
        Assert.Equal("20d", KubeKinds.Age(now.AddDays(-20), now));
        Assert.Equal(string.Empty, KubeKinds.Age(null, now));
    }
}
