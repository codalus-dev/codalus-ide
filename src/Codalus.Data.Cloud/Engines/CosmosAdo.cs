using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Azure.Core;
using Codalus.Data.Protocol;
using Microsoft.Azure.Cosmos;

namespace Codalus.Data.Host.Engines;

/// <summary>
/// A Cosmos DB for NoSQL database as an ADO.NET connection (M70c), so the data host's reads, edits and queries run on it
/// as on the other engines. A command's text is a Cosmos SQL query, whose container is the name after its first
/// <c>FROM</c> (<c>SELECT * FROM Orders o</c>, Cosmos SQL's own way to name it) or a <c>-- container: name</c> line for a
/// name that isn't an identifier; or one item operation in the SDK's words (<see cref="CosmosStatement"/>). Requests go
/// through the gateway, which also plans queries: the SDK's native query planner is closed and not shipped (D62). A
/// client, which is the SDK's pool, is kept per account and sign-in until <see cref="Release"/>.
/// </summary>
internal sealed class CosmosConnection(string connectionString, string? database, TokenCredential? credential) : DbConnection
{
    private static readonly ConcurrentDictionary<string, CosmosClient> s_clients = new(StringComparer.Ordinal);
    private ConnectionState _state = ConnectionState.Closed;
    private string _database = database is { Length: > 0 } ? database : Setting(connectionString, "Database") ?? string.Empty;
    private string _serverVersion = string.Empty;

    /// <summary>A query's request charge and the like, for the query editor's messages.</summary>
    public event Action<QueryMessage>? Message;

    public CosmosClient? Client { get; private set; }

    [AllowNull]
    public override string ConnectionString
    {
        get => connectionString;
        set => throw new NotSupportedException();
    }

    public override string Database => _database;

    public override string DataSource => Setting(connectionString, "AccountEndpoint") ?? string.Empty;

    public override string ServerVersion => _serverVersion;

    public override ConnectionState State => _state;

    public override void ChangeDatabase(string databaseName) => _database = databaseName;

    public override void Open() => OpenAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task OpenAsync(CancellationToken cancellationToken)
    {
        var endpoint = Setting(connectionString, "AccountEndpoint") ?? throw new ArgumentException("A Cosmos DB connection needs its account's endpoint (AccountEndpoint=https://….documents.azure.com:443/).");
        var key = Setting(connectionString, "AccountKey");
        if (key is null && credential is null)
        {
            throw new ArgumentException("A Cosmos DB connection needs its account key, or an Entra ID sign-in.");
        }

        var cacheKey = endpoint + "|" + (credential is null ? key : "entra:" + RuntimeHelpers.GetHashCode(credential).ToString(CultureInfo.InvariantCulture));
        Client = s_clients.GetOrAdd(cacheKey, _ =>
        {
            var options = new CosmosClientOptions
            {
                ConnectionMode = ConnectionMode.Gateway,
                // The emulator answers on localhost only; an account's other regions are the SDK's to choose.
                LimitToEndpoint = IsLocal(endpoint),
                ApplicationName = "Codalus",
            };
            return credential is null ? new CosmosClient(endpoint, key, options) : new CosmosClient(endpoint, credential, options);
        });
        try
        {
            var account = await Client.ReadAccountAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            // After the engine's name: "Azure Cosmos DB for NoSQL (West Europe)" (it said "Azure Cosmos DB Cosmos DB …", found by hand).
            _serverVersion = "for NoSQL (" + string.Join(", ", account.ReadableRegions.Select(r => r.Name)) + ")";
        }
        catch (CosmosException ex)
        {
            throw new CosmosDbException(ex);
        }

        _state = ConnectionState.Open;
    }

    private static bool IsLocal(string endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && (uri.IsLoopback || uri.Host == "localhost");

    /// <summary>A setting of a Cosmos DB connection string (<c>AccountEndpoint</c>, <c>AccountKey</c>, <c>Database</c>).</summary>
    internal static string? Setting(string connectionString, string name)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        return builder.TryGetValue(name, out var value) && value?.ToString() is { Length: > 0 } text ? text : null;
    }

