using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Codalus.LanguageServices.Protocol;
using Codalus.Markup.Host.Json;
using Codalus.Workbench.Localization.Internal;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Codalus.Markup.Host.Yaml;

/// <summary>
/// YAML (ADR 0016): syntax errors, and schema validation, completion and hover through the JSON schema machinery: the
/// YAML is converted to positioned JSON values, so a SchemaStore schema (GitHub Actions, Azure Pipelines, …) applies as
/// is. Every document of a stream is checked on its own (M79b). A Kubernetes manifest (a document with <c>apiVersion</c>
/// and <c>kind</c>) is checked against its kind's schema, from the cluster's own when the shell has fetched them, else the
/// bundled Kubernetes 1.38 ones; a Helm chart's <c>Chart.yaml</c> and a <c>kustomization.yaml</c> against SchemaStore's, a
/// chart's values files against its <c>values.schema.json</c>; a chart's templates aren't YAML until Helm renders them,
/// so they aren't checked.
/// </summary>
internal sealed class YamlLanguage(SchemaStore schemas)
{
    public static bool Handles(string languageId) => languageId == "yaml";

    /// <summary>
    /// The clusters' schemas, from the shell (<c>kubernetesSchemas</c>): a folder of <c>/openapi/v3</c> documents for the
    /// files under a folder (a resource opened with Edit YAML, under its context's), or for every other file (no folder).
    /// </summary>
    public IReadOnlyList<(string? Under, string Folder, string? Name)> ClusterSchemas
    {
        get;
        set
        {
            field = value;
            _clusters.Clear();
        }
    } = [];

    /// <summary>Messages for the host's log.</summary>
    public Action<string>? Log { get; init; }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<KubernetesSchemas?>> _clusters = new(StringComparer.Ordinal);

    /// <summary>The Kubernetes schemas for a file, in the order they're asked: its cluster's, then the bundled ones (for the groups the cluster's don't have).</summary>
    internal IReadOnlyList<KubernetesSchemas> KubernetesFor(string? path)
    {
        var entry = ClusterSchemas
            .Where(c => c.Under is null || path is not null && IsUnder(path, c.Under))
            .OrderByDescending(c => c.Under?.Length ?? -1)
            .FirstOrDefault();
        var cluster = entry.Folder is null ? null : _clusters.GetOrAdd(entry.Folder, folder => new Lazy<KubernetesSchemas?>(() => KubernetesSchemas.LoadFolder(folder, entry.Name, Log))).Value;
        return [.. new[] { cluster, KubernetesSchemas.Bundled }.OfType<KubernetesSchemas>()];
    }

