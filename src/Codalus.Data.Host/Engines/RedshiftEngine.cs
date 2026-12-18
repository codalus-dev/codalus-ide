using System.Data.Common;
using Codalus.Data.Protocol;
using Npgsql;

namespace Codalus.Data.Host.Engines;

/// <summary>
/// Amazon Redshift through Npgsql (ADR 0130): PostgreSQL's protocol, with Npgsql's type loading off (its catalog query
/// uses what Redshift doesn't have), so a data source per connection string keeps the pool. Redshift is PostgreSQL 8.0's catalog with its own additions: no indexes (sort and distribution
/// keys instead), constraints that are informational, a text plan only, and no <c>EXPLAIN ANALYZE</c>.
/// </summary>
internal sealed class RedshiftEngine : PostgresEngine
{
    public override string Id => DataEngines.Redshift;

    /// <summary>Redshift has no Entra ID.</summary>
    public override string? AzureScope => null;

    /// <summary>Redshift's IAM sign-in is its own (<see cref="CreateSignedInAsync"/>), not RDS's tokens.</summary>
    public override bool RdsIam => false;

    /// <summary>
    /// AWS IAM: Redshift gives a temporary user and password for the IAM identity, through
    /// <c>GetClusterCredentialsWithIAM</c> on a provisioned cluster (<c>cluster.id.region.redshift.amazonaws.com</c>) or
    /// <c>GetCredentials</c> on a Serverless workgroup (<c>workgroup.account.region.redshift-serverless.amazonaws.com</c>),
    /// valid for an hour; the region is the host's.
    /// </summary>
    public override async Task<DbConnection> CreateSignedInAsync(string connectionString, string? database, DataSignIn signIn, CancellationToken cancellationToken)
    {
        if (!SignInMethods.IsAws(signIn.Method))
        {
            return await base.CreateSignedInAsync(connectionString, database, signIn, cancellationToken).ConfigureAwait(false);
        }

        var builder = Builder(connectionString, database);
        var (user, password) = await TemporaryCredentialsAsync(builder.Host ?? string.Empty, builder.Database, signIn, cancellationToken).ConfigureAwait(false);
        builder.Username = user;
        builder.Password = password;
        return Create(builder.ConnectionString, null);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Host, string? Database, string Method, string? Profile), (string User, string Password, DateTime Expires)> s_credentials = new();

    private static async Task<(string User, string Password)> TemporaryCredentialsAsync(string host, string? database, DataSignIn signIn, CancellationToken cancellationToken)
    {
        var key = (host, database, signIn.Method, signIn.Profile);
        if (s_credentials.TryGetValue(key, out var cached) && cached.Expires - DateTime.UtcNow > TimeSpan.FromMinutes(5))
        {
            return (cached.User, cached.Password);
        }

        var (name, region, serverless) = ParseHost(host)
            ?? throw new Cloud.CloudSignInException($"'{host}' isn't a Redshift cluster's or Serverless workgroup's endpoint: IAM sign-in needs the name AWS gave it.");
        var endpoint = signIn.Region is { Length: > 0 } own ? Amazon.RegionEndpoint.GetBySystemName(own) : Amazon.RegionEndpoint.GetBySystemName(region);
        var credentials = Cloud.CloudSignIn.AwsCredentials(signIn);
        (string User, string Password, DateTime Expires) fresh;
        if (serverless)
        {
            using var client = new Amazon.RedshiftServerless.AmazonRedshiftServerlessClient(credentials, endpoint);
            var answer = await client.GetCredentialsAsync(new Amazon.RedshiftServerless.Model.GetCredentialsRequest { WorkgroupName = name, DbName = database }, cancellationToken).ConfigureAwait(false);
            fresh = (answer.DbUser, answer.DbPassword, answer.Expiration ?? DateTime.UtcNow.AddMinutes(15));
        }
        else
        {
            using var client = new Amazon.Redshift.AmazonRedshiftClient(credentials, endpoint);
            var answer = await client.GetClusterCredentialsWithIAMAsync(new Amazon.Redshift.Model.GetClusterCredentialsWithIAMRequest { ClusterIdentifier = name, DbName = database }, cancellationToken).ConfigureAwait(false);
            fresh = (answer.DbUser, answer.DbPassword, answer.Expiration ?? DateTime.UtcNow.AddMinutes(15));
        }

        s_credentials[key] = fresh;
        return (fresh.User, fresh.Password);
    }

