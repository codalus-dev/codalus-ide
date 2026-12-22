// A stand-in for kubectl (M79a): the commands the Kubernetes window runs, against a cluster kept in a JSON file, with
// kubectl's own output and messages. CODALUS_FAKE_KUBECTL_CLUSTER names the file (cluster.json beside this program by
// default); CODALUS_FAKE_KUBECTL_LOG, when set, gets each command line. The file:
//
//   { "current": "dev",
//     "contexts": [ { "name": "dev", "cluster": "dev", "user": "dev", "namespace": "shop" } ],
//     "clusters": { "dev": { "objects": [ <Kubernetes objects> ], "logs": { "<ns>/<pod>/<container>": [ "line" ] },
//                            "openapi": { "<get --raw path>": <document> },
//                            "unreachable": false, "forbidNamespaces": false } } }
//
// M79c: `exec -i POD -c C -- sh -c script` runs the script here (as the SSH stand-in does), or fails as an image without
// a shell does for a container in the cluster's "noShell" list ("<namespace>/<pod>/<container>"); `debug POD --target`
// adds a running ephemeral container (one of an image named …/missing… waits in ErrImagePull).
//
// `kubectl kustomize <dir>` joins the kustomization's resources (M79b). With `helm` as its first argument it stands in for
// Helm's `helm template <release> <chart> [--values file] [--namespace ns]`: each template of the chart with
// {{ .Values.a.b }}, {{ .Release.Name }}, {{ .Release.Namespace }} and {{ .Chart.Name }} filled in, under Helm's
// `# Source:` comments; a value the values don't have fails as Helm does.

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

var clusterFile = Environment.GetEnvironmentVariable("CODALUS_FAKE_KUBECTL_CLUSTER") is { Length: > 0 } file ? file : Path.Combine(AppContext.BaseDirectory, "cluster.json");
if (Environment.GetEnvironmentVariable("CODALUS_FAKE_KUBECTL_LOG") is { Length: > 0 } log)
{
    AppendLine(log, string.Join(' ', args) + "\n");
}

