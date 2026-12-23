using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Amazon;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using Codalus.Data.Protocol;

namespace Codalus.Data.Host.Engines;

/// <summary>
/// An Amazon DynamoDB region as an ADO.NET connection (M70c): a command's text is a PartiQL statement, run through
/// <c>ExecuteStatement</c> a page at a time. Its items read as plain JSON (<see cref="Json"/>). The connection string
/// names the region (<c>Region=eu-west-1</c>) and, for DynamoDB Local or another endpoint, <c>ServiceURL</c>; its keys,
/// when it has them, are <c>AccessKeyId</c> and <c>Password</c> (the secret key, kept as passwords are); otherwise the
/// connection's AWS sign-in gives the credentials.
/// </summary>
internal sealed partial class DynamoConnection(string connectionString, AWSCredentials? credentials, RegionEndpoint? signInRegion) : DbConnection
{
    private ConnectionState _state = ConnectionState.Closed;

    public event Action<QueryMessage>? Message;

    public AmazonDynamoDBClient? Client { get; private set; }

    [AllowNull]
    public override string ConnectionString
    {
        get => connectionString;
        set => throw new NotSupportedException();
    }

    public override string Database => Region;

    public string Region => Setting("Region") ?? signInRegion?.SystemName ?? "us-east-1";

    public override string DataSource => Setting("ServiceURL") ?? "dynamodb." + Region + ".amazonaws.com";

    /// <summary>
    /// The region, or the endpoint, after the engine's name the IDE puts first ("Connected: Amazon DynamoDB eu-west-1."):
    /// it said the name twice ("Amazon DynamoDB DynamoDB at http://…", found by hand).
    /// </summary>
    public override string ServerVersion => Setting("ServiceURL") is { } url ? "at " + url : Region;

    public override ConnectionState State => _state;

    public override void ChangeDatabase(string databaseName)
    {
    }

    public override void Open() => OpenAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task OpenAsync(CancellationToken cancellationToken)
    {
        var config = new AmazonDynamoDBConfig();
        if (Setting("ServiceURL") is { } url)
        {
            config.ServiceURL = url;
            config.AuthenticationRegion = Region;
        }
        else
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(Region);
        }

        var keys = Setting("AccessKeyId") is { } id ? new BasicAWSCredentials(id, Setting("Password") ?? string.Empty) : null;
        Client = new AmazonDynamoDBClient(credentials ?? keys ?? throw new ArgumentException("A DynamoDB connection needs an AWS sign-in, or its access key (AccessKeyId and the secret key as the password)."), config);
        try
        {
            await Client.ListTablesAsync(new ListTablesRequest { Limit = 1 }, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonDynamoDBException ex)
        {
            Client.Dispose();
            throw new DynamoDbException(ex);
        }

        _state = ConnectionState.Open;
    }

