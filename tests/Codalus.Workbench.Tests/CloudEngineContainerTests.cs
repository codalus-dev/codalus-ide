using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Codalus.Data.Protocol;
using Codalus.Platform.Credentials;
using Codalus.Rpc;
using Codalus.Tests;
using Codalus.Workbench.Data;
using Codalus.Workbench.Secrets;
using Microsoft.Azure.Cosmos;

namespace Codalus.Workbench.Tests;

/// <summary>
/// M70c's cloud databases in the data host against their emulators in containers (D62): Cosmos DB for NoSQL (Microsoft's
/// Linux emulator) and DynamoDB (DynamoDB Local). Each is set up through its SDK, as the explorer can't create
/// containers or tables. Skipped where no container runtime can run them.
/// </summary>
public sealed class CloudEngineContainerTests : IAsyncLifetime
{
    /// <summary>The emulator's well-known key (documented by Microsoft; it signs nothing anywhere else).</summary>
    private const string EmulatorKey = "C2y6yDjf5/R+ob0N8A7Cgv30VRDJIWEHLM+4QDU5DE2nQ9nDuVTqobD4b8mGGyPMbIZnqyMsEcaGQy67XIw/Jw==";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-cloud-engines-" + Guid.NewGuid().ToString("N"));
    private DataService _data = null!;