Console.OutputEncoding = new UTF8Encoding(false);
try
{
    return args is ["helm", .. var helm] ? FakeHelm.Run(helm) : await new FakeKubectl(clusterFile).RunAsync(args);
}
catch (KubectlError error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

// The IDE runs several at once: on Windows a second writer is refused while the first has the file open.
static void AppendLine(string path, string line)
{
    for (var attempt = 0; ; attempt++)
    {
        try
        {
            File.AppendAllText(path, line);
            return;
        }
        catch (IOException) when (attempt < 500)
        {
            Thread.Sleep(10);
        }
    }
}

internal sealed class KubectlError(string message) : Exception(message);

internal sealed class FakeKubectl(string clusterFile)
{
    private static readonly (string Plural, string Kind, string ApiVersion, bool Namespaced, string Short)[] s_kinds =
    [
        ("pods", "Pod", "v1", true, "po"),
        ("services", "Service", "v1", true, "svc"),
        ("configmaps", "ConfigMap", "v1", true, "cm"),
        ("secrets", "Secret", "v1", true, ""),
        ("serviceaccounts", "ServiceAccount", "v1", true, "sa"),
        ("persistentvolumeclaims", "PersistentVolumeClaim", "v1", true, "pvc"),
        ("persistentvolumes", "PersistentVolume", "v1", false, "pv"),
        ("nodes", "Node", "v1", false, "no"),
        ("namespaces", "Namespace", "v1", false, "ns"),
        ("events", "Event", "v1", true, "ev"),
        ("deployments", "Deployment", "apps/v1", true, "deploy"),
        ("statefulsets", "StatefulSet", "apps/v1", true, "sts"),
        ("daemonsets", "DaemonSet", "apps/v1", true, "ds"),
        ("replicasets", "ReplicaSet", "apps/v1", true, "rs"),
        ("jobs", "Job", "batch/v1", true, ""),
        ("cronjobs", "CronJob", "batch/v1", true, "cj"),
        ("ingresses", "Ingress", "networking.k8s.io/v1", true, "ing"),
        ("networkpolicies", "NetworkPolicy", "networking.k8s.io/v1", true, "netpol"),
        ("storageclasses", "StorageClass", "storage.k8s.io/v1", false, "sc"),
        ("customresourcedefinitions", "CustomResourceDefinition", "apiextensions.k8s.io/v1", false, "crd"),
    ];

    private JsonObject _state = new();
    private JsonObject _cluster = new();
    private string _context = string.Empty;
    private string? _namespace;
    private bool _allNamespaces;
    private bool _namespaceGiven;

    public async Task<int> RunAsync(string[] args)
    {
        _state = JsonNode.Parse(File.ReadAllText(clusterFile))!.AsObject();
        var rest = new List<string>();
        string? output = null;
        var flags = new Dictionary<string, string>(StringComparer.Ordinal);
        var dashDash = -1;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--")
            {
                dashDash = rest.Count;
                rest.AddRange(args.Skip(i + 1));
                break;
            }

            if (arg.StartsWith("--context=", StringComparison.Ordinal))
            {
                _context = arg["--context=".Length..];
            }
            else if (arg.StartsWith("--namespace=", StringComparison.Ordinal))
            {
                _namespace = arg["--namespace=".Length..];
                _namespaceGiven = true;
            }
            else if (arg is "-n" or "--namespace")
            {
                _namespace = args[++i];
                _namespaceGiven = true;
            }
            else if (arg is "-A" or "--all-namespaces")
            {
                _allNamespaces = true;
            }
            else if (arg == "-o")
            {
                output = args[++i];
            }
            else if (arg.StartsWith("-o", StringComparison.Ordinal) && arg.Length > 2)
            {
                output = arg[2..].TrimStart('=');
            }
            else if (arg is "-f")
            {
                flags["-f"] = args[++i];
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                var eq = arg.IndexOf('=', StringComparison.Ordinal);
                flags[eq > 0 ? arg[..eq] : arg] = eq > 0 ? arg[(eq + 1)..] : "true";
            }
            else if (arg is "-it" or "-i" or "-t")
            {
                flags[arg] = "true";
            }
            else
            {
                rest.Add(arg);
            }
        }

        if (rest.Count >= 2 && rest[0] == "config" && rest[1] == "view")
        {
            return ConfigView();
        }

        if (rest.Count >= 2 && rest[0] == "kustomize")
        {
            return Kustomize(rest[1]);
        }

        SelectContext();
        var verb = rest.Count > 0 ? rest[0] : throw new KubectlError("error: You must specify the type of resource to get.");
        return verb switch
        {
            "get" when flags.ContainsKey("--raw") => Raw(rest[1]),
            "get" => Get(rest.Skip(1).ToList(), output, flags.ContainsKey("--ignore-not-found")),
            "describe" => Describe(rest[1], rest[2]),
            "logs" => await LogsAsync(rest[1], flags),
            "apply" => Apply(flags, output),
            "delete" => Delete(rest[1], rest[2]),
            "scale" => Scale(rest[1], int.Parse(flags["--replicas"], CultureInfo.InvariantCulture)),
            "rollout" when rest[1] == "restart" => Restart(rest[2]),
            "cordon" or "uncordon" => Cordon(rest[1], verb == "cordon"),
            "port-forward" => await PortForwardAsync(rest[1], rest[2]),
            "exec" => Exec(rest[1], flags, dashDash >= 0 ? [.. rest.Skip(dashDash)] : []),
            "debug" => Debug(rest[1], flags, dashDash >= 0 ? [.. rest.Skip(dashDash)] : []),
            _ => throw new KubectlError($"error: unknown command \"{verb}\" for \"kubectl\""),
        };
    }

    // ------------------------------------------------------------------ M79b: schemas and Kustomize

    private int Raw(string path)
    {
        var key = path.Split('?')[0];
        var document = _cluster["openapi"]?[key] ?? throw new KubectlError($"Error from server (NotFound): the server could not find the requested resource");
        Console.Out.Write(document.ToJsonString());
        Console.Out.Write('\n');
        return 0;
    }

    private static readonly string[] s_kustomizations = ["kustomization.yaml", "kustomization.yml", "Kustomization"];

    private static int Kustomize(string folder)
    {
        var file = s_kustomizations.Select(n => Path.Combine(folder, n)).FirstOrDefault(File.Exists)
            ?? throw new KubectlError($"error: unable to find one of 'kustomization.yaml', 'kustomization.yml' or 'Kustomization' in directory '{Path.GetFullPath(folder)}'");
        var stream = new YamlStream();
        stream.Load(new StringReader(File.ReadAllText(file)));
        var root = (YamlMappingNode)stream.Documents[0].RootNode;
        var prefix = root.Children.TryGetValue(new YamlScalarNode("namePrefix"), out var p) ? ((YamlScalarNode)p).Value : null;
        var parts = new List<string>();
        if (root.Children.TryGetValue(new YamlScalarNode("resources"), out var resources))
        {
            foreach (var resource in ((YamlSequenceNode)resources).Children.OfType<YamlScalarNode>())
            {
                var path = Path.Combine(folder, resource.Value!);
                if (!File.Exists(path))
                {
                    throw new KubectlError($"error: accumulating resources: accumulation err='accumulating resources from '{resource.Value}': open {Path.GetFullPath(path)}: no such file or directory'");
                }

                var text = File.ReadAllText(path).Trim();
                parts.Add(prefix is null ? text : System.Text.RegularExpressions.Regex.Replace(text, @"(?m)^(  name: )(\S+)", "${1}" + prefix + "$2", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)));
            }
        }

        Console.Out.Write(string.Join("\n---\n", parts) + "\n");
        return 0;
    }

    // ------------------------------------------------------------------ contexts

    private int ConfigView()
    {
        var contexts = new JsonArray();
        foreach (var c in Contexts())
        {
            var context = new JsonObject { ["cluster"] = Str(c["cluster"]), ["user"] = Str(c["user"]) };
            if (Str(c["namespace"]) is { } ns)
            {
                context["namespace"] = ns;
            }

            contexts.Add(new JsonObject { ["name"] = Str(c["name"]), ["context"] = context });
        }

        Write(new JsonObject { ["kind"] = "Config", ["apiVersion"] = "v1", ["current-context"] = Str(_state["current"]) ?? "", ["contexts"] = contexts });
        return 0;
    }

    private IEnumerable<JsonObject> Contexts() => (_state["contexts"] as JsonArray)?.OfType<JsonObject>() ?? [];

    private void SelectContext()
    {
        if (_context.Length == 0)
        {
            _context = Str(_state["current"]) ?? throw new KubectlError("error: current-context is not set");
        }

        var context = Contexts().FirstOrDefault(c => Str(c["name"]) == _context) ?? throw new KubectlError($"error: context \"{_context}\" does not exist");
        _cluster = _state["clusters"]?[Str(context["cluster"]) ?? ""] as JsonObject ?? throw new KubectlError($"error: cluster \"{Str(context["cluster"])}\" does not exist");
        if (_cluster["unreachable"]?.GetValue<bool>() == true)
        {
            throw new KubectlError("Unable to connect to the server: dial tcp 10.0.0.1:6443: i/o timeout");
        }

        _namespace ??= Str(context["namespace"]) ?? "default";
    }

    // ------------------------------------------------------------------ reading

    private JsonArray Objects => _cluster["objects"] as JsonArray ?? (JsonArray)(_cluster["objects"] = new JsonArray());

    private (string Plural, string Kind, string ApiVersion, bool Namespaced) Kind(string type)
    {
        var name = type.Split('/')[0];
        foreach (var k in s_kinds)
        {
            var group = k.ApiVersion.Contains('/', StringComparison.Ordinal) ? k.ApiVersion[..k.ApiVersion.IndexOf('/', StringComparison.Ordinal)] : "";
            var version = k.ApiVersion.Contains('/', StringComparison.Ordinal) ? k.ApiVersion[(k.ApiVersion.IndexOf('/', StringComparison.Ordinal) + 1)..] : k.ApiVersion;
            if (name == k.Plural || name == k.Short || string.Equals(name, k.Kind, StringComparison.OrdinalIgnoreCase) || name == k.Kind.ToLowerInvariant() + "s"
                || name == k.Plural + "." + group || name == k.Kind + "." + version + "." + group || (group.Length == 0 && name == k.Kind + "." + version))
            {
                return (k.Plural, k.Kind, k.ApiVersion, k.Namespaced);
            }
        }

        // The cluster's custom resources, from its CRDs.
        foreach (var crd in Objects.OfType<JsonObject>().Where(o => Str(o["kind"]) == "CustomResourceDefinition"))
        {
            var spec = crd["spec"]!;
            var group = Str(spec["group"])!;
            var plural = Str(spec["names"]?["plural"])!;
            var kind = Str(spec["names"]?["kind"])!;
            var version = Str((spec["versions"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault()?["name"]) ?? "v1";
            if (name == plural || name == plural + "." + group || string.Equals(name, kind, StringComparison.OrdinalIgnoreCase) || name == kind + "." + version + "." + group)
            {
                return (plural + "." + group, kind, group + "/" + version, Str(spec["scope"]) != "Cluster");
            }
        }

        throw new KubectlError($"error: the server doesn't have a resource type \"{name}\"");
    }

    private IEnumerable<JsonObject> Find(string kind, string? ns) =>
        Objects.OfType<JsonObject>().Where(o => Str(o["kind"]) == kind && (ns is null || Str(o["metadata"]?["namespace"]) == ns));

    private int Get(List<string> rest, string? output, bool ignoreNotFound)
    {
        if (output != "json")
        {
            throw new KubectlError("error: the fake kubectl writes only -o json");
        }

        var types = rest[0];
        if (rest.Count > 1 || types.Contains('/', StringComparison.Ordinal))
        {
            var (type, name) = rest.Count > 1 ? (types, rest[1]) : (types.Split('/')[0], types.Split('/')[1]);
            var k = Kind(type);
            var item = Find(k.Kind, k.Namespaced ? _namespace : null).FirstOrDefault(o => Str(o["metadata"]?["name"]) == name);
            if (item is null)
            {
                if (ignoreNotFound)
                {
                    return 0;
                }

                throw new KubectlError($"Error from server (NotFound): {k.Plural.Split('.')[0]} \"{name}\" not found");
            }

            Write(item);
            return 0;
        }

        var items = new JsonArray();
        foreach (var type in types.Split(','))
        {
            var k = Kind(type);
            if (k.Kind == "Namespace" && _cluster["forbidNamespaces"]?.GetValue<bool>() == true)
            {
                throw new KubectlError($"Error from server (Forbidden): namespaces is forbidden: User \"{_context}\" cannot list resource \"namespaces\" in API group \"\" at the cluster scope");
            }

            foreach (var item in Find(k.Kind, k.Namespaced && !_allNamespaces ? _namespace : null))
            {
                items.Add(item.DeepClone());
            }
        }

        Write(new JsonObject { ["apiVersion"] = "v1", ["kind"] = "List", ["items"] = items, ["metadata"] = new JsonObject { ["resourceVersion"] = "" } });
        return 0;
    }

    private JsonObject One(string type, string name)
    {
        var k = Kind(type);
        return Find(k.Kind, k.Namespaced ? _namespace : null).FirstOrDefault(o => Str(o["metadata"]?["name"]) == name)
            ?? throw new KubectlError($"Error from server (NotFound): {k.Plural.Split('.')[0]} \"{name}\" not found");
    }

    private int Describe(string type, string name)
    {
        var item = One(type, name);
        var metadata = item["metadata"]!;
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Name:         {name}\n");
        if (Str(metadata["namespace"]) is { } ns)
        {
            text.Append(CultureInfo.InvariantCulture, $"Namespace:    {ns}\n");
        }

        var labels = (metadata["labels"] as JsonObject)?.Select(p => p.Key + "=" + Str(p.Value)).ToList() ?? [];
        text.Append("Labels:       ").Append(labels.Count > 0 ? string.Join("\n              ", labels) : "<none>").Append('\n');
        if (item["spec"]?["replicas"] is { } replicas)
        {
            text.Append(CultureInfo.InvariantCulture, $"Replicas:     {replicas} desired | {item["status"]?["readyReplicas"] ?? 0} ready\n");
        }

        if (Str(item["status"]?["phase"]) is { } phase)
        {
            text.Append(CultureInfo.InvariantCulture, $"Status:       {phase}\n");
        }

        var events = Objects.OfType<JsonObject>().Where(o => Str(o["kind"]) == "Event" && Str(o["involvedObject"]?["name"]) == name).ToList();
        text.Append("Events:");
        if (events.Count == 0)
        {
            text.Append("       <none>\n");
        }
        else
        {
            text.Append("\n  Type    Reason   Message\n  ----    ------   -------\n");
            foreach (var e in events)
            {
                text.Append(CultureInfo.InvariantCulture, $"  {Str(e["type"])}  {Str(e["reason"])}  {Str(e["message"])}\n");
            }
        }

        Console.Write(text.ToString());
        return 0;
    }

    private async Task<int> LogsAsync(string pod, Dictionary<string, string> flags)
    {
        var item = One("pods", pod);
        var containers = (item["spec"]?["containers"] as JsonArray)?.OfType<JsonObject>().Select(c => Str(c["name"])!).ToList() ?? [];
        var container = flags.TryGetValue("--container", out var c) ? c : null;
        if (container is null && containers.Count > 1)
        {
            throw new KubectlError($"error: a container name must be specified for pod {pod}, choose one of: [{string.Join(' ', containers)}]");
        }

        container ??= containers.FirstOrDefault() ?? "";
        var key = _namespace + "/" + pod + "/" + container + (flags.ContainsKey("--previous") ? "/previous" : "");
        var lines = (_cluster["logs"]?[key] as JsonArray)?.Select(l => Str(l) ?? "").ToList();
        if (lines is null && flags.ContainsKey("--previous"))
        {
            throw new KubectlError($"Error from server (BadRequest): previous terminated container \"{container}\" in pod \"{pod}\" not found");
        }

        lines ??= [];
        var tail = flags.TryGetValue("--tail", out var t) ? int.Parse(t, CultureInfo.InvariantCulture) : -1;
        foreach (var line in tail >= 0 ? lines.TakeLast(tail) : lines)
        {
            Console.WriteLine(line);
        }

        if (flags.ContainsKey("--follow"))
        {
            // A followed log: a new line now and then, until the IDE stops following (it ends the process).
            for (var n = 1; ; n++)
            {
                await Task.Delay(500);
                Console.WriteLine($"follow line {n}");
            }
        }

        return 0;
    }

    // ------------------------------------------------------------------ changing

    private int Apply(Dictionary<string, string> flags, string? output)
    {
        var dryRun = flags.TryGetValue("--dry-run", out var d) ? d : null;
        var input = flags.TryGetValue("-f", out var f) && f != "-" ? File.ReadAllText(f) : Console.In.ReadToEnd();
        var documents = ReadYaml(input);
        var results = new List<JsonObject>();
        var lines = new List<string>();
        foreach (var document in documents)
        {
            if (Str(document["kind"]) is not { } kindName || Str(document["apiVersion"]) is not { } apiVersion)
            {
                throw new KubectlError("error: error validating \"STDIN\": error validating data: [apiVersion not set, kind not set]; if you choose to ignore these errors, turn validation off with --validate=false");
            }

            var match = s_kinds.FirstOrDefault(k => k.Kind == kindName && k.ApiVersion == apiVersion);
            (string Plural, string Kind, string ApiVersion, bool Namespaced) custom = default;
            if (match.Kind is null)
            {
                try
                {
                    custom = Kind(kindName);
                }
                catch (KubectlError)
                {
                }
            }

            if (match.Kind is null && custom.Kind is null)
            {
                throw new KubectlError($"error: resource mapping not found for name: \"{Str(document["metadata"]?["name"])}\" namespace: \"\" from \"STDIN\": no matches for kind \"{kindName}\" in version \"{apiVersion}\"");
            }

            var namespaced = match.Kind is not null ? match.Namespaced : custom.Namespaced;
            var plural = match.Kind is not null ? match.Plural : custom.Plural!;
            var metadata = document["metadata"] as JsonObject ?? throw new KubectlError("error: error validating \"STDIN\": error validating data: ValidationError(" + kindName + "): missing required field \"metadata\"");
            var name = Str(metadata["name"]) ?? throw new KubectlError("error: error when retrieving current configuration of:\nResource: \"" + plural + "\", GroupVersionKind: \"" + kindName + "\"\nName: \"\", Namespace: \"" + _namespace + "\"\nfrom server for: \"STDIN\": resource name may not be empty");
            if (namespaced)
            {
                var given = Str(metadata["namespace"]);
                if (given is not null && _namespace is not null && _namespaceGiven && given != _namespace)
                {
                    throw new KubectlError($"error: the namespace from the provided object \"{given}\" does not match the namespace \"{_namespace}\". You must pass '--namespace={given}' to perform this operation.");
                }

                metadata["namespace"] = given ?? _namespace;
            }

            if (kindName == "Deployment" && document["spec"]?["replicas"] is { } r && r.GetValueKind() != JsonValueKind.Number)
            {
                throw new KubectlError($"Error from server (BadRequest): error when creating \"STDIN\": Deployment in version \"v1\" cannot be handled as a Deployment: json: cannot unmarshal string into Go struct field DeploymentSpec.spec.replicas of type int32");
            }

            var ns = namespaced ? Str(metadata["namespace"]) : null;
            var existing = Find(kindName, ns).FirstOrDefault(o => Str(o["metadata"]?["name"]) == name);
            JsonObject after;
            string verb;
            if (existing is null)
            {
                after = (JsonObject)document.DeepClone();
                var m = (JsonObject)after["metadata"]!;
                m["uid"] = Guid.NewGuid().ToString();
                m["creationTimestamp"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                m["resourceVersion"] = "1";
                m["generation"] = 1;
                if (kindName == "Deployment")
                {
                    after["status"] = new JsonObject { ["readyReplicas"] = document["spec"]?["replicas"]?.GetValue<int>() ?? 1 };
                }

                verb = "created";
            }
            else
            {
                // Merged into what the cluster has, objects key by key and lists replaced, as a strategic merge does for most fields.
                after = (JsonObject)existing.DeepClone();
                var given = (JsonObject)document.DeepClone();
                given.Remove("status");
                Merge(after, given);

                var changed = !JsonNode.DeepEquals(Strip(existing), Strip(after));
                if (changed)
                {
                    var m = (JsonObject)after["metadata"]!;
                    m["resourceVersion"] = (int.Parse(Str(m["resourceVersion"]) ?? "1", CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
                    m["generation"] = (m["generation"]?.GetValue<int>() ?? 1) + 1;
                }

                verb = changed ? "configured" : "unchanged";
            }

            results.Add(after);
            lines.Add($"{Singular(plural, kindName, apiVersion)}/{name} {verb}{(dryRun is not null ? " (server dry run)" : "")}");
            if (dryRun is null)
            {
                if (existing is not null)
                {
                    Objects.Remove(existing);
                }

                Objects.Add(after.DeepClone());
            }
        }

        if (dryRun is null)
        {
            Save();
        }

        if (output == "json")
        {
            Write(results.Count == 1 ? results[0] : new JsonObject { ["apiVersion"] = "v1", ["kind"] = "List", ["items"] = new JsonArray([.. results.Select(r => (JsonNode)r.DeepClone())]) });
        }
        else
        {
            foreach (var line in lines)
            {
                Console.WriteLine(line);
            }
        }

        return 0;
    }

    private static void Merge(JsonObject into, JsonObject from)
    {
        foreach (var (key, value) in from.ToList())
        {
            if (value is JsonObject child && into[key] is JsonObject existing)
            {
                Merge(existing, child);
            }
            else
            {
                into[key] = value?.DeepClone();
            }
        }
    }

    private static JsonObject Strip(JsonObject o)
    {
        var copy = (JsonObject)o.DeepClone();
        if (copy["metadata"] is JsonObject m)
        {
            m.Remove("resourceVersion");
            m.Remove("generation");
        }

        copy.Remove("status");
        return copy;
    }

    private static string Singular(string plural, string kind, string apiVersion)
    {
        var group = apiVersion.Contains('/', StringComparison.Ordinal) ? apiVersion[..apiVersion.IndexOf('/', StringComparison.Ordinal)] : "";
        return kind.ToLowerInvariant() + (group.Length > 0 && !plural.Contains('.', StringComparison.Ordinal) ? "." + group : plural.Contains('.', StringComparison.Ordinal) ? plural[plural.IndexOf('.', StringComparison.Ordinal)..] : "");
    }

    private int Delete(string type, string name)
    {
        var k = Kind(type);
        var item = One(type, name);
        Objects.Remove(item);
        if (k.Kind == "Deployment")
        {
            // Its pods go with it.
            foreach (var pod in Find("Pod", _namespace).Where(p => (Str(p["metadata"]?["name"]) ?? "").StartsWith(name + "-", StringComparison.Ordinal)).ToList())
            {
                Objects.Remove(pod);
            }
        }

        Save();
        Console.WriteLine($"{Singular(k.Plural, k.Kind, k.ApiVersion)} \"{name}\" deleted");
        return 0;
    }

    private int Scale(string reference, int replicas)
    {
        var (type, name) = (reference.Split('/')[0], reference.Split('/')[1]);
        var k = Kind(type);
        var item = One(type, name);
        ((JsonObject)item["spec"]!)["replicas"] = replicas;
        item["status"] ??= new JsonObject();
        ((JsonObject)item["status"]!)["readyReplicas"] = replicas;
        Save();
        Console.WriteLine($"{Singular(k.Plural, k.Kind, k.ApiVersion)}/{name} scaled");
        return 0;
    }

    private int Restart(string reference)
    {
        var (type, name) = (reference.Split('/')[0], reference.Split('/')[1]);
        var k = Kind(type);
        if (k.Kind is not ("Deployment" or "StatefulSet" or "DaemonSet"))
        {
            throw new KubectlError($"error: {k.Plural}/{name} restarting is not supported");
        }

        var item = One(type, name);
        var template = (JsonObject)(item["spec"]!["template"] ??= new JsonObject());
        var metadata = (JsonObject)(template["metadata"] ??= new JsonObject());
        var annotations = (JsonObject)(metadata["annotations"] ??= new JsonObject());
        annotations["kubectl.kubernetes.io/restartedAt"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        Save();
        Console.WriteLine($"{Singular(k.Plural, k.Kind, k.ApiVersion)}/{name} restarted");
        return 0;
    }

    private int Cordon(string node, bool cordon)
    {
        var item = One("nodes", node);
        var spec = (JsonObject)(item["spec"] ??= new JsonObject());
        var already = spec["unschedulable"]?.GetValue<bool>() == true;
        spec["unschedulable"] = cordon;
        Save();
        Console.WriteLine(already == cordon ? $"node/{node} already {(cordon ? "cordoned" : "uncordoned")}" : $"node/{node} {(cordon ? "cordoned" : "uncordoned")}");
        return 0;
    }

    private async Task<int> PortForwardAsync(string reference, string ports)
    {
        var (type, name) = (reference.Split('/')[0], reference.Split('/')[1]);
        One(type, name);
        var parts = ports.Split(':');
        var local = parts[0].Length > 0 ? int.Parse(parts[0], CultureInfo.InvariantCulture) : 0;
        var listener = new TcpListener(IPAddress.Loopback, local);
        try
        {
            listener.Start();
        }
        catch (SocketException)
        {
            throw new KubectlError($"Unable to listen on port {local}: Listeners failed to create with the following errors: [unable to create listener: Error listen tcp4 127.0.0.1:{local}: bind: address already in use]\nerror: unable to listen on any of the requested ports: [{{{local} {parts[1]}}}]");
        }

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Console.WriteLine($"Forwarding from 127.0.0.1:{port} -> {parts[1]}");
        Console.WriteLine($"Forwarding from [::1]:{port} -> {parts[1]}");
        if (_cluster["portForwardEndsAfterMs"]?.GetValue<int>() is { } endsAfter)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(endsAfter);
                Console.Error.WriteLine("error: lost connection to pod");
                Environment.Exit(1);
            });
        }

        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync();
            Console.WriteLine($"Handling connection for {port}");
            var stream = client.GetStream();
            var buffer = new byte[4096];
            _ = await stream.ReadAsync(buffer);
            var body = $"fake {reference}\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"));
        }
    }

    private int Exec(string pod, Dictionary<string, string> flags, IReadOnlyList<string> command)
    {
        var item = One("pods", pod);
        var container = flags.TryGetValue("--container", out var c) ? c : Names(item, "containers").FirstOrDefault() ?? "";
        if (!Names(item, "containers").Concat(Names(item, "ephemeralContainers")).Contains(container))
        {
            throw new KubectlError($"error: unable to upgrade connection: container not found (\"{container}\")");
        }

        if (!flags.ContainsKey("-it") && !flags.ContainsKey("-t"))
        {
            // M79c: a script through sh -c, as the debugger's transport runs it: here, as the SSH stand-in does, unless
            // the container's image has no shell (the cluster's "noShell": "<namespace>/<pod>/<container>").
            if ((_cluster["noShell"] as JsonArray)?.Any(n => Str(n) == $"{_namespace}/{pod}/{container}") == true && command.Count > 0)
            {
                throw new KubectlError($"error: Internal error occurred: error executing command in container: failed to exec in container: failed to start exec \"5b1f0c2e\": OCI runtime exec failed: exec failed: unable to start container process: exec: \"{command[0]}\": executable file not found in $PATH: unknown");
            }

            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(command[0], command.Skip(1)) { UseShellExecute = false })!;
            process.WaitForExit();
            return process.ExitCode;
        }

        Console.WriteLine($"fake shell in {pod}: {string.Join(' ', command)}");
        while (Console.ReadLine() is { } line)
        {
            if (line.Trim() == "exit")
            {
                break;
            }

            Console.WriteLine(line);
        }

        return 0;
    }

    /// <summary>
    /// M79c: <c>kubectl debug POD --target=C --image=I --container=N -- command</c> adds an ephemeral container to the
    /// pod, running at once; an image named <c>…/missing…</c> never pulls (ErrImagePull).
    /// </summary>
    private int Debug(string pod, Dictionary<string, string> flags, IReadOnlyList<string> command)
    {
        var item = One("pods", pod);
        var target = flags.GetValueOrDefault("--target");
        if (target is not null && !Names(item, "containers").Contains(target))
        {
            throw new KubectlError($"error: target container \"{target}\" not found in pod \"{pod}\"");
        }

        var image = flags.GetValueOrDefault("--image") ?? throw new KubectlError("error: --image is required");
        var name = flags.GetValueOrDefault("--container") ?? "debugger-" + Guid.NewGuid().ToString("N")[..5];
        if (Names(item, "ephemeralContainers").Contains(name))
        {
            throw new KubectlError($"error: ephemeral container \"{name}\" already exists");
        }

        var spec = item["spec"]!.AsObject();
        var ephemeral = spec["ephemeralContainers"] as JsonArray ?? (JsonArray)(spec["ephemeralContainers"] = new JsonArray());
        ephemeral.Add(new JsonObject
        {
            ["name"] = name,
            ["image"] = image,
            ["targetContainerName"] = target,
            ["command"] = new JsonArray([.. command.Select(a => (JsonNode?)JsonValue.Create(a))]),
            ["securityContext"] = flags.GetValueOrDefault("--profile") == "general" ? new JsonObject { ["capabilities"] = new JsonObject { ["add"] = new JsonArray("SYS_PTRACE") } } : null,
        });
        var status = item["status"] as JsonObject ?? (JsonObject)(item["status"] = new JsonObject());
        var statuses = status["ephemeralContainerStatuses"] as JsonArray ?? (JsonArray)(status["ephemeralContainerStatuses"] = new JsonArray());
        statuses.Add(new JsonObject
        {
            ["name"] = name,
            ["image"] = image,
            ["ready"] = false,
            ["state"] = image.Contains("/missing", StringComparison.Ordinal)
                ? new JsonObject { ["waiting"] = new JsonObject { ["reason"] = "ErrImagePull", ["message"] = "failed to pull image" } }
                : new JsonObject { ["running"] = new JsonObject { ["startedAt"] = "2026-12-21T09:00:00Z" } },
        });
        Save();
        return 0;
    }

    private static IEnumerable<string> Names(JsonObject pod, string field) =>
        (pod["spec"]?[field] as JsonArray)?.OfType<JsonObject>().Select(c => Str(c["name"]) ?? "") ?? [];

    // ------------------------------------------------------------------ the file and YAML

    private void Save()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.WriteAllText(clusterFile, _state.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                return;
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(50);
            }
        }
    }

    private static void Write(JsonNode node) => Console.WriteLine(node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static List<JsonObject> ReadYaml(string text)
    {
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(text));
        }
        catch (YamlException ex)
        {
            throw new KubectlError($"error: error parsing STDIN: error converting YAML to JSON: yaml: line {ex.Start.Line}: {ex.Message}");
        }

        return [.. stream.Documents.Select(d => ToJson(d.RootNode)).OfType<JsonObject>()];
    }

    private static JsonNode? ToJson(YamlNode node) => node switch
    {
        YamlMappingNode map => new JsonObject(map.Children.Select(p => KeyValuePair.Create(((YamlScalarNode)p.Key).Value ?? "", ToJson(p.Value)))),
        YamlSequenceNode seq => new JsonArray([.. seq.Children.Select(ToJson)]),
        YamlScalarNode { Style: ScalarStyle.Plain } scalar => scalar.Value switch
        {
            null or "" or "null" or "~" => null,
            "true" => JsonValue.Create(true),
            "false" => JsonValue.Create(false),
            var v when long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n is >= int.MinValue and <= int.MaxValue ? JsonValue.Create((int)n) : JsonValue.Create(n),
            var v when double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) => JsonValue.Create(x),
            var v => JsonValue.Create(v),
        },
        YamlScalarNode scalar => JsonValue.Create(scalar.Value ?? ""),
        _ => null,
    };
}

