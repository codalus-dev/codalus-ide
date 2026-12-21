using System.Data.Common;
using Codalus.Data.Host.Cloud;
using Codalus.Data.Host.Engines;
using Codalus.Data.Protocol;

namespace Codalus.Data.Host;

/// <summary>
/// The Cloud and NoSQL workload's part of the data host (ADR 0140): its engines, Azure's and AWS's sign-ins and the
/// cloud's databases, which the host finds through <see cref="CloudPart"/>.
/// </summary>
internal sealed class CloudEngines : ICloudPart
{
    public DbEngine? Engine(string engine) => engine switch
    {
        DataEngines.Redshift => new RedshiftEngine(),
        DataEngines.Snowflake => new SnowflakeEngine(),
        DataEngines.Cassandra => new CassandraEngine(),
        DataEngines.MongoDb => new MongoEngine(),
        DataEngines.Redis => new RedisEngine(),
        DataEngines.CosmosDb => new CosmosEngine(),
        DataEngines.DynamoDb => new DynamoEngine(),
        _ => null,
    };

    public Task<string> AzureTokenAsync(DataSignIn signIn, string scope, CancellationToken cancellationToken) =>
        CloudSignIn.AzureTokenAsync(signIn, scope, cancellationToken);

    public async Task<string> RdsTokenAsync(DataSignIn signIn, string host, int port, string user, CancellationToken cancellationToken) =>
        await Amazon.RDS.Util.RDSAuthTokenGenerator.GenerateAuthTokenAsync(CloudSignIn.AwsCredentials(signIn), CloudSignIn.RequireAwsRegion(signIn), host, port, user).ConfigureAwait(false);

    public Task<CloudDiscoverResult> DiscoverAsync(DataSignIn signIn, CancellationToken cancellationToken) =>
        CloudDiscovery.DiscoverAsync(signIn, cancellationToken);

    public bool IsCloudError(Exception exception) =>
        exception is Amazon.Runtime.AmazonClientException or Amazon.Runtime.AmazonServiceException or Azure.Identity.AuthenticationFailedException
            or Azure.RequestFailedException or Microsoft.Azure.Cosmos.CosmosException;

    public Task<KeysResult> KeysAsync(DbConnection connection, KeysParams parameters, CancellationToken cancellationToken) =>
        RedisEngine.KeysAsync(Redis(connection), parameters, cancellationToken);

    public Task<KeyValueResult> KeyValueAsync(DbConnection connection, KeyValueParams parameters, CancellationToken cancellationToken) =>
        RedisEngine.ValueAsync(Redis(connection), parameters, cancellationToken);

    public Task<KeyCommitResult> KeyCommitAsync(DbConnection connection, KeyCommitParams parameters, CancellationToken cancellationToken) =>
        RedisEngine.CommitAsync(Redis(connection), parameters, cancellationToken);

    public KeyCommitResult KeyCommitPreview(KeyCommitParams parameters) =>
        new([.. RedisEngine.Commands(parameters.Edits).Select(RedisCommandLine.Join)], 0);

    /// <summary>A key-value engine's connection: the keys' methods are Redis's only.</summary>
    private static RedisConnection Redis(DbConnection connection) =>
        connection as RedisConnection ?? throw new NotSupportedException("Keys are a Redis connection's: this engine has tables.");
}
