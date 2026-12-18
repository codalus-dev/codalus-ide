using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Codalus.Data.Protocol;

namespace Codalus.Data.Host.Engines;

/// <summary>
/// Amazon DynamoDB through the AWS SDK (M70c), on <see cref="DynamoConnection"/>: the connection's region is the
/// explorer's one database, its tables the tables, with their key attributes, the attributes of a sample of their items,
/// and their global and local secondary indexes. The query editor takes PartiQL; a page is a <c>SELECT</c> with the
/// filter the user typed as its condition. Edits are PartiQL's <c>INSERT</c>, <c>UPDATE</c> and <c>DELETE</c> by the
/// item's key (DynamoDB's PutItem, UpdateItem and DeleteItem), applied one by one with the statements shown first (D62).
/// </summary>
internal sealed partial class DynamoEngine : DbEngine
{
    /// <summary>Items read for a table's attributes in the explorer.</summary>
    private const int Sample = 50;

    public override string Id => DataEngines.DynamoDb;

    public override DbConnection Create(string connectionString, string? database) => new DynamoConnection(connectionString, null, null);

    public override Task<DbConnection> CreateSignedInAsync(string connectionString, string? database, DataSignIn signIn, CancellationToken cancellationToken) =>
        Task.FromResult<DbConnection>(new DynamoConnection(connectionString, Cloud.CloudSignIn.AwsCredentials(signIn), Cloud.CloudSignIn.AwsRegion(signIn)));

    public override string Quote(string identifier) => DynamoConnection.Name(identifier);

    public override bool Transactional => false;

    public override bool ColumnsFromPage => true;

    public override IDisposable? Listen(DbConnection connection, Action<QueryMessage> message)
    {
        var dynamo = (DynamoConnection)connection;
        dynamo.Message += message;
        return new Unsubscribe(() => dynamo.Message -= message);
    }