internal static class FakeHelm
{
    public static int Run(string[] args)
    {
        if (args is not ["template", var release, var chart, .. var rest])
        {
            throw new KubectlError("Error: the fake helm runs only 'helm template <release> <chart>'");
        }

        string? valuesFile = null;
        var ns = "default";
        for (var i = 0; i < rest.Length; i++)
        {
            if (rest[i] is "--values" or "-f")
            {
                valuesFile = rest[++i];
            }
            else if (rest[i] is "--namespace" or "-n")
            {
                ns = rest[++i];
            }
        }

        var chartFile = Path.Combine(chart, "Chart.yaml");
        if (!File.Exists(chartFile))
        {
            throw new KubectlError($"Error: Chart.yaml file is missing");
        }

        var chartName = Scalars(File.ReadAllText(chartFile)).GetValueOrDefault("name") ?? Path.GetFileName(chart);
        var values = File.Exists(Path.Combine(chart, "values.yaml")) ? Scalars(File.ReadAllText(Path.Combine(chart, "values.yaml"))) : [];
        if (valuesFile is not null)
        {
            if (!File.Exists(valuesFile))
            {
                throw new KubectlError($"Error: open {valuesFile}: no such file or directory");
            }

            foreach (var (key, value) in Scalars(File.ReadAllText(valuesFile)))
            {
                values[key] = value;
            }
        }

        var output = new StringBuilder();
        foreach (var template in Directory.EnumerateFiles(Path.Combine(chart, "templates"), "*.yaml").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(template);
            var lines = File.ReadAllLines(template);
            var rendered = new List<string>();
            for (var l = 0; l < lines.Length; l++)
            {
                var line = lines[l];
                rendered.Add(System.Text.RegularExpressions.Regex.Replace(line, @"\{\{-?\s*(\.[A-Za-z0-9_.]+)\s*-?\}\}", m =>
                {
                    var reference = m.Groups[1].Value;
                    return reference switch
                    {
                        ".Release.Name" => release,
                        ".Release.Namespace" => ns,
                        ".Chart.Name" => chartName,
                        _ when reference.StartsWith(".Values.", StringComparison.Ordinal) && values.TryGetValue(reference[".Values.".Length..], out var value) => value,
                        _ => throw new KubectlError($"Error: template: {chartName}/templates/{name}:{l + 1}:{m.Index + 3}: executing \"{chartName}/templates/{name}\" at <{reference}>: nil pointer evaluating interface {{}}"),
                    };
                }, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)));
            }

            output.Append("---\n# Source: ").Append(chartName).Append("/templates/").Append(name).Append('\n').Append(string.Join('\n', rendered).TrimEnd()).Append('\n');
        }

        Console.Out.Write(output.ToString());
        return 0;
    }

    /// <summary>A values file's scalars by dotted path (a.b.c).</summary>
    private static Dictionary<string, string> Scalars(string yaml)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        if (stream.Documents.Count > 0)
        {
            Walk(stream.Documents[0].RootNode, string.Empty, result);
        }

        return result;

        static void Walk(YamlNode node, string prefix, Dictionary<string, string> into)
        {
            if (node is YamlMappingNode mapping)
            {
                foreach (var (key, value) in mapping.Children)
                {
                    Walk(value, prefix.Length == 0 ? ((YamlScalarNode)key).Value! : prefix + "." + ((YamlScalarNode)key).Value, into);
                }
            }
            else if (node is YamlScalarNode scalar)
            {
                into[prefix] = scalar.Value ?? string.Empty;
            }
        }
    }
}
