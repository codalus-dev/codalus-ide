using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Codalus.Platform;
using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Kubernetes;

/// <summary>The outcome of a kubectl command: its exit code, its output and its errors.</summary>
public sealed record KubectlResult(int ExitCode, string Output, string Error)
{
    public bool Succeeded => ExitCode == 0;

    /// <summary>What to tell the user: kubectl's error (its <c>error: </c> prefix dropped), else its output.</summary>
    public string Message
    {
        get
        {
            var text = (Error.Trim().Length > 0 ? Error : Output).Trim();
            return text.StartsWith("error: ", StringComparison.Ordinal) ? text["error: ".Length..] : text;
        }
    }
}

/// <summary>A command kubectl refused or couldn't run, with kubectl's own words.</summary>
public sealed class KubectlException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The user's kubectl (M79a, ADR 0143): one process per operation, its JSON read (<c>-o json</c>), with the user's own
/// kubeconfig and sign-in (never a credential of ours), and the cluster's own checks (a server-side dry run before an
/// apply). Every command names its context (<c>--context</c>) instead of switching kubectl's current one, so the IDE
/// never changes what the user's terminal talks to. <see cref="Tool"/> is the command line (<c>kubectl</c>, or a
/// stand-in's <c>dotnet fake-kubectl.dll</c> in tests). Everything is cancellable: a cancelled command's process is ended.
/// </summary>
public sealed class Kubectl(IReadOnlyList<string> tool)
{
    /// <summary>The setting with kubectl's command line (empty: <c>kubectl</c> on the search path).</summary>
    public const string ToolSetting = "kubernetes.kubectl";

    /// <summary>The setting with the contexts the user marked as production.</summary>
    public const string ProductionContextsSetting = "kubernetes.productionContexts";

    public IReadOnlyList<string> Tool { get; } = tool.Count > 0 ? tool : ["kubectl"];

    /// <summary>The tool's name in messages (Helm runs through this class too, M79b).</summary>
    public string Name { get; init; } = "kubectl";

    /// <summary>The setting that names the tool's command line, which a message about a missing tool points to.</summary>
    public string Setting { get; init; } = ToolSetting;

    /// <summary>What to say when a tool isn't found: what to install, and the setting that names it.</summary>
    public static string NotFound(string name, string setting, string detail) =>
        Localizer.Format("msg.kubernetes.toolNotFound", "{0} wasn't found ({1}). Install {0} and make sure it is on the search path, or set '{2}'.", name, detail, setting);

    /// <summary>What to say when a tool's process didn't start.</summary>
    public static string DidNotStart(string name) => Localizer.Format("msg.kubernetes.toolDidNotStart", "{0} didn't start.", name);

    private static string NotJson(string detail) => Localizer.Format("msg.kubernetes.answerNotJson", "kubectl's answer couldn't be read: {0}", detail);