    private string? Setting(string name)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        return builder.TryGetValue(name, out var value) && value?.ToString() is { Length: > 0 } text ? text : null;
    }

    public void Say(string level, string text) => Message?.Invoke(new QueryMessage(level, text));

    public override void Close()
    {
        Client?.Dispose();
        Client = null;
        _state = ConnectionState.Closed;
    }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
        throw new NotSupportedException("The data host applies DynamoDB's changes one by one.");

    protected override DbCommand CreateDbCommand() => new DynamoCommand(this);

    /// <summary>An item as plain JSON: a string, a number, a boolean, null, a map an object, a list or a set an array, binary base64.</summary>
    internal static JsonNode? Json(AttributeValue value)
    {
        if (value.S is not null)
        {
            return JsonValue.Create(value.S);
        }

        if (value.N is not null)
        {
            return JsonNode.Parse(value.N);
        }

        if (value.BOOL is { } b)
        {
            return JsonValue.Create(b);
        }

        if (value.NULL is true)
        {
            return null;
        }

        if (value.M is { } map)
        {
            return Json(map);
        }

        if (value.L is { } list)
        {
            return new JsonArray([.. list.Select(Json)]);
        }

        if (value.SS is { Count: > 0 } strings)
        {
            return new JsonArray([.. strings.Select(s => (JsonNode)JsonValue.Create(s))]);
        }

        if (value.NS is { Count: > 0 } numbers)
        {
            return new JsonArray([.. numbers.Select(n => JsonNode.Parse(n))]);
        }

        if (value.B is { } bytes)
        {
            return JsonValue.Create(Convert.ToBase64String(bytes.ToArray()));
        }

        return value.BS is { Count: > 0 } binaries ? new JsonArray([.. binaries.Select(s => (JsonNode)JsonValue.Create(Convert.ToBase64String(s.ToArray())))]) : null;
    }

    internal static JsonObject Json(Dictionary<string, AttributeValue> item)
    {
        var document = new JsonObject();
        foreach (var (name, value) in item)
        {
            document[name] = Json(value);
        }

        return document;
    }

    /// <summary>
    /// JSON as a PartiQL literal: a string <c>'text'</c>, a number, <c>true</c>, <c>null</c>, an object a map
    /// <c>{'a': 1}</c>, an array a list <c>[1, 2]</c>; with <paramref name="stored"/>, a set stays a set (<c>&lt;&lt;'a', 'b'&gt;&gt;</c>).
    /// </summary>
    internal static string Literal(JsonNode? value, AttributeValue? stored = null)
    {
        switch (value)
        {
            case null:
                return "null";
            case JsonObject map:
                return "{" + string.Join(", ", map.Select(p => Text(p.Key) + ": " + Literal(p.Value))) + "}";
            case JsonArray array when stored is { SS.Count: > 0 } or { NS.Count: > 0 }:
                return "<<" + string.Join(", ", array.Select(v => Literal(v))) + ">>";
            case JsonArray array:
                return "[" + string.Join(", ", array.Select(v => Literal(v))) + "]";
        }

        return value.GetValueKind() switch
        {
            JsonValueKind.String => Text(value.GetValue<string>()),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => value.ToJsonString(),
        };
    }

    /// <summary>A PartiQL string literal.</summary>
    internal static string Text(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>A PartiQL name: <c>"Orders"</c>, <c>"price"</c>.</summary>
    internal static string Name(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}

/// <summary>A DynamoDB error, with its code and message, as the data host's database errors are.</summary>
internal sealed class DynamoDbException(AmazonServiceException inner) : DbException(inner.ErrorCode + ": " + inner.Message, inner);

internal sealed partial class DynamoCommand(DynamoConnection connection) : DbCommand
{
    [AllowNull]
    public override string CommandText { get; set; } = string.Empty;

    public override int CommandTimeout { get; set; }

    public override CommandType CommandType { get; set; } = CommandType.Text;

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    protected override DbConnection? DbConnection { get; set; } = connection;

    protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException("PartiQL's values are in the statement's text.");

    protected override DbTransaction? DbTransaction { get; set; }

    public override void Cancel()
    {
    }

    public override void Prepare()
    {
    }

    protected override DbParameter CreateDbParameter() => throw new NotSupportedException();

    /// <summary>The data tab's page (<c>-- page: offset limit</c>) and count (<c>-- count</c>) lines, which the host reads and DynamoDB doesn't see.</summary>
    [GeneratedRegex(@"^\s*--\s*page:\s*(?<offset>\d+)\s+(?<limit>\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex PageLine();

    [GeneratedRegex(@"^\s*--\s*count\s*$", RegexOptions.Multiline)]
    private static partial Regex CountLine();

    [GeneratedRegex(@"^\s*(SELECT|EXISTS)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Query();

    private string Statement => CountLine().Replace(PageLine().Replace(CommandText, string.Empty), string.Empty).Trim().TrimEnd(';');

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => ExecuteDbDataReaderAsync(behavior, CancellationToken.None).GetAwaiter().GetResult();

    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        if (!Query().IsMatch(Statement))
        {
            var applied = await ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return await JsonDocumentReader.CreateAsync(null, applied, [], null, cancellationToken).ConfigureAwait(false);
        }

        var page = PageLine().Match(CommandText);
        var (offset, limit) = page.Success ? (int.Parse(page.Groups["offset"].Value, CultureInfo.InvariantCulture), int.Parse(page.Groups["limit"].Value, CultureInfo.InvariantCulture)) : (0, int.MaxValue);
        var keys = await DynamoEngine.KeyNamesAsync(connection, Statement, cancellationToken).ConfigureAwait(false);
        return await JsonDocumentReader.CreateAsync(ItemsAsync(Statement, offset, limit, cancellationToken), 0, keys, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A statement's items from <paramref name="offset"/>, at most <paramref name="limit"/>: DynamoDB has no offset, so the
    /// items before it are read and skipped. The capacity it consumed is a message, and so is a statement that scanned the
    /// whole table (no condition on a key DynamoDB can look up).
    /// </summary>
    private async IAsyncEnumerable<JsonObject> ItemsAsync(string statement, int offset, int limit, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? next = null;
        var seen = 0;
        var returned = 0;
        double capacity = 0;
        try
        {
            do
            {
                ExecuteStatementResponse response;
                try
                {
                    response = await connection.Client!.ExecuteStatementAsync(new ExecuteStatementRequest { Statement = statement, NextToken = next, ReturnConsumedCapacity = ReturnConsumedCapacity.TOTAL }, cancellationToken).ConfigureAwait(false);
                }
                catch (AmazonDynamoDBException ex)
                {
                    throw new DynamoDbException(ex);
                }

                capacity += response.ConsumedCapacity?.CapacityUnits ?? 0;
                foreach (var item in response.Items ?? [])
                {
                    if (seen++ < offset)
                    {
                        continue;
                    }

                    if (returned++ >= limit)
                    {
                        yield break;
                    }

                    yield return DynamoConnection.Json(item);
                }

                next = response.NextToken;
            }
            while (next is not null);
        }
        finally
        {
            connection.Say("info", string.Create(CultureInfo.InvariantCulture, $"{Math.Min(returned, limit):N0} item(s); {capacity:0.##} read capacity unit(s)."));
        }
    }

    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        if (Query().IsMatch(Statement))
        {
            await using var reader = await ExecuteDbDataReaderAsync(CommandBehavior.Default, cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
            }

            return -1;
        }

        try
        {
            var response = await connection.Client!.ExecuteStatementAsync(new ExecuteStatementRequest { Statement = Statement, ReturnConsumedCapacity = ReturnConsumedCapacity.TOTAL }, cancellationToken).ConfigureAwait(false);
            connection.Say("info", string.Create(CultureInfo.InvariantCulture, $"{response.ConsumedCapacity?.CapacityUnits ?? 0:0.##} write capacity unit(s)."));
            return 1;
        }
        catch (ConditionalCheckFailedException)
        {
            return 0; // an UPDATE whose item isn't there
        }
        catch (DuplicateItemException)
        {
            return 0; // an INSERT whose key is there already
        }
        catch (AmazonDynamoDBException ex)
        {
            throw new DynamoDbException(ex);
        }
    }

    public override int ExecuteNonQuery() => ExecuteNonQueryAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override object? ExecuteScalar() => ExecuteScalarAsync(CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>A count (<c>-- count</c>): a whole table's by a scan that returns only the count, a filtered one by reading its items.</summary>
    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        if (CountLine().IsMatch(CommandText) && DynamoEngine.WholeTable(Statement) is { } table)
        {
            long count = 0;
            Dictionary<string, AttributeValue>? start = null;
            do
            {
                var response = await connection.Client!.ScanAsync(new ScanRequest { TableName = table, Select = Select.COUNT, ExclusiveStartKey = start }, cancellationToken).ConfigureAwait(false);
                count += response.Count ?? 0;
                start = response.LastEvaluatedKey is { Count: > 0 } last ? last : null;
            }
            while (start is not null);
            return count;
        }

        long items = 0;
        await foreach (var _ in ItemsAsync(Statement, 0, int.MaxValue, cancellationToken).ConfigureAwait(false))
        {
            items++;
        }

        return CountLine().IsMatch(CommandText) ? items : null;
    }
}
