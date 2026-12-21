using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Codalus.Workbench.Kubernetes;

/// <summary>
/// Kubernetes objects as YAML (M79a): kubectl is asked for JSON, the one format it writes the same in every version,
/// and the IDE writes the YAML a user reads and edits, without the server's bookkeeping. Reflection-free, so the
/// Native AOT shell can use it.
/// </summary>
public static partial class KubeYaml
{
    /// <summary>The annotation <c>kubectl apply</c> keeps the last applied object in.</summary>
    public const string LastAppliedAnnotation = "kubectl.kubernetes.io/last-applied-configuration";

    /// <summary>
    /// A copy without what nobody edits: <c>managedFields</c> (as kubectl's own <c>-o yaml</c> leaves out since 1.21)
    /// and the last-applied annotation, a JSON copy of the object itself.
    /// </summary>
    public static JsonObject ForDisplay(JsonObject resource)
    {
        var copy = (JsonObject)resource.DeepClone();
        if (copy["metadata"] is JsonObject metadata)
        {
            metadata.Remove("managedFields");
            if (metadata["annotations"] is JsonObject annotations)
            {
                annotations.Remove(LastAppliedAnnotation);
                if (annotations.Count == 0)
                {
                    metadata.Remove("annotations");
                }
            }
        }

        return copy;
    }

    /// <summary>
    /// A copy for an apply's diff: <see cref="ForDisplay"/>, and what every write changes by itself (the resource
    /// version, the generation) and what an apply doesn't (the status), so the diff shows only what the apply changes.
    /// </summary>
    public static JsonObject ForDiff(JsonObject resource)
    {
        var copy = ForDisplay(resource);
        copy.Remove("status");
        if (copy["metadata"] is JsonObject metadata)
        {
            metadata.Remove("resourceVersion");
            metadata.Remove("generation");
        }

        return copy;
    }

    /// <summary>A copy with each value of a Secret's <c>data</c> and <c>stringData</c> replaced, for agents (ADR 0143).</summary>
    public static JsonObject RedactSecret(JsonObject resource)
    {
        var copy = (JsonObject)resource.DeepClone();
        if (KubeKinds.Str(copy["kind"]) == "Secret")
        {
            foreach (var field in new[] { "data", "stringData" })
            {
                if (copy[field] is JsonObject data)
                {
                    foreach (var key in data.Select(p => p.Key).ToList())
                    {
                        data[key] = "(redacted)";
                    }
                }
            }

            if (copy["metadata"]?["annotations"] is JsonObject annotations)
            {
                // The last-applied annotation is a copy of the whole secret, values included.
                annotations.Remove(LastAppliedAnnotation);
            }
        }

        return copy;
    }

    /// <summary>Objects as one YAML stream, separated by <c>---</c>.</summary>
    public static string WriteAll(IEnumerable<JsonNode?> documents) => string.Join("---\n", documents.Select(Write));

    /// <summary>A JSON value as block-style YAML, ending with a line break.</summary>
    public static string Write(JsonNode? node)
    {
        var text = new StringBuilder();
        switch (node)
        {
            case JsonObject { Count: > 0 } obj:
                WriteObject(text, obj, 0);
                break;
            case JsonArray { Count: > 0 } array:
                WriteArray(text, array, 0);
                break;
            default:
                text.Append(Scalar(node, 0)).Append('\n');
                break;
        }

        return text.ToString();
    }

    private static void WriteObject(StringBuilder text, JsonObject obj, int indent)
    {
        var first = true;
        foreach (var (key, value) in obj)
        {
            if (!first)
            {
                text.Append(' ', indent);
            }

            first = false;
            text.Append(Key(key)).Append(':');
            WriteValue(text, value, indent, inSequence: false);
        }
    }

    private static void WriteArray(StringBuilder text, JsonArray array, int indent)
    {
        var first = true;
        foreach (var item in array)
        {
            if (!first)
            {
                text.Append(' ', indent);
            }

            first = false;
            text.Append('-');
            WriteValue(text, item, indent, inSequence: true);
        }
    }

