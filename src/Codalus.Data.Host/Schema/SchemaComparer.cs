using System.Text.RegularExpressions;
using Codalus.Data.Protocol;

namespace Codalus.Data.Host.Schema;

/// <summary>
/// Compares two schemas object by object (M70d, ADR 0133) and writes, for each difference, the statements that bring
/// the target to the source in the target engine's DDL. Objects match by kind, schema and name, case ignored; an
/// object in either side's default schema matches one in the other's. Keys match by what they are (their kind, columns
/// and what they reference), not by name, as an unnamed key gets a name of the server's; indexes match by name, and
/// the indexes behind keys are left to the keys. Across engines the compare is a report: types compare by family
/// (<see cref="SchemaDialect.Family"/>), defaults and definitions aren't compared, and there's no script.
/// </summary>
internal static partial class SchemaComparer
{
    private const string Rebuilt = "__codalus_new_";

    public static SchemaCompareResult Compare(SchemaSnapshot source, SchemaSnapshot target, bool targetIsDatabase = true)
    {
        var crossEngine = source.Engine != target.Engine;
        var dialect = SchemaDialect.For(target.Engine);
        var scripted = !crossEngine && dialect.Scripted && targetIsDatabase;
        var context = new Context(source, target, dialect, crossEngine, scripted);
        var sources = source.Objects.ToDictionary(o => context.Identity(o, source), o => o);
        var targets = target.Objects.ToDictionary(o => context.Identity(o, target), o => o);

        var differences = new List<SchemaDifference>();
        foreach (var (identity, item) in sources)
        {
            if (!targets.TryGetValue(identity, out var other))
            {
                differences.Add(context.Create(item));
            }
            else if (context.Change(item, other) is { } change)
            {
                differences.Add(change);
            }
        }

        differences.AddRange(targets.Where(t => !sources.ContainsKey(t.Key)).Select(t => context.Drop(t.Value)));
        return new SchemaCompareResult(
            source.Engine,
            target.Engine,
            source.Name,
            target.Name,
            scripted,
            [.. Order(differences, source)],
            [.. source.Warnings, .. target.Warnings],
            scripted ? dialect.Prologue : string.Empty,
            scripted ? dialect.Separator : "\n",
            scripted ? dialect.Epilogue : string.Empty);
    }

    /// <summary>
    /// Tables before views and routines; tables a created table references before it (DuckDB checks a foreign key's
    /// table when the table is created); views after the views their definitions name.
    /// </summary>
    private static IEnumerable<SchemaDifference> Order(List<SchemaDifference> differences, SchemaSnapshot source)
    {
        var tables = differences.Where(d => d.Kind == DbObjectKinds.Table).ToList();
        var references = source.Objects.Where(o => o.Kind == DbObjectKinds.Table).ToDictionary(
            o => o.Name.ToLowerInvariant(),
            o => o.Keys.Where(k => k.Kind == "foreign" && k.ReferencedTable is not null).Select(k => k.ReferencedTable!.ToLowerInvariant()).ToHashSet(),
            StringComparer.Ordinal);
        foreach (var table in Topological(tables, d => references.GetValueOrDefault(d.Name.ToLowerInvariant()) ?? []))
        {
            yield return table;
        }

        var views = differences.Where(d => d.Kind == DbObjectKinds.View).ToList();
        foreach (var view in Topological(views, d => views.Where(v => v != d && Mentions(d.SourceDefinition ?? string.Empty, v.Name)).Select(v => v.Name.ToLowerInvariant()).ToHashSet()))
        {
            yield return view;
        }

        foreach (var routine in differences.Where(d => d.Kind is not (DbObjectKinds.Table or DbObjectKinds.View)))
        {
            yield return routine;
        }
    }

