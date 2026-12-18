using Avalonia.Headless.XUnit;
using Codalus.Data.Protocol;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Data;

namespace Codalus.Shell.Tests;

/// <summary>
/// M70c in the shell: the connection form's Authentication box (Entra ID, AWS IAM, Snowflake's browser), Cosmos DB's and
/// DynamoDB's fields, and the Database Explorer's Azure and AWS nodes from this machine's CLI sign-ins.
/// </summary>
public sealed class CloudDataShellTests
{
    private static ConnectionFormViewModel Form(string engine) => new(null, _ => Task.FromResult(string.Empty), _ => Task.CompletedTask) { Engine = engine };

    [Fact]
    public void A_sign_in_replaces_the_password_and_keeps_the_user_where_the_server_needs_one()
    {
        var form = Form(DataEngines.PostgreSql);
        form.Host = "contoso.postgres.database.azure.com";
        form.Database = "shop";
        form.User = "ann@contoso.com";
        Assert.Equal(6, form.Authentications.Count);
        Assert.Equal("User and password", form.AuthenticationDisplay);
        Assert.True(form.UsesPassword);
        Assert.True(form.SupportsTunnel);

        form.AuthenticationDisplay = "Azure CLI account (az login)";
        Assert.Equal(SignInMethods.AzureCli, form.SignInMethod);
        Assert.False(form.UsesPassword);
        Assert.False(form.ShowsSavePassword);
        Assert.True(form.ShowsUser);
        Assert.True(form.IsAzureSignIn);
        Assert.False(form.SupportsTunnel); // a token is for the server's own name
        form.Tenant = "contoso.onmicrosoft.com";
        Assert.Null(form.Validate());
        Assert.Equal("Host=contoso.postgres.database.azure.com;Database=shop;Username=ann@contoso.com", form.BuildConnectionString());
        Assert.Equal(new DataSignIn(SignInMethods.AzureCli, Tenant: "contoso.onmicrosoft.com"), form.BuildSignIn());

        // AWS: an RDS token for the profile's region, or the one given.
        form.SignInMethod = SignInMethods.AwsProfile;
        Assert.True(form.IsAwsProfile);
        Assert.True(form.ShowsRegion);
        form.Profile = "dev";
        form.Region = "eu-west-1";
        Assert.Equal(new DataSignIn(SignInMethods.AwsProfile, Profile: "dev", Region: "eu-west-1"), form.BuildSignIn());

        // SQL Server with Entra ID: the token is the user.
        form.Engine = DataEngines.SqlServer;
        Assert.Null(form.SignInMethod); // AWS doesn't sign in to SQL Server
        form.SignInMethod = SignInMethods.AzureEnvironment;
        Assert.False(form.ShowsUser);
        Assert.False(form.ShowsIntegrated);
        form.Host = "contoso.database.windows.net";
        Assert.Equal("Server=contoso.database.windows.net;Database=shop", form.BuildConnectionString());

        // A stored connection's sign-in comes back into the form.
        var edited = Form(DataEngines.MySql);
        edited.LoadConnectionString("Server=shop.abc.eu-west-1.rds.amazonaws.com;User ID=app");
        edited.SetSignIn(new DataSignIn(SignInMethods.AwsProfile, Profile: "dev", Region: "eu-west-1"));
        Assert.Equal(("dev", "eu-west-1", "AWS CLI profile (keys, SSO or a role)"), (edited.Profile, edited.Region, edited.AuthenticationDisplay));
    }

