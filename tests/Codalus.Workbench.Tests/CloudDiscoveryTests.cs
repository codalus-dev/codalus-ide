using System.Text;
using System.Text.RegularExpressions;
using Amazon.Runtime;
using Azure.Core;
using Codalus.Data.Host.Cloud;
using Codalus.Data.Protocol;
using Codalus.Tests;

namespace Codalus.Workbench.Tests;

/// <summary>
/// The explorer's Azure and AWS nodes (M70c): what a sign-in reaches, from stand-ins for Azure Resource Manager and for
/// AWS's services (EC2, RDS, Redshift, Redshift Serverless, DynamoDB), each answering as the real one does.
/// </summary>
[Collection(nameof(CloudSignInTests))]
public sealed partial class CloudDiscoveryTests : IDisposable
{
    public CloudDiscoveryTests() => CloudSignIn.Reset();

    public void Dispose()
    {
        CloudSignIn.AzureCredentialOverride = null;
        CloudSignIn.AwsCredentialOverride = null;
        CloudDiscovery.ArmBase = new Uri("https://management.azure.com/");
        CloudDiscovery.AwsServiceUrl = null;
        CloudSignIn.Reset();
    }

    private sealed class StandInCredential(string token) : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => new(token, DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => new(GetToken(requestContext, cancellationToken));
    }

