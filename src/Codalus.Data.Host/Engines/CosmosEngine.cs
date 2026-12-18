using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Codalus.Data.Protocol;
using Microsoft.Azure.Cosmos;

namespace Codalus.Data.Host.Engines;

/// <summary>
/// Azure Cosmos DB for NoSQL through its SDK (M70c), on <see cref="CosmosConnection"/>. Databases are the explorer's
/// databases and containers its tables, with the fields of a sample of their documents as columns and <c>id</c> with the
/// partition key's fields as the key; a page is a Cosmos SQL query, with the filter the user typed as its condition on
/// <c>c</c>. Edits are item operations (<see cref="CosmosStatement"/>) found by id and partition key: a cell is a patch, a
/// document edited as JSON a replace, applied one by one with the operations shown first (D62: no transaction across
/// partitions). Entra ID signs in through Azure.Identity; an account key is the connection string's.
/// </summary>
internal sealed class CosmosEngine : DbEngine
{
    /// <summary>Documents read for a container's fields in the explorer.</summary>
    private const int Sample = 50;

    public override string Id => DataEngines.CosmosDb;

    public override DbConnection Create(string connectionString, string? database) => new CosmosConnection(connectionString, database, null);

    public override Task<DbConnection> CreateSignedInAsync(string connectionString, string? database, DataSignIn signIn, CancellationToken cancellationToken) =>
        Task.FromResult<DbConnection>(new CosmosConnection(connectionString, database, Cloud.CloudSignIn.AzureCredential(signIn)));

    /// <summary>A field's name in a query: <c>c["name"]</c>, whatever its letters.</summary>
    public override string Quote(string identifier) => "c[" + JsonSerializer.Serialize(identifier) + "]";

    public override bool Transactional => false;

    public override bool ColumnsFromPage => true;

    public override Task ReleaseAsync(string connectionString) => CosmosConnection.Release(connectionString);

    public override IDisposable? Listen(DbConnection connection, Action<QueryMessage> message)
    {
        var cosmos = (CosmosConnection)connection;
        cosmos.Message += message;
        return new Unsubscribe(() => cosmos.Message -= message);
    }