    /// <summary>Variables for every command (tests point <c>KUBECONFIG</c> and the stand-in's cluster elsewhere).</summary>
    public Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);

    /// <summary>The kubectl of the setting's value, split like a command line.</summary>
    public static Kubectl Resolve(string? setting) => new(Debugging.CommandLine.Split(setting ?? string.Empty));

    // ------------------------------------------------------------------ reading

    /// <summary>The kubeconfig's contexts and its current one (<c>config view -o json</c>).</summary>
    public async Task<KubeConfigSummary> ConfigAsync(CancellationToken cancellationToken)
    {
        var json = await JsonAsync(["config", "view", "-o", "json"], cancellationToken).ConfigureAwait(false);
        var contexts = (json["contexts"] as JsonArray)?.OfType<JsonObject>()
            .Select(c => new KubeContext(
                KubeKinds.Str(c["name"]) ?? string.Empty,
                KubeKinds.Str(c["context"]?["cluster"]) ?? string.Empty,
                KubeKinds.Str(c["context"]?["user"]) ?? string.Empty,
                KubeKinds.Str(c["context"]?["namespace"])))
            .Where(c => c.Name.Length > 0)
            .ToList() ?? [];
        var current = KubeKinds.Str(json["current-context"]);
        return new KubeConfigSummary(contexts, current is { Length: > 0 } ? current : null);
    }

    /// <summary>The namespaces of <paramref name="context"/>'s cluster, by name.</summary>
    public async Task<IReadOnlyList<string>> NamespacesAsync(string? context, CancellationToken cancellationToken)
    {
        var json = await JsonAsync([.. Scope(context, null), "get", "namespaces", "-o", "json"], cancellationToken).ConfigureAwait(false);
        return [.. Items(json).Select(i => KubeKinds.Str(i["metadata"]?["name"]) ?? string.Empty).Where(n => n.Length > 0).Order(StringComparer.Ordinal)];
    }

    /// <summary>The custom resources' kinds the cluster serves (<c>get crd</c>), by kind.</summary>
    public async Task<IReadOnlyList<KubeKind>> CustomResourceKindsAsync(string? context, CancellationToken cancellationToken)
    {
        var json = await JsonAsync([.. Scope(context, null), "get", "customresourcedefinitions", "-o", "json"], cancellationToken).ConfigureAwait(false);
        return [.. Items(json).Select(KubeKinds.ReadCustomResourceDefinition).OfType<KubeKind>().OrderBy(k => k.Kind, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The resources of <paramref name="kind"/> in <paramref name="ns"/> (every namespace when null; a cluster-wide
    /// kind ignores it), by namespace and name.
    /// </summary>
    public async Task<IReadOnlyList<KubeResource>> ListAsync(string? context, string? ns, KubeKind kind, CancellationToken cancellationToken)
    {
        List<string> arguments = [.. Scope(context, kind.Namespaced ? ns : null), "get", kind.Resource, "-o", "json"];
        if (kind.Namespaced && ns is null)
        {
            arguments.Add("--all-namespaces");
        }

        var json = await JsonAsync(arguments, cancellationToken).ConfigureAwait(false);
        return [.. Items(json).Select(i => KubeKinds.Read(kind, i)).OrderBy(r => r.Namespace, StringComparer.Ordinal).ThenBy(r => r.Name, StringComparer.Ordinal)];
    }

    /// <summary>One resource's JSON as the cluster has it.</summary>
    public Task<JsonObject> GetAsync(string? context, KubeResource resource, CancellationToken cancellationToken) =>
        JsonAsync([.. Scope(context, resource.Namespace), "get", resource.Kind.Resource, resource.Name, "-o", "json"], cancellationToken);

    /// <summary>One resource as YAML, without the server's bookkeeping (<see cref="KubeYaml.ForDisplay"/>).</summary>
    public async Task<string> YamlAsync(string? context, KubeResource resource, CancellationToken cancellationToken)
    {
        var json = KubeYaml.ForDisplay(await GetAsync(context, resource, cancellationToken).ConfigureAwait(false));
        // A secret's values aren't shown: the window can be on a shared screen, and an agent reads what the IDE shows.
        return KubeYaml.Write(resource.Kind.Resource == "secrets" ? KubeYaml.RedactSecret(json) : json);
    }

    /// <summary>kubectl's <c>describe</c> of a resource: its state and its events.</summary>
    public async Task<string> DescribeAsync(string? context, KubeResource resource, CancellationToken cancellationToken) =>
        await RequireAsync([.. Scope(context, resource.Namespace), "describe", resource.Kind.Resource, resource.Name], cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// A pod's log: its last <paramref name="tail"/> lines, then, with <paramref name="follow"/>, each new line as it
    /// comes until the pod's container ends or <paramref name="cancellationToken"/> is cancelled.
    /// </summary>
    public Task<KubectlResult> LogsAsync(string? context, string? ns, string pod, string? container, int tail, bool follow, bool previous, Action<string> onLine, CancellationToken cancellationToken)
    {
        List<string> arguments = [.. Scope(context, ns), "logs", pod, "--tail=" + tail.ToString(CultureInfo.InvariantCulture)];
        if (container is { Length: > 0 })
        {
            arguments.Add("--container=" + container);
        }

        if (follow)
        {
            arguments.Add("--follow");
        }

        if (previous)
        {
            arguments.Add("--previous");
        }

        return RunAsync(arguments, cancellationToken, onLine);
    }

    // ------------------------------------------------------------------ changing

    /// <summary>
    /// What applying <paramref name="manifest"/> would change, from the cluster's own server-side dry run (its
    /// defaults, admission and validation included): each object as it is now (null when it would be created) and
    /// as it would be. Nothing changes.
    /// </summary>
    public async Task<IReadOnlyList<KubeApplyChange>> DryRunApplyAsync(string? context, string? ns, string manifest, CancellationToken cancellationToken)
    {
        var result = await RunAsync([.. Scope(context, ns), "apply", "--dry-run=server", "-o", "json", "-f", "-"], cancellationToken, input: manifest).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new KubectlException(result.Message);
        }

        var after = Parse(result.Output);
        var items = KubeKinds.Str(after["kind"]) is "List" ? Items(after) : [after];
        var changes = new List<KubeApplyChange>();
        foreach (var item in items)
        {
            var kind = KubeKinds.Str(item["kind"]) ?? string.Empty;
            var name = KubeKinds.Str(item["metadata"]?["name"]) ?? string.Empty;
            var itemNamespace = KubeKinds.Str(item["metadata"]?["namespace"]);
            var apiVersion = KubeKinds.Str(item["apiVersion"]) ?? string.Empty;
            // kubectl's fully qualified type, Deployment.v1.apps, so a kind two groups serve isn't mistaken.
            var slash = apiVersion.IndexOf('/', StringComparison.Ordinal);
            var type = slash > 0 ? kind + "." + apiVersion[(slash + 1)..] + "." + apiVersion[..slash] : kind;
            var live = await RunAsync([.. Scope(context, itemNamespace), "get", type, name, "-o", "json", "--ignore-not-found"], cancellationToken).ConfigureAwait(false);
            if (!live.Succeeded)
            {
                throw new KubectlException(live.Message);
            }

            changes.Add(new KubeApplyChange(kind, name, itemNamespace, live.Output.Trim().Length > 0 ? Parse(live.Output) : null, item));
        }

        return changes;
    }

    /// <summary>Applies <paramref name="manifest"/> (client-side apply, as <c>kubectl apply -f</c>), and returns kubectl's lines.</summary>
    public Task<string> ApplyAsync(string? context, string? ns, string manifest, CancellationToken cancellationToken) =>
        RequireAsync([.. Scope(context, ns), "apply", "-f", "-"], cancellationToken, manifest);

    /// <summary>Deletes a resource; kubectl returns once the cluster accepted it, not when it is gone.</summary>
    public Task<string> DeleteAsync(string? context, KubeResource resource, CancellationToken cancellationToken) =>
        RequireAsync([.. Scope(context, resource.Namespace), "delete", resource.Kind.Resource, resource.Name, "--wait=false"], cancellationToken);

    /// <summary>Sets a deployment's, stateful set's or replica set's replicas.</summary>
    public Task<string> ScaleAsync(string? context, KubeResource resource, int replicas, CancellationToken cancellationToken) =>
        RequireAsync([.. Scope(context, resource.Namespace), "scale", resource.Reference, "--replicas=" + replicas.ToString(CultureInfo.InvariantCulture)], cancellationToken);

    /// <summary>Restarts a deployment's, stateful set's or daemon set's pods, one by one as its rollout says.</summary>
    public Task<string> RestartAsync(string? context, KubeResource resource, CancellationToken cancellationToken) =>
        RequireAsync([.. Scope(context, resource.Namespace), "rollout", "restart", resource.Reference], cancellationToken);

    /// <summary>Marks a node unschedulable (<paramref name="cordon"/>) or schedulable again.</summary>
    public Task<string> CordonAsync(string? context, string node, bool cordon, CancellationToken cancellationToken) =>
        RequireAsync([.. Scope(context, null), cordon ? "cordon" : "uncordon", node], cancellationToken);

    // ------------------------------------------------------------------ command lines the IDE runs elsewhere

    /// <summary>
    /// The command line of a shell in a pod's container, for the terminal: <c>kubectl exec -it</c> running <c>bash</c>
    /// where the image has it, else <c>sh</c>.
    /// </summary>
    public IReadOnlyList<string> ExecCommand(string? context, string? ns, string pod, string? container)
    {
        List<string> arguments = [.. Tool, .. Scope(context, ns), "exec", "-it", pod];
        if (container is { Length: > 0 })
        {
            arguments.Add("--container=" + container);
        }

        arguments.AddRange(["--", "sh", "-c", "command -v bash >/dev/null && exec bash || exec sh"]);
        return arguments;
    }

    /// <summary>The arguments of <c>port-forward</c> from <paramref name="localPort"/> (0: one kubectl picks) to a resource's port.</summary>
    public IReadOnlyList<string> PortForwardArguments(string? context, KubeResource resource, int localPort, int remotePort) =>
        [.. Scope(context, resource.Namespace), "port-forward", resource.Kind.Resource + "/" + resource.Name, (localPort == 0 ? string.Empty : localPort.ToString(CultureInfo.InvariantCulture)) + ":" + remotePort.ToString(CultureInfo.InvariantCulture)];

    /// <summary><c>--context</c> and <c>--namespace</c>, each when given.</summary>
    public static List<string> Scope(string? context, string? ns)
    {
        var arguments = new List<string>();
        if (context is { Length: > 0 })
        {
            arguments.Add("--context=" + context);
        }

        if (ns is { Length: > 0 })
        {
            arguments.Add("--namespace=" + ns);
        }

        return arguments;
    }

    // ------------------------------------------------------------------ running the CLI

    /// <summary>
    /// Runs one command to its end, with <paramref name="input"/> on its standard input. <paramref name="onLine"/>
    /// hears each line of its output as it arrives (a followed log).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "kubectl, the user's CLI (ADR 0143)")]
    public async Task<KubectlResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken, Action<string>? onLine = null, string? input = null)
    {
        // kubectl on the login shell's PATH (M56): a Kubernetes window restored at startup lists while it comes in.
        await Codalus.Rpc.ProcessEnvironment.WhenReadyAsync(cancellationToken).ConfigureAwait(false);
        var start = new ProcessStartInfo(Tool[0])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in Tool.Skip(1).Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in Environment)
        {
            start.Environment[name] = value;
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new KubectlException(DidNotStart(Name));
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new KubectlException(NotFound(Name, Setting, ex.Message), ex);
        }

        using (process)
        {
            if (input is not null)
            {
                try
                {
                    await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // kubectl ended before reading it all: its exit code and stderr say why.
                }
            }

            try
            {
                process.StandardInput.Close();
            }
            catch (IOException)
            {
            }

            var output = new StringBuilder();
            var error = new StringBuilder();
            async Task ReadAsync(StreamReader reader, StringBuilder into, bool report)
            {
                while (await reader.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
                {
                    lock (into)
                    {
                        into.Append(line).Append('\n');
                    }

                    if (report)
                    {
                        onLine?.Invoke(line);
                    }
                }
            }

            var reading = Task.WhenAll(ReadAsync(process.StandardOutput, output, true), ReadAsync(process.StandardError, error, false));
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    ProcessTree.Kill(process);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }

                throw;
            }

            await reading.ConfigureAwait(false);
            return new KubectlResult(process.ExitCode, output.ToString(), error.ToString());
        }
    }

    private async Task<string> RequireAsync(List<string> arguments, CancellationToken cancellationToken, string? input = null)
    {
        var result = await RunAsync(arguments, cancellationToken, input: input).ConfigureAwait(false);
        return result.Succeeded ? result.Output : throw new KubectlException(result.Message);
    }

    private async Task<JsonObject> JsonAsync(List<string> arguments, CancellationToken cancellationToken) =>
        Parse(await RequireAsync(arguments, cancellationToken).ConfigureAwait(false));

    private static JsonObject Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? throw new KubectlException(NotJson(Localizer.Get("msg.kubernetes.notJsonObject", "it isn't a JSON object")));
        }
        catch (JsonException ex)
        {
            throw new KubectlException(NotJson(ex.Message), ex);
        }
    }

    private static IEnumerable<JsonObject> Items(JsonObject list) => (list["items"] as JsonArray)?.OfType<JsonObject>() ?? [];
}

/// <summary>One object of an apply: as the cluster has it now (null: it would be created) and as it would be after.</summary>
public sealed record KubeApplyChange(string Kind, string Name, string? Namespace, JsonObject? Before, JsonObject After)
{
    /// <summary><c>Deployment web (shop)</c>.</summary>
    public string Display => Kind + " " + Name + (Namespace is { Length: > 0 } ? " (" + Namespace + ")" : string.Empty);

    /// <summary>Whether applying changes it: a new object, or one whose spec, labels or data differ.</summary>
    public bool Changes => Before is null || KubeYaml.Write(KubeYaml.ForDiff(Before)) != KubeYaml.Write(KubeYaml.ForDiff(After));
}
