using System.Globalization;
using System.Text.RegularExpressions;
using Codalus.Data.Protocol;

namespace Codalus.Data.Host.Schema;

/// <summary>
/// How an engine writes the DDL a schema compare's script needs (M70d, ADR 0133): names, column definitions, CREATE
/// TABLE, the changes to a table, and dropping objects. Engines without a dialect of their own get a report only, and
/// <see cref="Generic"/> writes their tables' definitions for the diff.
/// </summary>
internal abstract partial class SchemaDialect
{
    public static SchemaDialect For(string engine) => engine switch
    {
        DataEngines.SqlServer => new SqlServerDialect(),
        DataEngines.PostgreSql => new PostgresDialect(),
        DataEngines.MySql => new MySqlDialect(),
        DataEngines.Sqlite => new SqliteDialect(),
        DataEngines.DuckDb => new DuckDbDialect(),
        _ => new Generic(),
    };

    /// <summary>Whether the engine gets a script; when false, a compare is a report.</summary>
    public virtual bool Scripted => true;

    /// <summary>Whether the engine's DDL runs in a transaction, so a failed script changes nothing.</summary>
    public virtual bool Transactional => true;

    public virtual string Prologue => "BEGIN TRANSACTION;\n\n";

    public virtual string Separator => ";\n\n";

    public virtual string Epilogue => "COMMIT;\n";

    /// <summary>Whether changing a column's type needs its keys and indexes dropped first (SQL Server refuses otherwise).</summary>
    public virtual bool ColumnChangeDropsDependents => false;

    /// <summary>Whether foreign keys are written in CREATE TABLE (engines that can't add one later) rather than added after.</summary>
    public virtual bool InlineForeignKeys => false;

    public abstract string Quote(string identifier);

    public string Name(string? schema, string name) => schema is { Length: > 0 } ? Quote(schema) + "." + Quote(name) : Quote(name);

    public string Columns(IEnumerable<string> columns) => "(" + string.Join(", ", columns.Select(Quote)) + ")";

    /// <summary>A type as the engine compares it: case and spaces ignored, and the engine's default sizes written out.</summary>
    public virtual string NormalizeType(string type) => Squeeze(type).ToLowerInvariant();

    /// <summary>Whether a compare looks at a column's identity (SQLite's is implied by an INTEGER primary key).</summary>
    public virtual bool ComparesIdentity => true;

    /// <summary>A column's definition in CREATE TABLE and ADD COLUMN.</summary>
    public virtual string Column(DbColumnInfo column) =>
        $"{Quote(column.Name)} {column.Type}{(column.Nullable ? " NULL" : " NOT NULL")}{(column.Default is { } value ? " DEFAULT " + value : string.Empty)}";

    /// <summary>A column's short description in a compare's details: <c>decimal(12,2) not null default 0</c>.</summary>
    public static string Describe(DbColumnInfo column) =>
        column.Type + (column.Nullable ? " null" : " not null") + (column.IsIdentity ? " identity" : string.Empty) + (column.Default is { } value ? " default " + value : string.Empty);

    public static string Describe(DbKeyInfo key) =>
        "(" + string.Join(", ", key.Columns) + ")" + (key.Kind == "foreign" ? " → " + (key.ReferencedSchema is { Length: > 0 } schema ? schema + "." : string.Empty) + key.ReferencedTable + " (" + string.Join(", ", key.ReferencedColumns ?? []) + ")" : string.Empty);

    public static string Describe(DbIndexInfo index) => (index.IsUnique ? "unique " : string.Empty) + "(" + string.Join(", ", index.Columns) + ")";

    /// <summary>A primary or unique key's clause, named when it has a name.</summary>
    public virtual string KeyClause(DbKeyInfo key) =>
        (key.Name is { Length: > 0 } ? "CONSTRAINT " + Quote(key.Name) + " " : string.Empty) + (key.Kind == "primary" ? "PRIMARY KEY " : "UNIQUE ") + Columns(key.Columns);

    public virtual string ForeignKeyClause(DbKeyInfo key, string? referencedSchema) =>
        (key.Name is { Length: > 0 } ? "CONSTRAINT " + Quote(key.Name) + " " : string.Empty) + "FOREIGN KEY " + Columns(key.Columns)
        + " REFERENCES " + Name(referencedSchema, key.ReferencedTable ?? string.Empty) + (key.ReferencedColumns is { Length: > 0 } referenced && referenced.All(c => c.Length > 0) ? " " + Columns(referenced) : string.Empty);