    public Database Db => Client!.GetDatabase(_database is { Length: > 0 } ? _database : throw new InvalidOperationException("Choose a database first."));

    public void Say(string text) => Message?.Invoke(new QueryMessage("info", text));

    public override void Close() => _state = ConnectionState.Closed;

    /// <summary>Disposes the clients of a connection string (the explorer's connection closed).</summary>
    public static Task Release(string connectionString)
    {
        var endpoint = Setting(connectionString, "AccountEndpoint") + "|";
        foreach (var key in s_clients.Keys.Where(k => k.StartsWith(endpoint, StringComparison.Ordinal)).ToList())
        {
            if (s_clients.TryRemove(key, out var client))
            {
                client.Dispose();
            }
        }

        return Task.CompletedTask;
    }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
        throw new NotSupportedException("Cosmos DB has no transaction across documents of different partitions: changes apply one by one.");

    protected override DbCommand CreateDbCommand() => new CosmosCommand(this);
}

/// <summary>A Cosmos DB error, with the service's status and message, as the data host's database errors are.</summary>
internal sealed class CosmosDbException(CosmosException inner) : DbException(Describe(inner), inner)
{
    private static string Describe(CosmosException ex)
    {
        var message = ex.ResponseBody is { Length: > 0 } body && TryMessage(body) is { } text ? text : ex.Message.Split('\n')[0];
        return $"{(int)ex.StatusCode} {ex.StatusCode}: {message}";
    }