    private static CancellationToken Timeout(int seconds = 120) =>
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken, new CancellationTokenSource(TimeSpan.FromSeconds(seconds)).Token).Token;

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _data = new DataService(() => ProcessLaunchInfo.FromPath(DataHostTests.HostPath), _root, new SecretStorage(new InMemoryCredentialStore(), "Codalus IDE (tests)"));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _data.DisposeAsync();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void The_Cosmos_DB_SDK_s_closed_native_libraries_are_left_out()
    {
        // D62: its package carries Microsoft.Azure.Cosmos.ServiceInterop.dll and libQueryPlanInterop.so, which aren't open
        // source; the host's Cloud and NoSQL part excludes the package's native assets, and the SDK plans queries through
        // the gateway instead.
        var host = DataHostTests.CloudFolder;
        Assert.True(File.Exists(Path.Combine(host, "Microsoft.Azure.Cosmos.Client.dll")));
        var native = Directory.EnumerateFiles(host, "*", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .Where(name => name!.Contains("ServiceInterop", StringComparison.OrdinalIgnoreCase) || name.Contains("QueryPlanInterop", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Cosmos.CRTCompat", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Empty(native);
    }

    [Fact]
    public async Task CosmosDb()
    {
        await using var server = await ContainerDatabase.StartAsync("mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-preview", 8081, [], ["--protocol", "http"]);
        var endpoint = $"http://127.0.0.1:{server.Port}/";
        var connectionString = $"AccountEndpoint={endpoint};AccountKey={EmulatorKey};Database=shop";
        await server.WaitAsync(_data, DataEngines.CosmosDb, connectionString);

        using (var client = new CosmosClient(endpoint, EmulatorKey, new CosmosClientOptions { ConnectionMode = ConnectionMode.Gateway, LimitToEndpoint = true, UseSystemTextJsonSerializerWithOptions = new() }))
        {
            var database = (await client.CreateDatabaseIfNotExistsAsync("shop", cancellationToken: Timeout())).Database;
            var container = (await database.CreateContainerIfNotExistsAsync("products", "/category", cancellationToken: Timeout())).Container;
            foreach (var item in new[]
            {
                new Dictionary<string, object?> { ["id"] = "1", ["category"] = "tea", ["name"] = "Chai", ["price"] = 18 },
                new Dictionary<string, object?> { ["id"] = "2", ["category"] = "tea", ["name"] = "Earl Grey", ["price"] = 9.5 },
                new Dictionary<string, object?> { ["id"] = "3", ["category"] = "coffee", ["name"] = "Espresso", ["price"] = 3, ["origin"] = new Dictionary<string, string> { ["country"] = "IT" }, ["notes"] = new[] { "crème \"forte\"" } },
            })
            {
                await container.CreateItemAsync(item, new PartitionKey((string)item["category"]!), cancellationToken: Timeout());
            }
        }

        // After the engine's name in "Connected: Azure Cosmos DB for NoSQL (…)" (it said "Azure Cosmos DB Cosmos DB", found by hand).
        Assert.StartsWith("for NoSQL (", (await _data.TestAsync(DataEngines.CosmosDb, connectionString, Timeout())).ServerVersion, StringComparison.Ordinal);
        await _data.SaveAsync(new DataConnection("db", "db", DataEngines.CosmosDb, connectionString), null, Timeout());

        // The explorer: containers with their sampled fields, id and the partition key as the key.
        var info = await _data.SchemaAsync("db", null, refresh: true, Timeout());
        var products = info.Objects.Single(o => o.Name == "products");
        Assert.Contains(products.Columns, c => c is { Name: "id", IsKey: true });
        Assert.Contains(products.Columns, c => c is { Name: "category", IsKey: true });
        Assert.Contains(products.Columns, c => c.Name == "origin");
        Assert.Contains("shop", (await _data.DatabasesAsync("db", Timeout())).Databases);

        // A page, a filter in Cosmos DB's SQL, and a count.
        var table = new DbTableRef(null, "products");
        var page = await _data.ReadAsync(new ReadParams("db", null, table, 1, 2, OrderBy: "id"), Timeout());
        Assert.Equal(["id", "category"], page.KeyColumns);
        Assert.Equal(["2", "3"], page.Rows.Select(r => r[Array.FindIndex(page.Columns, c => c.Name == "id")]!));
        Assert.Equal(2, page.Documents!.Length);
        Assert.DoesNotContain("_rid", page.Columns.Select(c => c.Name));
        // As typed, not escaped: the pane showed "\u0022" for a quote, and every non-ASCII letter as \uXXXX (found by hand).
        Assert.Contains("\"crème \\\"forte\\\"\"", page.Documents[1], StringComparison.Ordinal);
        Assert.Equal("[\"crème \\\"forte\\\"\"]", page.Rows[1][Array.FindIndex(page.Columns, c => c.Name == "notes")]);
        Assert.Equal(2, (await _data.CountAsync(new CountParams("db", null, table, "c.price < 10"), Timeout())).Count);

        // Edits, shown first: a cell is a patch, a document a replacement, a new one gets an id, and a delete.
        RowChange[] changes =
        [
            new RowChange(RowChangeKinds.Update, new() { ["id"] = "1", ["category"] = "tea" }, new() { ["price"] = "19.25", ["name"] = "Masala Chai" }),
            new RowChange(RowChangeKinds.Insert, Values: new() { ["category"] = "tea", ["name"] = "Sencha", ["price"] = "7" }),
            new RowChange(RowChangeKinds.Update, new() { ["id"] = "3", ["category"] = "coffee" }, Document: """{ "id": "3", "category": "coffee", "name": "Ristretto", "price": 2.5 }"""),
            new RowChange(RowChangeKinds.Delete, new() { ["id"] = "2", ["category"] = "tea" }),
        ];
        var preview = await _data.CommitPreviewAsync(new CommitParams("db", null, table, changes), Timeout());
        Assert.False(preview.Transactional);
        Assert.Equal(4, preview.Statements.Length);
        Assert.StartsWith("container(\"products\").patchItem(", preview.Statements[0], StringComparison.Ordinal);
        Assert.StartsWith("container(\"products\").createItem(", preview.Statements[1], StringComparison.Ordinal);
        Assert.StartsWith("container(\"products\").replaceItem(", preview.Statements[2], StringComparison.Ordinal);
        Assert.StartsWith("container(\"products\").deleteItem(", preview.Statements[3], StringComparison.Ordinal);
        Assert.Equal(4, (await _data.CommitAsync(new CommitParams("db", null, table, changes), Timeout())).Affected);

        var stored = await _data.ExecuteAsync(new ExecuteParams("db", "SELECT c.name, c.price FROM products c ORDER BY c.name"), Timeout());
        Assert.Equal(["Masala Chai", "Ristretto", "Sencha"], stored.ResultSets[0].Rows.Select(r => r[0]!));
        Assert.Equal(["19.25", "2.5", "7"], stored.ResultSets[0].Rows.Select(r => r[1]!));
        Assert.Contains(stored.Messages, m => m.Text.Contains("RU", StringComparison.Ordinal));

        // A document someone else deleted since it was read is a conflict, not a silent no-op.
        var gone = await Assert.ThrowsAsync<JsonRpcRemoteException>(() => _data.CommitAsync(new CommitParams("db", null, table,
            [new RowChange(RowChangeKinds.Update, new() { ["id"] = "2", ["category"] = "tea" }, new() { ["price"] = "1" })]), Timeout()));
        Assert.Equal(DataErrorCodes.Conflict, gone.Code);

        // A query's error is the service's, in the messages.
        var bad = await _data.ExecuteAsync(new ExecuteParams("db", "SELECT FROM products c", Session: "s"), Timeout());
        Assert.Contains(bad.Messages, m => m.Kind == "error");
    }

    [Fact]
    public async Task DynamoDb()
    {
        await using var server = await ContainerDatabase.StartAsync("docker.io/amazon/dynamodb-local:latest", 8000, [], ["-jar", "DynamoDBLocal.jar", "-inMemory", "-sharedDb"]);
        var url = $"http://127.0.0.1:{server.Port}";
        var connectionString = $"ServiceURL={url};Region=us-east-1;AccessKeyId=local;Password=local";
        await server.WaitAsync(_data, DataEngines.DynamoDb, connectionString);

        using (var client = new AmazonDynamoDBClient(new Amazon.Runtime.BasicAWSCredentials("local", "local"), new AmazonDynamoDBConfig { ServiceURL = url, AuthenticationRegion = "us-east-1" }))
        {
            await client.CreateTableAsync(new CreateTableRequest
            {
                TableName = "Orders",
                BillingMode = BillingMode.PAY_PER_REQUEST,
                AttributeDefinitions = [new("customer", ScalarAttributeType.S), new("order", ScalarAttributeType.N), new("status", ScalarAttributeType.S)],
                KeySchema = [new("customer", KeyType.HASH), new("order", KeyType.RANGE)],
                GlobalSecondaryIndexes = [new() { IndexName = "byStatus", KeySchema = [new("status", KeyType.HASH)], Projection = new() { ProjectionType = ProjectionType.ALL } }],
            }, Timeout());
            foreach (var (customer, order, status, total) in new[] { ("ann", 1, "open", "18"), ("ann", 2, "shipped", "9.5"), ("bob", 1, "open", "3") })
            {
                await client.PutItemAsync("Orders", new Dictionary<string, AttributeValue>
                {
                    ["customer"] = new() { S = customer },
                    ["order"] = new() { N = order.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    ["status"] = new() { S = status },
                    ["total"] = new() { N = total },
                    ["tags"] = new() { SS = ["gift"] },
                }, Timeout());
            }
        }

        // Test Connection names the endpoint after the engine's name, which the IDE puts first: not the name again.
        var tested = await _data.TestAsync(DataEngines.DynamoDb, connectionString, Timeout());
        Assert.Equal("at " + url, tested.ServerVersion);

        await _data.SaveAsync(new DataConnection("db", "db", DataEngines.DynamoDb, connectionString), null, Timeout());

        // The explorer: the region's tables, their key, the sampled attributes and the indexes.
        var info = await _data.SchemaAsync("db", null, refresh: true, Timeout());
        var orders = info.Objects.Single(o => o.Name == "Orders");
        Assert.Equal(["customer", "order"], orders.Columns.Where(c => c.IsKey).Select(c => c.Name));
        Assert.Contains(orders.Columns, c => c is { Name: "tags", Type: "string set" });
        Assert.Contains(orders.Indexes, i => i.Name == "byStatus (global)");

        // A page and a count, filtered in PartiQL.
        var table = new DbTableRef(null, "Orders");
        var page = await _data.ReadAsync(new ReadParams("db", null, table, 0, 10, Filter: "\"customer\" = 'ann'"), Timeout());
        Assert.Equal(["customer", "order"], page.KeyColumns);
        Assert.Equal(2, page.Rows.Length);
        // Without a filter, and with one on another attribute, a page is in DynamoDB's order: its ORDER BY needs the
        // partition key's value (View Data failed, found by hand).
        Assert.Equal(3, (await _data.ReadAsync(new ReadParams("db", null, table, 0, 10), Timeout())).Rows.Length);
        Assert.Equal(2, (await _data.ReadAsync(new ReadParams("db", null, table, 0, 10, Filter: "\"status\" = 'open'"), Timeout())).Rows.Length);
        var newest = await _data.ReadAsync(new ReadParams("db", null, table, 0, 10, Filter: "\"customer\" = 'ann'", Descending: true), Timeout());
        Assert.Equal(["2", "1"], newest.Rows.Select(r => r[Array.IndexOf(newest.Columns.Select(c => c.Name).ToArray(), "order")]));
        Assert.Equal(3, (await _data.CountAsync(new CountParams("db", null, table), Timeout())).Count);
        Assert.Equal(2, (await _data.CountAsync(new CountParams("db", null, table, "\"status\" = 'open'"), Timeout())).Count);

        // A statement that reads the whole table says so.
        var scan = await _data.ExecuteAsync(new ExecuteParams("db", "SELECT * FROM \"Orders\" WHERE \"total\" > 5"), Timeout());
        Assert.Contains(scan.Messages, m => m.Kind == "warning" && m.Text.Contains("whole table", StringComparison.Ordinal));
        var lookup = await _data.ExecuteAsync(new ExecuteParams("db", "SELECT * FROM \"Orders\" WHERE \"customer\" = 'bob'"), Timeout());
        Assert.DoesNotContain(lookup.Messages, m => m.Kind == "warning");

        // Edits, shown first: a cell keeps its attribute's type, a document's lost attribute is removed, and a delete.
        RowChange[] changes =
        [
            new RowChange(RowChangeKinds.Update, new() { ["customer"] = "ann", ["order"] = "1" }, new() { ["total"] = "19.25", ["status"] = "paid" }),
            new RowChange(RowChangeKinds.Insert, Values: new() { ["customer"] = "cy", ["order"] = "1", ["status"] = "open" }),
            new RowChange(RowChangeKinds.Update, new() { ["customer"] = "bob", ["order"] = "1" }, Document: """{ "customer": "bob", "order": 1, "status": "open", "total": 4 }"""),
            new RowChange(RowChangeKinds.Delete, new() { ["customer"] = "ann", ["order"] = "2" }),
        ];
        var preview = await _data.CommitPreviewAsync(new CommitParams("db", null, table, changes), Timeout());
        Assert.False(preview.Transactional);
        Assert.Equal("UPDATE \"Orders\" SET \"total\" = 19.25 SET \"status\" = 'paid' WHERE \"customer\" = 'ann' AND \"order\" = 1", preview.Statements[0]);
        Assert.StartsWith("INSERT INTO \"Orders\" VALUE {", preview.Statements[1], StringComparison.Ordinal);
        Assert.Contains("REMOVE \"tags\"", preview.Statements[2], StringComparison.Ordinal);
        Assert.Equal("DELETE FROM \"Orders\" WHERE \"customer\" = 'ann' AND \"order\" = 2", preview.Statements[3]);
        Assert.Equal(4, (await _data.CommitAsync(new CommitParams("db", null, table, changes), Timeout())).Affected);

        var stored = await _data.ExecuteAsync(new ExecuteParams("db", "SELECT \"customer\", \"total\", \"tags\" FROM \"Orders\""), Timeout());
        var rows = stored.ResultSets[0].Rows.OrderBy(r => r[0]).ToArray();
        Assert.Equal(["ann", "bob", "cy"], rows.Select(r => r[0]!));
        Assert.Equal("19.25", rows[0][1]);
        Assert.Equal("4", rows[1][1]);
        Assert.Null(rows[1][2]);

        // An item someone else deleted since it was read is a conflict.
        var gone = await Assert.ThrowsAsync<JsonRpcRemoteException>(() => _data.CommitAsync(new CommitParams("db", null, table,
            [new RowChange(RowChangeKinds.Update, new() { ["customer"] = "ann", ["order"] = "2" }, new() { ["total"] = "1" })]), Timeout()));
        Assert.Equal(DataErrorCodes.Conflict, gone.Code);
    }
}