    private sealed class Unsubscribe(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    /// <summary>A query's <c>FROM</c>: the container's name when it is an identifier, else a <c>-- container:</c> line names it.</summary>
    internal static string From(string container, string rest) =>
        IsIdentifier(container) ? rest.Replace("{from}", container + " c", StringComparison.Ordinal) : "-- container: " + container + "\n" + rest.Replace("{from}", "c", StringComparison.Ordinal);

    private static bool IsIdentifier(string name) =>
        name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_')
        && !name.Equals("root", StringComparison.OrdinalIgnoreCase) && !s_keywords.Contains(name);

    private static readonly HashSet<string> s_keywords = new(["select", "from", "where", "order", "by", "value", "top", "join", "in", "as", "and", "or", "not", "offset", "limit", "group", "between", "exists", "array", "true", "false", "null", "undefined", "distinct", "asc", "desc", "like", "escape"], StringComparer.OrdinalIgnoreCase);

    private static string Where(string? filter) => filter is { Length: > 0 } ? " WHERE " + filter : string.Empty;

    public override string Page(DbTableRef table, string? filter, IReadOnlyList<string> order, bool descending, int offset, int count) =>
        From(table.Name, "SELECT * FROM {from}" + Where(filter)
            + (order.Count > 0 ? " ORDER BY " + string.Join(", ", order.Select(o => Quote(o) + (descending ? " DESC" : " ASC"))) : string.Empty)
            + string.Create(CultureInfo.InvariantCulture, $" OFFSET {offset} LIMIT {count}"));

    public override string SelectAll(DbTableRef table) => From(table.Name, "SELECT * FROM {from}");

    public override string Count(DbTableRef table, string? filter) => From(table.Name, "SELECT VALUE COUNT(1) FROM {from}" + Where(filter));

    /// <summary>An object of a JSON file as a document.</summary>
    public override string? InsertDocument(DbTableRef table, string json) =>
        CosmosStatement.Write(table.Name, "createItem", JsonNode.Parse(json) as JsonObject ?? throw new FormatException("A document is a JSON object."));

    /// <summary>An imported row as a document: each value JSON when it is JSON, else text.</summary>
    public override string? InsertText(DbTableRef table, IReadOnlyList<KeyValuePair<string, string?>> values) =>
        CosmosStatement.Write(table.Name, "createItem", Document(values));

    public override Task<bool> IsViewAsync(DbConnection connection, DbTableRef table, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>A page's own columns are its documents' fields; the key is <c>id</c> with the partition key's top-level fields.</summary>
    public override async Task<(ResultColumn[] Columns, string[] Keys, Dictionary<string, Type> Types)> ShapeAsync(DbConnection connection, DbTableRef table, CancellationToken cancellationToken)
    {
        var paths = await PathsAsync((CosmosConnection)connection, table.Name, cancellationToken).ConfigureAwait(false);
        string[] keys = ["id", .. TopLevel(paths).Where(f => f != "id")];
        return ([.. keys.Select(k => new ResultColumn(k, "string", false))], keys, new Dictionary<string, Type>(StringComparer.Ordinal));
    }

    public override async Task<DatabasesResult> DatabasesAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var cosmos = (CosmosConnection)connection;
        var names = new List<string>();
        using var iterator = cosmos.Client!.GetDatabaseQueryIterator<DatabaseProperties>();
        while (iterator.HasMoreResults)
        {
            names.AddRange((await Guard(iterator.ReadNextAsync(cancellationToken)).ConfigureAwait(false)).Select(d => d.Id));
        }

        return new DatabasesResult([.. names.Order(StringComparer.Ordinal)], cosmos.Database is { Length: > 0 } current ? current : names.FirstOrDefault());
    }

    /// <summary>The containers, each with the fields of its first documents (their JSON kinds), id and the partition key as its key.</summary>
    public override async Task<SchemaResult> SchemaAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var cosmos = (CosmosConnection)connection;
        var objects = new List<DbObjectInfo>();
        if (cosmos.Database is not { Length: > 0 })
        {
            return new SchemaResult(null, null, []);
        }

        var containers = new List<ContainerProperties>();
        using (var iterator = cosmos.Db.GetContainerQueryIterator<ContainerProperties>())
        {
            while (iterator.HasMoreResults)
            {
                containers.AddRange(await Guard(iterator.ReadNextAsync(cancellationToken)).ConfigureAwait(false));
            }
        }

        foreach (var properties in containers.OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            var sample = new List<JsonObject>();
            using (var command = (CosmosCommand)cosmos.CreateCommand())
            {
                command.CommandText = From(properties.Id, string.Create(CultureInfo.InvariantCulture, $"SELECT TOP {Sample} * FROM {{from}}"));
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    sample.Add(JsonNode.Parse(((IDocumentReader)reader).CurrentExtendedJson)!.AsObject());
                }
            }

            var paths = Paths(properties);
            var keys = new List<string> { "id" };
            keys.AddRange(TopLevel(paths).Where(f => f != "id"));
            var fields = keys.Concat(sample.SelectMany(d => d.Select(p => p.Key))).Distinct(StringComparer.Ordinal).Where(f => !JsonDocumentReader.CosmosSystemFields.Contains(f)).ToList();
            var columns = fields.Select(f => new DbColumnInfo(f,
                Kind([.. sample.Select(d => JsonDocumentReader.Kind(d.TryGetPropertyValue(f, out var v) ? v : null)).Where(k => k != "null").Distinct()]),
                !keys.Contains(f), keys.Contains(f), false, null)).ToArray();
            var partition = "partition key " + string.Join(", ", paths);
            objects.Add(new DbObjectInfo(null, properties.Id, DbObjectKinds.Table, columns, [new DbKeyInfo(partition, "primary", [.. keys])], []));
        }

