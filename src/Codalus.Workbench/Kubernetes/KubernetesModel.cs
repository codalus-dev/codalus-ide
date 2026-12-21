using System.Globalization;
using System.Text.Json.Nodes;

namespace Codalus.Workbench.Kubernetes;

/// <summary>A context of the user's kubeconfig: its name, cluster, user and default namespace (kubectl's <c>config view</c>).</summary>
public sealed record KubeContext(string Name, string Cluster, string User, string? Namespace);

/// <summary>The kubeconfig's contexts and the current one (null when it names none).</summary>
public sealed record KubeConfigSummary(IReadOnlyList<KubeContext> Contexts, string? Current);

/// <summary>
/// A kind of resource the Kubernetes window lists: its plural resource name (what kubectl takes, <c>deployments</c>,
/// <c>certificates.cert-manager.io</c>), its kind, the group of the tree it is shown in, and whether it lives in a namespace.
/// </summary>
public sealed record KubeKind(string Resource, string Kind, string Category, bool Namespaced)
{
    /// <summary>Whether a pod's logs, a shell and port forwarding apply.</summary>
    public bool IsPod => Resource == "pods";

    /// <summary>Whether <c>scale</c> applies.</summary>
    public bool CanScale => Resource is "deployments" or "statefulsets" or "replicasets";

    /// <summary>Whether <c>rollout restart</c> applies.</summary>
    public bool CanRestart => Resource is "deployments" or "statefulsets" or "daemonsets";
}

/// <summary>
/// A resource as the Kubernetes window shows it: its name and namespace, a status in a word or two (<c>Running</c>,
/// <c>CrashLoopBackOff</c>, <c>2/3 ready</c>, <c>ClusterIP 10.0.0.12</c>), its age, labels, and for a pod its containers.
/// </summary>
public sealed record KubeResource(
    KubeKind Kind,
    string Name,
    string? Namespace,
    string Status,
    KubeHealth Health,
    DateTimeOffset? Created,
    IReadOnlyDictionary<string, string> Labels,
    IReadOnlyList<string> Containers,
    IReadOnlyList<int> Ports,
    int? Replicas)
{
    /// <summary>What kubectl takes: <c>deployments/web</c>.</summary>
    public string Reference => Kind.Resource + "/" + Name;
}

/// <summary>How a resource's status is drawn: fine, on its way, failing, or nothing to say.</summary>
public enum KubeHealth
{
    None,
    Ok,
    Pending,
    Failed,
}

/// <summary>The kinds the Kubernetes window knows, by category, and how a resource's status reads from its JSON.</summary>
public static class KubeKinds
{
    public const string Workloads = "Workloads";
    public const string Network = "Network";
    public const string Config = "Config";
    public const string Storage = "Storage";
    public const string Cluster = "Cluster";
    public const string CustomResources = "Custom Resources";

    /// <summary>The built-in kinds, in the tree's order.</summary>
    public static IReadOnlyList<KubeKind> BuiltIn { get; } =
    [
        new("deployments", "Deployment", Workloads, true),
        new("statefulsets", "StatefulSet", Workloads, true),
        new("daemonsets", "DaemonSet", Workloads, true),
        new("replicasets", "ReplicaSet", Workloads, true),
        new("jobs", "Job", Workloads, true),
        new("cronjobs", "CronJob", Workloads, true),
        new("pods", "Pod", Workloads, true),
        new("services", "Service", Network, true),
        new("ingresses", "Ingress", Network, true),
        new("networkpolicies", "NetworkPolicy", Network, true),
        new("configmaps", "ConfigMap", Config, true),
        new("secrets", "Secret", Config, true),
        new("serviceaccounts", "ServiceAccount", Config, true),
        new("persistentvolumeclaims", "PersistentVolumeClaim", Storage, true),
        new("persistentvolumes", "PersistentVolume", Storage, false),
        new("storageclasses", "StorageClass", Storage, false),
        new("nodes", "Node", Cluster, false),
        new("namespaces", "Namespace", Cluster, false),
        new("events", "Event", Cluster, true),
    ];

    /// <summary>The categories, in the tree's order.</summary>
    public static IReadOnlyList<string> Categories { get; } = [Workloads, Network, Config, Storage, Cluster, CustomResources];

