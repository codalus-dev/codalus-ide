using System.Buffers;
using System.IO.Compression;
using System.Text.Json;
using Codalus.Markup.Host.Json;

namespace Codalus.Markup.Host.Yaml;

/// <summary>A Kubernetes kind a set of schemas knows: its <c>apiVersion</c>, <c>kind</c> and definition.</summary>
internal sealed record KubernetesKind(string ApiVersion, string Kind, string Definition, string? Description);

/// <summary>
/// The Kubernetes API's schemas (M79b, ADR 0143): the bundled ones (Kubernetes 1.38, <c>eng/kubernetes-schema.py</c>), or a
/// cluster's own <c>/openapi/v3</c> documents with its custom resources, converted once to the JSON Schema the host checks
/// with: <c>$ref</c>s into <c>#/definitions</c>, int-or-string and quantities that take a number or a string, and the
/// unknown fields kubectl's strict field validation refuses flagged (an object's <c>additionalProperties: false</c>, unless
/// it keeps unknown fields). Each manifest is checked against the definition its <c>apiVersion</c> and <c>kind</c> name.
/// </summary>
internal sealed class KubernetesSchemas
{
    private readonly Dictionary<(string ApiVersion, string Kind), string> _definitions = [];
    private readonly HashSet<string> _groups = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, JsonSchema?> _views = new(StringComparer.Ordinal);
    private readonly JsonElement _schemas;

    private KubernetesSchemas(JsonSchema schema, string source)
    {
        Schema = schema;
        Source = source;
        _schemas = schema.Root.GetProperty("definitions");
        var kinds = new List<KubernetesKind>();
        foreach (var definition in _schemas.EnumerateObject())
        {
            if (!definition.Value.TryGetProperty("x-kubernetes-group-version-kind", out var gvks) || gvks.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var gvk in gvks.EnumerateArray())
            {
                var group = gvk.TryGetProperty("group", out var g) ? g.GetString() ?? string.Empty : string.Empty;
                var version = gvk.TryGetProperty("version", out var v) ? v.GetString() ?? string.Empty : string.Empty;
                var kind = gvk.TryGetProperty("kind", out var k) ? k.GetString() ?? string.Empty : string.Empty;
                var apiVersion = group.Length == 0 ? version : group + "/" + version;
                _definitions[(apiVersion, kind)] = definition.Name;
                _groups.Add(group);

                // What a manifest is written for: objects with metadata (not lists, options or events).
                if (!kind.EndsWith("List", StringComparison.Ordinal) && IsObject(definition.Value))
                {
                    kinds.Add(new KubernetesKind(apiVersion, kind, definition.Name, JsonSchema.Description(definition.Value)));
                }
            }
        }

        Kinds = [.. kinds.DistinctBy(k => (k.ApiVersion, k.Kind)).OrderBy(k => k.Kind, StringComparer.Ordinal).ThenBy(k => k.ApiVersion, StringComparer.Ordinal)];
    }

    /// <summary>The converted schemas: <c>{ "definitions": { name: schema } }</c>.</summary>
    public JsonSchema Schema { get; }

    /// <summary>Where they come from: "Kubernetes 1.38" for the bundled ones, else the cluster's context.</summary>
    public string Source { get; }

    /// <summary>The kinds a manifest can be written for, by kind then version.</summary>
    public IReadOnlyList<KubernetesKind> Kinds { get; }

    /// <summary>The schema of a manifest of <paramref name="kind"/> in <paramref name="apiVersion"/>, or null when these schemas don't have it.</summary>
    public JsonSchema? For(string apiVersion, string kind) =>
        _definitions.TryGetValue((apiVersion, kind), out var name)
            ? _views.GetOrAdd(name, n => _schemas.TryGetProperty(n, out var start) ? Schema.StartingAt(start) : null)
            : null;

    /// <summary>Whether <paramref name="apiVersion"/>'s group is one these schemas have (so an unknown kind in it is a mistake, not a custom resource).</summary>
    public bool KnowsGroup(string apiVersion) => _groups.Contains(apiVersion.Contains('/', StringComparison.Ordinal) ? apiVersion[..apiVersion.IndexOf('/', StringComparison.Ordinal)] : string.Empty);

