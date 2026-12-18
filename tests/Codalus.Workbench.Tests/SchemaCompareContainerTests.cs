using Codalus.Data.Protocol;
using Codalus.Platform.Credentials;
using Codalus.Rpc;
using Codalus.Tests;
using Codalus.Workbench.Data;
using Codalus.Workbench.Secrets;

namespace Codalus.Workbench.Tests;

/// <summary>
/// Schema compare against real servers in containers (M70d, ADR 0133): a SQL Server database project brought to a
/// database and two databases of each of SQL Server, PostgreSQL and MySQL, by the script the compare writes, compared
/// again to nothing. Skipped where no container runtime can run them.
/// </summary>
public sealed class SchemaCompareContainerTests : IAsyncLifetime
{
    private const string Password = "Codalus-Test-1";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-compare-containers-" + Guid.NewGuid().ToString("N"));
    private DataService _data = null!;

    private static CancellationToken Timeout(int seconds = 180) => SchemaCompareTests.Timeout(seconds);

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
    public async Task SqlServer_a_database_project_and_a_database_bring_a_database_level()
    {
        await using var server = await ContainerDatabase.StartAsync("mcr.microsoft.com/mssql/server:2022-latest", 1433, ["ACCEPT_EULA=Y", $"MSSQL_SA_PASSWORD={Password}", "MSSQL_PID=Developer"]);
        var master = $"Server=127.0.0.1,{server.Port};User ID=sa;Password={Password};TrustServerCertificate=true";
        await server.WaitAsync(_data, DataEngines.SqlServer, master, seconds: 240);
        await _data.SaveAsync(new DataConnection("master", "master", DataEngines.SqlServer, master), null, Timeout());
        await RunAsync("master", "CREATE DATABASE source; CREATE DATABASE target;");

        const string Target = """
            CREATE TABLE dbo.Customers (Id int IDENTITY PRIMARY KEY, Name nvarchar(100) NULL, Legacy nvarchar(20) DEFAULT 'x');
            CREATE TABLE dbo.Orders (Id int NOT NULL CONSTRAINT PK_Orders PRIMARY KEY, CustomerId int NOT NULL, Total decimal(10,2) NULL);
            CREATE INDEX IX_Orders_Total ON dbo.Orders (Total);
            CREATE TABLE dbo.Old (Id int PRIMARY KEY);
            GO
            CREATE VIEW dbo.BigOrders AS SELECT Id, Total FROM dbo.Orders WHERE Total > 50;
            GO
            CREATE PROCEDURE dbo.Gone AS SELECT 1;
            GO
            INSERT INTO dbo.Customers (Name) VALUES ('Contoso');
            INSERT INTO dbo.Orders VALUES (10, 1, 120);
            """;

        // The project: the files a database project would have, as the target should become.
        var project = Path.Combine(_root, "Contoso.Db");
        Directory.CreateDirectory(Path.Combine(project, "Tables"));
        Directory.CreateDirectory(Path.Combine(project, "Sales"));
        File.WriteAllText(Path.Combine(project, "Contoso.Db.sqlproj"), """<Project Sdk="Microsoft.Build.Sql/1.0.0"><PropertyGroup><Name>Contoso.Db</Name></PropertyGroup></Project>""");
        File.WriteAllText(Path.Combine(project, "Tables", "Customers.sql"), """
            CREATE TABLE [dbo].[Customers] (
                [Id] INT IDENTITY (1, 1) NOT NULL,
                [Name] NVARCHAR (200) NOT NULL,
                [Email] NVARCHAR (200) NULL,
                CONSTRAINT [PK_Customers] PRIMARY KEY CLUSTERED ([Id] ASC)
            );
            """);
        File.WriteAllText(Path.Combine(project, "Tables", "Orders.sql"), """
            CREATE TABLE [dbo].[Orders] (
                [Id] INT NOT NULL,
                [CustomerId] INT NOT NULL,
                [Total] DECIMAL (12, 2) NULL,
                [Placed] DATETIME2 CONSTRAINT [DF_Orders_Placed] DEFAULT (sysutcdatetime()) NOT NULL,
                CONSTRAINT [PK_Orders] PRIMARY KEY ([Id]),
                CONSTRAINT [FK_Orders_Customers] FOREIGN KEY ([CustomerId]) REFERENCES [dbo].[Customers] ([Id])
            );
            GO
            CREATE INDEX [IX_Orders_CustomerId] ON [dbo].[Orders] ([CustomerId]);
            """);
        File.WriteAllText(Path.Combine(project, "Sales", "Sales.sql"), "CREATE SCHEMA [Sales];");
        File.WriteAllText(Path.Combine(project, "Sales", "Products.sql"), "CREATE TABLE [Sales].[Products] ([Id] INT NOT NULL PRIMARY KEY, [Name] NVARCHAR (100) NOT NULL UNIQUE);");
        File.WriteAllText(Path.Combine(project, "Tables", "BigOrders.sql"), "CREATE VIEW dbo.BigOrders AS SELECT Id, Total FROM dbo.Orders WHERE Total > 100;");

        // The database project's schema needs Sales to exist in the target first: a schema isn't one of the objects
        // a compare scripts (a limit the docs name), so the test makes it.
        await _data.SaveAsync(new DataConnection("target", "target", DataEngines.SqlServer, master + ";Database=target"), null, Timeout());
        await RunAsync("target", Target + "\nGO\nCREATE SCHEMA Sales;");
        var fromProject = await LevelAsync(new SchemaSide(Project: Path.Combine(project, "Contoso.Db.sqlproj")), "target");
        Assert.Contains(fromProject.Differences, d => d is { Name: "Products", Schema: "Sales", Change: SchemaChanges.Create });
        var rows = await _data.ExecuteAsync(new ExecuteParams("target", "SELECT o.Id, o.Total, c.Name FROM dbo.Orders o JOIN dbo.Customers c ON c.Id = o.CustomerId"), Timeout());
        Assert.Equal("10|120.00|Contoso", string.Join('|', rows.ResultSets[0].Rows[0]));

        // A statement that fails rolls the whole script back, and the batches after it don't run.
        var sqlServer = Codalus.Data.Host.Schema.SchemaDialect.For(DataEngines.SqlServer);
        var failing = sqlServer.Prologue + string.Join(sqlServer.Separator, ["CREATE TABLE dbo.First (Id int)", "ALTER TABLE dbo.Missing ADD Id int", "CREATE TABLE dbo.Third (Id int)"]) + sqlServer.Separator + sqlServer.Epilogue;
        var failed = await _data.ExecuteAsync(new ExecuteParams("target", failing, Session: "compare"), Timeout());
        Assert.Contains(failed.Messages, m => m.Kind == "error");
        var left = await _data.ExecuteAsync(new ExecuteParams("target", "SELECT count(*) FROM sys.tables WHERE name IN ('First', 'Third'); SELECT @@TRANCOUNT;", Session: "compare"), Timeout());
        Assert.Equal(["0", "0"], left.ResultSets.Select(r => r.Rows[0][0]));

        // Database to database: the source made from the same files, the target as it was.
        await _data.SaveAsync(new DataConnection("source", "source", DataEngines.SqlServer, master + ";Database=source"), null, Timeout());
        // The files in the order their objects need each other, named rather than enumerated: the directory's order put
        // the view before its table (Linux CI, run 49765413724).
        string[] files = ["Sales/Sales.sql", "Tables/Customers.sql", "Tables/Orders.sql", "Sales/Products.sql", "Tables/BigOrders.sql"];
        Assert.Equal(files.Length, Directory.EnumerateFiles(project, "*.sql", SearchOption.AllDirectories).Count());
        await RunAsync("source", string.Join("\nGO\n", files.Select(f => File.ReadAllText(Path.Combine(project, f)))));
        await RunAsync("master", "CREATE DATABASE again;");
        await _data.SaveAsync(new DataConnection("again", "again", DataEngines.SqlServer, master + ";Database=again"), null, Timeout());
        await RunAsync("again", Target + "\nGO\nCREATE SCHEMA Sales;");
        await LevelAsync(new SchemaSide("source"), "again");
    }