    /// <summary>The cluster or workgroup, its region and whether it's Serverless, from an endpoint AWS named; null for another host.</summary>
    internal static (string Name, string Region, bool Serverless)? ParseHost(string host)
    {
        var labels = host.ToLowerInvariant().Split('.');
        if (labels.Length >= 6 && labels[^2] == "amazonaws" && labels[^3] is "redshift" or "redshift-serverless")
        {
            return (labels[0], labels[^4], labels[^3] == "redshift-serverless");
        }

        return null;
    }

    /// <summary>
    /// A data source per connection string without its password, which <see cref="s_passwords"/> gives when a connection
    /// opens: an IAM sign-in's password changes every hour, and a source per password would never be let go.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, NpgsqlDataSource> s_sources = new(StringComparer.Ordinal);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> s_passwords = new(StringComparer.Ordinal);

    /// <summary>How many data sources are kept (tests).</summary>
    internal static int SourceCount => s_sources.Count;

    public override DbConnection Create(string connectionString, string? database)
    {
        var builder = Builder(connectionString, database);
        var password = builder.Password ?? string.Empty;
        builder.Password = null;
        var key = builder.ConnectionString;
        s_passwords[key] = password;
        return s_sources.GetOrAdd(key, text =>
        {
            var source = new NpgsqlDataSourceBuilder(text);
            source.ConfigureTypeLoading(types => types.EnableTypeLoading(false));
            source.UsePasswordProvider(_ => s_passwords[text], (_, _) => ValueTask.FromResult(s_passwords[text]));
            return source.Build();
        }).CreateConnection();
    }

