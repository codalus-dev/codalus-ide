using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Amazon;
using Amazon.DynamoDBv2;
using Amazon.EC2;
using Amazon.RDS;
using Amazon.Redshift;
using Amazon.RedshiftServerless;
using Amazon.Runtime;
using Codalus.Data.Protocol;

namespace Codalus.Data.Host.Cloud;

/// <summary>
/// The databases a cloud sign-in reaches (M70c), for the explorer's Azure and AWS nodes: Azure's subscriptions and their
/// SQL databases, PostgreSQL and MySQL flexible servers and Cosmos DB accounts, from Azure Resource Manager's resource
/// list; AWS's enabled regions (EC2's DescribeRegions), each asked in parallel for its RDS and Aurora databases, Redshift
/// clusters, Redshift Serverless workgroups and whether it has DynamoDB tables. What can't be listed (a subscription or
/// a service the sign-in may not read) comes back as an error line, and the rest still shows.
/// </summary>
internal static class CloudDiscovery
{
    /// <summary>Azure Resource Manager (a stand-in for tests).</summary>
    internal static Uri ArmBase { get; set; } = new("https://management.azure.com/");

    /// <summary>One endpoint for every AWS service (a stand-in for tests); null: each service's own in each region.</summary>
    internal static string? AwsServiceUrl { get; set; }

    private const string ArmScope = "https://management.azure.com/.default";

    /// <summary>Regions asked at once: about thirty are enabled at most, each with five calls.</summary>
    private const int Parallel = 8;

    private static readonly HttpClient s_http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static Task<CloudDiscoverResult> DiscoverAsync(DataSignIn signIn, CancellationToken cancellationToken) =>
        SignInMethods.IsAzure(signIn.Method) ? AzureAsync(signIn, cancellationToken)
        : SignInMethods.IsAws(signIn.Method) ? AwsAsync(signIn, cancellationToken)
        : throw new CloudSignInException($"'{signIn.Method}' isn't a sign-in to Azure or AWS.");

    // ------------------------------------------------------------------ Azure

    private const string ResourceFilter =
        "resourceType eq 'Microsoft.Sql/servers/databases' or resourceType eq 'Microsoft.DBforPostgreSQL/flexibleServers'"
        + " or resourceType eq 'Microsoft.DBforMySQL/flexibleServers' or resourceType eq 'Microsoft.DocumentDB/databaseAccounts'";

    private static async Task<CloudDiscoverResult> AzureAsync(DataSignIn signIn, CancellationToken cancellationToken)
    {
        var token = await CloudSignIn.AzureTokenAsync(signIn, ArmScope, cancellationToken).ConfigureAwait(false);
        var user = UserOf(token);
        var subscriptions = new List<(string Id, string Name)>();
        await foreach (var item in ArmListAsync(new Uri(ArmBase, "subscriptions?api-version=2022-12-01"), token, cancellationToken).ConfigureAwait(false))
        {
            if (item.TryGetProperty("subscriptionId", out var id) && id.GetString() is { } value)
            {
                subscriptions.Add((value, item.TryGetProperty("displayName", out var name) ? name.GetString() ?? value : value));
            }
        }

        var errors = new ConcurrentBag<string>();
        var groups = await Task.WhenAll(subscriptions.Select(async subscription =>
        {
            var databases = new List<CloudDatabase>();
            try
            {
                var uri = new Uri(ArmBase, $"subscriptions/{Uri.EscapeDataString(subscription.Id)}/resources?api-version=2021-04-01&$filter={Uri.EscapeDataString(ResourceFilter)}");
                await foreach (var resource in ArmListAsync(uri, token, cancellationToken).ConfigureAwait(false))
                {
                    if (AzureDatabase(resource, user, signIn) is { } database)
                    {
                        databases.Add(database);
                    }
                }
            }
            catch (HttpRequestException ex)
            {
                errors.Add($"{subscription.Name}: {ex.Message}");
            }

            return new CloudGroup(subscription.Id, subscription.Name, [.. databases.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)]);
        })).ConfigureAwait(false);