    /// <summary>A table's CREATE TABLE with its columns, primary and unique keys, and (where the engine needs) its foreign keys.</summary>
    public virtual string CreateTable(string? schema, DbObjectInfo table, bool foreignKeys, Func<string?, string?> referencedSchema)
    {
        var lines = table.Columns.Select(Column)
            .Concat(table.Keys.Where(k => k.Kind is "primary" or "unique").Select(KeyClause))
            .Concat(foreignKeys ? table.Keys.Where(k => k.Kind == "foreign").Select(k => ForeignKeyClause(k, referencedSchema(k.ReferencedSchema))) : []);
        return $"CREATE TABLE {Name(schema, table.Name)} (\n    {string.Join(",\n    ", lines)}\n)";
    }

    public virtual string DropTable(string table) => "DROP TABLE " + table;

    public virtual string AddColumn(string table, DbColumnInfo column) => $"ALTER TABLE {table} ADD COLUMN {Column(column)}";

    public virtual IEnumerable<string> DropColumn(string table, DbColumnInfo column) => [$"ALTER TABLE {table} DROP COLUMN {Quote(column.Name)}"];

    /// <summary>The statements that change a column from the target's to the source's; empty when the engine can't (the table is rebuilt).</summary>
    public abstract IEnumerable<string> AlterColumn(string table, DbColumnInfo source, DbColumnInfo target);

    public virtual string AddKey(string table, DbKeyInfo key) => $"ALTER TABLE {table} ADD {KeyClause(key)}";

    public virtual string AddForeignKey(string table, DbKeyInfo key, string? referencedSchema) => $"ALTER TABLE {table} ADD {ForeignKeyClause(key, referencedSchema)}";

    public virtual string DropKey(string table, DbKeyInfo key) => $"ALTER TABLE {table} DROP CONSTRAINT {Quote(key.Name)}";

    public virtual string CreateIndex(string table, string? schema, DbIndexInfo index) =>
        $"CREATE {(index.IsUnique ? "UNIQUE " : string.Empty)}INDEX {Quote(index.Name)} ON {table} {Columns(index.Columns)}";

    public virtual string DropIndex(string table, string? schema, DbIndexInfo index) => "DROP INDEX " + Name(schema, index.Name);

    public virtual string DropRoutine(string kind, string name, string? definition) => kind switch
    {
        DbObjectKinds.View => "DROP VIEW " + name,
        DbObjectKinds.Procedure => "DROP PROCEDURE " + name,
        _ => "DROP FUNCTION " + name,
    };

    /// <summary>
    /// Whether a table's changes need it rebuilt (created anew, its rows copied, the old one dropped and the new one
    /// renamed): SQLite alters little more than added columns, DuckDB can't change keys in place.
    /// </summary>
    public virtual bool NeedsRebuild(TableChange change) => false;

    /// <summary>A view's or routine's definition as a compare reads it: spaces squeezed, no closing semicolon.</summary>
    public static string NormalizeDefinition(string definition) => Squeeze(definition).TrimEnd(';', ' ');

    /// <summary>A definition as a script runs it: no closing semicolon, which the separator adds.</summary>
    public static string Statement(string definition) => definition.TrimEnd().TrimEnd(';').TrimEnd();

    public static string NormalizeDefault(string? value)
    {
        if (value is null)
        {
            return string.Empty;
        }

        var text = Squeeze(value);
        while (text.Length > 1 && text[0] == '(' && text[^1] == ')' && Balanced(text[1..^1]))
        {
            text = text[1..^1].Trim();
        }

        return text.ToLowerInvariant();
    }

    private static bool Balanced(string text)
    {
        var depth = 0;
        foreach (var c in text)
        {
            depth += c == '(' ? 1 : c == ')' ? -1 : 0;
            if (depth < 0)
            {
                return false;
            }
        }

        return depth == 0;
    }

    protected static string Squeeze(string text) => Spaces().Replace(text.Trim(), " ");