    /// <summary>Disposes the sources of every database and user of the connection's server (the explorer opens one per database).</summary>
    public override async Task ReleaseAsync(string connectionString)
    {
        var server = Server(connectionString);
        foreach (var key in s_sources.Keys.Where(k => Server(k) == server).ToList())
        {
            if (s_sources.TryRemove(key, out var source))
            {
                s_passwords.TryRemove(key, out _);
                await source.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static (string?, int) Server(string connectionString)
    {
        var builder = Builder(connectionString, null);
        return (builder.Host?.ToLowerInvariant(), builder.Port);
    }

    /// <summary>Npgsql's key information reads <c>pg_index</c> in ways Redshift doesn't have.</summary>
    protected override bool ReaderKnowsKeys => false;

    private static string User(string column) => $"{column} NOT IN ('pg_catalog', 'information_schema', 'pg_internal', 'pg_automv') AND {column} NOT LIKE 'pg_toast%' AND {column} NOT LIKE 'pg_temp%'";

    protected override async Task<string[]> KeysAsync(DbConnection connection, DbTableRef table, CancellationToken cancellationToken)
    {
        var rows = await RowsAsync(connection, """
            SELECT kcu.column_name FROM information_schema.table_constraints tc
            JOIN information_schema.key_column_usage kcu ON kcu.constraint_schema = tc.constraint_schema AND kcu.constraint_name = tc.constraint_name AND kcu.table_name = tc.table_name
            WHERE tc.constraint_type = 'PRIMARY KEY' AND tc.table_name = @n AND tc.table_schema = @s ORDER BY kcu.ordinal_position
            """, cancellationToken, ("@n", table.Name), ("@s", table.Schema ?? "public")).ConfigureAwait(false);
        return [.. rows.Select(r => Text(r[0]))];
    }

    public override async Task<DatabasesResult> DatabasesAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var rows = await RowsAsync(connection, "SELECT datname FROM pg_database WHERE datname NOT IN ('template0', 'template1', 'padb_harvest') ORDER BY datname", cancellationToken).ConfigureAwait(false);
        return new DatabasesResult([.. rows.Select(r => Text(r[0]))], connection.Database);
    }

    public override async Task<SchemaResult> SchemaAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var objects = await RowsAsync(connection, $"""
            SELECT table_schema, table_name, CASE table_type WHEN 'VIEW' THEN 'view' ELSE 'table' END FROM information_schema.tables WHERE {User("table_schema")}
            UNION ALL
            SELECT routine_schema, routine_name, CASE routine_type WHEN 'PROCEDURE' THEN 'procedure' ELSE 'function' END FROM information_schema.routines WHERE {User("routine_schema")}
            """, cancellationToken).ConfigureAwait(false);
        var columns = (await RowsAsync(connection, $"""
            SELECT table_schema, table_name, column_name, data_type, CASE is_nullable WHEN 'YES' THEN 1 ELSE 0 END, column_default,
                   CASE WHEN column_default LIKE '%identity%' OR column_default LIKE 'nextval(%' THEN 1 ELSE 0 END,
                   character_maximum_length, numeric_precision, numeric_scale
            FROM information_schema.columns WHERE {User("table_schema")} ORDER BY table_schema, table_name, ordinal_position
            """, cancellationToken).ConfigureAwait(false))
            .Select(c => new[] { c[0], c[1], c[2], TypeName(c[3], c[7], c[8], c[9]), c[4], c[5], c[6] }).ToList();

        // The referenced columns by their position in the referenced key (Redshift's catalog has no position_in_unique_constraint).
        var constraints = await RowsAsync(connection, $"""
            SELECT tc.table_schema, tc.table_name, tc.constraint_name, tc.constraint_type, kcu.column_name, kcu.ordinal_position,
                   ruk.table_schema, ruk.table_name, ruk.column_name
            FROM information_schema.table_constraints tc
            JOIN information_schema.key_column_usage kcu ON kcu.constraint_schema = tc.constraint_schema AND kcu.constraint_name = tc.constraint_name AND kcu.table_name = tc.table_name
            LEFT JOIN information_schema.referential_constraints rc ON rc.constraint_schema = tc.constraint_schema AND rc.constraint_name = tc.constraint_name
            LEFT JOIN information_schema.key_column_usage ruk ON ruk.constraint_schema = rc.unique_constraint_schema AND ruk.constraint_name = rc.unique_constraint_name AND ruk.ordinal_position = kcu.ordinal_position
            WHERE tc.constraint_type IN ('PRIMARY KEY', 'FOREIGN KEY', 'UNIQUE') AND {User("tc.table_schema")}
            """, cancellationToken).ConfigureAwait(false);
        var schema = Text(await ScalarAsync(connection, "SELECT current_schema()", cancellationToken).ConfigureAwait(false));
        return new SchemaResult(connection.Database, schema, Assemble(objects, columns, constraints, []));
    }

    public override async Task<(PlanInfo Plan, List<ResultSetInfo>? Results)> PlanAsync(DbConnection connection, string text, bool actual, Func<DbCommand, Task<List<ResultSetInfo>>> read, CancellationToken cancellationToken)
    {
        if (actual)
        {
            throw new NotSupportedException("Redshift has no actual execution plan; use the estimated plan, and SVL_QUERY_SUMMARY for a query that ran.");
        }

        var plan = string.Join('\n', (await RowsAsync(connection, "EXPLAIN " + text.Trim().TrimEnd(';'), cancellationToken).ConfigureAwait(false)).Select(r => Text(r[0])));
        return (new PlanInfo("text", plan, Plans.PostgresText(plan), false), null);
    }
}