    private sealed class Unsubscribe(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private static string Where(string? filter) => filter is { Length: > 0 } ? " WHERE " + filter : string.Empty;

    /// <summary>
    /// A page in key order only where DynamoDB can sort, a query with the partition key's value: its ORDER BY needs a WHERE
    /// with that equality, and View Data without a filter failed with "Must have WHERE clause in the statement when using
    /// ORDER BY clause" (found by hand). Elsewhere the items come in DynamoDB's own order.
    /// </summary>
    public override string Page(DbTableRef table, string? filter, IReadOnlyList<string> order, bool descending, int offset, int count) =>
        string.Create(CultureInfo.InvariantCulture, $"-- page: {offset} {count}\n")
        + "SELECT * FROM " + Quote(table.Name) + Where(filter)
        + (order.Count > 0 && filter is { Length: > 0 } && Regex.IsMatch(filter, Regex.Escape(Quote(order[0])) + @"\s*=(?!=)")
            ? " ORDER BY " + string.Join(", ", order.Select(o => Quote(o) + (descending ? " DESC" : " ASC")))
            : string.Empty);

    public override string SelectAll(DbTableRef table) => "SELECT * FROM " + Quote(table.Name);

    public override string Count(DbTableRef table, string? filter) => "-- count\nSELECT * FROM " + Quote(table.Name) + Where(filter);

    public override string? InsertDocument(DbTableRef table, string json) =>
        "INSERT INTO " + Quote(table.Name) + " VALUE " + DynamoConnection.Literal(JsonNode.Parse(json) as JsonObject ?? throw new FormatException("An item is a JSON object."));

    public override string? InsertText(DbTableRef table, IReadOnlyList<KeyValuePair<string, string?>> values) =>
        "INSERT INTO " + Quote(table.Name) + " VALUE " + DynamoConnection.Literal(Item(values));

    public override Task<bool> IsViewAsync(DbConnection connection, DbTableRef table, CancellationToken cancellationToken) => Task.FromResult(false);

    public override async Task<(ResultColumn[] Columns, string[] Keys, Dictionary<string, Type> Types)> ShapeAsync(DbConnection connection, DbTableRef table, CancellationToken cancellationToken)
    {
        var description = await DescribeAsync((DynamoConnection)connection, table.Name, cancellationToken).ConfigureAwait(false);
        var keys = description.KeySchema.OrderBy(k => k.KeyType == KeyType.HASH ? 0 : 1).Select(k => k.AttributeName).ToArray();
        return ([.. keys.Select(k => new ResultColumn(k, TypeName(description, k), false))], keys, new Dictionary<string, Type>(StringComparer.Ordinal));
    }

    /// <summary>One database: the connection's region (or its endpoint's).</summary>
    public override Task<DatabasesResult> DatabasesAsync(DbConnection connection, CancellationToken cancellationToken) =>
        Task.FromResult(new DatabasesResult([connection.Database], connection.Database));

    public override async Task<SchemaResult> SchemaAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var dynamo = (DynamoConnection)connection;
        var names = new List<string>();
        string? start = null;
        do
        {
            var page = await Guard(dynamo.Client!.ListTablesAsync(new ListTablesRequest { ExclusiveStartTableName = start }, cancellationToken)).ConfigureAwait(false);
            names.AddRange(page.TableNames ?? []);
            start = page.LastEvaluatedTableName;
        }
        while (start is not null);

        var objects = new List<DbObjectInfo>();
        foreach (var name in names.Order(StringComparer.Ordinal))
        {
            var description = await DescribeAsync(dynamo, name, cancellationToken).ConfigureAwait(false);
            var scan = await Guard(dynamo.Client!.ScanAsync(new ScanRequest { TableName = name, Limit = Sample }, cancellationToken)).ConfigureAwait(false);
            var keys = description.KeySchema.OrderBy(k => k.KeyType == KeyType.HASH ? 0 : 1).Select(k => k.AttributeName).ToList();
            var fields = keys.Concat(scan.Items?.SelectMany(i => i.Keys) ?? []).Distinct(StringComparer.Ordinal).ToList();
            var columns = fields.Select(f => new DbColumnInfo(f,
                keys.Contains(f) ? TypeName(description, f) : Kind([.. (scan.Items ?? []).Where(i => i.ContainsKey(f)).Select(i => TypeName(i[f])).Distinct()]),
                !keys.Contains(f), keys.Contains(f), false, null)).ToArray();
            var indexes = (description.GlobalSecondaryIndexes ?? []).Select(g => new DbIndexInfo(g.IndexName + " (global)", [.. g.KeySchema.Select(k => k.AttributeName)], false))
                .Concat((description.LocalSecondaryIndexes ?? []).Select(l => new DbIndexInfo(l.IndexName + " (local)", [.. l.KeySchema.Select(k => k.AttributeName)], false)));
            objects.Add(new DbObjectInfo(null, name, DbObjectKinds.Table, columns, [new DbKeyInfo("key", "primary", [.. keys])], [.. indexes]));
        }

        return new SchemaResult(connection.Database, null, [.. objects]);
    }

    private static readonly ConcurrentDictionary<(string Source, string Table), TableDescription> s_tables = new();

    private static async Task<TableDescription> DescribeAsync(DynamoConnection connection, string table, CancellationToken cancellationToken)
    {
        var key = (connection.DataSource, table);
        if (s_tables.TryGetValue(key, out var known))
        {
            return known;
        }

        var description = (await Guard(connection.Client!.DescribeTableAsync(new DescribeTableRequest { TableName = table }, cancellationToken)).ConfigureAwait(false)).Table;
        s_tables[key] = description;
        return description;
    }

