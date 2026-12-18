using Codalus.Data.Host.Schema;
using Codalus.Data.Protocol;
using Codalus.Platform.Credentials;
using Codalus.Rpc;
using Codalus.Workbench.Data;
using Codalus.Workbench.Secrets;

namespace Codalus.Workbench.Tests;

/// <summary>
/// Schema compare (M70d, ADR 0133): SQLite and DuckDB databases compared and brought level by their script for real,
/// a SQL Server database project read with ScriptDom, each engine's script against a golden file, and a compare across
/// engines as a report.
/// </summary>
public sealed class SchemaCompareTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-compare-" + Guid.NewGuid().ToString("N"));
    private DataService _data = null!;

    internal static CancellationToken Timeout(int seconds = 120) =>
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

    // ------------------------------------------------------------------ real databases

    [Fact]
    public async Task Two_SQLite_databases_are_brought_level_by_the_script_and_the_rows_stay()
    {
        var result = await RoundTripAsync(
            DataEngines.Sqlite,
            "Data Source=" + Path.Combine(_root, "source.db"),
            "Data Source=" + Path.Combine(_root, "target.db"),
            """
            CREATE TABLE Customers (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, Email TEXT);
            CREATE TABLE Orders (Id INTEGER PRIMARY KEY, CustomerId INTEGER NOT NULL REFERENCES Customers (Id), Total REAL, Placed TEXT DEFAULT CURRENT_TIMESTAMP);
            CREATE INDEX IX_Orders_CustomerId ON Orders (CustomerId);
            CREATE TABLE Products (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL UNIQUE);
            CREATE VIEW BigOrders AS SELECT Id, Total FROM Orders WHERE Total > 100;
            """,
            """
            CREATE TABLE Customers (Id INTEGER PRIMARY KEY, Name TEXT, Legacy TEXT);
            CREATE TABLE Orders (Id INTEGER PRIMARY KEY, CustomerId INTEGER NOT NULL, Total INTEGER);
            CREATE TABLE Old (Id INTEGER PRIMARY KEY);
            CREATE VIEW BigOrders AS SELECT Id, Total FROM Orders WHERE Total > 50;
            INSERT INTO Customers VALUES (1, 'Contoso', 'x'), (2, 'Fabrikam', NULL);
            INSERT INTO Orders VALUES (10, 1, 120), (11, 2, 80);
            """);

        var customers = result.Differences.Single(d => d.Name == "Customers");
        Assert.Equal(SchemaChanges.Change, customers.Change);
        Assert.Contains(customers.Details, d => d is { Part: SchemaParts.Column, Name: "Email", Change: SchemaChanges.Create });
        Assert.Contains(customers.Details, d => d is { Part: SchemaParts.Column, Name: "Legacy", Change: SchemaChanges.Drop });
        Assert.Contains(customers.Details, d => d is { Part: SchemaParts.Column, Name: "Name", Change: SchemaChanges.Change, Source: "TEXT not null", Target: "TEXT null" });
        var orders = result.Differences.Single(d => d.Name == "Orders");
        Assert.Contains(orders.Details, d => d is { Part: SchemaParts.ForeignKey, Change: SchemaChanges.Create });
        Assert.Contains(orders.Details, d => d is { Part: SchemaParts.Index, Name: "IX_Orders_CustomerId", Change: SchemaChanges.Create });
        Assert.Equal(SchemaChanges.Create, result.Differences.Single(d => d.Name == "Products").Change);
        Assert.Equal(SchemaChanges.Drop, result.Differences.Single(d => d.Name == "Old").Change);
        Assert.Equal(SchemaChanges.Change, result.Differences.Single(d => d.Name == "BigOrders").Change);

        // The rebuilt tables kept their rows.
        var rows = await _data.ExecuteAsync(new ExecuteParams("target", "SELECT o.Id, o.Total, c.Name FROM Orders o JOIN Customers c ON c.Id = o.CustomerId ORDER BY o.Id"), Timeout());
        Assert.Equal(["10|120|Contoso", "11|80|Fabrikam"], rows.ResultSets[0].Rows.Select(r => string.Join('|', r)));
    }

    [Fact]
    public async Task Two_DuckDB_databases_are_brought_level_by_the_script()
    {
        await RoundTripAsync(
            DataEngines.DuckDb,
            "Data Source=" + Path.Combine(_root, "source.duckdb"),
            "Data Source=" + Path.Combine(_root, "target.duckdb"),
            """
            CREATE SCHEMA sales;
            CREATE TABLE customers (id INTEGER PRIMARY KEY, name VARCHAR NOT NULL, email VARCHAR);
            CREATE TABLE sales.orders (id INTEGER PRIMARY KEY, customer_id INTEGER NOT NULL, total DECIMAL(12,2), placed TIMESTAMP DEFAULT current_timestamp);
            CREATE INDEX ix_orders_customer ON sales.orders (customer_id);
            CREATE TABLE products (id INTEGER PRIMARY KEY, name VARCHAR NOT NULL);
            CREATE VIEW big_orders AS SELECT id, total FROM sales.orders WHERE total > 100;
            CREATE MACRO doubled(x) AS x * 2;
            """,
            """
            CREATE SCHEMA sales;
            CREATE TABLE customers (id INTEGER PRIMARY KEY, name VARCHAR, legacy VARCHAR);
            CREATE TABLE sales.orders (id INTEGER, customer_id INTEGER NOT NULL, total DECIMAL(10,2));
            CREATE TABLE old (id INTEGER);
            CREATE VIEW big_orders AS SELECT id, total FROM sales.orders WHERE total > 50;
            CREATE MACRO doubled(x) AS x + x;
            INSERT INTO customers VALUES (1, 'Contoso', 'x');
            INSERT INTO sales.orders VALUES (10, 1, 120);
            """);
    }

    [Fact]
    public async Task A_failed_script_leaves_no_transaction_open_on_the_editors_connection()
    {
        var file = Path.Combine(_root, "failed.db");
        await _data.SaveAsync(new DataConnection("db", "db", DataEngines.Sqlite, "Data Source=" + file), null, Timeout());
        var failed = await _data.ExecuteAsync(new ExecuteParams("db", "BEGIN TRANSACTION; CREATE TABLE Made (Id INTEGER); SELECT * FROM Missing; COMMIT;", Session: "editor"), Timeout());
        Assert.Contains(failed.Messages, m => m.Kind == "error");

        // The table the failed script made is gone with its transaction, and the editor can begin another.
        var again = await _data.ExecuteAsync(new ExecuteParams("db", "BEGIN TRANSACTION; SELECT count(*) FROM sqlite_schema WHERE name = 'Made'; COMMIT;", Session: "editor"), Timeout());
        Assert.DoesNotContain(again.Messages, m => m.Kind == "error");
        Assert.Equal("0", again.ResultSets.Single().Rows[0][0]);
    }

    /// <summary>
    /// Makes both databases, compares them, runs the whole script on the target in a query editor's session, and
    /// compares again: nothing may differ.
    /// </summary>
    private async Task<SchemaCompareResult> RoundTripAsync(string engine, string sourceConnection, string targetConnection, string sourceSql, string targetSql)
    {
        await _data.SaveAsync(new DataConnection("source", "Source", engine, sourceConnection), null, Timeout());
        await _data.SaveAsync(new DataConnection("target", "Target", engine, targetConnection), null, Timeout());
        await RunAsync("source", sourceSql);
        await RunAsync("target", targetSql);
        var result = await _data.SchemaCompareAsync(new SchemaSide("source"), new SchemaSide("target"), Timeout());
        Assert.True(result.Scripted);
        Assert.NotEmpty(result.Differences);
        var script = SchemaScripts.Assemble(result, result.Differences);
        var run = await _data.ExecuteAsync(new ExecuteParams("target", script, Session: "compare"), Timeout());
        Assert.True(run.Messages.All(m => m.Kind != "error"), string.Join("\n", run.Messages.Select(m => m.Text)) + "\n\n" + script);

        var after = await _data.SchemaCompareAsync(new SchemaSide("source"), new SchemaSide("target"), Timeout());
        Assert.True(after.Differences.Length == 0, "Still different after the script:\n" + string.Join("\n", after.Differences.Select(d => $"{d.Kind} {d.QualifiedName} {d.Change}: {string.Join("; ", d.Details.Select(x => $"{x.Part} {x.Name} {x.Change} {x.Source} / {x.Target}"))}")) + "\n\n" + script);
        return result;
    }

    private async Task RunAsync(string id, string sql)
    {
        var run = await _data.ExecuteAsync(new ExecuteParams(id, sql), Timeout());
        Assert.True(run.Messages.All(m => m.Kind != "error"), string.Join("\n", run.Messages.Select(m => m.Text)));
    }

    // ------------------------------------------------------------------ database projects

    [Fact]
    public void A_database_project_reads_into_tables_keys_indexes_and_routines()
    {
        var project = SqlProject.Read("Contoso.Db.sqlproj",
        [
            ("Tables/Customers.sql", """
                CREATE TABLE [dbo].[Customers] (
                    [Id] INT IDENTITY (1, 1) NOT NULL,
                    [Name] NVARCHAR (200) NOT NULL,
                    [Created] DATETIME2 CONSTRAINT [DF_Customers_Created] DEFAULT (sysutcdatetime()) NOT NULL,
                    CONSTRAINT [PK_Customers] PRIMARY KEY CLUSTERED ([Id] ASC)
                );
                GO
                CREATE UNIQUE INDEX [IX_Customers_Name] ON [dbo].[Customers] ([Name]);
                """),
            ("Tables/Orders.sql", """
                CREATE TABLE Sales.Orders (Id int NOT NULL PRIMARY KEY, CustomerId int NOT NULL, Total decimal(12, 2) NULL, Notes nvarchar(max));
                GO
                ALTER TABLE Sales.Orders ADD CONSTRAINT FK_Orders_Customers FOREIGN KEY (CustomerId) REFERENCES dbo.Customers (Id);
                """),
            ("Views/BigOrders.sql", "CREATE VIEW Sales.BigOrders AS SELECT Id, Total FROM Sales.Orders WHERE Total > 100;"),
            ("Procedures/Touch.sql", "CREATE PROCEDURE dbo.Touch @Id int AS UPDATE dbo.Customers SET Name = Name WHERE Id = @Id;"),
            ("Broken.sql", "CREATE TABLE ("),
        ]);

        var customers = project.Objects.Single(o => o.Name == "Customers");
        Assert.Equal("dbo", customers.Schema);
        Assert.Equal(["int not null identity", "nvarchar(200) not null", "datetime2 not null default (sysutcdatetime())"], customers.Columns.Select(SchemaDialect.Describe));
        Assert.True(customers.Columns[0].IsKey);
        Assert.Equal(["PK_Customers:primary:Id"], customers.Keys.Select(k => $"{k.Name}:{k.Kind}:{string.Join(',', k.Columns)}"));
        Assert.Equal("IX_Customers_Name", Assert.Single(customers.Indexes, i => i.IsUnique).Name);

        var orders = project.Objects.Single(o => o.Name == "Orders");
        Assert.Equal("Sales", orders.Schema);
        Assert.Equal(["int not null", "int not null", "decimal(12,2) null", "nvarchar(max) null"], orders.Columns.Select(SchemaDialect.Describe));
        Assert.Contains(orders.Keys, k => k is { Kind: "primary", Name: "", Columns: ["Id"] });
        Assert.Contains(orders.Keys, k => k is { Kind: "foreign", Name: "FK_Orders_Customers", ReferencedSchema: "dbo", ReferencedTable: "Customers", ReferencedColumns: ["Id"] });

        Assert.Equal(DbObjectKinds.View, project.Objects.Single(o => o.Name == "BigOrders").Kind);
        Assert.Equal("CREATE VIEW Sales.BigOrders AS SELECT Id, Total FROM Sales.Orders WHERE Total > 100;", project.Definitions[SchemaSnapshot.Key("Sales", "BigOrders")]);
        Assert.StartsWith("CREATE PROCEDURE dbo.Touch", project.Definitions[SchemaSnapshot.Key("dbo", "Touch")], StringComparison.Ordinal);
        Assert.StartsWith("Broken.sql(1,", Assert.Single(project.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void A_database_projects_files_leave_out_bin_obj_and_deployment_scripts()
    {
        var folder = Path.Combine(_root, "Contoso.Db");
        foreach (var file in new[] { "Tables/A.sql", "Tables/B.sql", "bin/Debug/Out.sql", "obj/X.sql", "Scripts/Seed.sql", "Scripts/Old/Gone.sql", "Removed.sql" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, file))!);
            File.WriteAllText(Path.Combine(folder, file), "SELECT 1;");
        }

        var project = Path.Combine(folder, "Contoso.Db.sqlproj");
        File.WriteAllText(project, """
            <Project Sdk="Microsoft.Build.Sql/1.0.0">
              <ItemGroup>
                <PostDeploy Include="Scripts\Seed.sql" />
                <Build Remove="Scripts\Old\**" />
                <Build Remove="Removed.sql" />
              </ItemGroup>
            </Project>
            """);
        Assert.Equal(["Tables/A.sql", "Tables/B.sql"], SqlProject.Files(project).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')));
    }

    // ------------------------------------------------------------------ scripts and reports

    /// <summary>
    /// Every scripted engine's statements for one set of differences, against a golden file
    /// (<c>tests/Codalus.Workbench.Tests/SchemaCompare/&lt;engine&gt;.sql</c>).
    /// </summary>
    [Theory]
    [InlineData(DataEngines.SqlServer, "dbo")]
    [InlineData(DataEngines.PostgreSql, "public")]
    [InlineData(DataEngines.MySql, null)]
    [InlineData(DataEngines.Sqlite, null)]
    [InlineData(DataEngines.DuckDb, "main")]
    public void Each_engines_script_matches_its_golden_file(string engine, string? schema)
    {
        var (source, target) = Golden.Snapshots(engine, schema);
        var result = SchemaComparer.Compare(source, target);
        Assert.True(result.Scripted);
        var script = SchemaScripts.Assemble(result, result.Differences);
        var file = Path.Combine(DataHostTests.Metadata("CodalusRepoRoot"), "tests", "Codalus.Workbench.Tests", "SchemaCompare", engine + ".sql");
        if (Environment.GetEnvironmentVariable("CODALUS_UPDATE_SCHEMA_SCRIPTS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, script);
        }

        Assert.True(File.Exists(file), "No golden file: run with CODALUS_UPDATE_SCHEMA_SCRIPTS=1. The script:\n" + script);
        Assert.Equal(File.ReadAllText(file).ReplaceLineEndings("\n"), script);
    }

    [Fact]
    public void Only_the_chosen_differences_are_scripted_phase_by_phase_each_statement_once()
    {
        var (source, target) = Golden.Snapshots(DataEngines.PostgreSql, "public");
        var result = SchemaComparer.Compare(source, target);
        var view = result.Differences.Single(d => d.Name == "BigOrders");
        var orders = result.Differences.Single(d => d.Name == "Orders");
        var script = SchemaScripts.Assemble(result, [view, orders, orders]);
        Assert.DoesNotContain("Products", script, StringComparison.Ordinal);
        Assert.True(script.IndexOf("DROP VIEW", StringComparison.Ordinal) < script.IndexOf("ALTER TABLE", StringComparison.Ordinal));
        Assert.True(script.IndexOf("ADD CONSTRAINT \"FK_Orders_Customers\"", StringComparison.Ordinal) > script.IndexOf("ALTER COLUMN", StringComparison.Ordinal));
        Assert.Equal(1, script.Split("ADD CONSTRAINT \"FK_Orders_Customers\"").Length - 1);
        Assert.StartsWith("BEGIN TRANSACTION;", script, StringComparison.Ordinal);
        Assert.EndsWith("COMMIT;\n", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Across_engines_a_compare_is_a_report_of_structure_by_type_family()
    {
        var (source, _) = Golden.Snapshots(DataEngines.SqlServer, "dbo");
        var (_, target) = Golden.Snapshots(DataEngines.PostgreSql, "public");
        var result = SchemaComparer.Compare(source, target);
        Assert.False(result.Scripted);
        Assert.All(result.Differences, d => Assert.Empty(d.Script));
        Assert.Empty(result.Prologue);

        // nvarchar(100) and text are both text; int and integer both integer; decimal(12,2) and decimal(10,2) both decimal.
        var orders = result.Differences.Single(d => d.Name == "Orders");
        Assert.DoesNotContain(orders.Details, d => d is { Part: SchemaParts.Column, Name: "Total" });
        Assert.Contains(orders.Details, d => d is { Part: SchemaParts.Column, Name: "Placed", Change: SchemaChanges.Create });

        // Views compare by name only across engines: their SQL is each engine's own.
        Assert.DoesNotContain(result.Differences, d => d.Name == "BigOrders");
        Assert.Equal("datetime", SchemaDialect.Family("timestamp with time zone"));
        Assert.Equal("boolean", SchemaDialect.Family("tinyint(1)"));
        Assert.Equal("integer", SchemaDialect.Family("int unsigned"));
    }

    [Fact]
    public void Keys_match_by_what_they_are_not_their_names_and_key_indexes_are_left_to_their_keys()
    {
        DbObjectInfo Table(string key, string index) => new("dbo", "T", DbObjectKinds.Table,
            [new("Id", "int", false, true, false, null), new("Code", "nvarchar(10)", false, false, false, null)],
            [new(key, "primary", ["Id"]), new("UQ_" + key, "unique", ["Code"])],
            [new(key, ["Id"], true), new("UQ_" + key, ["Code"], true), new(index, ["Code"], false)]);
        var source = new SchemaSnapshot(DataEngines.SqlServer, "project", "dbo", [Table("", "IX_T_Code") with { Keys = [new("", "primary", ["Id"]), new("", "unique", ["Code"])], Indexes = [new("IX_T_Code", ["Code"], false)] }], new Dictionary<string, string>(), []);
        var target = new SchemaSnapshot(DataEngines.SqlServer, "db", "dbo", [Table("PK__T__3214EC07A1B2C3D4", "IX_T_Code")], new Dictionary<string, string>(), []);
        Assert.Empty(SchemaComparer.Compare(source, target).Differences);
    }
}