        return new SchemaResult(cosmos.Database, null, [.. objects]);
    }

    private static string Kind(IReadOnlyList<string> kinds) => kinds.Count switch { 0 => "null", 1 => kinds[0], _ => "mixed" };

    /// <summary>A container's partition key paths (<c>/customerId</c>; up to three, hierarchical).</summary>
    internal static IReadOnlyList<string> Paths(ContainerProperties properties) =>
        properties.PartitionKeyPaths is { Count: > 0 } many ? [.. many] : properties.PartitionKeyPath is { Length: > 0 } one ? [one] : [];

    private static async Task<IReadOnlyList<string>> PathsAsync(CosmosConnection connection, string container, CancellationToken cancellationToken) =>
        Paths((await Guard(connection.Db.GetContainer(container).ReadContainerAsync(cancellationToken: cancellationToken)).ConfigureAwait(false)).Resource);

    /// <summary>The fields of the paths that are a document's own (<c>/customerId</c>, not <c>/address/zip</c>).</summary>
    private static IEnumerable<string> TopLevel(IReadOnlyList<string> paths) =>
        paths.Select(p => p.TrimStart('/')).Where(p => p.Length > 0 && !p.Contains('/', StringComparison.Ordinal));

    /// <summary>A document's partition key values, in its paths' order (JSON null where it has none).</summary>
    internal static JsonArray PartitionValues(JsonObject document, IReadOnlyList<string> paths)
    {
        var values = new JsonArray();
        foreach (var path in paths)
        {
            JsonNode? at = document;
            foreach (var segment in path.Trim('/').Split('/'))
            {
                at = at is JsonObject o && o.TryGetPropertyValue(segment, out var next) ? next : null;
            }

            values.Add(at?.DeepClone());
        }

        return values;
    }

    internal static PartitionKey PartitionKeyOf(JsonObject document, IReadOnlyList<string> paths) => PartitionKeyOf(PartitionValues(document, paths));

    /// <summary>The partition key of the preview's values (<c>["a"]</c>, <c>["a", 2]</c>; <c>[]</c> for a container without one).</summary>
    internal static PartitionKey PartitionKeyOf(JsonNode? values)
    {
        var list = values as JsonArray ?? new JsonArray(values?.DeepClone());
        if (list.Count == 0)
        {
            return PartitionKey.None;
        }

        var builder = new PartitionKeyBuilder();
        foreach (var value in list)
        {
            switch (value?.GetValueKind())
            {
                case null or JsonValueKind.Null:
                    builder.AddNullValue();
                    break;
                case JsonValueKind.String:
                    builder.Add(value.GetValue<string>());
                    break;
                case JsonValueKind.Number:
                    builder.Add(value.GetValue<double>());
                    break;
                case JsonValueKind.True or JsonValueKind.False:
                    builder.Add(value.GetValue<bool>());
                    break;
                default:
                    throw new FormatException("A partition key's value is a string, a number, a boolean or null.");
            }
        }

        return builder.Build();
    }

    /// <summary>
    /// A commit's item operations, each finding its document by id and partition key (read from the stored document,
    /// so a nested partition key works too). A grid cell's text keeps the field's JSON kind in the stored document; a new
    /// field, or a new document's field, is JSON when it parses and text otherwise.
    /// </summary>
    public override async Task<List<DataServer.Statement>?> CommitStatementsAsync(DbConnection connection, CommitParams parameters, CancellationToken cancellationToken)
    {
        var cosmos = (CosmosConnection)connection;
        var name = parameters.Table.Name;
        var paths = await PathsAsync(cosmos, name, cancellationToken).ConfigureAwait(false);
        var statements = new List<DataServer.Statement>();
        foreach (var change in parameters.Changes)
        {
            string text;
            switch (change.Kind)
            {
                case RowChangeKinds.Insert:
                    var inserted = change.Document is { Length: > 0 } json ? ParseDocument(json) : Document(change.Values ?? []);
                    if (!inserted.ContainsKey("id"))
                    {
                        inserted["id"] = Guid.NewGuid().ToString();
                    }

                    text = CosmosStatement.Write(name, "createItem", inserted);
                    break;
                case RowChangeKinds.Update when change.Document is { Length: > 0 } edited:
                {
                    var stored = await StoredAsync(cosmos, name, change, paths, cancellationToken).ConfigureAwait(false);
                    var replacement = ParseDocument(edited);
                    foreach (var system in JsonDocumentReader.CosmosSystemFields)
                    {
                        replacement.Remove(system);
                    }

                    if (replacement["id"]?.ToJsonString() != stored["id"]?.ToJsonString() || PartitionValues(replacement, paths).ToJsonString() != PartitionValues(stored, paths).ToJsonString())
                    {
                        throw new FormatException("A document's id and partition key can't change: copy it as a new document instead.");
                    }

                    text = CosmosStatement.Write(name, "replaceItem", stored["id"]!.DeepClone(), PartitionValues(stored, paths), replacement);
                    break;
                }

                case RowChangeKinds.Update when change.Values is { Count: > 0 } values:
                {
                    var stored = await StoredAsync(cosmos, name, change, paths, cancellationToken).ConfigureAwait(false);
                    var keys = TopLevel(paths).Append("id").ToHashSet(StringComparer.Ordinal);
                    var operations = new JsonArray();
                    foreach (var (field, value) in values)
                    {
                        if (keys.Contains(field))
                        {
                            throw new FormatException($"'{field}' is the document's id or partition key, which can't change: copy it as a new document instead.");
                        }

                        operations.Add(new JsonObject { ["op"] = "set", ["path"] = "/" + field.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal), ["value"] = Typed(value, stored.TryGetPropertyValue(field, out var old) ? old : null) });
                    }

                    text = CosmosStatement.Write(name, "patchItem", stored["id"]!.DeepClone(), PartitionValues(stored, paths), operations);
                    break;
                }

                case RowChangeKinds.Update:
                    continue;
                case RowChangeKinds.Delete:
                {
                    var stored = await StoredAsync(cosmos, name, change, paths, cancellationToken).ConfigureAwait(false);
                    text = CosmosStatement.Write(name, "deleteItem", stored["id"]!.DeepClone(), PartitionValues(stored, paths));
                    break;
                }

                default:
                    throw new ArgumentException($"Unknown change '{change.Kind}'.");
            }

            statements.Add(new DataServer.Statement(change.Kind, text, [], []));
        }

        return statements;
    }

    /// <summary>The stored document of a changed row: by its id, and its partition key fields where the grid has them.</summary>
    private static async Task<JsonObject> StoredAsync(CosmosConnection connection, string container, RowChange change, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var id = change.Key?.GetValueOrDefault("id") ?? throw new NotSupportedException("A document needs its id to be changed.");
        var query = new QueryDefinition("SELECT * FROM c WHERE c.id = @id").WithParameter("@id", id);
        var found = new List<JsonObject>();
        using var iterator = connection.Db.GetContainer(container).GetItemQueryStreamIterator(query);
        while (iterator.HasMoreResults)
        {
            using var response = await iterator.ReadNextAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new CosmosDbException(new CosmosException(response.ErrorMessage ?? response.StatusCode.ToString(), response.StatusCode, 0, response.Headers.ActivityId, response.Headers.RequestCharge));
            }

            var page = await JsonNode.ParseAsync(response.Content, cancellationToken: cancellationToken).ConfigureAwait(false);
            found.AddRange((page?["Documents"]?.AsArray() ?? []).OfType<JsonObject>());
        }

        // The same id can be in several partitions: the grid's partition key fields tell them apart.
        var matching = found.Where(d => TopLevel(paths).All(f => change.Key!.TryGetValue(f, out var shown) is false || Same(d.TryGetPropertyValue(f, out var v) ? v : null, shown))).ToList();
        return matching.Count switch
        {
            1 => matching[0],
            0 => throw new Codalus.Rpc.JsonRpcHandlerException(DataErrorCodes.Conflict, "A document was deleted by someone else since it was read: refresh and edit again."),
            _ => throw new NotSupportedException($"{matching.Count} documents have the id '{id}' in different partitions: edit them as JSON in a query instead."),
        };
    }

    private static bool Same(JsonNode? stored, string? shown) =>
        shown is null ? stored is null : stored is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() == shown : stored?.ToJsonString() == shown;

    /// <summary>A cell's text as the stored field's kind: text stays text, a number a number, a boolean a boolean.</summary>
    private static JsonNode? Typed(string? text, JsonNode? stored)
    {
        if (text is null)
        {
            return null;
        }

        return JsonDocumentReader.Kind(stored) switch
        {
            "string" => JsonValue.Create(text),
            "number" => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? JsonNode.Parse(text) : throw new FormatException($"'{text}' isn't a number: edit the document as JSON to change the field's type."),
            "bool" => bool.TryParse(text, out var b) ? JsonValue.Create(b) : throw new FormatException($"'{text}' isn't true or false: edit the document as JSON to change the field's type."),
            "null" => Loose(text),
            _ => JsonNode.Parse(text),
        };
    }

    /// <summary>A new value: JSON when it parses (<c>42</c>, <c>true</c>, <c>{ … }</c>), else the text.</summary>
    private static JsonNode? Loose(string? text)
    {
        if (text is null)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return JsonValue.Create(text);
        }
    }

    private static JsonObject Document(IEnumerable<KeyValuePair<string, string?>> values)
    {
        var document = new JsonObject();
        foreach (var (field, value) in values)
        {
            document[field] = Loose(value);
        }

        return document;
    }

    private static JsonObject ParseDocument(string json) =>
        JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
        ?? throw new FormatException("A document is a JSON object.");

    /// <summary>
    /// A query's plan as Cosmos DB tells it: the indexes it used and could have used (index metrics), its documents and
    /// its request charge. The query runs; its documents aren't returned.
    /// </summary>
    public override async Task<(PlanInfo Plan, List<ResultSetInfo>? Results)> PlanAsync(DbConnection connection, string text, bool actual, Func<DbCommand, Task<List<ResultSetInfo>>> read, CancellationToken cancellationToken)
    {
        var cosmos = (CosmosConnection)connection;
        var (container, query) = CosmosCommand.Query(text);
        var options = new QueryRequestOptions { PopulateIndexMetrics = true, MaxItemCount = 1000 };
        using var iterator = cosmos.Db.GetContainer(container).GetItemQueryStreamIterator(new QueryDefinition(query), requestOptions: options);
        double charge = 0;
        long documents = 0;
        string? indexes = null;
        while (iterator.HasMoreResults)
        {
            using var response = await iterator.ReadNextAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new CosmosDbException(new CosmosException(response.ErrorMessage ?? response.StatusCode.ToString(), response.StatusCode, 0, response.Headers.ActivityId, response.Headers.RequestCharge));
            }

            charge += response.Headers.RequestCharge;
            indexes ??= response.Headers["x-ms-cosmos-index-utilization"] is { Length: > 0 } encoded ? IndexMetrics(encoded) : null;
            var page = await JsonNode.ParseAsync(response.Content, cancellationToken: cancellationToken).ConfigureAwait(false);
            documents += page?["Documents"]?.AsArray().Count ?? 0;
        }

        var raw = $"Request charge: {charge.ToString("0.##", CultureInfo.InvariantCulture)} RUs\nDocuments: {documents.ToString(CultureInfo.InvariantCulture)}\n\n{indexes ?? "(no index metrics)"}";
        var root = new PlanNode("Query " + container, query.Trim(), null, documents, charge, 100, [new PlanNode("Index metrics", indexes, null, null, null, null, [])]);
        return (new PlanInfo("text", raw, [root], true), null);
    }

    /// <summary>The index metrics header, base64 JSON, as text.</summary>
    private static string IndexMetrics(string encoded)
    {
        try
        {
            var json = JsonNode.Parse(Convert.FromBase64String(encoded));
            return json?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? string.Empty;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return encoded;
        }
    }

    /// <summary>The SDK's exceptions as the data host's database errors.</summary>
    private static async Task<T> Guard<T>(Task<T> task)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (CosmosException ex)
        {
            throw new CosmosDbException(ex);
        }
    }
}