    /// <summary>
    /// A query's table's key attributes, to show first; and a warning, before it runs, when it has no equality on the
    /// partition key of the table or of one of its indexes, so DynamoDB reads the whole table for it.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> KeyNamesAsync(DynamoConnection connection, string statement, CancellationToken cancellationToken)
    {
        var from = FromTable().Match(statement);
        if (!from.Success)
        {
            return [];
        }

        var table = from.Groups["quoted"].Success ? from.Groups["quoted"].Value.Replace("\"\"", "\"", StringComparison.Ordinal) : from.Groups["bare"].Value;
        TableDescription description;
        try
        {
            description = await DescribeAsync(connection, table, cancellationToken).ConfigureAwait(false);
        }
        catch (DbException)
        {
            return []; // DynamoDB says what's wrong with the statement itself.
        }

        var index = from.Groups["index"].Success ? from.Groups["index"].Value.Replace("\"\"", "\"", StringComparison.Ordinal) : null;
        var schema = index is null ? description.KeySchema
            : description.GlobalSecondaryIndexes?.FirstOrDefault(g => g.IndexName == index)?.KeySchema ?? description.LocalSecondaryIndexes?.FirstOrDefault(l => l.IndexName == index)?.KeySchema ?? description.KeySchema;
        var partition = schema.First(k => k.KeyType == KeyType.HASH).AttributeName;
        if (!LooksUp(statement, partition))
        {
            connection.Say("warning", $"This statement has no '{partition} = …' condition, so DynamoDB reads the whole {(index is null ? "table" : "index")} {(index ?? table)} for it, item by item and capacity unit by capacity unit.");
        }

        return [.. description.KeySchema.OrderBy(k => k.KeyType == KeyType.HASH ? 0 : 1).Select(k => k.AttributeName)];
    }

    /// <summary>Whether a statement's WHERE has an equality (or IN) on <paramref name="attribute"/>, which DynamoDB looks up instead of scanning.</summary>
    internal static bool LooksUp(string statement, string attribute)
    {
        var where = statement.IndexOf(" WHERE ", StringComparison.OrdinalIgnoreCase);
        if (where < 0)
        {
            return false;
        }

        var name = "(?:\"" + Regex.Escape(attribute.Replace("\"", "\"\"", StringComparison.Ordinal)) + "\"|" + Regex.Escape(attribute) + ")";
        return Regex.IsMatch(statement[where..], @"(?:^|[\s(])" + name + @"\s*(?:=|\bIN\b)", RegexOptions.IgnoreCase);
    }

    /// <summary>The table of a <c>SELECT * FROM "Orders"</c> with nothing after it (a whole table, counted by a scan); null otherwise.</summary>
    internal static string? WholeTable(string statement)
    {
        var match = WholeTablePattern().Match(statement);
        return match.Success ? match.Groups["quoted"].Success ? match.Groups["quoted"].Value.Replace("\"\"", "\"", StringComparison.Ordinal) : match.Groups["bare"].Value : null;
    }

    [GeneratedRegex("""\bFROM\s+(?:"(?<quoted>(?:[^"]|"")+)"|(?<bare>[A-Za-z0-9_.-]+))(?:\."(?<index>(?:[^"]|"")+)")?""", RegexOptions.IgnoreCase)]
    private static partial Regex FromTable();

    [GeneratedRegex("""^\s*SELECT\s+\*\s+FROM\s+(?:"(?<quoted>(?:[^"]|"")+)"|(?<bare>[A-Za-z0-9_.-]+))\s*$""", RegexOptions.IgnoreCase)]
    private static partial Regex WholeTablePattern();