    /// <summary>The family a type belongs to, for a compare across engines: <c>integer</c>, <c>text</c>, <c>datetime</c>.</summary>
    public static string Family(string type)
    {
        var name = type.ToLowerInvariant().Trim();
        if (name is "tinyint(1)" or "bit" or "bool" or "boolean")
        {
            return "boolean";
        }

        var paren = name.IndexOf('(', StringComparison.Ordinal);
        name = (paren >= 0 ? name[..paren] : name).Replace(" unsigned", string.Empty, StringComparison.Ordinal).Trim();
        return name switch
        {
            "int" or "integer" or "int2" or "int4" or "int8" or "bigint" or "smallint" or "tinyint" or "mediumint" or "serial" or "bigserial" or "smallserial" or "hugeint" or "ubigint" or "uinteger" or "usmallint" or "utinyint" => "integer",
            "decimal" or "numeric" or "money" or "smallmoney" or "number" => "decimal",
            "float" or "real" or "double" or "double precision" or "float4" or "float8" => "float",
            "char" or "varchar" or "nchar" or "nvarchar" or "text" or "ntext" or "character" or "character varying" or "string" or "clob" or "tinytext" or "mediumtext" or "longtext" or "citext" or "enum" or "set" or "bpchar" or "varchar2" or "nvarchar2" => "text",
            "json" or "jsonb" => "json",
            "binary" or "varbinary" or "blob" or "bytea" or "image" or "tinyblob" or "mediumblob" or "longblob" or "rowversion" => "binary",
            "date" => "date",
            "time" or "time without time zone" or "time with time zone" or "timetz" => "time",
            "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset" or "timestamp" or "timestamptz" or "timestamp without time zone" or "timestamp with time zone" => "datetime",
            "uniqueidentifier" or "uuid" => "uuid",
            _ => name,
        };
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>Engines without a script of their own: their tables' definitions for a report's diff.</summary>
    private sealed class Generic : SchemaDialect
    {
        public override bool Scripted => false;

        public override string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

        public override IEnumerable<string> AlterColumn(string table, DbColumnInfo source, DbColumnInfo target) => [];
    }
}

/// <summary>What differs in a table that's in both schemas, and the names its statements use.</summary>
internal sealed class TableChange(DbObjectInfo source, DbObjectInfo target, string table, string? schema)
{
    public DbObjectInfo Source { get; } = source;

    public DbObjectInfo Target { get; } = target;

    /// <summary>The target table's name as statements write it.</summary>
    public string Table { get; } = table;

    /// <summary>The target table's schema (an index's in PostgreSQL).</summary>
    public string? Schema { get; } = schema;

    public List<DbColumnInfo> AddedColumns { get; } = [];

    public List<DbColumnInfo> DroppedColumns { get; } = [];

    public List<(DbColumnInfo Source, DbColumnInfo Target)> ChangedColumns { get; } = [];

    public List<DbKeyInfo> AddedKeys { get; } = [];

    public List<DbKeyInfo> DroppedKeys { get; } = [];

    public List<DbIndexInfo> AddedIndexes { get; } = [];

    public List<DbIndexInfo> DroppedIndexes { get; } = [];

    public bool IsEmpty => AddedColumns.Count + DroppedColumns.Count + ChangedColumns.Count + AddedKeys.Count + DroppedKeys.Count + AddedIndexes.Count + DroppedIndexes.Count == 0;
}

internal sealed class SqlServerDialect : SchemaDialect
{
    // Each statement is a batch of its own (CREATE VIEW must start one). A failed statement rolls the transaction back
    // (XACT_ABORT), and the batch after it turns execution off, so nothing after it runs.
    public override string Prologue => "SET XACT_ABORT ON;\nGO\nBEGIN TRANSACTION;\nGO\n";

    public override string Separator => "\nGO\nIF @@ERROR <> 0 AND @@TRANCOUNT > 0 ROLLBACK TRANSACTION;\nIF @@TRANCOUNT = 0 SET NOEXEC ON;\nGO\n";

    public override string Epilogue => "IF @@TRANCOUNT > 0 COMMIT TRANSACTION;\nGO\nSET NOEXEC OFF;\nGO\n";

    public override bool ColumnChangeDropsDependents => true;

    public override string Quote(string identifier) => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";