    private static string Base64Url(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [Fact]
    public async Task Azure_lists_each_subscription_s_databases_and_says_which_it_could_not_read()
    {
        var token = Base64Url("""{"alg":"none"}""") + "." + Base64Url("""{"upn":"ann@contoso.com","tid":"t"}""") + ".sig";
        MockHttpServer? arm = null;
        await using var server = arm = new MockHttpServer(request =>
        {
            Assert.Equal(token, request.BearerToken);
            return request.Path switch
            {
                "/subscriptions" => MockHttpResponse.Json("""{ "value": [ { "subscriptionId": "s1", "displayName": "Contoso Production" }, { "subscriptionId": "s2", "displayName": "Contoso Test" } ] }"""),
                "/subscriptions/s1/resources" when request.QueryValue("page") is null => MockHttpResponse.Json($$"""
                    { "value": [
                        { "name": "sales/orders", "type": "Microsoft.Sql/servers/databases" },
                        { "name": "sales/master", "type": "Microsoft.Sql/servers/databases" },
                        { "name": "pg-shop", "type": "Microsoft.DBforPostgreSQL/flexibleServers" } ],
                      "nextLink": "{{arm!.BaseUrl.TrimEnd('/')}}/subscriptions/s1/resources?page=2" }
                    """),
                "/subscriptions/s1/resources" => MockHttpResponse.Json("""
                    { "value": [
                        { "name": "my-shop", "type": "Microsoft.DBforMySQL/flexibleServers" },
                        { "name": "contoso-docs", "type": "Microsoft.DocumentDB/databaseAccounts", "kind": "GlobalDocumentDB" },
                        { "name": "contoso-mongo", "type": "Microsoft.DocumentDB/databaseAccounts", "kind": "MongoDB" } ] }
                    """),
                _ => MockHttpResponse.Json("""{ "error": { "code": "AuthorizationFailed", "message": "The client does not have authorization to perform action 'Microsoft.Resources/subscriptions/resources/read'." } }""", 403),
            };
        });
        CloudDiscovery.ArmBase = new Uri(server.BaseUrl.TrimEnd('/') + "/");
        CloudSignIn.AzureCredentialOverride = _ => new StandInCredential(token);

        var signIn = new DataSignIn(SignInMethods.AzureCli);
        var result = await CloudDiscovery.DiscoverAsync(signIn, TestContext.Current.CancellationToken);

        Assert.Equal(["Contoso Production", "Contoso Test"], result.Groups.Select(g => g.Name));
        var production = result.Groups[0].Databases;
        Assert.Equal(["contoso-docs", "my-shop", "orders (sales)", "pg-shop"], production.Select(d => d.Name));
        Assert.All(production, d => Assert.Equal(signIn, d.SignIn));
        Assert.Equal((DataEngines.SqlServer, "Server=tcp:sales.database.windows.net,1433;Database=orders;Encrypt=True"), (production[2].Engine, production[2].ConnectionString));
        Assert.Equal("Host=pg-shop.postgres.database.azure.com;Database=postgres;Username=ann@contoso.com;SSL Mode=Require", production[3].ConnectionString);
        Assert.Equal("Server=my-shop.mysql.database.azure.com;User ID=ann@contoso.com;SslMode=Required", production[1].ConnectionString);
        Assert.Equal((DataEngines.CosmosDb, "AccountEndpoint=https://contoso-docs.documents.azure.com:443/"), (production[0].Engine, production[0].ConnectionString));
        Assert.Empty(result.Groups[1].Databases);
        Assert.Equal("Contoso Test: The client does not have authorization to perform action 'Microsoft.Resources/subscriptions/resources/read'.", Assert.Single(result.Errors));
    }

    [GeneratedRegex(@"Credential=[^/]+/\d+/(?<region>[^/]+)/(?<service>[^/]+)/")]
    private static partial Regex Scope();

    [Fact]
    public async Task AWS_asks_every_enabled_region_for_its_databases()
    {
        await using var server = new MockHttpServer(request =>
        {
            var scope = Scope().Match(request.Header("Authorization") ?? string.Empty);
            var (region, service) = (scope.Groups["region"].Value, scope.Groups["service"].Value);
            var action = request.Form.GetValueOrDefault("Action") ?? request.Header("X-Amz-Target");
            return (service, action, region) switch
            {
                ("ec2", "DescribeRegions", _) => Xml("""
                    <DescribeRegionsResponse xmlns="http://ec2.amazonaws.com/doc/2016-11-15/"><requestId>r</requestId><regionInfo>
                      <item><regionName>us-east-1</regionName><regionEndpoint>ec2.us-east-1.amazonaws.com</regionEndpoint></item>
                      <item><regionName>eu-west-1</regionName><regionEndpoint>ec2.eu-west-1.amazonaws.com</regionEndpoint></item>
                    </regionInfo></DescribeRegionsResponse>
                    """),
                ("rds", "DescribeDBClusters", "eu-west-1") => Xml("""
                    <DescribeDBClustersResponse xmlns="http://rds.amazonaws.com/doc/2014-10-31/"><DescribeDBClustersResult><DBClusters>
                      <DBCluster><DBClusterIdentifier>orders</DBClusterIdentifier><Engine>aurora-postgresql</Engine><Endpoint>orders.cluster-abc.eu-west-1.rds.amazonaws.com</Endpoint><Port>5432</Port><MasterUsername>postgres</MasterUsername><DatabaseName>orders</DatabaseName><IAMDatabaseAuthenticationEnabled>true</IAMDatabaseAuthenticationEnabled></DBCluster>
                    </DBClusters></DescribeDBClustersResult><ResponseMetadata><RequestId>r</RequestId></ResponseMetadata></DescribeDBClustersResponse>
                    """),
                ("rds", "DescribeDBInstances", "eu-west-1") => Xml("""
                    <DescribeDBInstancesResponse xmlns="http://rds.amazonaws.com/doc/2014-10-31/"><DescribeDBInstancesResult><DBInstances>
                      <DBInstance><DBInstanceIdentifier>orders-1</DBInstanceIdentifier><DBClusterIdentifier>orders</DBClusterIdentifier><Engine>aurora-postgresql</Engine><Endpoint><Address>orders-1.abc.eu-west-1.rds.amazonaws.com</Address><Port>5432</Port></Endpoint></DBInstance>
                      <DBInstance><DBInstanceIdentifier>shop</DBInstanceIdentifier><Engine>mysql</Engine><Endpoint><Address>shop.abc.eu-west-1.rds.amazonaws.com</Address><Port>3306</Port></Endpoint><MasterUsername>admin</MasterUsername><IAMDatabaseAuthenticationEnabled>false</IAMDatabaseAuthenticationEnabled></DBInstance>
                      <DBInstance><DBInstanceIdentifier>ledger</DBInstanceIdentifier><Engine>oracle-ee</Engine><Endpoint><Address>ledger.abc.eu-west-1.rds.amazonaws.com</Address><Port>1521</Port></Endpoint></DBInstance>
                    </DBInstances></DescribeDBInstancesResult><ResponseMetadata><RequestId>r</RequestId></ResponseMetadata></DescribeDBInstancesResponse>
                    """),
                ("rds", "DescribeDBClusters", _) => Xml("""<DescribeDBClustersResponse xmlns="http://rds.amazonaws.com/doc/2014-10-31/"><DescribeDBClustersResult><DBClusters/></DescribeDBClustersResult></DescribeDBClustersResponse>"""),
                ("rds", "DescribeDBInstances", _) => Xml("""<DescribeDBInstancesResponse xmlns="http://rds.amazonaws.com/doc/2014-10-31/"><DescribeDBInstancesResult><DBInstances/></DescribeDBInstancesResult></DescribeDBInstancesResponse>"""),
                ("redshift", _, _) => Xml("""
                    <ErrorResponse xmlns="http://redshift.amazonaws.com/doc/2012-12-01/"><Error><Type>Sender</Type><Code>AccessDenied</Code><Message>User is not authorized to perform redshift:DescribeClusters</Message></Error><RequestId>r</RequestId></ErrorResponse>
                    """, 403),
                ("redshift-serverless", _, "us-east-1") => MockHttpResponse.Json("""{ "workgroups": [ { "workgroupName": "analytics", "endpoint": { "address": "analytics.123456789012.us-east-1.redshift-serverless.amazonaws.com", "port": 5439 } } ] }"""),
                ("redshift-serverless", _, _) => MockHttpResponse.Json("""{ "workgroups": [] }"""),
                ("dynamodb", _, "eu-west-1") => MockHttpResponse.Json("""{ "TableNames": [ "Orders" ], "LastEvaluatedTableName": "Orders" }"""),
                ("dynamodb", _, _) => MockHttpResponse.Json("""{ "TableNames": [] }"""),
                _ => MockHttpResponse.Text($"unexpected {service} {action}", 500),
            };
        });
        CloudDiscovery.AwsServiceUrl = server.BaseUrl;
        CloudSignIn.AwsCredentialOverride = _ => new BasicAWSCredentials("AKIDEXAMPLE", "stand-in-secret");

        var signIn = new DataSignIn(SignInMethods.AwsProfile, Profile: "dev", Region: "eu-west-1");
        var result = await CloudDiscovery.DiscoverAsync(signIn, TestContext.Current.CancellationToken);

        Assert.Equal(["eu-west-1", "us-east-1"], result.Groups.Select(g => g.Name));
        var europe = result.Groups[0].Databases;
        Assert.Equal(["DynamoDB (eu-west-1)", "orders", "shop"], europe.Select(d => d.Name));
        Assert.Equal((DataEngines.DynamoDb, "Region=eu-west-1", "eu-west-1"), (europe[0].Engine, europe[0].ConnectionString, europe[0].SignIn?.Region));
        Assert.Equal(("Aurora PostgreSQL", "Host=orders.cluster-abc.eu-west-1.rds.amazonaws.com;Port=5432;Database=orders;Username=postgres;SSL Mode=Require"), (europe[1].Kind, europe[1].ConnectionString));
        Assert.Equal(signIn with { Region = "eu-west-1" }, europe[1].SignIn);

        // IAM authentication is off on this one: it opens with its password.
        Assert.Equal(("RDS MySQL", DataEngines.MySql), (europe[2].Kind, europe[2].Engine));
        Assert.Null(europe[2].SignIn);

        var workgroup = Assert.Single(result.Groups[1].Databases);
        Assert.Equal(("Redshift Serverless", DataEngines.Redshift, "us-east-1"), (workgroup.Kind, workgroup.Engine, workgroup.SignIn?.Region));
        Assert.Equal("Redshift in eu-west-1, us-east-1: User is not authorized to perform redshift:DescribeClusters", Assert.Single(result.Errors));
    }

    private static MockHttpResponse Xml(string xml, int status = 200) => MockHttpResponse.Text(xml, status, "text/xml");
}
