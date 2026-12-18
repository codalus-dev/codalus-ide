using Codalus.Data.Host.Schema;
using Codalus.Data.Protocol;

namespace Codalus.Workbench.Tests;

/// <summary>
/// One set of differences in each engine's words, for <see cref="SchemaCompareTests"/>' golden scripts: a column added,
/// one dropped and one changed; a foreign key and an index added, an index dropped; a table created and one dropped;
/// a view changed (and, where the engine has them, a procedure dropped).
/// </summary>
internal static class Golden
{
    private sealed record Types(string Integer, string Text, string Wide, string Narrow, string Stamp, string Now, bool Identity, bool Procedures);

    private static Types For(string engine) => engine switch
    {
        DataEngines.SqlServer => new("int", "nvarchar(100)", "decimal(12,2)", "decimal(10,2)", "datetime2", "(getdate())", true, true),
        DataEngines.PostgreSql => new("integer", "character varying(100)", "numeric(12,2)", "numeric(10,2)", "timestamp without time zone", "now()", true, true),
        DataEngines.MySql => new("int", "varchar(100)", "decimal(12,2)", "decimal(10,2)", "datetime", "CURRENT_TIMESTAMP", true, true),
        DataEngines.Sqlite => new("INTEGER", "TEXT", "NUMERIC(12,2)", "NUMERIC(10,2)", "TEXT", "CURRENT_TIMESTAMP", true, false),
        _ => new("INTEGER", "VARCHAR", "DECIMAL(12,2)", "DECIMAL(10,2)", "TIMESTAMP", "current_timestamp", false, false),
    };

    public static (SchemaSnapshot Source, SchemaSnapshot Target) Snapshots(string engine, string? schema)
    {
        var t = For(engine);
        var dialect = SchemaDialect.For(engine);
        DbColumnInfo Id(bool identity = false) => new("Id", t.Integer, false, true, identity && t.Identity, null);
        DbColumnInfo Column(string name, string type, bool nullable = true, string? value = null) => new(name, type, nullable, false, false, value);
        string View(int over) => $"CREATE VIEW {dialect.Name(schema, "BigOrders")} AS SELECT Id, Total FROM {dialect.Name(schema, "Orders")} WHERE Total > {over}";
        var primary = engine == DataEngines.MySql ? "PRIMARY" : "PK_Orders";

        DbObjectInfo[] source =
        [
            new(schema, "Customers", DbObjectKinds.Table, [Id(identity: true), Column("Name", t.Text, nullable: false), Column("Email", t.Text)], [new(engine == DataEngines.MySql ? "PRIMARY" : "PK_Customers", "primary", ["Id"])], []),
            new(schema, "Orders", DbObjectKinds.Table,
                [Id(), Column("CustomerId", t.Integer, nullable: false), Column("Total", t.Wide), Column("Placed", t.Stamp, value: t.Now)],
                [new(primary, "primary", ["Id"]), new("FK_Orders_Customers", "foreign", ["CustomerId"], schema, "Customers", ["Id"])],
                [new("IX_Orders_CustomerId", ["CustomerId"], false)]),
            new(schema, "Products", DbObjectKinds.Table, [Id(), Column("Name", t.Text, nullable: false)], [new("PK_Products", "primary", ["Id"])], [new("IX_Products_Name", ["Name"], true)]),
            new(schema, "BigOrders", DbObjectKinds.View, [], [], []),
        ];
        DbObjectInfo[] target =
        [
            new(schema, "Customers", DbObjectKinds.Table, [Id(identity: true), Column("Name", t.Text, nullable: false), Column("Legacy", t.Text)], [new(engine == DataEngines.MySql ? "PRIMARY" : "PK_Customers", "primary", ["Id"])], []),
            new(schema, "Orders", DbObjectKinds.Table,
                [Id(), Column("CustomerId", t.Integer, nullable: false), Column("Total", t.Narrow)],
                [new(primary, "primary", ["Id"])],
                [new("IX_Orders_Total", ["Total"], false)]),
            new(schema, "Old", DbObjectKinds.Table, [Id()], [new("PK_Old", "primary", ["Id"])], []),
            new(schema, "BigOrders", DbObjectKinds.View, [], [], []),
            .. t.Procedures ? new DbObjectInfo[] { new(schema, "Gone", DbObjectKinds.Procedure, [], [], []) } : [],
        ];

        var sourceDefinitions = new Dictionary<string, string> { [SchemaSnapshot.Key(schema, "BigOrders")] = View(100) };
        var targetDefinitions = new Dictionary<string, string> { [SchemaSnapshot.Key(schema, "BigOrders")] = View(50) };
        return (new SchemaSnapshot(engine, "source", schema, source, sourceDefinitions, []), new SchemaSnapshot(engine, "target", schema, target, targetDefinitions, []));
    }
}