    public static KubeKind? Find(string resource) => BuiltIn.FirstOrDefault(k => k.Resource == resource);

    /// <summary>A built-in kind by its <c>kind</c> (<c>Deployment</c>), as a manifest names it.</summary>
    public static KubeKind? FindByKind(string kind) => BuiltIn.FirstOrDefault(k => string.Equals(k.Kind, kind, StringComparison.Ordinal));

    /// <summary>A resource of <paramref name="kind"/> read from one item of kubectl's <c>get -o json</c>.</summary>
    public static KubeResource Read(KubeKind kind, JsonObject item)
    {
        var metadata = item["metadata"] as JsonObject;
        var name = Str(metadata?["name"]) ?? string.Empty;
        var ns = Str(metadata?["namespace"]);
        DateTimeOffset? created = DateTimeOffset.TryParse(Str(metadata?["creationTimestamp"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var c) ? c : null;
        var labels = (metadata?["labels"] as JsonObject)?.Where(p => p.Value is JsonValue).ToDictionary(p => p.Key, p => Str(p.Value) ?? string.Empty, StringComparer.Ordinal)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var spec = item["spec"] as JsonObject;
        var status = item["status"] as JsonObject;
        var containers = kind.IsPod
            ? (spec?["containers"] as JsonArray)?.OfType<JsonObject>().Select(o => Str(o["name"]) ?? string.Empty).Where(n => n.Length > 0).ToList() ?? []
            : [];
        var ports = kind.IsPod
            ? (spec?["containers"] as JsonArray)?.OfType<JsonObject>().SelectMany(o => (o["ports"] as JsonArray)?.OfType<JsonObject>() ?? []).Select(p => Int(p["containerPort"])).OfType<int>().Distinct().ToList() ?? []
            : kind.Resource == "services"
                ? (spec?["ports"] as JsonArray)?.OfType<JsonObject>().Select(p => Int(p["port"])).OfType<int>().Distinct().ToList() ?? []
                : [];
        var (text, health, replicas) = StatusOf(kind, item, metadata, spec, status);
        return new KubeResource(kind, name, ns, text, health, created, labels, containers, ports, replicas);
    }

    private static (string Text, KubeHealth Health, int? Replicas) StatusOf(KubeKind kind, JsonObject item, JsonObject? metadata, JsonObject? spec, JsonObject? status)
    {
        if (metadata?["deletionTimestamp"] is not null)
        {
            return ("Terminating", KubeHealth.Pending, null);
        }

        switch (kind.Resource)
        {
            case "pods":
            {
                var phase = Str(status?["phase"]) ?? "Unknown";
                var statuses = (status?["containerStatuses"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
                // A waiting or terminated container's reason says more than the phase (CrashLoopBackOff, ImagePullBackOff, Error).
                var reason = statuses.Select(s => Str(s["state"]?["waiting"]?["reason"]) ?? Str(s["state"]?["terminated"]?["reason"])).FirstOrDefault(r => r is { Length: > 0 } && r != "Completed");
                var ready = statuses.Count(s => s["ready"]?.GetValue<bool>() == true);
                var text = reason ?? phase;
                var health = reason is not null || phase is "Failed" or "Unknown" ? KubeHealth.Failed
                    : phase == "Succeeded" ? KubeHealth.None
                    : phase == "Running" && ready == statuses.Count ? KubeHealth.Ok
                    : KubeHealth.Pending;
                return (statuses.Count > 0 && phase == "Running" ? $"{text} · {ready}/{statuses.Count}" : text, health, null);
            }

            case "deployments" or "statefulsets" or "replicasets":
            {
                var wanted = Int(spec?["replicas"]) ?? 1;
                var ready = Int(status?["readyReplicas"]) ?? 0;
                return ($"{ready}/{wanted} ready", ready >= wanted ? KubeHealth.Ok : KubeHealth.Pending, wanted);
            }

            case "daemonsets":
            {
                var wanted = Int(status?["desiredNumberScheduled"]) ?? 0;
                var ready = Int(status?["numberReady"]) ?? 0;
                return ($"{ready}/{wanted} ready", ready >= wanted ? KubeHealth.Ok : KubeHealth.Pending, null);
            }

            case "jobs":
            {
                var failed = Int(status?["failed"]) ?? 0;
                var succeeded = Int(status?["succeeded"]) ?? 0;
                var completions = Int(spec?["completions"]) ?? 1;
                return succeeded >= completions ? ("Complete", KubeHealth.Ok, null)
                    : failed > 0 && Int(status?["active"]) is null or 0 ? ("Failed", KubeHealth.Failed, null)
                    : ($"{succeeded}/{completions} done", KubeHealth.Pending, null);
            }

            case "cronjobs":
                return (spec?["suspend"]?.GetValue<bool>() == true ? "Suspended" : Str(spec?["schedule"]) ?? string.Empty, KubeHealth.None, null);

            case "services":
            {
                var type = Str(spec?["type"]) ?? "ClusterIP";
                var ip = Str(spec?["clusterIP"]);
                return (ip is { Length: > 0 } && ip != "None" ? type + " " + ip : type, KubeHealth.None, null);
            }

            case "nodes":
            {
                var ready = (status?["conditions"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(c => Str(c["type"]) == "Ready");
                var isReady = Str(ready?["status"]) == "True";
                var text = isReady ? "Ready" : "NotReady";
                if (spec?["unschedulable"]?.GetValue<bool>() == true)
                {
                    text += ", SchedulingDisabled";
                }

                return (text, isReady ? KubeHealth.Ok : KubeHealth.Failed, null);
            }

            case "namespaces":
                return (Str(status?["phase"]) ?? string.Empty, KubeHealth.None, null);

            case "persistentvolumeclaims" or "persistentvolumes":
            {
                var phase = Str(status?["phase"]) ?? string.Empty;
                return (phase, phase == "Bound" ? KubeHealth.Ok : phase is "Lost" or "Failed" ? KubeHealth.Failed : KubeHealth.Pending, null);
            }

            case "events":
            {
                var type = Str(item["type"]);
                return ((Str(item["reason"]) ?? string.Empty) + ": " + (Str(item["message"]) ?? string.Empty), type == "Warning" ? KubeHealth.Failed : KubeHealth.None, null);
            }

            case "configmaps" or "secrets":
            {
                var count = (item["data"] as JsonObject)?.Count ?? 0;
                return (count == 1 ? "1 item" : count.ToString(CultureInfo.InvariantCulture) + " items", KubeHealth.None, null);
            }

            default:
            {
                // A custom resource: its Ready condition, as most operators write one.
                var ready = (status?["conditions"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(c => Str(c["type"]) == "Ready");
                return ready is null ? (string.Empty, KubeHealth.None, null)
                    : Str(ready["status"]) == "True" ? ("Ready", KubeHealth.Ok, null)
                    : (Str(ready["reason"]) ?? "Not ready", KubeHealth.Pending, null);
            }
        }
    }

    /// <summary>A custom resource's kind from one item of <c>get crd -o json</c>: its served version's plural and scope.</summary>
    public static KubeKind? ReadCustomResourceDefinition(JsonObject item)
    {
        var spec = item["spec"] as JsonObject;
        var group = Str(spec?["group"]);
        var plural = Str(spec?["names"]?["plural"]);
        var kind = Str(spec?["names"]?["kind"]);
        if (group is null || plural is null || kind is null)
        {
            return null;
        }

        return new KubeKind(plural + "." + group, kind, CustomResources, Str(spec?["scope"]) != "Cluster");
    }

    /// <summary>An age as kubectl prints it: <c>45s</c>, <c>12m</c>, <c>5h</c>, <c>3d</c>.</summary>
    public static string Age(DateTimeOffset? created, DateTimeOffset now)
    {
        if (created is not { } c)
        {
            return string.Empty;
        }

        var span = now - c;
        return span.TotalSeconds < 0 ? "0s"
            : span.TotalMinutes < 1 ? ((int)span.TotalSeconds).ToString(CultureInfo.InvariantCulture) + "s"
            : span.TotalHours < 1 ? ((int)span.TotalMinutes).ToString(CultureInfo.InvariantCulture) + "m"
            : span.TotalDays < 1 ? ((int)span.TotalHours).ToString(CultureInfo.InvariantCulture) + "h"
            : ((int)span.TotalDays).ToString(CultureInfo.InvariantCulture) + "d";
    }

    internal static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    internal static int? Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var i) ? i : node is JsonValue s && s.TryGetValue<string>(out var t) && int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var j) ? j : null;
}
