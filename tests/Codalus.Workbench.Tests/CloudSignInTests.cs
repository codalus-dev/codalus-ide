using Amazon.Runtime;
using Azure.Core;
using Azure.Identity;
using Codalus.Data.Host.Cloud;
using Codalus.Data.Host.Engines;
using Codalus.Data.Protocol;
using Codalus.Workbench.Data;

namespace Codalus.Workbench.Tests;

/// <summary>
/// M70c's sign-in to cloud databases in the data host, with stand-in credentials: a token fetched before each connect as
/// the server's password (Entra ID's, RDS's), SQL Server's access token, the errors that name the method, and the
/// workbench's side (a signed-in connection asks for no password; Cosmos DB's key and AWS's secret are passwords).
/// </summary>
[Collection(nameof(CloudSignInTests))]
public sealed class CloudSignInTests : IDisposable
{
    private readonly List<string> _scopes = [];

    public CloudSignInTests() => CloudSignIn.Reset();

    public void Dispose()
    {
        CloudSignIn.AzureCredentialOverride = null;
        CloudSignIn.AwsCredentialOverride = null;
        CloudSignIn.Reset();
    }

    private sealed class StandInCredential(Func<TokenRequestContext, AccessToken> token) : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => token(requestContext);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => new(token(requestContext));
    }

    private void Azure(string token, TimeSpan lasts) =>
        CloudSignIn.AzureCredentialOverride = _ => new StandInCredential(context =>
        {
            _scopes.Add(context.Scopes[0]);
            return new AccessToken(token + _scopes.Count, DateTimeOffset.UtcNow + lasts);
        });

    [Fact]
    public async Task An_Entra_ID_token_is_the_password_of_Azure_PostgreSQL_and_MySQL()
    {
        Azure("aad-", TimeSpan.FromHours(1));
        var signIn = new DataSignIn(SignInMethods.AzureCli);
        await using var postgres = await DbEngine.For(DataEngines.PostgreSql).CreateSignedInAsync("Host=contoso.postgres.database.azure.com;Username=ann@contoso.com;Database=shop", null, signIn, TestContext.Current.CancellationToken);
        Assert.Contains("Password=aad-1", postgres.ConnectionString, StringComparison.Ordinal);
        Assert.Equal("https://ossrdbms-aad.database.windows.net/.default", _scopes[0]);

        // From memory while it has more than five minutes left: MySQL's servers take the same scope.
        await using var mysql = await DbEngine.For(DataEngines.MySql).CreateSignedInAsync("Server=contoso.mysql.database.azure.com;User ID=ann@contoso.com", null, signIn, TestContext.Current.CancellationToken);
        Assert.Contains("aad-1", mysql.ConnectionString, StringComparison.Ordinal);
        Assert.Single(_scopes);
    }

    [Fact]
    public async Task A_token_about_to_expire_is_fetched_again()
    {
        Azure("aad-", TimeSpan.FromMinutes(3));
        var signIn = new DataSignIn(SignInMethods.AzureBrowser, Tenant: "contoso.onmicrosoft.com");
        Assert.Equal("aad-1", await CloudSignIn.AzureTokenAsync(signIn, "scope/.default", TestContext.Current.CancellationToken));
        Assert.Equal("aad-2", await CloudSignIn.AzureTokenAsync(signIn, "scope/.default", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SQL_Server_gets_its_token_as_the_connection_s_access_token()
    {
        Azure("aad-", TimeSpan.FromHours(1));
        await using var connection = await DbEngine.For(DataEngines.SqlServer).CreateSignedInAsync(
            "Server=contoso.database.windows.net;Database=shop;User ID=ann;Password=old;Authentication=SqlPassword", null, new DataSignIn(SignInMethods.AzureEnvironment), TestContext.Current.CancellationToken);
        var sql = Assert.IsType<Microsoft.Data.SqlClient.SqlConnection>(connection);
        Assert.Equal("aad-1", sql.AccessToken);
        Assert.DoesNotContain("Password", sql.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("User ID", sql.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("https://database.windows.net/.default", _scopes[0]);
    }

    [Fact]
    public async Task An_RDS_token_for_the_host_port_and_user_is_the_password_and_MySQL_then_needs_TLS()
    {
        CloudSignIn.AwsCredentialOverride = _ => new BasicAWSCredentials("AKIDEXAMPLE", "stand-in-secret");
        var signIn = new DataSignIn(SignInMethods.AwsProfile, Profile: "dev", Region: "eu-west-1");
        await using var mysql = await DbEngine.For(DataEngines.MySql).CreateSignedInAsync(
            "Server=shop.abc123.eu-west-1.rds.amazonaws.com;Port=3306;User ID=app;SslMode=Preferred", null, signIn, TestContext.Current.CancellationToken);
        var builder = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = mysql.ConnectionString };
        var token = Assert.IsType<string>(builder["Password"]);
        Assert.StartsWith("shop.abc123.eu-west-1.rds.amazonaws.com:3306/?", token, StringComparison.Ordinal);
        Assert.Contains("Action=connect", token, StringComparison.Ordinal);
        Assert.Contains("DBUser=app", token, StringComparison.Ordinal);
        Assert.Contains("AKIDEXAMPLE", token, StringComparison.Ordinal);
        Assert.Contains("eu-west-1", token, StringComparison.Ordinal);
        Assert.Equal(MySqlConnector.MySqlSslMode.Required, new MySqlConnector.MySqlConnectionStringBuilder(mysql.ConnectionString).SslMode);
    }

    [Fact]
    public async Task Errors_name_the_sign_in_method()
    {
        CloudSignIn.AzureCredentialOverride = _ => new StandInCredential(_ => throw new AuthenticationFailedException("Please run 'az login' to set up account.\nMore lines."));
        var failed = await Assert.ThrowsAsync<CloudSignInException>(() => CloudSignIn.AzureTokenAsync(new DataSignIn(SignInMethods.AzureCli), "s", TestContext.Current.CancellationToken));
        Assert.Equal("The Azure CLI's account didn't give a token: Please run 'az login' to set up account.", failed.Message);

        // An engine with no such sign-in, and a method of the other cloud.
        var sqlite = await Assert.ThrowsAsync<CloudSignInException>(() => DbEngine.For(DataEngines.Sqlite).CreateSignedInAsync("Data Source=a.db", null, new DataSignIn(SignInMethods.AwsEnvironment), TestContext.Current.CancellationToken));
        Assert.Contains("The environment's AWS credentials can't sign in", sqlite.Message, StringComparison.Ordinal);
        Assert.Throws<CloudSignInException>(() => CloudSignIn.AzureCredential(new DataSignIn(SignInMethods.AwsProfile)));

        // A profile without a region, where nothing else names one.
        CloudSignIn.AwsCredentialOverride = _ => new BasicAWSCredentials("AKIDEXAMPLE", "stand-in-secret");
        if (Environment.GetEnvironmentVariable("AWS_REGION") is null && Environment.GetEnvironmentVariable("AWS_DEFAULT_REGION") is null)
        {
            var region = Assert.Throws<CloudSignInException>(() => CloudSignIn.RequireAwsRegion(new DataSignIn(SignInMethods.AwsProfile, Profile: "codalus-tests-none")));
            Assert.StartsWith("The AWS profile 'codalus-tests-none' has no region", region.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("analytics.c1a2b3.eu-west-1.redshift.amazonaws.com", "analytics", "eu-west-1", false)]
    [InlineData("default-wg.123456789012.us-east-1.redshift-serverless.amazonaws.com", "default-wg", "us-east-1", true)]
    [InlineData("localhost", null, null, false)]
    [InlineData("contoso.example.com", null, null, false)]
    public void A_Redshift_host_names_its_cluster_or_workgroup_and_region(string host, string? name, string? region, bool serverless)
    {
        var parsed = RedshiftEngine.ParseHost(host);
        Assert.Equal(name, parsed?.Name);
        Assert.Equal(region, parsed?.Region);
        Assert.Equal(serverless, parsed?.Serverless ?? false);
    }

    [Fact]
    public async Task A_Redshift_connection_keeps_one_data_source_as_its_temporary_password_changes()
    {
        var engine = new RedshiftEngine();
        const string server = "Host=contoso.abc123.eu-west-1.redshift.amazonaws.com;Port=5439;Database=dev;Username=IAM:ann";
        await engine.ReleaseAsync(server);
        var before = RedshiftEngine.SourceCount;
        await using (engine.Create(server + ";Password=first", null))
        await using (engine.Create(server + ";Password=second", null))
        {
            Assert.Equal(before + 1, RedshiftEngine.SourceCount);
        }

        await engine.ReleaseAsync("Host=CONTOSO.abc123.eu-west-1.redshift.amazonaws.com;Port=5439;Username=other");
        Assert.Equal(before, RedshiftEngine.SourceCount);
    }

    [Fact]
    public void A_signed_in_connection_asks_for_no_password_and_cloud_keys_are_passwords()
    {
        var signedIn = new DataConnection("a", "a", DataEngines.PostgreSql, "Host=h;Username=ann", SignIn: new DataSignIn(SignInMethods.AzureCli));
        Assert.False(DataService.NeedsPassword(signedIn));
        Assert.True(DataService.NeedsPassword(signedIn with { SignIn = null }));

        // Cosmos DB's account key comes out of the connection string, to the credential store, and goes back in as the key.
        var (cosmos, key) = DataService.SplitPassword("AccountEndpoint=https://contoso.documents.azure.com:443/;AccountKey=c2VjcmV0;Database=shop");
        Assert.Equal("c2VjcmV0", key);
        Assert.DoesNotContain("c2VjcmV0", cosmos, StringComparison.Ordinal);
        Assert.True(DataService.NeedsPassword(new DataConnection("c", "c", DataEngines.CosmosDb, cosmos)));
        Assert.Contains("accountkey=c2VjcmV0", DataService.WithPassword(cosmos, "c2VjcmV0"), StringComparison.OrdinalIgnoreCase);

        // DynamoDB's access key: its secret is the password.
        Assert.True(DataService.NeedsPassword(new DataConnection("d", "d", DataEngines.DynamoDb, "Region=eu-west-1;AccessKeyId=AKIDEXAMPLE")));
        Assert.False(DataService.NeedsPassword(new DataConnection("d", "d", DataEngines.DynamoDb, "Region=eu-west-1", SignIn: new DataSignIn(SignInMethods.AwsProfile))));
        Assert.Contains(" · AWS profile dev (eu-west-1)", new DataConnection("d", "d", DataEngines.DynamoDb, "Region=eu-west-1", SignIn: new DataSignIn(SignInMethods.AwsProfile, "dev", Region: "eu-west-1")).Description, StringComparison.Ordinal);
    }
}
