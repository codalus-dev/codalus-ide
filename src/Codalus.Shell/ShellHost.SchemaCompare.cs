using Codalus.Data.Protocol;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Data;
using Codalus.Workbench.Localization;

namespace Codalus.Shell;

/// <summary>
/// Schema compare (M70d, ADR 0133): Compare Schemas asks for the source (a connection's database, or a SQL Server
/// database project) and the target (a connection's database), then opens the compare's page. Generate Script opens
/// the script in a query editor on the target, where it runs only when it's run.
/// </summary>
public sealed partial class ShellHost
{
    private const string ProjectPick = "project";

    public async Task<SchemaCompareDocument?> CompareSchemasAsync()
    {
        if (Data.Connections.Count == 0)
        {
            ShowMessage(Localizer.Get("msg.data.noConnections", "There are no connections: add one in the Database Explorer."));
            return null;
        }

        if (!Data.Connections.Any(c => DatabaseEngines.ComparesSchemas(c.Engine)))
        {
            ShowMessage(Localizer.Get("msg.schemaCompare.noComparableConnections", "Compare Schemas compares SQL Server, PostgreSQL, MySQL and MariaDB, SQLite and DuckDB databases: add a connection to one in the Database Explorer."));
            return null;
        }

        var selected = DbExplorer.Selected;
        if (await PickSchemaSideAsync(Localizer.Get("msg.schemaCompare.pickSource", "Compare schemas: the source, what the target should become"), selected, allowProject: true).ConfigureAwait(true) is not { } source)
        {
            return null;
        }

        // A file database has one schema, so it isn't offered as its own target; a server's other databases are.
        var sourceFile = source.Side.Id is { } sourceId && Data.Find(sourceId) is { } sourceConnection && DatabaseEngines.IsFile(sourceConnection.Engine) ? sourceConnection : null;
        if (await PickSchemaSideAsync(Localizer.Format("msg.schemaCompare.pickTarget", "Compare {0} with: the target, the database to bring level", source.Label), null, allowProject: false, sourceFile).ConfigureAwait(true) is not { } target)
        {
            return null;
        }

        return await OpenSchemaCompareAsync(source.Side, source.Label, target.Side, target.Label).ConfigureAwait(true);
    }

    /// <summary>Opens a compare's page and compares; also what the shell tests call.</summary>
    public async Task<SchemaCompareDocument> OpenSchemaCompareAsync(SchemaSide source, string sourceLabel, SchemaSide target, string targetLabel)
    {
        var vm = new SchemaCompareViewModel(Data, source, target, sourceLabel, targetLabel)
        {
            OpenScript = async script =>
            {
                if (target.Id is { } id && Data.Find(id) is { } connection)
                {
                    await OpenQueryAsync(connection, target.Database, null, script).ConfigureAwait(true);
                }
            },
            OpenDiff = (name, sourceText, targetText) => OpenTextDiffAsync(name + ".sql", targetLabel, targetText, sourceLabel, sourceText),
        };
        var document = new SchemaCompareDocument(vm) { Font = EditorFont };
        Layout.OpenDocument(document, focus: true);
        await vm.CompareAsync().ConfigureAwait(true);
        return document;
    }

    /// <summary>
    /// A side of a compare: a connection (the one selected in the Database Explorer first), then its database where
    /// the server has more than one; or, for a source, a database project's <c>.sqlproj</c>. <paramref name="leaveOut"/>
    /// is a connection that isn't offered (the source, for a target).
    /// </summary>
    private async Task<(SchemaSide Side, string Label)?> PickSchemaSideAsync(string placeholder, DbNodeViewModel? selected, bool allowProject, DataConnection? leaveOut = null)
    {
        // Only the engines a compare reads (ADR 0133): the others have no comparable DDL.
        var first = selected?.ConnectionId is { } selectedId && Data.Find(selectedId) is { } found && DatabaseEngines.ComparesSchemas(found.Engine) ? found : null;
        var items = new List<QuickPickItem>();
        if (first is not null)
        {
            items.Add(new QuickPickItem(first.Label) { Tag = first, Detail = selected!.Database is { } database ? database + " · " + first.Description : first.Description, Icon = "database" });
        }

        if (allowProject)
        {
            items.Add(new QuickPickItem(Localizer.Get("msg.schemaCompare.databaseProject", "Database Project (.sqlproj)…")) { Tag = ProjectPick, Detail = Localizer.Get("msg.schemaCompare.databaseProjectDetail", "A SQL Server database project's .sql files") });
        }

        items.AddRange(Data.Connections.Where(c => c != first && c != leaveOut && DatabaseEngines.ComparesSchemas(c.Engine)).Select(c => new QuickPickItem(c.Label) { Tag = c, Detail = c.Description, Icon = "database" }));
        var item = await Palette.ShowAsync(items, placeholder).ConfigureAwait(true);
        switch (item?.Tag)
        {
            case ProjectPick:
                if (Window is null || await Window.PickFileAsync(Localizer.Get("msg.schemaCompare.openDatabaseProject", "Open a Database Project"), Localizer.Get("msg.schemaCompare.sqlProjects", "SQL Server database projects"), ["*.sqlproj"]).ConfigureAwait(true) is not { } project)
                {
                    return null;
                }

                return (new SchemaSide(Project: project), Path.GetFileNameWithoutExtension(project));
            case DataConnection connection:
                var (picked, database) = connection == first && selected?.Database is { } chosen ? (true, chosen) : await PickDatabaseAsync(connection).ConfigureAwait(true);
                if (!picked)
                {
                    return null;
                }

                return (new SchemaSide(connection.Id, database), database is null ? connection.Name : $"{connection.Name} ({database})");
            default:
                return null;
        }
    }

    /// <summary>
    /// A server connection's database, asked for when it has more than one (null: a file database, or the connection's
    /// own); not picked when the list was dismissed or couldn't be read.
    /// </summary>
    private async Task<(bool Picked, string? Database)> PickDatabaseAsync(DataConnection connection)
    {
        if (DatabaseEngines.IsFile(connection.Engine))
        {
            return (true, null);
        }

        DatabasesResult databases;
        try
        {
            databases = await Data.DatabasesAsync(connection.Id, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is Rpc.JsonRpcRemoteException or InvalidOperationException or Rpc.JsonRpcConnectionLostException)
        {
            ShowMessage(ex.Message);
            return (false, null);
        }

        if (databases.Databases.Length <= 1)
        {
            return (true, databases.Current);
        }

        var ordered = databases.Databases.OrderBy(d => d == databases.Current ? 0 : 1).ThenBy(d => d, StringComparer.OrdinalIgnoreCase);
        var picked = await Palette.ShowAsync([.. ordered.Select(d => new QuickPickItem(d) { Tag = d, Icon = "database" })], Localizer.Format("msg.schemaCompare.pickDatabase", "The database of {0}", connection.Name)).ConfigureAwait(true);
        return (picked is not null, picked?.Tag as string);
    }
}