    public override string NormalizeType(string type)
    {
        var name = base.NormalizeType(type);
        return name switch
        {
            "varchar" or "nvarchar" or "char" or "nchar" or "binary" or "varbinary" => name + "(1)",
            "decimal" or "numeric" => name + "(18,0)",
            "datetime2(7)" or "time(7)" or "datetimeoffset(7)" => name[..name.IndexOf('(', StringComparison.Ordinal)],
            "float(53)" => "float",
            "rowversion" => "timestamp",
            _ when name.StartsWith("text(", StringComparison.Ordinal) || name.StartsWith("ntext(", StringComparison.Ordinal) || name.StartsWith("image(", StringComparison.Ordinal) || name.StartsWith("xml(", StringComparison.Ordinal) => name[..name.IndexOf('(', StringComparison.Ordinal)],
            _ => name,
        };
    }

    public override string Column(DbColumnInfo column) =>
        $"{Quote(column.Name)} {TypeText(column.Type)}{(column.IsIdentity ? " IDENTITY(1,1)" : string.Empty)}{(column.Nullable ? " NULL" : " NOT NULL")}{(column.Default is { } value ? " DEFAULT " + value : string.Empty)}";

    /// <summary>A type as the catalog reads it, written so SQL Server takes it back: <c>xml(max)</c> is <c>xml</c>.</summary>
    private static string TypeText(string type) =>
        type.IndexOf('(', StringComparison.Ordinal) is var paren and > 0 && type[..paren].ToLowerInvariant() is "text" or "ntext" or "image" or "xml" ? type[..paren] : type;

    public override string AddColumn(string table, DbColumnInfo column) => $"ALTER TABLE {table} ADD {Column(column)}";

    public override IEnumerable<string> DropColumn(string table, DbColumnInfo column) => [.. DropDefault(table, column), $"ALTER TABLE {table} DROP COLUMN {Quote(column.Name)}"];

    public override IEnumerable<string> AlterColumn(string table, DbColumnInfo source, DbColumnInfo target)
    {
        if (source.IsIdentity != target.IsIdentity)
        {
            yield return $"-- {Quote(source.Name)}: SQL Server can't add IDENTITY to a column or take it away; the table has to be rebuilt by hand.";
        }

        if (NormalizeType(source.Type) != NormalizeType(target.Type) || source.Nullable != target.Nullable)
        {
            yield return $"ALTER TABLE {table} ALTER COLUMN {Quote(source.Name)} {TypeText(source.Type)}{(source.Nullable ? " NULL" : " NOT NULL")}";
        }

        if (NormalizeDefault(source.Default) != NormalizeDefault(target.Default))
        {
            foreach (var statement in DropDefault(table, target))
            {
                yield return statement;
            }

            if (source.Default is { } value)
            {
                yield return $"ALTER TABLE {table} ADD DEFAULT {value} FOR {Quote(source.Name)}";
            }
        }
    }

    /// <summary>A column's default constraint has a name the catalog's columns don't give: it's looked up when the script runs.</summary>
    private IEnumerable<string> DropDefault(string table, DbColumnInfo column)
    {
        if (column.Default is null)
        {
            yield break;
        }

        var literal = "N'" + table.Replace("'", "''", StringComparison.Ordinal) + "'";
        var name = "N'" + column.Name.Replace("'", "''", StringComparison.Ordinal) + "'";
        yield return $"""
            DECLARE @default nvarchar(max) = (SELECT N'ALTER TABLE {table.Replace("'", "''", StringComparison.Ordinal)} DROP CONSTRAINT ' + QUOTENAME(name) FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID({literal}) AND parent_column_id = COLUMNPROPERTY(OBJECT_ID({literal}), {name}, 'ColumnId'));
            IF @default IS NOT NULL EXEC (@default);
            """;
    }

    public override string DropIndex(string table, string? schema, DbIndexInfo index) => $"DROP INDEX {Quote(index.Name)} ON {table}";
}

internal sealed class PostgresDialect : SchemaDialect
{
    public override string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    public override string NormalizeType(string type) => base.NormalizeType(type) switch
    {
        "int" or "int4" => "integer",
        "int8" => "bigint",
        "int2" => "smallint",
        "varchar" => "charactervarying",
        var other when other.StartsWith("varchar(", StringComparison.Ordinal) => "charactervarying" + other[7..],
        var other => other,
    };

    private static bool Serial(DbColumnInfo column) => column.Default?.StartsWith("nextval(", StringComparison.OrdinalIgnoreCase) == true;