    private static List<SchemaDifference> Topological(List<SchemaDifference> items, Func<SchemaDifference, HashSet<string>> dependsOn)
    {
        var byName = items.GroupBy(i => i.Name.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var done = new HashSet<SchemaDifference>();
        var visiting = new HashSet<SchemaDifference>();
        var ordered = new List<SchemaDifference>();
        void Visit(SchemaDifference item)
        {
            if (done.Contains(item) || !visiting.Add(item))
            {
                return;
            }

            foreach (var name in dependsOn(item))
            {
                foreach (var dependency in byName.GetValueOrDefault(name) ?? [])
                {
                    Visit(dependency);
                }
            }

            visiting.Remove(item);
            done.Add(item);
            ordered.Add(item);
        }

        foreach (var item in items)
        {
            Visit(item);
        }

        return ordered;
    }

    /// <summary>Whether a definition names an object (a whole word, quoted or not).</summary>
    internal static bool Mentions(string definition, string name) =>
        Regex.IsMatch(definition, @"(?<![\w$])" + Regex.Escape(name) + @"(?![\w$])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private sealed class Context(SchemaSnapshot source, SchemaSnapshot target, SchemaDialect dialect, bool crossEngine, bool scripted)
    {
        private readonly SchemaDialect _sourceDialect = SchemaDialect.For(source.Engine);
        private readonly SchemaDialect _targetDialect = dialect;

        /// <summary>An object's identity: its kind, then its schema (empty for its side's default) and name, case ignored.</summary>
        public string Identity(DbObjectInfo item, SchemaSnapshot side) => Group(item.Kind) + "\u001f" + SchemaKey(item.Schema, side) + "\u001f" + item.Name.ToLowerInvariant();

        private static string Group(string kind) => kind is DbObjectKinds.Procedure or DbObjectKinds.Function ? "routine" : kind;

        private static string SchemaKey(string? schema, SchemaSnapshot side) =>
            schema is null || string.Equals(schema, side.DefaultSchema, StringComparison.OrdinalIgnoreCase) ? string.Empty : schema.ToLowerInvariant();

        /// <summary>The schema an object of the source is written in, in the target: the target's default for the source's.</summary>
        private string? TargetSchema(string? sourceSchema) => SchemaKey(sourceSchema, source) is { Length: > 0 } ? sourceSchema : target.DefaultSchema;

        private string TargetName(string? schema, string name) => _targetDialect.Name(schema, name);

        private static string Id(DbObjectInfo item) => item.Kind + ":" + item.QualifiedName;

        // ------------------------------------------------------------------ created and dropped

        public SchemaDifference Create(DbObjectInfo item)
        {
            var schema = TargetSchema(item.Schema);
            var definition = Definition(item, source, _sourceDialect);
            var script = new List<SchemaStatement>();
            if (scripted)
            {
                if (item.Kind == DbObjectKinds.Table)
                {
                    script.Add(new(SchemaPhases.Tables, _targetDialect.CreateTable(schema, item, _targetDialect.InlineForeignKeys, TargetSchema)));
                    script.AddRange(item.Indexes.Where(i => !BehindKey(i, item)).Select(i => new SchemaStatement(SchemaPhases.Indexes, _targetDialect.CreateIndex(TargetName(schema, item.Name), schema, i))));
                    if (!_targetDialect.InlineForeignKeys)
                    {
                        script.AddRange(item.Keys.Where(k => k.Kind == "foreign").Select(k => new SchemaStatement(SchemaPhases.ForeignKeys, _targetDialect.AddForeignKey(TargetName(schema, item.Name), k, TargetSchema(k.ReferencedSchema)))));
                    }
                }
                else if (source.Definition(item) is { } text)
                {
                    script.Add(new(SchemaPhases.Routines, SchemaDialect.Statement(text)));
                }
            }

            return new SchemaDifference(Id(item), item.Kind, item.Schema, item.Name, SchemaChanges.Create, [], definition, null, [.. script]);
        }

        public SchemaDifference Drop(DbObjectInfo item)
        {
            var name = TargetName(item.Schema, item.Name);
            var script = new List<SchemaStatement>();
            if (scripted)
            {
                if (item.Kind == DbObjectKinds.Table)
                {
                    // Other tables' foreign keys to it go first, or the table can't be dropped.
                    script.AddRange(ReferencesTo(item).Select(r => new SchemaStatement(SchemaPhases.DropForeignKeys, _targetDialect.DropKey(TargetName(r.Table.Schema, r.Table.Name), r.Key))));
                    script.Add(new(SchemaPhases.DropTables, _targetDialect.DropTable(name)));
                }
                else
                {
                    script.Add(new(SchemaPhases.DropRoutines, _targetDialect.DropRoutine(item.Kind, name, target.Definition(item))));
                }
            }

            return new SchemaDifference(Id(item), item.Kind, item.Schema, item.Name, SchemaChanges.Drop, [], null, Definition(item, target, _targetDialect), [.. script]);
        }

        /// <summary>The target's foreign keys, on other tables, that reference a table.</summary>
        private IEnumerable<(DbObjectInfo Table, DbKeyInfo Key)> ReferencesTo(DbObjectInfo table) =>
            target.Objects.Where(o => o.Kind == DbObjectKinds.Table && o != table)
                .SelectMany(o => o.Keys.Where(k => k.Kind == "foreign" && References(k, table, target)).Select(k => (o, k)));

        private static bool References(DbKeyInfo key, DbObjectInfo table, SchemaSnapshot side) =>
            string.Equals(key.ReferencedTable, table.Name, StringComparison.OrdinalIgnoreCase) && SchemaKey(key.ReferencedSchema, side) == SchemaKey(table.Schema, side);

        // ------------------------------------------------------------------ changed

        public SchemaDifference? Change(DbObjectInfo item, DbObjectInfo other)
        {
            if (item.Kind != DbObjectKinds.Table)
            {
                var sourceText = source.Definition(item);
                var targetText = target.Definition(other);
                if (item.Kind == other.Kind
                    && (crossEngine || sourceText is null || targetText is null || SchemaDialect.NormalizeDefinition(sourceText) == SchemaDialect.NormalizeDefinition(targetText)))
                {
                    return null;
                }

                var name = TargetName(other.Schema, other.Name);
                SchemaStatement[] script = scripted && sourceText is not null
                    ? [new(SchemaPhases.DropRoutines, _targetDialect.DropRoutine(other.Kind, name, targetText)), new(SchemaPhases.Routines, SchemaDialect.Statement(sourceText))]
                    : [];
                return new SchemaDifference(Id(item), item.Kind, item.Schema, item.Name, SchemaChanges.Change, [], sourceText, targetText, script);
            }

            var change = new TableChange(item, other, TargetName(other.Schema, other.Name), other.Schema);
            var details = new List<SchemaDetail>();
            CompareColumns(change, details);
            CompareKeys(change, details);
            CompareIndexes(change, details);
            if (change.IsEmpty)
            {
                return null;
            }

            return new SchemaDifference(Id(item), item.Kind, item.Schema, item.Name, SchemaChanges.Change, [.. details], Definition(item, source, _sourceDialect), Definition(other, target, _targetDialect), scripted ? [.. Alter(change)] : []);
        }

        private void CompareColumns(TableChange change, List<SchemaDetail> details)
        {
            var targetColumns = change.Target.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var column in change.Source.Columns)
            {
                if (!targetColumns.TryGetValue(column.Name, out var existing))
                {
                    change.AddedColumns.Add(column);
                    details.Add(new(SchemaParts.Column, column.Name, SchemaChanges.Create, SchemaDialect.Describe(column), null));
                }
                else if (!SameColumn(column, existing))
                {
                    change.ChangedColumns.Add((column, existing));
                    details.Add(new(SchemaParts.Column, column.Name, SchemaChanges.Change, SchemaDialect.Describe(column), SchemaDialect.Describe(existing)));
                }
            }

            var sourceNames = change.Source.Columns.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var column in change.Target.Columns.Where(c => !sourceNames.Contains(c.Name)))
            {
                change.DroppedColumns.Add(column);
                details.Add(new(SchemaParts.Column, column.Name, SchemaChanges.Drop, null, SchemaDialect.Describe(column)));
            }
        }

        private bool SameColumn(DbColumnInfo column, DbColumnInfo other)
        {
            if (crossEngine)
            {
                return SchemaDialect.Family(column.Type) == SchemaDialect.Family(other.Type) && column.Nullable == other.Nullable;
            }

            return _targetDialect.NormalizeType(column.Type) == _targetDialect.NormalizeType(other.Type)
                && column.Nullable == other.Nullable
                && (!_targetDialect.ComparesIdentity || column.IsIdentity == other.IsIdentity)
                && ((column.IsIdentity && other.IsIdentity) || SchemaDialect.NormalizeDefault(column.Default) == SchemaDialect.NormalizeDefault(other.Default));
        }

        private void CompareKeys(TableChange change, List<SchemaDetail> details)
        {
            var sourceKeys = change.Source.Keys.ToLookup(k => Shape(k, change.Source, source));
            var targetKeys = change.Target.Keys.ToLookup(k => Shape(k, change.Target, target));
            foreach (var key in change.Source.Keys.Where(k => !targetKeys.Contains(Shape(k, change.Source, source))))
            {
                change.AddedKeys.Add(key);
                details.Add(new(Part(key), key.Name, SchemaChanges.Create, SchemaDialect.Describe(key), null));
            }

            foreach (var key in change.Target.Keys.Where(k => !sourceKeys.Contains(Shape(k, change.Target, target))))
            {
                change.DroppedKeys.Add(key);
                details.Add(new(Part(key), key.Name, SchemaChanges.Drop, null, SchemaDialect.Describe(key)));
            }
        }

        private static string Part(DbKeyInfo key) => key.Kind switch
        {
            "primary" => SchemaParts.PrimaryKey,
            "foreign" => SchemaParts.ForeignKey,
            _ => SchemaParts.UniqueKey,
        };

        /// <summary>What a key is, whatever its name: its kind, its columns, and for a foreign key what it references.</summary>
        private static string Shape(DbKeyInfo key, DbObjectInfo table, SchemaSnapshot side)
        {
            var columns = string.Join(",", key.Columns).ToLowerInvariant();
            if (key.Kind != "foreign")
            {
                return key.Kind + ":" + columns;
            }

            // SQLite's foreign key to a table's primary key may leave the referenced columns out.
            var referenced = key.ReferencedColumns is { Length: > 0 } list && list.All(c => c.Length > 0)
                ? list
                : side.Objects.FirstOrDefault(o => o.Kind == DbObjectKinds.Table && string.Equals(o.Name, key.ReferencedTable, StringComparison.OrdinalIgnoreCase))
                    ?.Keys.FirstOrDefault(k => k.Kind == "primary")?.Columns ?? [];
            return "foreign:" + columns + ">" + SchemaKey(key.ReferencedSchema ?? table.Schema, side) + "." + key.ReferencedTable?.ToLowerInvariant() + ":" + string.Join(",", referenced).ToLowerInvariant();
        }

        private void CompareIndexes(TableChange change, List<SchemaDetail> details)
        {
            var sourceIndexes = change.Source.Indexes.Where(i => !BehindKey(i, change.Source)).ToList();
            var targetIndexes = change.Target.Indexes.Where(i => !BehindKey(i, change.Target)).ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var index in sourceIndexes)
            {
                if (!targetIndexes.TryGetValue(index.Name, out var existing))
                {
                    change.AddedIndexes.Add(index);
                    details.Add(new(SchemaParts.Index, index.Name, SchemaChanges.Create, SchemaDialect.Describe(index), null));
                }
                else if (index.IsUnique != existing.IsUnique || !index.Columns.SequenceEqual(existing.Columns, StringComparer.OrdinalIgnoreCase))
                {
                    change.DroppedIndexes.Add(existing);
                    change.AddedIndexes.Add(index);
                    details.Add(new(SchemaParts.Index, index.Name, SchemaChanges.Change, SchemaDialect.Describe(index), SchemaDialect.Describe(existing)));
                }
            }

            var names = sourceIndexes.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var index in targetIndexes.Values.Where(i => !names.Contains(i.Name)))
            {
                change.DroppedIndexes.Add(index);
                details.Add(new(SchemaParts.Index, index.Name, SchemaChanges.Drop, null, SchemaDialect.Describe(index)));
            }
        }

        /// <summary>An index a key made (named as the key, or SQLite's automatic one), which the key stands for.</summary>
        private static bool BehindKey(DbIndexInfo index, DbObjectInfo table) =>
            index.Name.StartsWith("sqlite_autoindex_", StringComparison.OrdinalIgnoreCase)
            || table.Keys.Any(k => string.Equals(k.Name, index.Name, StringComparison.OrdinalIgnoreCase));

        // ------------------------------------------------------------------ the statements

        private IEnumerable<SchemaStatement> Alter(TableChange change)
        {
            var schema = change.Schema;
            if (_targetDialect.NeedsRebuild(change))
            {
                foreach (var statement in Rebuild(change))
                {
                    yield return statement;
                }

                yield break;
            }

            // SQL Server changes no column that a key or an index holds: they're dropped and made again around it.
            var touched = change.DroppedColumns.Select(c => c.Name).Concat(change.ChangedColumns.Select(c => c.Target.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var droppedKeys = change.DroppedKeys.ToList();
            var addedKeys = change.AddedKeys.ToList();
            var droppedIndexes = change.DroppedIndexes.ToList();
            var addedIndexes = change.AddedIndexes.ToList();
            if (_targetDialect.ColumnChangeDropsDependents && touched.Count > 0)
            {
                foreach (var key in change.Target.Keys.Where(k => k.Columns.Any(touched.Contains) && !droppedKeys.Contains(k)))
                {
                    droppedKeys.Add(key);
                    if (change.Source.Keys.FirstOrDefault(k => Shape(k, change.Source, source) == Shape(key, change.Target, target)) is { } again && !addedKeys.Contains(again))
                    {
                        addedKeys.Add(again);
                    }
                }

                foreach (var index in change.Target.Indexes.Where(i => i.Columns.Any(touched.Contains) && !BehindKey(i, change.Target) && !droppedIndexes.Contains(i)))
                {
                    droppedIndexes.Add(index);
                    if (change.Source.Indexes.FirstOrDefault(i => string.Equals(i.Name, index.Name, StringComparison.OrdinalIgnoreCase)) is { } again && !addedIndexes.Contains(again))
                    {
                        addedIndexes.Add(again);
                    }
                }
            }

            // A primary or unique key that's dropped takes the other tables' foreign keys to it first; they come back
            // after it where the source has them.
            foreach (var key in droppedKeys.Where(k => k.Kind is "primary" or "unique"))
            {
                foreach (var (table, foreign) in ReferencesTo(change.Target).Where(r => r.Key.ReferencedColumns is null || r.Key.ReferencedColumns.SequenceEqual(key.Columns, StringComparer.OrdinalIgnoreCase)))
                {
                    yield return new(SchemaPhases.DropForeignKeys, _targetDialect.DropKey(TargetName(table.Schema, table.Name), foreign));
                    if (SourceTable(table) is { } sourceTable && sourceTable.Keys.FirstOrDefault(k => Shape(k, sourceTable, source) == Shape(foreign, table, target)) is { } again)
                    {
                        yield return new(SchemaPhases.ForeignKeys, _targetDialect.AddForeignKey(TargetName(table.Schema, table.Name), again, TargetSchema(again.ReferencedSchema)));
                    }
                }
            }

            foreach (var key in droppedKeys)
            {
                yield return new(key.Kind == "foreign" ? SchemaPhases.DropForeignKeys : SchemaPhases.DropKeysAndIndexes, _targetDialect.DropKey(change.Table, key));
            }

            foreach (var index in droppedIndexes)
            {
                yield return new(SchemaPhases.DropKeysAndIndexes, _targetDialect.DropIndex(change.Table, schema, index));
            }

            foreach (var column in change.DroppedColumns)
            {
                foreach (var statement in _targetDialect.DropColumn(change.Table, column))
                {
                    yield return new(SchemaPhases.Tables, statement);
                }
            }

            foreach (var column in change.AddedColumns)
            {
                yield return new(SchemaPhases.Tables, _targetDialect.AddColumn(change.Table, column));
            }

            foreach (var (sourceColumn, targetColumn) in change.ChangedColumns)
            {
                foreach (var statement in _targetDialect.AlterColumn(change.Table, sourceColumn, targetColumn))
                {
                    yield return new(SchemaPhases.Tables, statement);
                }
            }

            foreach (var key in addedKeys.Where(k => k.Kind != "foreign"))
            {
                yield return new(SchemaPhases.Keys, _targetDialect.AddKey(change.Table, key));
            }

            foreach (var index in addedIndexes)
            {
                yield return new(SchemaPhases.Indexes, _targetDialect.CreateIndex(change.Table, schema, index));
            }

            foreach (var key in addedKeys.Where(k => k.Kind == "foreign"))
            {
                yield return new(SchemaPhases.ForeignKeys, _targetDialect.AddForeignKey(change.Table, key, TargetSchema(key.ReferencedSchema)));
            }
        }

        private DbObjectInfo? SourceTable(DbObjectInfo table) =>
            source.Objects.FirstOrDefault(o => o.Kind == DbObjectKinds.Table && Identity(o, source) == Identity(table, target));

        /// <summary>
        /// A table made anew as the source has it: created under another name, the rows of the columns both have copied,
        /// the old table dropped and the new one renamed; then its indexes. SQLite checks views when a table is renamed,
        /// so the views that name the table are dropped first and made again after.
        /// </summary>
        private IEnumerable<SchemaStatement> Rebuild(TableChange change)
        {
            var schema = change.Schema;
            var views = _targetDialect is SqliteDialect
                ? target.Objects.Where(o => o.Kind == DbObjectKinds.View && target.Definition(o) is { } text && Mentions(text, change.Target.Name)).ToList()
                : [];
            foreach (var view in views)
            {
                yield return new(SchemaPhases.DropRoutines, _targetDialect.DropRoutine(DbObjectKinds.View, TargetName(view.Schema, view.Name), null));
            }

            var temporary = Rebuilt + change.Target.Name;
            var common = change.Source.Columns.Where(c => change.Target.Columns.Any(t => string.Equals(t.Name, c.Name, StringComparison.OrdinalIgnoreCase))).Select(c => _targetDialect.Quote(c.Name)).ToList();
            yield return new(SchemaPhases.Tables, _targetDialect.CreateTable(schema, change.Source with { Name = temporary }, _targetDialect.InlineForeignKeys, TargetSchema));
            if (common.Count > 0)
            {
                yield return new(SchemaPhases.Tables, $"INSERT INTO {TargetName(schema, temporary)} ({string.Join(", ", common)}) SELECT {string.Join(", ", common)} FROM {change.Table}");
            }

            yield return new(SchemaPhases.Tables, _targetDialect.DropTable(change.Table));
            yield return new(SchemaPhases.Tables, $"ALTER TABLE {TargetName(schema, temporary)} RENAME TO {_targetDialect.Quote(change.Target.Name)}");
            foreach (var index in change.Source.Indexes.Where(i => !BehindKey(i, change.Source)))
            {
                yield return new(SchemaPhases.Indexes, _targetDialect.CreateIndex(change.Table, schema, index));
            }

            foreach (var view in views)
            {
                var sourceView = source.Objects.FirstOrDefault(o => o.Kind == DbObjectKinds.View && Identity(o, source) == Identity(view, target));
                if (sourceView is not null && source.Definition(sourceView) is { } text)
                {
                    yield return new(SchemaPhases.Routines, SchemaDialect.Statement(text));
                }
            }
        }

        // ------------------------------------------------------------------ for the diff

        /// <summary>An object's definition as a diff shows it: a table's CREATE TABLE in its engine's words, a routine's own text.</summary>
        private static string? Definition(DbObjectInfo item, SchemaSnapshot side, SchemaDialect dialect) =>
            item.Kind == DbObjectKinds.Table
                ? dialect.CreateTable(item.Schema, item, true, s => s)
                    + string.Concat(item.Indexes.Where(i => !BehindKey(i, item)).Select(i => ";\n" + dialect.CreateIndex(dialect.Name(item.Schema, item.Name), item.Schema, i)))
                : side.Definition(item);
    }
}