    private static readonly Lazy<KubernetesSchemas?> s_bundled = new(LoadBundled);

    /// <summary>The bundled schemas (Kubernetes 1.38).</summary>
    public static KubernetesSchemas? Bundled => s_bundled.Value;

    private static KubernetesSchemas? LoadBundled()
    {
        using var stream = typeof(KubernetesSchemas).Assembly.GetManifestResourceStream("Schemas.kubernetes.json.gz");
        if (stream is null)
        {
            return null;
        }

        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var document = JsonDocument.Parse(gzip);
        var version = document.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
        return Load([document.RootElement], "Kubernetes " + version);
    }

    /// <summary>
    /// A cluster's schemas: every <c>*.json</c> in <paramref name="folder"/> (its <c>/openapi/v3</c> group version
    /// documents, as the shell caches them), or null when there are none.
    /// </summary>
    public static KubernetesSchemas? LoadFolder(string folder, string? name, Action<string>? log = null)
    {
        var documents = new List<JsonDocument>();
        try
        {
            if (!Directory.Exists(folder))
            {
                return null;
            }

            foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal))
            {
                try
                {
                    documents.Add(JsonDocument.Parse(File.ReadAllBytes(file)));
                }
                catch (JsonException e)
                {
                    log?.Invoke($"Kubernetes schema {file}: {e.Message}");
                }
            }