        return new CloudDiscoverResult([.. groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)], [.. errors.Order(StringComparer.Ordinal)]);
    }

    /// <summary>A resource as a database to open, with the public cloud's host names; null for one that isn't (master, a Cosmos DB account of another API).</summary>
    private static CloudDatabase? AzureDatabase(JsonElement resource, string? user, DataSignIn signIn)
    {
        var type = resource.TryGetProperty("type", out var t) ? t.GetString() : null;
        var name = resource.TryGetProperty("name", out var n) ? n.GetString() : null;
        if (type is null || name is null)
        {
            return null;
        }

        var login = user is { Length: > 0 } ? user : "user@contoso.com";
        switch (type.ToLowerInvariant())
        {
            case "microsoft.sql/servers/databases" when name.Split('/') is [var server, var database] && database != "master":
                return new CloudDatabase($"{database} ({server})", DataEngines.SqlServer,
                    $"Server=tcp:{server}.database.windows.net,1433;Database={database};Encrypt=True", "Azure SQL Database", signIn);
            case "microsoft.dbforpostgresql/flexibleservers":
                return new CloudDatabase(name, DataEngines.PostgreSql,
                    $"Host={name}.postgres.database.azure.com;Database=postgres;Username={login};SSL Mode=Require", "Azure Database for PostgreSQL", signIn);
            case "microsoft.dbformysql/flexibleservers":
                return new CloudDatabase(name, DataEngines.MySql,
                    $"Server={name}.mysql.database.azure.com;User ID={login};SslMode=Required", "Azure Database for MySQL", signIn);
            case "microsoft.documentdb/databaseaccounts" when !resource.TryGetProperty("kind", out var kind) || kind.GetString() is null or "GlobalDocumentDB":
                return new CloudDatabase(name, DataEngines.CosmosDb, $"AccountEndpoint=https://{name}.documents.azure.com:443/", "Azure Cosmos DB", signIn);
            default:
                return null;
        }
    }

    /// <summary>An ARM list's items, page by page (<c>nextLink</c>).</summary>
    private static async IAsyncEnumerable<JsonElement> ArmListAsync(Uri uri, string token, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Uri? next = uri;
        while (next is not null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, next);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await s_http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(ArmError(text) ?? $"Azure Resource Manager answered {(int)response.StatusCode} {response.ReasonPhrase}.", null, response.StatusCode);
            }

            using var page = JsonDocument.Parse(text);
            if (page.RootElement.TryGetProperty("value", out var items))
            {
                foreach (var item in items.EnumerateArray())
                {
                    yield return item.Clone();
                }
            }

            next = page.RootElement.TryGetProperty("nextLink", out var link) && link.GetString() is { Length: > 0 } more ? new Uri(more) : null;
        }
    }

    private static string? ArmError(string text)
    {
        try
        {
            using var error = JsonDocument.Parse(text);
            return error.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m) ? m.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The signed-in user's name from an Entra ID token (<c>upn</c>, <c>preferred_username</c> or <c>unique_name</c>): the database user Entra ID signs in as.</summary>
    internal static string? UserOf(string token)
    {
        var parts = token.Split('.');
        if (parts.Length < 2)
        {
            return null;
        }

        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
            using var claims = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            foreach (var claim in new[] { "upn", "preferred_username", "unique_name" })
            {
                if (claims.RootElement.TryGetProperty(claim, out var value) && value.GetString() is { Length: > 0 } name)
                {
                    return name;
                }
            }
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
        }

        return null;
    }

    // ------------------------------------------------------------------ AWS

    private static T Config<T>(RegionEndpoint region)
        where T : ClientConfig, new()
    {
        var config = new T();
        if (AwsServiceUrl is { } url)
        {
            config.ServiceURL = url;
            config.AuthenticationRegion = region.SystemName;
        }
        else
        {
            config.RegionEndpoint = region;
        }

        return config;
    }

    private static async Task<CloudDiscoverResult> AwsAsync(DataSignIn signIn, CancellationToken cancellationToken)
    {
        var credentials = CloudSignIn.AwsCredentials(signIn);
        var home = CloudSignIn.AwsRegion(signIn) ?? RegionEndpoint.USEast1;
        List<string> regions;
        using (var ec2 = new AmazonEC2Client(credentials, Config<AmazonEC2Config>(home)))
        {
            // The regions the account has enabled (opt-in regions it hasn't aren't listed).
            var response = await ec2.DescribeRegionsAsync(new Amazon.EC2.Model.DescribeRegionsRequest(), cancellationToken).ConfigureAwait(false);
            regions = [.. (response.Regions ?? []).Select(r => r.RegionName).Order(StringComparer.Ordinal)];
        }

        var errors = new ConcurrentDictionary<(string Service, string Message), ConcurrentBag<string>>();
        using var gate = new SemaphoreSlim(Parallel);
        var groups = await Task.WhenAll(regions.Select(async name =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var region = RegionEndpoint.GetBySystemName(name);
                var regional = signIn with { Region = name };
                var found = await Task.WhenAll(
                    Listed("RDS", () => RdsAsync(credentials, region, regional, cancellationToken)),
                    Listed("Redshift", () => RedshiftAsync(credentials, region, regional, cancellationToken)),
                    Listed("Redshift Serverless", () => ServerlessAsync(credentials, region, regional, cancellationToken)),
                    Listed("DynamoDB", () => DynamoAsync(credentials, region, regional, cancellationToken))).ConfigureAwait(false);
                return new CloudGroup(name, name, [.. found.SelectMany(f => f).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)]);

                async Task<List<CloudDatabase>> Listed(string service, Func<Task<List<CloudDatabase>>> list)
                {
                    try
                    {
                        return await list().ConfigureAwait(false);
                    }
                    catch (AmazonServiceException ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        errors.GetOrAdd((service, ex.Message), _ => []).Add(name);
                        return [];
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        // One line per service and message, with its regions: an account that may not list RDS says so once, not thirty times.
        var lines = errors.Select(e => $"{e.Key.Service} in {string.Join(", ", e.Value.Order(StringComparer.Ordinal))}: {e.Key.Message}").Order(StringComparer.Ordinal);
        return new CloudDiscoverResult([.. groups.Where(g => g.Databases.Length > 0)], [.. lines]);
    }

    private static async Task<List<CloudDatabase>> RdsAsync(AWSCredentials credentials, RegionEndpoint region, DataSignIn signIn, CancellationToken cancellationToken)
    {
        using var rds = new AmazonRDSClient(credentials, Config<AmazonRDSConfig>(region));
        var databases = new List<CloudDatabase>();
        string? marker = null;
        do
        {
            var clusters = await rds.DescribeDBClustersAsync(new Amazon.RDS.Model.DescribeDBClustersRequest { Marker = marker }, cancellationToken).ConfigureAwait(false);
            foreach (var cluster in clusters.DBClusters ?? [])
            {
                if (Rds(cluster.DBClusterIdentifier, cluster.Engine, cluster.Endpoint, cluster.Port, cluster.MasterUsername, cluster.DatabaseName, cluster.IAMDatabaseAuthenticationEnabled == true, signIn, aurora: true) is { } database)
                {
                    databases.Add(database);
                }
            }

            marker = clusters.Marker;
        }
        while (marker is { Length: > 0 });

        do
        {
            var instances = await rds.DescribeDBInstancesAsync(new Amazon.RDS.Model.DescribeDBInstancesRequest { Marker = marker }, cancellationToken).ConfigureAwait(false);
            foreach (var instance in (instances.DBInstances ?? []).Where(i => string.IsNullOrEmpty(i.DBClusterIdentifier)))
            {
                if (Rds(instance.DBInstanceIdentifier, instance.Engine, instance.Endpoint?.Address, instance.Endpoint?.Port, instance.MasterUsername, instance.DBName, instance.IAMDatabaseAuthenticationEnabled == true, signIn, aurora: false) is { } database)
                {
                    databases.Add(database);
                }
            }

            marker = instances.Marker;
        }
        while (marker is { Length: > 0 });

        return databases;
    }

    /// <summary>An RDS or Aurora database by its engine; a sign-in only where IAM authentication is on (else its password is asked).</summary>
    private static CloudDatabase? Rds(string name, string? engine, string? host, int? port, string? user, string? database, bool iam, DataSignIn signIn, bool aurora)
    {
        if (host is null || engine is null)
        {
            return null; // still being created
        }

        var login = user ?? "admin";
        var kind = (aurora ? "Aurora " : "RDS ") + engine switch
        {
            _ when engine.Contains("postgres", StringComparison.Ordinal) => "PostgreSQL",
            _ when engine.Contains("mysql", StringComparison.Ordinal) => "MySQL",
            "mariadb" => "MariaDB",
            _ when engine.StartsWith("sqlserver", StringComparison.Ordinal) => "SQL Server",
            _ => engine,
        };
        var token = iam ? signIn : null;
        return engine switch
        {
            _ when engine.Contains("postgres", StringComparison.Ordinal) => new CloudDatabase(name, DataEngines.PostgreSql,
                $"Host={host};Port={port ?? 5432};Database={database ?? "postgres"};Username={login};SSL Mode=Require", kind, token),
            _ when engine.Contains("mysql", StringComparison.Ordinal) || engine == "mariadb" => new CloudDatabase(name, DataEngines.MySql,
                $"Server={host};Port={port ?? 3306};User ID={login};SslMode=Required" + (database is { Length: > 0 } ? $";Database={database}" : string.Empty), kind, token),
            _ when engine.StartsWith("sqlserver", StringComparison.Ordinal) => new CloudDatabase(name, DataEngines.SqlServer,
                $"Server={host},{port ?? 1433};User ID={login};Encrypt=True", kind, null),
            _ => null, // Oracle and Db2 aren't engines of Codalus's
        };
    }

    private static async Task<List<CloudDatabase>> RedshiftAsync(AWSCredentials credentials, RegionEndpoint region, DataSignIn signIn, CancellationToken cancellationToken)
    {
        using var redshift = new AmazonRedshiftClient(credentials, Config<AmazonRedshiftConfig>(region));
        var databases = new List<CloudDatabase>();
        string? marker = null;
        do
        {
            var response = await redshift.DescribeClustersAsync(new Amazon.Redshift.Model.DescribeClustersRequest { Marker = marker }, cancellationToken).ConfigureAwait(false);
            foreach (var cluster in response.Clusters ?? [])
            {
                if (cluster.Endpoint?.Address is { } host)
                {
                    databases.Add(new CloudDatabase(cluster.ClusterIdentifier, DataEngines.Redshift,
                        $"Host={host};Port={cluster.Endpoint.Port ?? 5439};Database={cluster.DBName ?? "dev"};Username={cluster.MasterUsername ?? "awsuser"};SSL Mode=Require", "Redshift", signIn));
                }
            }

            marker = response.Marker;
        }
        while (marker is { Length: > 0 });

        return databases;
    }

    private static async Task<List<CloudDatabase>> ServerlessAsync(AWSCredentials credentials, RegionEndpoint region, DataSignIn signIn, CancellationToken cancellationToken)
    {
        using var serverless = new AmazonRedshiftServerlessClient(credentials, Config<AmazonRedshiftServerlessConfig>(region));
        var databases = new List<CloudDatabase>();
        string? next = null;
        do
        {
            var response = await serverless.ListWorkgroupsAsync(new Amazon.RedshiftServerless.Model.ListWorkgroupsRequest { NextToken = next }, cancellationToken).ConfigureAwait(false);
            foreach (var workgroup in response.Workgroups ?? [])
            {
                if (workgroup.Endpoint?.Address is { } host)
                {
                    databases.Add(new CloudDatabase(workgroup.WorkgroupName, DataEngines.Redshift,
                        $"Host={host};Port={workgroup.Endpoint.Port ?? 5439};Database=dev;SSL Mode=Require", "Redshift Serverless", signIn));
                }
            }

            next = response.NextToken;
        }
        while (next is { Length: > 0 });

        return databases;
    }

    /// <summary>The region's DynamoDB, when it has tables: the explorer lists them under it.</summary>
    private static async Task<List<CloudDatabase>> DynamoAsync(AWSCredentials credentials, RegionEndpoint region, DataSignIn signIn, CancellationToken cancellationToken)
    {
        using var dynamo = new AmazonDynamoDBClient(credentials, Config<AmazonDynamoDBConfig>(region));
        var tables = await dynamo.ListTablesAsync(new Amazon.DynamoDBv2.Model.ListTablesRequest { Limit = 1 }, cancellationToken).ConfigureAwait(false);
        return tables.TableNames is { Count: > 0 }
            ? [new CloudDatabase("DynamoDB (" + region.SystemName + ")", DataEngines.DynamoDb, "Region=" + region.SystemName, "DynamoDB", signIn)]
            : [];
    }
}