    /// <summary>
    /// A commit's statements, each finding its item by its key. A grid cell's text keeps the attribute's type in the
    /// stored item (a string stays a string, a set a set); a new attribute, or a new item's, is JSON when it parses and
    /// text otherwise. An item edited as JSON sets every attribute it has and removes the ones it lost.
    /// </summary>
    public override async Task<List<DataServer.Statement>?> CommitStatementsAsync(DbConnection connection, CommitParams parameters, CancellationToken cancellationToken)
    {
        var dynamo = (DynamoConnection)connection;
        var table = parameters.Table.Name;
        var description = await DescribeAsync(dynamo, table, cancellationToken).ConfigureAwait(false);
        var keys = description.KeySchema.Select(k => k.AttributeName).ToList();
        var statements = new List<DataServer.Statement>();
        foreach (var change in parameters.Changes)
        {
            string text;
            switch (change.Kind)
            {
                case RowChangeKinds.Insert:
                    var item = change.Document is { Length: > 0 } json ? Parse(json) : Item(change.Values ?? []);
                    var missing = keys.Where(k => item[k] is null).ToList();
                    if (missing.Count > 0)
                    {
                        throw new FormatException($"A new item needs its key: {string.Join(", ", missing)}.");
                    }

                    text = "INSERT INTO " + Quote(table) + " VALUE " + DynamoConnection.Literal(item);
                    break;
                case RowChangeKinds.Update when change.Document is { Length: > 0 } edited:
                {
                    var stored = await StoredAsync(dynamo, description, change, cancellationToken).ConfigureAwait(false);
                    var replacement = Parse(edited);
                    if (keys.Any(k => replacement[k]?.ToJsonString() != DynamoConnection.Json(stored[k])?.ToJsonString()))
                    {
                        throw new FormatException("An item's key can't change: copy it as a new item instead.");
                    }

                    var sets = replacement.Where(p => !keys.Contains(p.Key)).Select(p => Quote(p.Key) + " = " + DynamoConnection.Literal(p.Value, stored.GetValueOrDefault(p.Key))).ToList();
                    var removes = stored.Keys.Where(k => !keys.Contains(k) && !replacement.ContainsKey(k)).Select(Quote).ToList();
                    if (sets.Count == 0 && removes.Count == 0)
                    {
                        continue;
                    }

                    text = "UPDATE " + Quote(table) + Clauses(sets, removes) + " WHERE " + KeyCondition(description, stored);
                    break;
                }

                case RowChangeKinds.Update when change.Values is { Count: > 0 } values:
                {
                    var stored = await StoredAsync(dynamo, description, change, cancellationToken).ConfigureAwait(false);
                    var sets = new List<string>();
                    var removes = new List<string>();
                    foreach (var (field, value) in values)
                    {
                        if (keys.Contains(field))
                        {
                            throw new FormatException($"'{field}' is the item's key, which can't change: copy it as a new item instead.");
                        }

                        if (value is null)
                        {
                            removes.Add(Quote(field));
                        }
                        else
                        {
                            sets.Add(Quote(field) + " = " + Typed(value, stored.GetValueOrDefault(field)));
                        }
                    }

                    text = "UPDATE " + Quote(table) + Clauses(sets, removes) + " WHERE " + KeyCondition(description, stored);
                    break;
                }

                case RowChangeKinds.Update:
                    continue;
                case RowChangeKinds.Delete:
                {
                    var stored = await StoredAsync(dynamo, description, change, cancellationToken).ConfigureAwait(false);
                    text = "DELETE FROM " + Quote(table) + " WHERE " + KeyCondition(description, stored);
                    break;
                }

                default:
                    throw new ArgumentException($"Unknown change '{change.Kind}'.");
            }

            statements.Add(new DataServer.Statement(change.Kind, text, [], []));
        }

        return statements;
    }

    private static string Clauses(List<string> sets, List<string> removes) =>
        string.Concat(sets.Select(s => " SET " + s)) + string.Concat(removes.Select(r => " REMOVE " + r));

    private static string KeyCondition(TableDescription description, Dictionary<string, AttributeValue> item) =>
        string.Join(" AND ", description.KeySchema.OrderBy(k => k.KeyType == KeyType.HASH ? 0 : 1).Select(k => DynamoConnection.Name(k.AttributeName) + " = " + DynamoConnection.Literal(DynamoConnection.Json(item[k.AttributeName]))));