            return documents.Count == 0 ? null : Load([.. documents.Select(d => d.RootElement)], name ?? folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"Kubernetes schemas in {folder}: {e.Message}");
            return null;
        }
        finally
        {
            foreach (var document in documents)
            {
                document.Dispose();
            }
        }
    }

    /// <summary>Converts OpenAPI v3 documents (or v2's <c>definitions</c>) into one JSON Schema document.</summary>
    internal static KubernetesSchemas Load(IReadOnlyList<JsonElement> documents, string source)
    {
        var merged = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            var schemas = document.TryGetProperty("components", out var components) && components.TryGetProperty("schemas", out var s) ? s
                : document.TryGetProperty("definitions", out var d) ? d : default;
            if (schemas.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var schema in schemas.EnumerateObject())
            {
                merged[schema.Name] = schema.Value;
            }
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("definitions");
            foreach (var (name, schema) in merged.OrderBy(m => m.Key, StringComparer.Ordinal))
            {
                writer.WritePropertyName(name);
                Convert(schema, writer, name, null);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        using var converted = JsonDocument.Parse(buffer.WrittenMemory);
        return new KubernetesSchemas(new JsonSchema(converted.RootElement.Clone()), source);
    }

    private static bool IsObject(JsonElement definition) =>
        definition.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
        && properties.TryGetProperty("metadata", out var metadata)
        && metadata.GetRawText().Contains("apis.meta.v1.ObjectMeta", StringComparison.Ordinal);

    private static void Convert(JsonElement node, Utf8JsonWriter writer, string? definition, string[]? values)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            node.WriteTo(writer);
            return;
        }

        var intOrString = (node.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String && format.GetString() == "int-or-string")
                          || (node.TryGetProperty("x-kubernetes-int-or-string", out var ios) && ios.ValueKind == JsonValueKind.True);
        var quantity = definition is not null && definition.EndsWith(".pkg.api.resource.Quantity", StringComparison.Ordinal);
        var preserve = node.TryGetProperty("x-kubernetes-preserve-unknown-fields", out var keep) && keep.ValueKind == JsonValueKind.True;
        var embedded = node.TryGetProperty("x-kubernetes-embedded-resource", out var em) && em.ValueKind == JsonValueKind.True;
        var hasItems = node.TryGetProperty("items", out _);

        writer.WriteStartObject();
        var wroteType = false;
        foreach (var keyword in node.EnumerateObject())
        {
            switch (keyword.Name)
            {
                case "$ref" when keyword.Value.ValueKind == JsonValueKind.String:
                    var target = keyword.Value.GetString()!;
                    var slash = target.LastIndexOf('/');
                    writer.WriteString("$ref", "#/definitions/" + target[(slash + 1)..]);
                    break;
                case "type" when intOrString || quantity:
                    WriteTypes(writer, intOrString ? ["integer", "string"] : ["string", "number"]);
                    wroteType = true;
                    break;
                case "oneOf" or "anyOf" when intOrString || quantity:
                    break; // the type says it
                case "properties" when keyword.Value.ValueKind == JsonValueKind.Object:
                    writer.WriteStartObject("properties");
                    var owner = definition is null ? null : definition[(definition.LastIndexOf('.') + 1)..];
                    foreach (var property in keyword.Value.EnumerateObject())
                    {
                        writer.WritePropertyName(property.Name);
                        Convert(property.Value, writer, null, owner is not null && s_values.TryGetValue((owner, property.Name), out var known) ? known : null);
                    }

                    writer.WriteEndObject();
                    break;
                case "items":
                    writer.WritePropertyName("items");
                    Convert(keyword.Value, writer, null, values);
                    break;
                case "additionalProperties" when keyword.Value.ValueKind == JsonValueKind.Object:
                    writer.WritePropertyName("additionalProperties");
                    Convert(keyword.Value, writer, null, null);
                    break;
                case "allOf" or "anyOf" or "oneOf" when keyword.Value.ValueKind == JsonValueKind.Array:
                    writer.WriteStartArray(keyword.Name);
                    foreach (var branch in keyword.Value.EnumerateArray())
                    {
                        Convert(branch, writer, null, null);
                    }

                    writer.WriteEndArray();
                    break;
                case "type":
                    wroteType = true;
                    keyword.WriteTo(writer);
                    break;
                case "description" or "required" or "enum" or "additionalProperties" or "x-kubernetes-group-version-kind":
                    keyword.WriteTo(writer);
                    break;
                case "format" when !intOrString:
                    keyword.WriteTo(writer);
                    break;
            }
        }

        if ((intOrString || quantity) && !wroteType)
        {
            WriteTypes(writer, intOrString ? ["integer", "string"] : ["string", "number"]);
        }

        // Fields the API doesn't have: kubectl's strict field validation refuses them (an object that keeps unknown
        // fields, or an embedded resource, takes any).
        if (node.TryGetProperty("properties", out _) && !node.TryGetProperty("additionalProperties", out _) && !preserve && !embedded)
        {
            writer.WriteBoolean("additionalProperties", false);
        }

        if (values is not null && !hasItems)
        {
            writer.WriteStartArray("x-codalus-values");
            foreach (var value in values)
            {
                writer.WriteStringValue(value);
            }

            writer.WriteEndArray();
            if (values != s_secretTypes && values != s_verbs)
            {
                writer.WriteBoolean("x-codalus-closed", true); // the API server refuses any other: a warning (QA, M79b)
            }
        }

        writer.WriteEndObject();
    }

    private static void WriteTypes(Utf8JsonWriter writer, string[] types)
    {
        writer.WriteStartArray("type");
        foreach (var type in types)
        {
            writer.WriteStringValue(type);
        }

        writer.WriteEndArray();
    }

    /// <summary>
    /// The values a field takes, for completion only (the API's schemas name them in prose, and a cluster's version may
    /// take others, so they aren't checked): by the type that has the field, and its name.
    /// </summary>
    /// <summary>The two open sets: a secret's type and a rule's verbs can be anything (custom types, custom verbs).</summary>
    private static readonly string[] s_secretTypes = ["Opaque", "kubernetes.io/tls", "kubernetes.io/dockerconfigjson", "kubernetes.io/basic-auth", "kubernetes.io/ssh-auth", "kubernetes.io/service-account-token"];

    private static readonly string[] s_verbs = ["get", "list", "watch", "create", "update", "patch", "delete", "deletecollection", "*"];

    private static readonly Dictionary<(string Type, string Property), string[]> s_values = new()
    {
        [("Container", "imagePullPolicy")] = ["Always", "IfNotPresent", "Never"],
        [("EphemeralContainer", "imagePullPolicy")] = ["Always", "IfNotPresent", "Never"],
        [("Container", "terminationMessagePolicy")] = ["File", "FallbackToLogsOnError"],
        [("Container", "restartPolicy")] = ["Always"],
        [("PodSpec", "restartPolicy")] = ["Always", "OnFailure", "Never"],
        [("PodSpec", "dnsPolicy")] = ["ClusterFirst", "ClusterFirstWithHostNet", "Default", "None"],
        [("PodSpec", "preemptionPolicy")] = ["PreemptLowerPriority", "Never"],
        [("ContainerPort", "protocol")] = ["TCP", "UDP", "SCTP"],
        [("ServicePort", "protocol")] = ["TCP", "UDP", "SCTP"],
        [("ServiceSpec", "type")] = ["ClusterIP", "NodePort", "LoadBalancer", "ExternalName"],
        [("ServiceSpec", "externalTrafficPolicy")] = ["Cluster", "Local"],
        [("ServiceSpec", "internalTrafficPolicy")] = ["Cluster", "Local"],
        [("ServiceSpec", "sessionAffinity")] = ["None", "ClientIP"],
        [("ServiceSpec", "ipFamilyPolicy")] = ["SingleStack", "PreferDualStack", "RequireDualStack"],
        [("ServiceSpec", "ipFamilies")] = ["IPv4", "IPv6"],
        [("DeploymentStrategy", "type")] = ["RollingUpdate", "Recreate"],
        [("StatefulSetUpdateStrategy", "type")] = ["RollingUpdate", "OnDelete"],
        [("DaemonSetUpdateStrategy", "type")] = ["RollingUpdate", "OnDelete"],
        [("StatefulSetSpec", "podManagementPolicy")] = ["OrderedReady", "Parallel"],
        [("PersistentVolumeClaimSpec", "accessModes")] = ["ReadWriteOnce", "ReadOnlyMany", "ReadWriteMany", "ReadWriteOncePod"],
        [("PersistentVolumeSpec", "accessModes")] = ["ReadWriteOnce", "ReadOnlyMany", "ReadWriteMany", "ReadWriteOncePod"],
        [("PersistentVolumeClaimSpec", "volumeMode")] = ["Filesystem", "Block"],
        [("PersistentVolumeSpec", "persistentVolumeReclaimPolicy")] = ["Retain", "Delete", "Recycle"],
        [("Toleration", "operator")] = ["Exists", "Equal"],
        [("Toleration", "effect")] = ["NoSchedule", "PreferNoSchedule", "NoExecute"],
        [("Taint", "effect")] = ["NoSchedule", "PreferNoSchedule", "NoExecute"],
        [("NodeSelectorRequirement", "operator")] = ["In", "NotIn", "Exists", "DoesNotExist", "Gt", "Lt"],
        [("LabelSelectorRequirement", "operator")] = ["In", "NotIn", "Exists", "DoesNotExist"],
        [("TopologySpreadConstraint", "whenUnsatisfiable")] = ["DoNotSchedule", "ScheduleAnyway"],
        [("CronJobSpec", "concurrencyPolicy")] = ["Allow", "Forbid", "Replace"],
        [("JobSpec", "completionMode")] = ["NonIndexed", "Indexed"],
        [("JobSpec", "podReplacementPolicy")] = ["TerminatingOrFailed", "Failed"],
        [("HTTPGetAction", "scheme")] = ["HTTP", "HTTPS"],
        [("SeccompProfile", "type")] = ["RuntimeDefault", "Unconfined", "Localhost"],
        [("AppArmorProfile", "type")] = ["RuntimeDefault", "Unconfined", "Localhost"],
        [("PodSecurityContext", "fsGroupChangePolicy")] = ["OnRootMismatch", "Always"],
        [("HTTPIngressPath", "pathType")] = ["Exact", "Prefix", "ImplementationSpecific"],
        [("HPAScalingRules", "selectPolicy")] = ["Max", "Min", "Disabled"],
        [("MetricSpec", "type")] = ["Resource", "ContainerResource", "Pods", "Object", "External"],
        [("MetricTarget", "type")] = ["Utilization", "Value", "AverageValue"],
        [("Secret", "type")] = s_secretTypes,
        [("PolicyRule", "verbs")] = s_verbs,
        [("NetworkPolicySpec", "policyTypes")] = ["Ingress", "Egress"],
    };
}