    private static bool IsUnder(string path, string folder)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var prefix = folder.TrimEnd('/', '\\');
        return path.StartsWith(prefix, comparison) && path.Length > prefix.Length && path[prefix.Length] is '/' or '\\';
    }

    public async Task<List<Diagnostic>> DiagnosticsAsync(TextDocument document, CancellationToken cancellationToken)
    {
        if (IsHelmTemplate(document.Path))
        {
            return []; // Go templates: YAML only once Helm renders them (Render checks that)
        }

        var diagnostics = new List<Diagnostic>();
        foreach (var part in Parse(document.Text))
        {
            if (part.Error is { } e)
            {
                var start = part.Start + LocalOffset(part.Text, e.Start);
                var message = e.InnerException?.Message ?? e.Message;
                diagnostics.Add(new Diagnostic(document.RangeOf(start, Math.Min(document.Text.Length, start + 1)), DiagnosticSeverity.Error, "yaml.syntax", "yaml", Clean(message)));
                continue;
            }

            if (part.Root is not { } root)
            {
                continue;
            }

            var (schema, problem) = await SchemaForAsync(document.Path, root, null, cancellationToken).ConfigureAwait(false);
            if (problem is { } p)
            {
                diagnostics.Add(new Diagnostic(document.RangeOf(p.Start, Math.Max(p.Start + 1, p.End)), DiagnosticSeverity.Warning, "yaml.kubernetes", "yaml", p.Message));
            }

            if (schema is null)
            {
                continue;
            }

            diagnostics.AddRange(schema.Validate(root).Take(200).Select(p => new Diagnostic(
                document.RangeOf(p.Start, Math.Max(p.Start + 1, p.End)),
                p.IsWarning ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error,
                "yaml.schema",
                "yaml",
                p.Message)));
        }

        return diagnostics;
    }

    /// <summary>
    /// A document's schema: the one bundled for its file name (Compose, Chart.yaml, kustomization.yaml), its chart's
    /// <c>values.schema.json</c>, its Kubernetes kind's (with a warning for a kind its API group doesn't have), else the
    /// SchemaStore catalog's for its path. <paramref name="kind"/> stands in for a document that doesn't parse (completion).
    /// </summary>
    private async Task<(JsonSchema? Schema, SchemaProblem? Problem)> SchemaForAsync(string? path, JsonNodeInfo? root, (string ApiVersion, string Kind)? kind, CancellationToken cancellationToken)
    {
        if (path is not null && schemas.BundledFor(path) is { } bundled)
        {
            return (await bundled.ConfigureAwait(false), null);
        }

        if (path is not null && ValuesSchema(path) is { } valuesSchema)
        {
            return (await schemas.FileAsync(valuesSchema).ConfigureAwait(false), null);
        }

        kind ??= root?.Member("apiVersion") is { Kind: JsonKind.String, Text: { Length: > 0 } apiVersion } && root.Member("kind") is { Kind: JsonKind.String, Text: { Length: > 0 } kindName }
            ? (apiVersion, kindName)
            : null;
        if (kind is { } k && KubernetesFor(path) is { Count: > 0 } all)
        {
            if (all.Select(s => s.For(k.ApiVersion, k.Kind)).FirstOrDefault(s => s is not null) is { } schema)
            {
                return (schema, null);
            }

            if (all.FirstOrDefault(s => s.KnowsGroup(k.ApiVersion)) is { } knows && root?.Member("kind") is { } kindNode)
            {
                var versions = all.SelectMany(s => s.Kinds).Where(x => x.Kind == k.Kind).Select(x => x.ApiVersion).Distinct().OrderBy(PreferredOrder).ToList();
                return (null, new SchemaProblem(kindNode.Start, kindNode.End, versions.Count > 0
                    ? Localizer.Format("yaml.kubernetes.otherVersion", "{0} doesn't have {1} in {2}: use {3}.", knows.Source, k.Kind, k.ApiVersion, string.Join(", ", versions))
                    : Localizer.Format("yaml.kubernetes.unknownKind", "{0} doesn't have the kind {1} in {2}.", knows.Source, k.Kind, k.ApiVersion), true));
            }

            return (null, null); // a custom resource the schemas don't have: not checked
        }

        return (await schemas.ForAsync(path, root, cancellationToken).ConfigureAwait(false), null);
    }

    /// <summary>A Helm chart's template: a file under a <c>templates</c> folder next to a <c>Chart.yaml</c>.</summary>
    internal static bool IsHelmTemplate(string? path)
    {
        for (var folder = path is null ? null : Path.GetDirectoryName(path); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (Path.GetFileName(folder) == "templates" && Path.GetDirectoryName(folder) is { } chart && IsChart(chart))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsChart(string folder) => File.Exists(Path.Combine(folder, "Chart.yaml")) || File.Exists(Path.Combine(folder, "Chart.yml"));

    /// <summary>A chart's values file's schema: <c>values.schema.json</c> next to it and to the chart's <c>Chart.yaml</c>.</summary>
    private static string? ValuesSchema(string path) =>
        Regex.IsMatch(Path.GetFileName(path), @"^values([.-][^/\\]*)?\.ya?ml$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
        && Path.GetDirectoryName(path) is { } folder && IsChart(folder) && Path.Combine(folder, "values.schema.json") is var schema && File.Exists(schema)
            ? schema
            : null;

    // ------------------------------------------------------------------ completion

    public async Task<CompletionList> CompletionAsync(TextDocument document, int offset, CancellationToken cancellationToken)
    {
        var cursor = YamlCursor.Locate(document.Text, offset);
        if (cursor.Kind == YamlCursorKind.None)
        {
            return new CompletionList(false, []);
        }

        var documentText = document.Text[cursor.DocumentStart..cursor.DocumentEnd];
        var (root, kind) = ParseForCompletion(documentText);
        var kubernetes = KubernetesFor(document.Path);
        var kinds = kubernetes.SelectMany(k => k.Kinds).DistinctBy(k => (k.ApiVersion, k.Kind)).OrderBy(k => k.Kind, StringComparer.Ordinal).ToList();
        var range = document.RangeOf(cursor.ReplaceStart, cursor.ReplaceEnd);
        var items = new List<CompletionItem>();

        // A Kubernetes manifest's apiVersion and kind.
        if (cursor.Path is ["kind"] && kinds.Count > 0 && !HasNamedSchema(document.Path))
        {
            var apiVersion = Scalar(documentText, "apiVersion");
            foreach (var k in kinds.Where(k => apiVersion is null || k.ApiVersion == apiVersion).DistinctBy(k => k.Kind))
            {
                items.Add(new CompletionItem(k.Kind) { Kind = CompletionItemKind.Class, Detail = apiVersion ?? k.ApiVersion, Documentation = Doc(k.Description), TextEdit = new TextEdit(range, k.Kind) });
            }

            return new CompletionList(false, [.. items]);
        }

        if (cursor.Path is ["apiVersion"] && kinds.Count > 0 && !HasNamedSchema(document.Path))
        {
            var kindName = Scalar(documentText, "kind");
            foreach (var version in kinds.Where(k => kindName is null || k.Kind == kindName).Select(k => k.ApiVersion).Distinct().OrderBy(PreferredOrder))
            {
                items.Add(new CompletionItem(version) { Kind = CompletionItemKind.Module, TextEdit = new TextEdit(range, version), SortText = PreferredOrder(version) });
            }

            return new CompletionList(false, [.. items]);
        }

        var (schema, _) = await SchemaForAsync(document.Path, root, kind ?? PreferredKind(kinds, documentText), cancellationToken).ConfigureAwait(false);
        if (cursor.Kind == YamlCursorKind.Key && cursor.Path.Count == 0 && cursor.ExistingKeys.Count == 0 && schema is null
            && kinds.Count > 0 && !HasNamedSchema(document.Path) && (document.Path is null || await schemas.ForAsync(document.Path, null, cancellationToken).ConfigureAwait(false) is null))
        {
            // An empty document that no schema claims: a new manifest.
            items.AddRange(KubernetesSnippets.All.Select(s => new CompletionItem(s.Label)
            {
                Kind = CompletionItemKind.Snippet,
                Detail = Localizer.Get("yaml.kubernetes.snippet", "Kubernetes manifest"),
                InsertTextFormat = InsertTextFormat.Snippet,
                TextEdit = new TextEdit(range, s.Body),
                FilterText = s.Label,
                // With nothing typed the list would pick the shortest name (Job); a Deployment is the usual new manifest.
                Preselect = s.Label == "Deployment" ? true : null,
                SoftSelection = s.Label == "Deployment" ? true : null,
            }));
            items.Add(Key("apiVersion", "apiVersion: ", null, null, range));
            items.Add(Key("kind", "kind: ", null, null, range));
            return new CompletionList(false, [.. items]);
        }

        if (schema is null)
        {
            return new CompletionList(false, []);
        }

        var candidates = schema.At(cursor.Path);
        if (cursor.Kind == YamlCursorKind.Key)
        {
            foreach (var property in candidates
                .Where(s => s.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object)
                .SelectMany(s => s.GetProperty("properties").EnumerateObject())
                .Where(p => !cursor.ExistingKeys.Contains(p.Name) && p.Name != "status")
                .DistinctBy(p => p.Name))
            {
                var propertySchema = schema.Expand(property.Value).ToList();
                var types = propertySchema.SelectMany(JsonSchema.Types).Distinct().ToList();
                var itemTypes = propertySchema.Where(s => s.TryGetProperty("items", out _)).SelectMany(s => schema.Expand(s.GetProperty("items"))).SelectMany(JsonSchema.Types).Distinct().ToList();
                var indent = new string(' ', cursor.Column + 2);
                var text = types switch
                {
                    ["object"] => property.Name + ":\n" + indent,
                    ["array"] when itemTypes is ["object"] => property.Name + ":\n" + indent + "- ",
                    ["array"] => property.Name + ":\n" + indent + "- ",
                    _ => property.Name + ": ",
                };
                items.Add(Key(property.Name, text, types, propertySchema.Select(JsonSchema.Description).FirstOrDefault(d => d is not null), range));
            }
        }
        else
        {
            var values = new List<string>();
            foreach (var candidate in candidates)
            {
                if (candidate.TryGetProperty("enum", out var enumeration) && enumeration.ValueKind == JsonValueKind.Array)
                {
                    values.AddRange(enumeration.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText()));
                }

                if (candidate.TryGetProperty("x-codalus-values", out var known) && known.ValueKind == JsonValueKind.Array)
                {
                    values.AddRange(known.EnumerateArray().Select(v => v.GetString()!));
                }

                if (candidate.TryGetProperty("const", out var constant))
                {
                    values.Add(constant.ValueKind == JsonValueKind.String ? constant.GetString()! : constant.GetRawText());
                }

                if (JsonSchema.Types(candidate).Contains("boolean"))
                {
                    values.Add("true");
                    values.Add("false");
                }
            }

            items.AddRange(values.Distinct(StringComparer.Ordinal).Select(v => new CompletionItem(v)
            {
                Kind = CompletionItemKind.EnumMember,
                TextEdit = new TextEdit(range, NeedsQuotes(v) ? "\"" + v + "\"" : v),
                FilterText = v,
            }));
        }

        return new CompletionList(false, [.. items]);
    }

    private bool HasNamedSchema(string? path) => path is not null && (schemas.BundledFor(path) is not null || ValuesSchema(path) is not null);

    private static CompletionItem Key(string name, string text, List<string>? types, string? description, Codalus.LanguageServices.Protocol.Range range) => new(name)
    {
        Kind = CompletionItemKind.Property,
        Detail = types is { Count: > 0 } ? string.Join(" | ", types) : null,
        Documentation = Doc(description),
        TextEdit = new TextEdit(range, text),
        FilterText = name,
    };

    private static MarkupContent? Doc(string? description) => description is null ? null : MarkupContent.Markdown(description);

    /// <summary>A value that YAML would read as another type, or that has characters YAML gives a meaning to.</summary>
    private static bool NeedsQuotes(string value) =>
        value.Length == 0 || value is "*" or "yes" or "no" or "on" or "off" or "y" or "n" || value.IndexOfAny([':', '#', '{', '}', '[', ']', ',', '&', '*', '!', '|', '>', '\'', '"', '%', '@', '`']) >= 0;

    /// <summary>A GA version first, then beta, then alpha (<c>v1</c>, <c>apps/v1</c> before <c>…/v1beta1</c>).</summary>
    private static string PreferredOrder(string apiVersion) =>
        (apiVersion.Contains("alpha", StringComparison.Ordinal) ? "2" : apiVersion.Contains("beta", StringComparison.Ordinal) ? "1" : "0") + apiVersion;

    /// <summary>A document whose kind is typed but not its apiVersion yet: the kind's preferred version.</summary>
    private static (string, string)? PreferredKind(List<KubernetesKind> kinds, string documentText) =>
        Scalar(documentText, "kind") is { } kind
            ? (Scalar(documentText, "apiVersion") ?? kinds.Where(k => k.Kind == kind).Select(k => k.ApiVersion).OrderBy(PreferredOrder).FirstOrDefault() ?? string.Empty, kind)
            : null;

    /// <summary>A top-level key's plain value, read from the lines (a document that doesn't parse while it's typed).</summary>
    private static string? Scalar(string documentText, string key) =>
        Regex.Match(documentText, "^" + key + @":[ \t]*[""']?([A-Za-z0-9_.\-/]+)[""']?[ \t]*(#.*)?\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant) is { Success: true } match
            ? match.Groups[1].Value
            : null;

    private static (JsonNodeInfo? Root, (string, string)? Kind) ParseForCompletion(string documentText)
    {
        var parsed = ParseOne(documentText, 0);
        return (parsed.Root, Scalar(documentText, "apiVersion") is { } apiVersion && Scalar(documentText, "kind") is { } kind ? (apiVersion, kind) : null);
    }

    // ------------------------------------------------------------------ hover

    public async Task<Hover?> HoverAsync(TextDocument document, int offset, CancellationToken cancellationToken)
    {
        var part = Parse(document.Text).FirstOrDefault(p => p.Root is not null && offset >= p.Start && offset <= p.Start + p.Text.Length);
        if (part.Root is not { } root || IsHelmTemplate(document.Path))
        {
            return null;
        }

        var (schema, _) = await SchemaForAsync(document.Path, root, null, cancellationToken).ConfigureAwait(false);
        if (schema is null)
        {
            return null;
        }

        var path = new List<string>();
        var node = root;
        while (node is not null)
        {
            JsonNodeInfo? next = null;
            foreach (var member in node.Members)
            {
                if (offset >= member.KeyStart && offset <= member.KeyEnd)
                {
                    path.Add(member.Key);
                    var schemasAt = schema.At(path);
                    var description = schemasAt.Select(JsonSchema.Description).FirstOrDefault(d => d is not null);
                    var types = schemasAt.SelectMany(JsonSchema.Types).Distinct().ToList();
                    if (description is null && types.Count == 0)
                    {
                        return null;
                    }

                    var text = $"**{member.Key}**" + (types.Count > 0 ? $": `{string.Join(" | ", types)}`" : string.Empty) + (description is null ? string.Empty : "\n\n" + description);
                    return new Hover(MarkupContent.Markdown(text), document.RangeOf(member.KeyStart, member.KeyEnd));
                }

                if (offset >= member.Value.Start && offset <= member.Value.End)
                {
                    path.Add(member.Key);
                    next = member.Value;
                    break;
                }
            }

            for (var i = 0; next is null && i < node.Items.Count; i++)
            {
                if (offset >= node.Items[i].Start && offset <= node.Items[i].End)
                {
                    path.Add(i.ToString(CultureInfo.InvariantCulture));
                    next = node.Items[i];
                }
            }

            node = next;
        }

        return null;
    }

    // ------------------------------------------------------------------ parsing

    /// <summary>A document of a stream: where it starts, its text, and its values or its syntax error.</summary>
    internal readonly record struct Part(int Start, string Text, JsonNodeInfo? Root, YamlException? Error);

    /// <summary>Every document of a stream, each parsed on its own (a mistake in one doesn't hide the others' problems).</summary>
    internal static List<Part> Parse(string text) =>
        [.. YamlCursor.Documents(text).Where(d => !string.IsNullOrWhiteSpace(d.Text)).Select(d => ParseOne(d.Text, d.Start))];

    private static Part ParseOne(string text, int start)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(text));
            return new Part(start, text, stream.Documents.Count == 0 ? null : Convert(stream.Documents[0].RootNode, start), null);
        }
        catch (YamlException e)
        {
            return new Part(start, text, null, e);
        }
    }

    private static int LocalOffset(string text, Mark mark)
    {
        var lines = YamlCursor.Lines(text);
        var line = (int)Math.Clamp(mark.Line - 1, 0, lines.Count - 1);
        return Math.Min(lines[line].Start + (int)Math.Max(0, mark.Column - 1), text.Length);
    }

    private static JsonNodeInfo Convert(YamlNode node, int offset)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
                var result = new JsonNodeInfo(JsonKind.Object, offset + (int)mapping.Start.Index) { End = offset + (int)mapping.End.Index };
                foreach (var (key, value) in mapping.Children)
                {
                    var name = key is YamlScalarNode scalar ? scalar.Value ?? string.Empty : key.ToString();
                    result.Members.Add(new JsonMember(name, offset + (int)key.Start.Index, offset + (int)key.End.Index, Convert(value, offset)));
                }

                // A block mapping's end is where its last value ends (YamlDotNet's ends where it starts).
                result.End = Math.Max(result.End, result.Members.Count > 0 ? result.Members[^1].Value.End : result.End);
                return result;
            case YamlSequenceNode sequence:
                var array = new JsonNodeInfo(JsonKind.Array, offset + (int)sequence.Start.Index) { End = offset + (int)sequence.End.Index };
                array.Items.AddRange(sequence.Children.Select(c => Convert(c, offset)));
                array.End = Math.Max(array.End, array.Items.Count > 0 ? array.Items[^1].End : array.End);
                return array;
            case YamlScalarNode scalar:
                var start = offset + (int)scalar.Start.Index;
                var end = offset + (int)scalar.End.Index;
                var text = scalar.Value ?? string.Empty;

                // Plain scalars follow YAML's core schema; quoted ones are strings.
                if (scalar.Style == ScalarStyle.Plain)
                {
                    if (text is "true" or "True" or "TRUE")
                    {
                        return new JsonNodeInfo(JsonKind.True, start) { End = end };
                    }

                    if (text is "false" or "False" or "FALSE")
                    {
                        return new JsonNodeInfo(JsonKind.False, start) { End = end };
                    }

                    if (text is "" or "~" or "null" or "Null" or "NULL")
                    {
                        return new JsonNodeInfo(JsonKind.Null, start) { End = end };
                    }

                    if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                    {
                        return new JsonNodeInfo(JsonKind.Number, start) { End = end, Number = number, Text = text };
                    }
                }

                return new JsonNodeInfo(JsonKind.String, start) { End = end, Text = text };
            default:
                return new JsonNodeInfo(JsonKind.Null, offset + (int)node.Start.Index) { End = offset + (int)node.End.Index };
        }
    }

    private static string Clean(string message)
    {
        // YamlDotNet prefixes positions, e.g. "(Line: 3, Col: 5, Idx: 20) - (...): message".
        var at = message.LastIndexOf("): ", StringComparison.Ordinal);
        return at >= 0 ? message[(at + 3)..] : message;
    }
}