    public override string Column(DbColumnInfo column)
    {
        if (Serial(column) && column.Type.ToLowerInvariant() is "integer" or "bigint" or "smallint")
        {
            return $"{Quote(column.Name)} {(column.Type.ToLowerInvariant() switch { "bigint" => "bigserial", "smallint" => "smallserial", _ => "serial" })}{(column.Nullable ? string.Empty : " NOT NULL")}";
        }

        return $"{Quote(column.Name)} {column.Type}{(column.IsIdentity && !Serial(column) ? " GENERATED BY DEFAULT AS IDENTITY" : string.Empty)}{(column.Nullable ? string.Empty : " NOT NULL")}{(column.Default is { } value ? " DEFAULT " + value : string.Empty)}";
    }

    public override IEnumerable<string> AlterColumn(string table, DbColumnInfo source, DbColumnInfo target)
    {
        var column = Quote(source.Name);
        if (NormalizeType(source.Type) != NormalizeType(target.Type))
        {
            yield return $"ALTER TABLE {table} ALTER COLUMN {column} TYPE {source.Type} USING {column}::{source.Type}";
        }

        if (source.Nullable != target.Nullable)
        {
            yield return $"ALTER TABLE {table} ALTER COLUMN {column} {(source.Nullable ? "DROP" : "SET")} NOT NULL";
        }

        if (source.IsIdentity != target.IsIdentity && !Serial(source) && !Serial(target))
        {
            yield return source.IsIdentity
                ? $"ALTER TABLE {table} ALTER COLUMN {column} ADD GENERATED BY DEFAULT AS IDENTITY"
                : $"ALTER TABLE {table} ALTER COLUMN {column} DROP IDENTITY IF EXISTS";
        }

        if (NormalizeDefault(source.Default) != NormalizeDefault(target.Default))
        {
            yield return source.Default is { } value ? $"ALTER TABLE {table} ALTER COLUMN {column} SET DEFAULT {value}" : $"ALTER TABLE {table} ALTER COLUMN {column} DROP DEFAULT";
        }
    }
}

internal sealed partial class MySqlDialect : SchemaDialect
{
    public override bool Transactional => false;

    // MySQL commits each DDL statement by itself: there's no transaction to begin.
    public override string Prologue => "-- MySQL commits each statement that changes the schema on its own: a failed statement leaves the ones before it done.\n\n";

    public override string Epilogue => string.Empty;

    public override string Quote(string identifier) => "`" + identifier.Replace("`", "``", StringComparison.Ordinal) + "`";

    public override string NormalizeType(string type) => IntWidth().Replace(base.NormalizeType(type), m => m.Groups[1].Value == "tinyint" && m.Groups[2].Value == "1" ? m.Value : m.Groups[1].Value);

    [GeneratedRegex(@"^(tinyint|smallint|mediumint|int|bigint)\((\d+)\)")]
    private static partial Regex IntWidth();

    public override string Column(DbColumnInfo column) =>
        $"{Quote(column.Name)} {column.Type}{(column.Nullable ? " NULL" : " NOT NULL")}{(column.Default is { } value ? " DEFAULT " + Default(column.Type, value) : string.Empty)}{(column.IsIdentity ? " AUTO_INCREMENT" : string.Empty)}";