    private static string? TryMessage(string body)
    {
        try
        {
            return JsonNode.Parse(body)?["message"]?.GetValue<string>()?.Split('\n')[0].Replace("Message: ", string.Empty, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// An item operation as the preview shows it: <c>container("Orders").createItem({…})</c>,
/// <c>replaceItem("id", [partition key], {…})</c>, <c>patchItem("id", [partition key], [{ "op": "set", "path": "/price",
/// "value": 20 }])</c> or <c>deleteItem("id", [partition key])</c>; the partition key's values in its paths' order.
/// </summary>
internal sealed partial record CosmosStatement(string Container, string Operation, JsonArray Arguments)
{
    public static string Write(string container, string operation, params JsonNode?[] arguments) =>
        "container(" + JsonSerializer.Serialize(container) + ")." + operation + "(" + string.Join(", ", arguments.Select(a => a?.ToJsonString(JsonDocumentReader.Plain) ?? "null")) + ")";

    public static CosmosStatement? TryParse(string text)
    {
        var match = StatementPattern().Match(text.Trim());
        if (!match.Success)
        {
            return null;
        }

        var container = JsonSerializer.Deserialize<string>(match.Groups["container"].Value)!;
        var arguments = JsonNode.Parse("[" + match.Groups["arguments"].Value + "]") as JsonArray ?? throw new FormatException("The operation's arguments aren't JSON.");
        return new CosmosStatement(container, match.Groups["operation"].Value, arguments);
    }

    [GeneratedRegex("""^container\((?<container>"(?:[^"\\]|\\.)*")\)\.(?<operation>createItem|replaceItem|patchItem|deleteItem)\((?<arguments>.*)\)\s*;?$""", RegexOptions.Singleline)]
    private static partial Regex StatementPattern();
}

internal sealed partial class CosmosCommand(CosmosConnection connection) : DbCommand
{
    [AllowNull]
    public override string CommandText { get; set; } = string.Empty;

    public override int CommandTimeout { get; set; }

    public override CommandType CommandType { get; set; } = CommandType.Text;

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    protected override DbConnection? DbConnection { get; set; } = connection;

    protected override DbParameterCollection DbParameterCollection { get; } = new ParameterList();

    protected override DbTransaction? DbTransaction { get; set; }

    public override void Cancel()
    {
    }

    public override void Prepare()
    {
    }

    protected override DbParameter CreateDbParameter() => throw new NotSupportedException();

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => ExecuteDbDataReaderAsync(behavior, CancellationToken.None).GetAwaiter().GetResult();

    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        if (CosmosStatement.TryParse(CommandText) is { } statement)
        {
            var applied = await RunAsync(statement, cancellationToken).ConfigureAwait(false);
            return await JsonDocumentReader.CreateAsync(null, applied, [], null, cancellationToken).ConfigureAwait(false);
        }

        var (container, query) = Query(CommandText);
        return await JsonDocumentReader.CreateAsync(QueryAsync(container, query, cancellationToken), 0, ["id"], JsonDocumentReader.CosmosSystemFields, cancellationToken).ConfigureAwait(false);
    }

    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        if (CosmosStatement.TryParse(CommandText) is { } statement)
        {
            return await RunAsync(statement, cancellationToken).ConfigureAwait(false);
        }

        await using var reader = await ExecuteDbDataReaderAsync(CommandBehavior.Default, cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
        }

        return -1;
    }

    public override int ExecuteNonQuery() => ExecuteNonQueryAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override object? ExecuteScalar() => ExecuteScalarAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        var (container, query) = Query(CommandText);
        await foreach (var value in ValuesAsync(container, query, cancellationToken).ConfigureAwait(false))
        {
            return value is null ? null : JsonDocumentReader.Cell(value);
        }

        return null;
    }

    /// <summary>The container a query is on (its first <c>FROM</c>'s name, or a <c>-- container:</c> line) and the query.</summary>
    internal static (string Container, string Query) Query(string text)
    {
        var line = ContainerLine().Match(text);
        if (line.Success)
        {
            return (line.Groups["name"].Value.Trim(), text);
        }

        var from = FromName().Match(text);
        return from.Success && !from.Groups["name"].Value.Equals("root", StringComparison.OrdinalIgnoreCase)
            ? (from.Groups["name"].Value, text)
            : throw new FormatException("Name the container after FROM (SELECT * FROM Orders o), or on a '-- container: name' line before the query.");
    }

    [GeneratedRegex(@"^\s*--\s*container:\s*(?<name>[^\r\n]+)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex ContainerLine();

    [GeneratedRegex(@"\bFROM\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.IgnoreCase)]
    private static partial Regex FromName();

    /// <summary>A query's documents (a <c>SELECT VALUE</c> of scalars reads as documents of one <c>value</c> field).</summary>
    private async IAsyncEnumerable<JsonObject> QueryAsync(string container, string query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var value in ValuesAsync(container, query, cancellationToken).ConfigureAwait(false))
        {
            yield return value as JsonObject ?? new JsonObject { ["value"] = value?.DeepClone() };
        }
    }

    private async IAsyncEnumerable<JsonNode?> ValuesAsync(string container, string query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var target = connection.Db.GetContainer(container);
        using var iterator = target.GetItemQueryStreamIterator(new QueryDefinition(query), requestOptions: new QueryRequestOptions { MaxItemCount = 200 });
        double charge = 0;
        var count = 0;
        try
        {
            while (iterator.HasMoreResults)
            {
                using var response = await iterator.ReadNextAsync(cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new CosmosDbException(new CosmosException(response.ErrorMessage ?? response.StatusCode.ToString(), response.StatusCode, 0, response.Headers.ActivityId, response.Headers.RequestCharge));
                }

                charge += response.Headers.RequestCharge;
                var page = await JsonNode.ParseAsync(response.Content, cancellationToken: cancellationToken).ConfigureAwait(false);
                foreach (var document in page?["Documents"]?.AsArray() ?? [])
                {
                    count++;
                    yield return document;
                }
            }
        }
        finally
        {
            connection.Say(string.Create(CultureInfo.InvariantCulture, $"{count:N0} document(s) from {container}; request charge {charge:0.##} RUs."));
        }
    }

    /// <summary>Runs an item operation: 1 when it applied, 0 when its item wasn't there (or, for a create, was already).</summary>
    private async Task<int> RunAsync(CosmosStatement statement, CancellationToken cancellationToken)
    {
        var container = connection.Db.GetContainer(statement.Container);
        var arguments = statement.Arguments;
        ResponseMessage response;
        switch (statement.Operation)
        {
            case "createItem":
                var created = arguments[0]?.AsObject() ?? throw new FormatException("createItem takes a document.");
                var properties = await container.ReadContainerAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                response = await container.CreateItemStreamAsync(Stream(created), CosmosEngine.PartitionKeyOf(created, CosmosEngine.Paths(properties.Resource)), cancellationToken: cancellationToken).ConfigureAwait(false);
                break;
            case "replaceItem":
                response = await container.ReplaceItemStreamAsync(Stream(arguments[2]!.AsObject()), Id(arguments[0]), CosmosEngine.PartitionKeyOf(arguments[1]), cancellationToken: cancellationToken).ConfigureAwait(false);
                break;
            case "patchItem":
                var operations = (arguments[2]?.AsArray() ?? []).Select(o => Patch(o!.AsObject())).ToList();
                response = await container.PatchItemStreamAsync(Id(arguments[0]), CosmosEngine.PartitionKeyOf(arguments[1]), operations, cancellationToken: cancellationToken).ConfigureAwait(false);
                break;
            case "deleteItem":
                response = await container.DeleteItemStreamAsync(Id(arguments[0]), CosmosEngine.PartitionKeyOf(arguments[1]), cancellationToken: cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new FormatException($"Unknown operation '{statement.Operation}'.");
        }

        using (response)
        {
            connection.Say(string.Create(CultureInfo.InvariantCulture, $"{statement.Operation}: {(int)response.StatusCode} {response.StatusCode}; request charge {response.Headers.RequestCharge:0.##} RUs."));
            if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Conflict or System.Net.HttpStatusCode.PreconditionFailed)
            {
                return 0;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new CosmosDbException(new CosmosException(response.ErrorMessage ?? response.StatusCode.ToString(), response.StatusCode, 0, response.Headers.ActivityId, response.Headers.RequestCharge));
            }

            return 1;
        }
    }

    private static string Id(JsonNode? node) => node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : throw new FormatException("An item's id is a string.");

    private static MemoryStream Stream(JsonObject document) => new(Encoding.UTF8.GetBytes(document.ToJsonString()));

    /// <summary>A patch operation of the preview's JSON (<c>{ "op": "set", "path": "/a", "value": 1 }</c>, or <c>remove</c>).</summary>
    private static PatchOperation Patch(JsonObject operation)
    {
        var path = operation["path"]?.GetValue<string>() ?? throw new FormatException("A patch operation needs its path.");
        return operation["op"]?.GetValue<string>() switch
        {
            "set" => PatchOperation.Set(path, Newtonsoft.Json.Linq.JToken.Parse(operation["value"]?.ToJsonString() ?? "null")),
            "remove" => PatchOperation.Remove(path),
            var other => throw new FormatException($"Unknown patch operation '{other}'."),
        };
    }

    private sealed class ParameterList : DbParameterCollection
    {
        private readonly List<DbParameter> _items = [];

        public override int Count => _items.Count;

        public override object SyncRoot => _items;

        public override int Add(object value)
        {
            _items.Add((DbParameter)value);
            return _items.Count - 1;
        }

        public override void AddRange(Array values)
        {
            foreach (var value in values)
            {
                Add(value);
            }
        }

        public override void Clear() => _items.Clear();

        public override bool Contains(object value) => _items.Contains((DbParameter)value);

        public override bool Contains(string value) => _items.Any(p => p.ParameterName == value);

        public override void CopyTo(Array array, int index) => ((System.Collections.ICollection)_items).CopyTo(array, index);

        public override System.Collections.IEnumerator GetEnumerator() => _items.GetEnumerator();

        public override int IndexOf(object value) => _items.IndexOf((DbParameter)value);

        public override int IndexOf(string parameterName) => _items.FindIndex(p => p.ParameterName == parameterName);

        public override void Insert(int index, object value) => _items.Insert(index, (DbParameter)value);

        public override void Remove(object value) => _items.Remove((DbParameter)value);

        public override void RemoveAt(int index) => _items.RemoveAt(index);

        public override void RemoveAt(string parameterName) => _items.RemoveAt(IndexOf(parameterName));

        protected override DbParameter GetParameter(int index) => _items[index];

        protected override DbParameter GetParameter(string parameterName) => _items[IndexOf(parameterName)];

        protected override void SetParameter(int index, DbParameter value) => _items[index] = value;

        protected override void SetParameter(string parameterName, DbParameter value) => _items[IndexOf(parameterName)] = value;
    }
}