    [Fact]
    public void Cosmos_DB_and_DynamoDB_show_their_own_fields()
    {
        var cosmos = Form(DataEngines.CosmosDb);
        Assert.Equal(("Account endpoint", "Account key"), (cosmos.ServerLabel, cosmos.PasswordLabel));
        Assert.False(cosmos.ShowsPort);
        Assert.False(cosmos.ShowsUser);
        Assert.False(cosmos.SupportsTunnel);
        cosmos.Host = string.Empty;
        Assert.StartsWith("Enter the account's endpoint", cosmos.Validate(), StringComparison.Ordinal);
        cosmos.Host = "https://contoso.documents.azure.com:443/";
        cosmos.Database = "shop";
        Assert.Null(cosmos.Validate());
        Assert.Equal("AccountEndpoint=https://contoso.documents.azure.com:443/;Database=shop", cosmos.BuildConnectionString());
        var again = Form(DataEngines.CosmosDb);
        again.LoadConnectionString(cosmos.BuildConnectionString());
        Assert.False(again.UseConnectionString);
        Assert.Equal(("https://contoso.documents.azure.com:443/", "shop"), (again.Host, again.Database));

        var dynamo = Form(DataEngines.DynamoDb);
        Assert.Equal(("Region", "Access key ID", "Secret access key"), (dynamo.ServerLabel, dynamo.UserLabel, dynamo.PasswordLabel));
        Assert.False(dynamo.ShowsDatabase);
        dynamo.Host = "eu-west-1";
        dynamo.User = "AKIDEXAMPLE";
        Assert.Equal("Region=eu-west-1;AccessKeyId=AKIDEXAMPLE", dynamo.BuildConnectionString());
        dynamo.SignInMethod = SignInMethods.AwsProfile;
        Assert.False(dynamo.ShowsUser);
        Assert.False(dynamo.ShowsRegion); // the server row is the region
        Assert.Equal("Region=eu-west-1", dynamo.BuildConnectionString());
        Assert.Equal("eu-west-1", dynamo.BuildSignIn()!.Region);
        Assert.False(DataService.NeedsPassword(new DataConnection("d", "d", DataEngines.DynamoDb, dynamo.BuildConnectionString(), SignIn: dynamo.BuildSignIn())));
    }

    [Fact]
    public void Snowflake_signs_in_in_the_browser_with_its_user()
    {
        var form = Form(DataEngines.Snowflake);
        form.Host = "myorg-account1";
        form.User = "ann@contoso.com";
        form.AuthenticationDisplay = "Browser sign-in (SSO)";
        Assert.False(form.UsesPassword);
        Assert.True(form.ShowsUser);
        Assert.Null(form.BuildSignIn()); // the connector's own: a keyword
        var text = form.BuildConnectionString();
        Assert.Equal("Account=myorg-account1;User=ann@contoso.com;Authenticator=externalbrowser", text);
        Assert.False(DataService.NeedsPassword(new DataConnection("s", "s", DataEngines.Snowflake, text)));

        var again = Form(DataEngines.Snowflake);
        again.LoadConnectionString(text);
        Assert.False(again.UseConnectionString);
        Assert.Equal(ConnectionFormViewModel.SnowflakeBrowser, again.SignInMethod);
    }

    [AvaloniaFact]
    public async Task The_explorer_has_Azure_and_a_node_per_AWS_profile()
    {
        await using var f = ShellFixture.Create();
        Directory.CreateDirectory(Path.Combine(f.UserData, "azure"));
        Directory.CreateDirectory(Path.Combine(f.UserData, "aws"));
        await File.WriteAllTextAsync(Path.Combine(f.UserData, "aws", "config"), "[default]\nregion = eu-west-1\n\n[profile dev]\nsso_session = contoso\n\n[sso-session contoso]\nsso_region = eu-west-1\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(f.UserData, "aws", "credentials"), "[ci]\naws_access_key_id = AKIDEXAMPLE\n", TestContext.Current.CancellationToken);

        f.Shell.ShowDatabaseExplorer();
        await ShellFixture.PumpUntil(() => f.Shell.DbExplorer.Roots.Any(r => r.Label == "AWS"));
        var azure = Assert.Single(f.Shell.DbExplorer.Roots, r => r.Label == "Azure");
        Assert.Equal(("cloud", "Azure CLI account"), (azure.Icon, azure.Description));
        var aws = f.Shell.DbExplorer.Roots.Single(r => r.Label == "AWS");
        Assert.Equal(["default", "ci", "dev"], aws.Children.Select(c => c.Label));
        Assert.Null(f.Shell.DbExplorer.Message);
    }
}