    /// <summary>The stored item of a changed row, by its key as the grid shows it.</summary>
    private static async Task<Dictionary<string, AttributeValue>> StoredAsync(DynamoConnection connection, TableDescription description, RowChange change, CancellationToken cancellationToken)
    {
        var key = new Dictionary<string, AttributeValue>(StringComparer.Ordinal);
        foreach (var part in description.KeySchema)
        {
            var shown = change.Key?.GetValueOrDefault(part.AttributeName) ?? throw new NotSupportedException($"An item needs its key ({part.AttributeName}) to be changed.");
            var type = description.AttributeDefinitions.First(a => a.AttributeName == part.AttributeName).AttributeType;
            key[part.AttributeName] = type == ScalarAttributeType.N ? new AttributeValue { N = shown }
                : type == ScalarAttributeType.B ? new AttributeValue { B = new MemoryStream(Convert.FromBase64String(shown)) }
                : new AttributeValue { S = shown };
        }

        var response = await Guard(connection.Client!.GetItemAsync(new GetItemRequest { TableName = description.TableName, Key = key, ConsistentRead = true }, cancellationToken)).ConfigureAwait(false);
        return response.Item is { Count: > 0 } item ? item
            : throw new Codalus.Rpc.JsonRpcHandlerException(DataErrorCodes.Conflict, "An item was deleted by someone else since it was read: refresh and edit again.");
    }

    /// <summary>A cell's text as the stored attribute's type: a string stays a string, a number a number, a set a set.</summary>
    private static string Typed(string text, AttributeValue? stored)
    {
        if (stored is null || stored.NULL is true)
        {
            return DynamoConnection.Literal(Loose(text));
        }

        if (stored.S is not null)
        {
            return DynamoConnection.Text(text);
        }

        if (stored.N is not null)
        {
            return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? text.Trim() : throw new FormatException($"'{text}' isn't a number: edit the item as JSON to change the attribute's type.");
        }

        if (stored.BOOL is not null)
        {
            return bool.TryParse(text, out var b) ? (b ? "true" : "false") : throw new FormatException($"'{text}' isn't true or false: edit the item as JSON to change the attribute's type.");
        }

        return DynamoConnection.Literal(JsonNode.Parse(text), stored);
    }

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

    private static JsonObject Item(IEnumerable<KeyValuePair<string, string?>> values)
    {
        var item = new JsonObject();
        foreach (var (field, value) in values)
        {
            item[field] = Loose(value);
        }

        return item;
    }

    private static JsonObject Parse(string json) =>
        JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
        ?? throw new FormatException("An item is a JSON object.");

    private static string TypeName(TableDescription description, string attribute) =>
        description.AttributeDefinitions.FirstOrDefault(a => a.AttributeName == attribute)?.AttributeType.Value switch
        {
            "S" => "string",
            "N" => "number",
            "B" => "binary",
            _ => "mixed",
        };

    private static string TypeName(AttributeValue value) =>
        value.S is not null ? "string" : value.N is not null ? "number" : value.BOOL is not null ? "bool" : value.M is not null ? "map"
        : value.L is not null ? "list" : value.SS is { Count: > 0 } ? "string set" : value.NS is { Count: > 0 } ? "number set" : value.B is not null ? "binary" : "null";

    private static string Kind(IReadOnlyList<string> kinds) => kinds.Count switch { 0 => "null", 1 => kinds[0], _ => "mixed" };

    /// <summary>DynamoDB has no plan to show: its statements are lookups by key or reads of a table or an index.</summary>
    public override Task<(PlanInfo Plan, List<ResultSetInfo>? Results)> PlanAsync(DbConnection connection, string text, bool actual, Func<DbCommand, Task<List<ResultSetInfo>>> read, CancellationToken cancellationToken) =>
        throw new NotSupportedException("DynamoDB has no query plans: a statement with an equality on the partition key looks items up, any other reads the whole table or index (the messages say which).");

    private static async Task<T> Guard<T>(Task<T> task)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (AmazonDynamoDBException ex)
        {
            throw new DynamoDbException(ex);
        }
    }
}
