using System.Xml.Linq;
using Codalus.Data.Protocol;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Codalus.Data.Host.Schema;

/// <summary>
/// A SQL Server database project's schema (M70d): its <c>.sql</c> files read with ScriptDom (MIT, ADR 0038) into the
/// objects a database's catalog would list. An SDK-style project builds every <c>.sql</c> file under its folder but
/// <c>bin</c> and <c>obj</c>, less the ones it removes or marks as pre- or post-deployment scripts; an older project
/// lists its files as <c>Build</c> items. Objects without a schema are in <c>dbo</c>.
/// </summary>
internal static class SqlProject
{
    public const string DefaultSchema = "dbo";

    public static async Task<SchemaSnapshot> ReadAsync(string project, CancellationToken cancellationToken)
    {
        if (!File.Exists(project))
        {
            throw new FileNotFoundException($"The database project {project} doesn't exist.", project);
        }

        var files = Files(project);
        var reader = new Reader();
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            reader.Read(Path.GetRelativePath(Path.GetDirectoryName(project)!, file), await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false));
        }

        return new SchemaSnapshot(DataEngines.SqlServer, Path.GetFileName(project), DefaultSchema, reader.Objects(), reader.Definitions, reader.Warnings);
    }

    /// <summary>Reads files' text: what <see cref="ReadAsync"/> does after finding them, for tests.</summary>
    public static SchemaSnapshot Read(string name, IEnumerable<(string Path, string Text)> files)
    {
        var reader = new Reader();
        foreach (var (path, text) in files)
        {
            reader.Read(path, text);
        }

        return new SchemaSnapshot(DataEngines.SqlServer, name, DefaultSchema, reader.Objects(), reader.Definitions, reader.Warnings);
    }

    /// <summary>The project's <c>.sql</c> files that build its schema.</summary>
    public static IReadOnlyList<string> Files(string project)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(project))!;
        var xml = XDocument.Load(project);
        var items = xml.Descendants().Where(e => e.Parent?.Name.LocalName == "ItemGroup").ToList();
        string Full(string include) => Path.GetFullPath(Path.Combine(folder, include.Replace('\\', Path.DirectorySeparatorChar)));

        var listed = items.Where(e => e.Name.LocalName == "Build" && e.Attribute("Include") is not null).Select(e => Full(e.Attribute("Include")!.Value)).ToList();
        var excluded = items.Where(e => e.Name.LocalName is "PreDeploy" or "PostDeploy" or "None" or "Content" or "RefactorLog")
            .Select(e => e.Attribute("Include")?.Value)
            .Concat(items.Where(e => e.Name.LocalName == "Build").Select(e => e.Attribute("Remove")?.Value))
            .OfType<string>()
            .SelectMany(v => v.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToList();

        IEnumerable<string> candidates = listed.Count > 0 && xml.Root?.Attribute("Sdk") is null
            ? listed.Where(f => f.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) && File.Exists(f))
            : Directory.EnumerateFiles(folder, "*.sql", SearchOption.AllDirectories)
                .Where(f => Path.GetRelativePath(folder, f).Split(Path.DirectorySeparatorChar) is [var top, _, ..] ? top is not ("bin" or "obj") : true);
        return [.. candidates.Where(f => !excluded.Any(pattern => Matches(folder, pattern, f))).Order(StringComparer.Ordinal)];
    }

    /// <summary>A project item's path, or a folder's <c>**</c> pattern (<c>Scripts\**</c>, <c>Scripts\**\*.sql</c>).</summary>
    private static bool Matches(string folder, string pattern, string file)
    {
        var normalized = pattern.Replace('\\', '/');
        var relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
        var star = normalized.IndexOf('*', StringComparison.Ordinal);
        if (star < 0)
        {
            return string.Equals(normalized, relative, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        var prefix = normalized[..star];
        var suffix = normalized.EndsWith("*.sql", StringComparison.OrdinalIgnoreCase) ? ".sql" : string.Empty;
        return relative.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && relative.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Reader
    {
        private readonly Dictionary<string, Table> _tables = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<DbObjectInfo> _routines = [];

        public Dictionary<string, string> Definitions { get; } = new(StringComparer.Ordinal);

        public List<string> Warnings { get; } = [];

        public void Read(string path, string text)
        {
            var parser = new TSql170Parser(initialQuotedIdentifiers: true);
            var fragment = parser.Parse(new StringReader(text), out var errors);
            if (errors.Count > 0)
            {
                Warnings.Add($"{path}({errors[0].Line},{errors[0].Column}): {errors[0].Message}");
                return;
            }

            foreach (var statement in ((TSqlScript)fragment).Batches.SelectMany(b => b.Statements))
            {
                switch (statement)
                {
                    case CreateTableStatement create:
                        AddTable(create);
                        break;
                    case AlterTableAddTableElementStatement alter when Find(alter.SchemaObjectName) is { } table:
                        AddConstraints(table, alter.Definition);
                        break;
                    case CreateIndexStatement index when Find(index.OnName) is { } table:
                        table.Indexes.Add(new DbIndexInfo(index.Name.Value, [.. index.Columns.Select(Column)], index.Unique));
                        break;
                    case ViewStatementBody view when view is not AlterViewStatement:
                        AddRoutine(view.SchemaObjectName, DbObjectKinds.View, statement, text);
                        break;
                    case ProcedureStatementBody procedure when procedure is not AlterProcedureStatement:
                        AddRoutine(procedure.ProcedureReference.Name, DbObjectKinds.Procedure, statement, text);
                        break;
                    case FunctionStatementBody function when function is not AlterFunctionStatement:
                        AddRoutine(function.Name, DbObjectKinds.Function, statement, text);
                        break;
                }
            }
        }

        public DbObjectInfo[] Objects() =>
        [
            .. _tables.Values.Select(t => new DbObjectInfo(
                t.Schema,
                t.Name,
                DbObjectKinds.Table,
                [.. t.Columns.Select(c => c with { IsKey = t.PrimaryKey.Contains(c.Name, StringComparer.OrdinalIgnoreCase), Nullable = c.Nullable && !t.PrimaryKey.Contains(c.Name, StringComparer.OrdinalIgnoreCase) })],
                [.. t.Keys],
                [.. t.Indexes])),
            .. _routines,
        ];

        private static string Schema(SchemaObjectName name) => name.SchemaIdentifier?.Value ?? DefaultSchema;

        private Table? Find(SchemaObjectName name) => _tables.GetValueOrDefault(Schema(name) + "." + name.BaseIdentifier.Value);

        private void AddTable(CreateTableStatement create)
        {
            var table = new Table(Schema(create.SchemaObjectName), create.SchemaObjectName.BaseIdentifier.Value);
            _tables[table.Schema + "." + table.Name] = table;
            if (create.Definition is null)
            {
                return;
            }

            foreach (var column in create.Definition.ColumnDefinitions)
            {
                var name = column.ColumnIdentifier.Value;
                var nullable = column.Constraints.OfType<NullableConstraintDefinition>().FirstOrDefault()?.Nullable ?? true;
                var type = column.DataType is null ? "computed" : TypeText(column.DataType);
                table.Columns.Add(new DbColumnInfo(name, type, nullable && column.IdentityOptions is null, false, column.IdentityOptions is not null, column.DefaultConstraint?.Expression is { } expression ? Text(expression) : null));
                foreach (var constraint in column.Constraints)
                {
                    switch (constraint)
                    {
                        case UniqueConstraintDefinition unique:
                            AddKey(table, unique.IsPrimaryKey ? "primary" : "unique", unique.ConstraintIdentifier, [name]);
                            break;
                        case ForeignKeyConstraintDefinition foreign:
                            table.Keys.Add(new DbKeyInfo(foreign.ConstraintIdentifier?.Value ?? string.Empty, "foreign", [name], Schema(foreign.ReferenceTableName), foreign.ReferenceTableName.BaseIdentifier.Value, [.. foreign.ReferencedTableColumns.Select(c => c.Value)]));
                            break;
                    }
                }

                if (column.Index is { } inline)
                {
                    table.Indexes.Add(new DbIndexInfo(inline.Name.Value, [name], inline.Unique));
                }
            }

            AddConstraints(table, create.Definition);
            foreach (var index in create.Definition.Indexes)
            {
                table.Indexes.Add(new DbIndexInfo(index.Name.Value, [.. index.Columns.Select(Column)], index.Unique));
            }
        }

        private static void AddConstraints(Table table, TableDefinition definition)
        {
            foreach (var constraint in definition.TableConstraints)
            {
                switch (constraint)
                {
                    case UniqueConstraintDefinition unique:
                        AddKey(table, unique.IsPrimaryKey ? "primary" : "unique", unique.ConstraintIdentifier, [.. unique.Columns.Select(Column)]);
                        break;
                    case ForeignKeyConstraintDefinition foreign:
                        table.Keys.Add(new DbKeyInfo(foreign.ConstraintIdentifier?.Value ?? string.Empty, "foreign", [.. foreign.Columns.Select(c => c.Value)], Schema(foreign.ReferenceTableName), foreign.ReferenceTableName.BaseIdentifier.Value, [.. foreign.ReferencedTableColumns.Select(c => c.Value)]));
                        break;
                }
            }
        }

        private static void AddKey(Table table, string kind, Identifier? name, string[] columns)
        {
            table.Keys.Add(new DbKeyInfo(name?.Value ?? string.Empty, kind, columns));
            if (kind == "primary")
            {
                table.PrimaryKey = columns;
            }
        }

        private void AddRoutine(SchemaObjectName name, string kind, TSqlStatement statement, string text)
        {
            var schema = Schema(name);
            _routines.Add(new DbObjectInfo(schema, name.BaseIdentifier.Value, kind, [], [], []));
            Definitions[SchemaSnapshot.Key(schema, name.BaseIdentifier.Value)] = text.Substring(statement.StartOffset, statement.FragmentLength);
        }

        private static string Column(ColumnWithSortOrder column) => column.Column.MultiPartIdentifier.Identifiers[^1].Value;

        private static string TypeText(DataTypeReference type)
        {
            var name = type.Name.BaseIdentifier.Value.ToLowerInvariant();
            return type is ParameterizedDataTypeReference { Parameters.Count: > 0 } sized
                ? $"{name}({string.Join(',', sized.Parameters.Select(p => p is MaxLiteral ? "max" : p.Value))})"
                : name;
        }

        private static string Text(TSqlFragment fragment) =>
            string.Concat(fragment.ScriptTokenStream.Skip(fragment.FirstTokenIndex).Take(fragment.LastTokenIndex - fragment.FirstTokenIndex + 1).Select(t => t.Text));
    }

    private sealed class Table(string schema, string name)
    {
        public string Schema { get; } = schema;

        public string Name { get; } = name;

        public List<DbColumnInfo> Columns { get; } = [];

        public List<DbKeyInfo> Keys { get; } = [];

        public List<DbIndexInfo> Indexes { get; } = [];

        public string[] PrimaryKey { get; set; } = [];
    }
}
