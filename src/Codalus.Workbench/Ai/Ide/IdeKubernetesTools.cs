namespace Codalus.Workbench.Ai.Ide;

/// <summary>
/// M79a's tools for agents (ADR 0143, D72): the user's Kubernetes clusters through their kubectl, as the Kubernetes
/// window shows them. Reading (contexts, lists, descriptions, YAML with secrets' values redacted, logs) never asks;
/// every change (apply, delete, scale, restart) asks the user each time, with the cluster's own dry run of it, and a
/// context marked as production is asked about every time.
/// </summary>
public static class IdeKubernetesTools
{
    private const string Scope =
        """
        "context":{"type":"string","description":"A context of the user's kubeconfig; the Kubernetes window's (else kubectl's current one) when empty. kubernetes_contexts lists them."},
        "namespace":{"type":"string","description":"The namespace; the Kubernetes window's (else the context's) when empty; * for every namespace (lists only)."}
        """;

    private const string Resource =
        """
        "kind":{"type":"string","description":"The kind, as kubectl takes it: deployments, pods, services, configmaps, nodes, a custom resource's plural (certificates.cert-manager.io)…"},
        "name":{"type":"string","description":"The resource's name."}
        """;

    /// <summary>The group's tools, in the order agents see them.</summary>
    public static IReadOnlyList<IdeToolDefinition> Tools { get; } =
    [
        IdeTools.Read("kubernetes_contexts", "The contexts of the user's kubeconfig (through their kubectl): which is kubectl's current one, which one Codalus IDE's Kubernetes window shows, and which the user marked as production.", "{}"),
        IdeTools.Read("kubernetes_list", "The resources of a kind in a namespace of a cluster, with their status (a pod's phase or why it fails, a workload's ready replicas, a service's address) and age, as the Kubernetes window lists them.", "{" + Scope + ""","kind":{"type":"string","description":"The kind, as kubectl takes it: deployments, pods, services, ingresses, configmaps, secrets, nodes, events, a custom resource's plural…"}}""", "kind"),
        IdeTools.Read("kubernetes_describe", "kubectl describe of a resource: its state, its conditions and its recent events (why a pod doesn't start, why a deployment doesn't roll out).", "{" + Scope + "," + Resource + "}", "kind", "name"),
        IdeTools.Read("kubernetes_get", "A resource as YAML, without the server's bookkeeping (managedFields, the last-applied copy). A Secret's values are redacted.", "{" + Scope + "," + Resource + "}", "kind", "name"),
        IdeTools.Read("kubernetes_logs", "The end of a pod's log (one container's, the first one's by default), or the log of its container's previous run (a crashed one's last words).", "{" + Scope + ""","pod":{"type":"string","description":"The pod's name. kubernetes_list with kind pods lists them."},"container":{"type":"string","description":"The container; the pod's first when empty."},"lines":{"type":"integer","description":"At most this many lines from the end (default 200, at most 2000)."},"previous":{"type":"boolean","description":"The log of the container's previous run."}}""", "pod"),
        IdeTools.ClusterChange("kubernetes_apply", "Apply a manifest (kubectl apply) to a cluster. The cluster checks it first (a server-side dry run) and the user sees what would change and approves it, every time; a production context is never allowed for the chat. Returns what changed, or the cluster's reason for refusing it.", "{" + Scope + ""","manifest":{"type":"string","description":"The manifest's YAML (one or more documents separated by ---)."},"path":{"type":"string","description":"Or a manifest file, relative to the workspace root."}}"""),
        IdeTools.ClusterChange("kubernetes_delete", "Delete a resource from a cluster (what it owns goes with it). The user approves it every time.", "{" + Scope + "," + Resource + "}", "kind", "name"),
        IdeTools.ClusterChange("kubernetes_scale", "Set the replicas of a deployment, stateful set or replica set. The user approves it every time.", "{" + Scope + "," + Resource + ""","replicas":{"type":"integer","description":"The number of replicas (0 stops every pod)."}}""", "kind", "name", "replicas"),
        IdeTools.ClusterChange("kubernetes_restart", "Restart a deployment's, stateful set's or daemon set's pods (kubectl rollout restart), one by one as its rollout says. The user approves it every time.", "{" + Scope + "," + Resource + "}", "kind", "name"),
    ];
}