    [Fact]
    public async Task PostgreSql_two_databases_are_brought_level()
    {
        await using var server = await ContainerDatabase.StartAsync("docker.io/library/postgres:17-alpine", 5432, [$"POSTGRES_PASSWORD={Password}", "POSTGRES_DB=source"]);
        var connection = $"Host=127.0.0.1;Port={server.Port};Username=postgres;Password={Password}";
        await server.WaitAsync(_data, DataEngines.PostgreSql, connection + ";Database=source");
        await _data.SaveAsync(new DataConnection("source", "source", DataEngines.PostgreSql, connection + ";Database=source"), null, Timeout());
        await RunAsync("source", "CREATE DATABASE target");
        await _data.SaveAsync(new DataConnection("target", "target", DataEngines.PostgreSql, connection + ";Database=target"), null, Timeout());
        await RunAsync("source", """
            CREATE TABLE customers (id integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, name varchar(200) NOT NULL, email text);
            CREATE TABLE orders (id serial PRIMARY KEY, customer_id integer NOT NULL REFERENCES customers (id), total numeric(12,2), placed timestamp DEFAULT now());
            CREATE INDEX ix_orders_customer ON orders (customer_id);
            CREATE TABLE products (id integer PRIMARY KEY, name text NOT NULL UNIQUE);
            CREATE VIEW big_orders AS SELECT id, total FROM orders WHERE total > 100;
            CREATE FUNCTION order_count() RETURNS bigint LANGUAGE sql AS 'SELECT count(*) FROM orders';
            """);
        await RunAsync("target", """
            CREATE TABLE customers (id integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, name varchar(100), legacy text DEFAULT 'x');
            CREATE TABLE orders (id serial PRIMARY KEY, customer_id integer NOT NULL, total numeric(10,2));
            CREATE INDEX ix_orders_total ON orders (total);
            CREATE TABLE old (id integer PRIMARY KEY);
            CREATE VIEW big_orders AS SELECT id, total FROM orders WHERE total > 50;
            CREATE FUNCTION order_count() RETURNS bigint LANGUAGE sql AS 'SELECT count(*) + 0 FROM orders';
            CREATE PROCEDURE gone() LANGUAGE sql AS 'SELECT 1';
            INSERT INTO customers (name) VALUES ('Contoso');
            INSERT INTO orders (customer_id, total) VALUES (1, 120);
            """);
        await LevelAsync(new SchemaSide("source"), "target");
    }