    /// <summary>
    /// Writes a value after a key's colon or a sequence's dash: a nested object or sequence continues on the same line
    /// after a dash (<c>- name: web</c>) and on the next lines after a key; a sequence under a key keeps the key's
    /// indent, as kubectl writes it.
    /// </summary>
    private static void WriteValue(StringBuilder text, JsonNode? value, int indent, bool inSequence)
    {
        switch (value)
        {
            case JsonObject { Count: > 0 } obj when inSequence:
                text.Append(' ');
                WriteObject(text, obj, indent + 2);
                break;
            case JsonObject { Count: > 0 } obj:
                text.Append('\n').Append(' ', indent + 2);
                WriteObject(text, obj, indent + 2);
                break;
            case JsonArray { Count: > 0 } array when inSequence:
                text.Append(' ');
                WriteArray(text, array, indent + 2);
                break;
            case JsonArray { Count: > 0 } array:
                text.Append('\n').Append(' ', indent);
                WriteArray(text, array, indent);
                break;
            default:
                text.Append(' ').Append(Scalar(value, indent + 2)).Append('\n');
                break;
        }
    }

    private static string Key(string key) => IsPlain(key) ? key : Quote(key);

    private static string Scalar(JsonNode? node, int indent)
    {
        switch (node)
        {
            case null:
                return "null";
            case JsonObject:
                return "{}";
            case JsonArray:
                return "[]";
        }

        switch (node.GetValueKind())
        {
            case JsonValueKind.True:
                return "true";
            case JsonValueKind.False:
                return "false";
            case JsonValueKind.Number:
                return node.ToJsonString();
            case JsonValueKind.Null:
                return "null";
        }

        var value = KubeKinds.Str(node) ?? node.ToJsonString();
        if (value.Contains('\n', StringComparison.Ordinal) && CanBeLiteral(value))
        {
            // A literal block, as kubectl writes a ConfigMap's file: |, or |- without the final line break.
            var chomp = value.EndsWith('\n') ? (value.EndsWith("\n\n", StringComparison.Ordinal) ? "|+" : "|") : "|-";
            var body = value.EndsWith('\n') ? value[..^1] : value;
            var block = new StringBuilder(chomp);
            foreach (var line in body.Split('\n'))
            {
                block.Append('\n');
                if (line.Length > 0)
                {
                    block.Append(' ', indent).Append(line);
                }
            }

            return block.ToString();
        }

        return IsPlain(value) ? value : Quote(value);
    }

    /// <summary>A literal block keeps every character but tabs and spaces at a line's start of its first line, and control characters.</summary>
    private static bool CanBeLiteral(string value) =>
        !value.StartsWith(' ') && !value.StartsWith('\t') && !value.Any(c => char.IsControl(c) && c != '\n' && c != '\t') && !value.Contains('\r', StringComparison.Ordinal);

    /// <summary>Whether a string can be written without quotes and still read back as the same string.</summary>
    private static bool IsPlain(string value) =>
        value.Length > 0
        && PlainScalar().IsMatch(value)
        && !Ambiguous().IsMatch(value)
        && !value.Contains(": ", StringComparison.Ordinal)
        && !value.Contains(" #", StringComparison.Ordinal)
        && !value.EndsWith(':')
        && !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    private static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        foreach (var c in value)
        {
            switch (c)
            {
                case '"':
                    text.Append("\\\"");
                    break;
                case '\\':
                    text.Append("\\\\");
                    break;
                case '\n':
                    text.Append("\\n");
                    break;
                case '\r':
                    text.Append("\\r");
                    break;
                case '\t':
                    text.Append("\\t");
                    break;
                default:
                    if (char.IsControl(c))
                    {
                        text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        text.Append(c);
                    }

                    break;
            }
        }

        return text.Append('"').ToString();
    }

    /// <summary>Starts with a character that can start a plain scalar, and has no flow indicators or leading or trailing space.</summary>
    [GeneratedRegex(@"^[^\s\-?:,\[\]{}#&*!|>'""%@`](?:[^\[\]{},]*[^\s\[\]{},])?$|^-[^\s\[\]{},](?:[^\[\]{},]*[^\s\[\]{},])?$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainScalar();

    /// <summary>Words YAML 1.1 readers (kubectl's) take as booleans or null, and hex and octal numbers.</summary>
    [GeneratedRegex(@"^(?:y|Y|yes|Yes|YES|n|N|no|No|NO|true|True|TRUE|false|False|FALSE|on|On|ON|off|Off|OFF|null|Null|NULL|~|0x[0-9a-fA-F]+|0o?[0-7]+|[-+]?\.(?:inf|Inf|INF|nan|NaN|NAN)|<<|=)$", RegexOptions.CultureInvariant)]
    private static partial Regex Ambiguous();
}