    /// <summary>MySQL's catalog gives a text default without its quotes (<c>abc</c>), MariaDB's with them.</summary>
    private static string Default(string type, string value)
    {
        if (value.StartsWith('\'') || value.StartsWith('(') || value.Equals("NULL", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("CURRENT_TIMESTAMP", StringComparison.OrdinalIgnoreCase) || value.StartsWith("current_timestamp", StringComparison.Ordinal))
        {
            return value;
        }

        return Family(type) is "integer" or "decimal" or "float" or "boolean" && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
            ? value
            : "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    public override IEnumerable<string> AlterColumn(string table, DbColumnInfo source, DbColumnInfo target) => [$"ALTER TABLE {table} MODIFY COLUMN {Column(source)}"];

    public override string DropKey(string table, DbKeyInfo key) => key.Kind switch
    {
        "primary" => $"ALTER TABLE {table} DROP PRIMARY KEY",
        "foreign" => $"ALTER TABLE {table} DROP FOREIGN KEY {Quote(key.Name)}",
        _ => $"ALTER TABLE {table} DROP INDEX {Quote(key.Name)}",
    };

    public override string KeyClause(DbKeyInfo key) =>
        key.Kind == "primary" ? "PRIMARY KEY " + Columns(key.Columns) : base.KeyClause(key);

    public override string DropIndex(string table, string? schema, DbIndexInfo index) => $"DROP INDEX {Quote(index.Name)} ON {table}";
}

internal sealed partial class SqliteDialect : SchemaDialect
{
    // Foreign keys are off while tables are rebuilt (SQLite's own steps for changing a table): its pragma does nothing
    // inside a transaction, so it's set before it begins.
    public override string Prologue => "PRAGMA foreign_keys = OFF;\nBEGIN TRANSACTION;\n\n";

    public override string Epilogue => "COMMIT;\nPRAGMA foreign_keys = ON;\n";

    public override bool InlineForeignKeys => true;

    public override bool ComparesIdentity => false;

    public override string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    public override string NormalizeType(string type) => base.NormalizeType(type) is "int" ? "integer" : base.NormalizeType(type);

    public override string Column(DbColumnInfo column) =>
        $"{Quote(column.Name)} {column.Type}{(column.Nullable ? string.Empty : " NOT NULL")}{(column.Default is { } value ? " DEFAULT " + value : string.Empty)}";

    public override IEnumerable<string> AlterColumn(string table, DbColumnInfo source, DbColumnInfo target) => [];

    /// <summary>A key unnamed in its table's SQL has a name of SQLite's own (<c>sqlite_autoindex_…</c>), which SQLite won't take back.</summary>
    public override string KeyClause(DbKeyInfo key) =>
        base.KeyClause(key.Name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase) ? key with { Name = string.Empty } : key);

    public override string DropRoutine(string kind, string name, string? definition) => "DROP VIEW " + name;

    /// <summary>SQLite adds a column that can be null or has a default, and that's in no key; anything else rebuilds.</summary>
    public override bool NeedsRebuild(TableChange change) =>
        change.DroppedColumns.Count > 0 || change.ChangedColumns.Count > 0
        || change.AddedKeys.Count > 0 || change.DroppedKeys.Count > 0
        || change.AddedColumns.Any(c => !c.Nullable && c.Default is null);
}

internal sealed class DuckDbDialect : SchemaDialect
{
    public override bool InlineForeignKeys => true;

    public override string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    public override string NormalizeType(string type) => base.NormalizeType(type) switch
    {
        "int" or "int4" => "integer",
        "int8" => "bigint",
        "string" or "text" => "varchar",
        var other => other,
    };

    public override string Column(DbColumnInfo column) =>
        $"{Quote(column.Name)} {column.Type}{(column.Nullable ? string.Empty : " NOT NULL")}{(column.Default is { } value ? " DEFAULT " + value : string.Empty)}";

    public override IEnumerable<string> AlterColumn(string table, DbColumnInfo source, DbColumnInfo target)
    {
        var column = Quote(source.Name);
        if (NormalizeType(source.Type) != NormalizeType(target.Type))
        {
            yield return $"ALTER TABLE {table} ALTER COLUMN {column} TYPE {source.Type}";
        }

        if (source.Nullable != target.Nullable)
        {
            yield return $"ALTER TABLE {table} ALTER COLUMN {column} {(source.Nullable ? "DROP" : "SET")} NOT NULL";
        }

        if (NormalizeDefault(source.Default) != NormalizeDefault(target.Default))
        {
            yield return source.Default is { } value ? $"ALTER TABLE {table} ALTER COLUMN {column} SET DEFAULT {value}" : $"ALTER TABLE {table} ALTER COLUMN {column} DROP DEFAULT";
        }
    }

    public override string DropRoutine(string kind, string name, string? definition) => kind switch
    {
        DbObjectKinds.View => "DROP VIEW " + name,
        _ when definition?.Contains("AS TABLE", StringComparison.OrdinalIgnoreCase) == true => "DROP MACRO TABLE " + name,
        _ => "DROP MACRO " + name,
    };

    /// <summary>DuckDB changes no key in place, and a column in a key or an index can't be changed or dropped.</summary>
    public override bool NeedsRebuild(TableChange change)
    {
        if (change.AddedKeys.Count > 0 || change.DroppedKeys.Count > 0)
        {
            return true;
        }

        var touched = change.DroppedColumns.Select(c => c.Name).Concat(change.ChangedColumns.Select(c => c.Target.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return change.Target.Keys.Any(k => k.Columns.Any(touched.Contains)) || change.Target.Indexes.Any(i => i.Columns.Any(touched.Contains));
    }
}