    [Fact]
    public async Task MySql_two_databases_are_brought_level()
    {
        await using var server = await ContainerDatabase.StartAsync("docker.io/library/mysql:8.4", 3306, [$"MYSQL_ROOT_PASSWORD={Password}", "MYSQL_DATABASE=source"]);
        var connection = $"Server=127.0.0.1;Port={server.Port};User ID=root;Password={Password};AllowPublicKeyRetrieval=true;SslMode=None";
        await server.WaitAsync(_data, DataEngines.MySql, connection + ";Database=source");
        await _data.SaveAsync(new DataConnection("source", "source", DataEngines.MySql, connection + ";Database=source"), null, Timeout());
        await RunAsync("source", "CREATE DATABASE target");
        await _data.SaveAsync(new DataConnection("target", "target", DataEngines.MySql, connection + ";Database=target"), null, Timeout());
        await RunAsync("source", """
            CREATE TABLE customers (id int AUTO_INCREMENT PRIMARY KEY, name varchar(200) NOT NULL, email varchar(200));
            CREATE TABLE orders (id int PRIMARY KEY, customer_id int NOT NULL, total decimal(12,2), status varchar(20) NOT NULL DEFAULT 'new', CONSTRAINT fk_orders_customers FOREIGN KEY (customer_id) REFERENCES customers (id));
            CREATE INDEX ix_orders_status ON orders (status);
            CREATE TABLE products (id int PRIMARY KEY, name varchar(100) NOT NULL UNIQUE);
            CREATE VIEW big_orders AS SELECT id, total FROM orders WHERE total > 100;
            CREATE PROCEDURE touch(IN p int) BEGIN UPDATE orders SET total = total WHERE id = p; END;
            """);
        await RunAsync("target", """
            CREATE TABLE customers (id int AUTO_INCREMENT PRIMARY KEY, name varchar(100), legacy varchar(20) DEFAULT 'x');
            CREATE TABLE orders (id int PRIMARY KEY, customer_id int NOT NULL, total decimal(10,2));
            CREATE INDEX ix_orders_total ON orders (total);
            CREATE TABLE old (id int PRIMARY KEY);
            CREATE VIEW big_orders AS SELECT id, total FROM orders WHERE total > 50;
            CREATE PROCEDURE gone() SELECT 1;
            INSERT INTO customers (name) VALUES ('Contoso');
            INSERT INTO orders VALUES (10, 1, 120);
            """);
        await LevelAsync(new SchemaSide("source"), "target");
    }

    /// <summary>Compares a side with the target, runs the whole script in a query editor's session, and compares again: nothing may differ.</summary>
    private async Task<SchemaCompareResult> LevelAsync(SchemaSide source, string target)
    {
        var result = await _data.SchemaCompareAsync(source, new SchemaSide(target), Timeout());
        Assert.True(result.Scripted);
        Assert.NotEmpty(result.Differences);
        var script = SchemaScripts.Assemble(result, result.Differences);
        var run = await _data.ExecuteAsync(new ExecuteParams(target, script, Session: "compare"), Timeout());
        Assert.True(run.Messages.All(m => m.Kind != "error"), string.Join("\n", run.Messages.Select(m => m.Text)) + "\n\n" + script);

        var after = await _data.SchemaCompareAsync(source, new SchemaSide(target), Timeout());
        Assert.True(after.Differences.Length == 0, "Still different after the script:\n" + string.Join("\n", after.Differences.Select(d => $"{d.Kind} {d.QualifiedName} {d.Change}: {string.Join("; ", d.Details.Select(x => $"{x.Part} {x.Name} {x.Change} {x.Source} / {x.Target}"))}")) + "\n\n" + script);
        return result;
    }

    private async Task RunAsync(string id, string sql)
    {
        var run = await _data.ExecuteAsync(new ExecuteParams(id, sql), Timeout());
        Assert.True(run.Messages.All(m => m.Kind != "error"), string.Join("\n", run.Messages.Select(m => m.Text)));
    }
}
