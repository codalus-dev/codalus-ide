using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Codalus.Data.Protocol;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Data;

namespace Codalus.Shell.Tests;

/// <summary>
/// M27b in the shell: a SQLite connection added in the form, the Database Explorer's tree, table data edited and
/// committed, a query editor with completion from the schema, results, a plan and the history; and the solution's own
/// connection strings.
/// </summary>
public sealed class DataShellTests
{
    private static async Task<DbNodeViewModel> ChildAsync(DbNodeViewModel node, Func<DbNodeViewModel, bool> match)
    {
        node.IsExpanded = true;
        await ShellFixture.PumpUntil(() => node.Children.Any(match), seconds: 60);
        return node.Children.First(match);
    }

    [AvaloniaFact]
    public async Task Refresh_with_no_connection_selected_reads_every_schema_again()
    {
        // Found by hand: the toolbar's Refresh rebuilt the tree from the schemas read before, so a table made outside
        // the IDE stayed missing.
        await using var f = ShellFixture.Create();
        var folder = f.CopySample("Data");
        f.Shell.ShowDatabaseExplorer();
        var form = f.Shell.OpenConnectionForm().ViewModel;
        form.EngineName = "SQLite";
        form.File = Path.Combine(folder, "Inventory", "inventory.db");
        await form.SaveAsync();
        var tables = await ChildAsync(Assert.Single(f.Shell.DbExplorer.Roots), n => n.Label == "Tables");
        Assert.DoesNotContain(tables.Children, n => n.Label == "Warehouses");
        var id = Assert.Single(f.Shell.Data.UserConnections).Id;
        await f.Shell.Data.ExecuteAsync(new ExecuteParams(id, "CREATE TABLE Warehouses (Id INTEGER PRIMARY KEY, Name TEXT)"), TestContext.Current.CancellationToken);

        f.Shell.DbExplorer.Selected = null;
        await f.Shell.RefreshDataAsync();
        var again = await ChildAsync(Assert.Single(f.Shell.DbExplorer.Roots), n => n.Label == "Tables");
        await ChildAsync(again, n => n.Label == "Warehouses");
    }

    [AvaloniaFact]
    public async Task Saving_a_connection_keeps_the_others_as_they_were_and_selects_it()
    {
        // Found by hand: saving a new connection rebuilt the tree, so every expanded connection collapsed (its schema read
        // again when opened), and the new one wasn't selected.
        await using var f = ShellFixture.Create();
        var folder = f.CopySample("Data");
        f.Window.Show();
        f.Shell.ShowDatabaseExplorer();
        var form = f.Shell.OpenConnectionForm().ViewModel;
        form.EngineName = "SQLite";
        form.File = Path.Combine(folder, "Inventory", "inventory.db");
        await form.SaveAsync();
        var first = Assert.Single(f.Shell.DbExplorer.Roots);
        Assert.Same(first, f.Shell.DbExplorer.Selected);
        var tables = await ChildAsync(first, n => n.Label == "Tables");

        var copy = Path.Combine(folder, "Inventory", "second.db");
        File.Copy(Path.Combine(folder, "Inventory", "inventory.db"), copy);
        form = f.Shell.OpenConnectionForm().ViewModel;
        form.EngineName = "SQLite";
        form.File = copy;
        await form.SaveAsync();

        Assert.Equal(2, f.Shell.DbExplorer.Roots.Count);
        Assert.Same(first, f.Shell.DbExplorer.Roots[0]);
        Assert.True(first.IsExpanded);
        Assert.Contains(tables, first.Children);
        Assert.Same(f.Shell.DbExplorer.Roots[1], f.Shell.DbExplorer.Selected);
        Assert.Equal("second.db", f.Shell.DbExplorer.Selected!.Label);

        // With the focus, so the arrows go on from it (the tree's focus was on its first row).
        await ShellFixture.PumpUntil(() => f.Window.FocusManager?.GetFocusedElement() is TreeViewItem { DataContext: DbNodeViewModel { Label: "second.db" } },
            describe: () => $"focused {(f.Window.FocusManager?.GetFocusedElement() as Control)?.DataContext}");

        // An edited connection gets a node of its own again (its connection string may have changed), in its place: it
        // moved to the end.
        f.Shell.DbExplorer.Selected = first;
        f.Shell.EditConnection();
        var edit = Assert.IsType<ConnectionFormDocument>(f.Shell.Layout.ActiveDocument).ViewModel;
        await edit.SaveAsync();
        Assert.NotSame(first, f.Shell.DbExplorer.Roots[0]);
        Assert.Same(f.Shell.DbExplorer.Roots[0], f.Shell.DbExplorer.Selected);
    }

    [AvaloniaFact]
    public async Task Explorer_table_data_and_the_query_editor()
    {
        await using var f = ShellFixture.Create();
        var folder = f.CopySample("Data");
        var database = Path.Combine(folder, "Inventory", "inventory.db");

        // Add a connection through the form.
        f.Shell.ShowDatabaseExplorer();
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<DatabaseExplorerView>().Any());
        var form = f.Shell.OpenConnectionForm().ViewModel;
        form.EngineName = "SQLite";
        form.File = database;
        Assert.Equal("Data Source=" + database, form.BuildConnectionString());
        await form.TestAsync();
        Assert.StartsWith("Connected: SQLite 3.", form.Result, StringComparison.Ordinal);
        await form.SaveAsync();
        var connection = Assert.Single(f.Shell.DbExplorer.Roots);
        Assert.Equal("inventory.db", connection.Label);

        // The tree: Tables → Products → its columns, keys and indexes.
        var tables = await ChildAsync(connection, n => n.Label == "Tables");
        var products = await ChildAsync(tables, n => n.Label == "Products");
        Assert.Contains(products.Children, n => n.Kind == DbNodeKinds.Column && n.Label == "Sku" && n.Description!.StartsWith("TEXT", StringComparison.Ordinal));
        Assert.Contains(products.Children, n => n.Label == "Keys");
        var views = await ChildAsync(connection, n => n.Label == "Views");
        Assert.Contains(views.Children, n => n.Label == "ProductsInStock");
        f.Shell.DbExplorer.Selected = products;
        Assert.Equal("table", f.Shell.Workbench.Context.GetValue("dataNodeKind"));
        NavigationDepthTests.Screenshot(f, "data-explorer");

        // A double-click on a table shows its data and leaves it as it was, expanded or not (found by hand: the tree's
        // item took the double-click to expand a table, which has columns, and the data never opened).
        var explorer = f.Window.GetVisualDescendants().OfType<DatabaseExplorerView>().First();
        TextBlock? label = null;
        await ShellFixture.PumpUntil(() =>
        {
            ShellFixture.RenderFrame(f.Window);
            return (label = explorer.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == "Products" && t.IsEffectivelyVisible)) is not null;
        });
        var shown = label!;
        var at = shown.TranslatePoint(new Point(shown.Bounds.Width / 2, shown.Bounds.Height / 2), f.Window)!.Value;
        var expanded = products.IsExpanded;
        for (var click = 0; click < 2; click++)
        {
            f.Window.MouseDown(at, MouseButton.Left);
            f.Window.MouseUp(at, MouseButton.Left);
        }

        await ShellFixture.PumpUntil(() => f.Shell.Layout.Documents.OfType<TableDataDocument>().Any(), seconds: 30);
        Assert.Equal(expanded, products.IsExpanded);

        // Table data: a page, an edit, the commit.
        var document = await f.Shell.ViewTableDataAsync(products);
        Assert.NotNull(document);
        var table = document.ViewModel;
        await ShellFixture.PumpUntil(() => table.Grid is { Rows.Count: 5 } && table.Status?.Contains("of 5", StringComparison.Ordinal) == true, seconds: 60);
        Assert.False(table.IsReadOnly);
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<TableDataView>().Any(v => v.Grid.Model == table.Grid));
        var nameColumn = Array.FindIndex(table.Grid!.Columns, c => c.Name == "Name");
        table.Grid.Rows[0].Set(nameColumn, "Masala Chai");
        Assert.True(table.HasPendingChanges);
        Assert.True(document.IsModified);
        NavigationDepthTests.Screenshot(f, "data-table");
        Assert.True(await table.CommitAsync());
        Assert.Equal("Masala Chai", table.Grid!.Rows[0].Values[nameColumn]);
        Assert.False(document.IsModified);
        table.AddRow();
        table.Revert();
        Assert.False(table.HasPendingChanges);

        // A query editor on the table: completion from the schema, results, a plan and the history.
        var editor = await f.Shell.OpenQueryAsync(products);
        Assert.NotNull(editor);
        await ShellFixture.PumpUntil(() => editor.Controller is not null);
        Assert.Equal(ShellHost.SqlLanguageId, editor.Model.LanguageId);
        Assert.Contains("FROM \"Products\" LIMIT 100", editor.Model.Text.Text, StringComparison.Ordinal);
        Assert.Contains(f.Shell.StatusBar.Right, i => i.Item.Id == ShellHost.SqlConnectionStatusItem && i.Item.Text.Contains("inventory.db", StringComparison.Ordinal));

        editor.Model.Text.Text = "SELECT p.Name, c. FROM Products p JOIN Categories c ON c.CategoryId = p.CategoryId";
        var client = await f.Shell.Languages.ClientAsync(ShellHost.SqlLanguageId);
        Assert.NotNull(client);
        CompletionList? completion = null;
        await ShellFixture.PumpUntil(() =>
        {
            completion = client.CompletionAsync(editor.Model.Uri, new Position(0, "SELECT p.Name, c.".Length), null, ShellFixture.RequestTimeout()).GetAwaiter().GetResult();
            return completion.Items.Any(i => i.Label == "Description");
        }, seconds: 60);
        Assert.DoesNotContain(completion!.Items, i => i.Label == "Sku");

        editor.Model.Text.Text = "SELECT Name, UnitPrice FROM Products ORDER BY ProductId;";
        var result = await f.Shell.ExecuteQueryAsync();
        Assert.NotNull(result);
        Assert.Equal(5, Assert.Single(f.Shell.QueryResults.Results).Grid.Rows.Count);
        Assert.Equal("Masala Chai", f.Shell.QueryResults.Results[0].Grid.Rows[0].Values[0]);
        Assert.Contains("5 row(s)", f.Shell.QueryResults.Status, StringComparison.Ordinal);
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<QueryResultsView>().Any(v => v.ResultGrids.Any()));
        NavigationDepthTests.Screenshot(f, "data-query");

        await f.Shell.ExecuteQueryAsync(plan: PlanKinds.Estimated);
        Assert.True(f.Shell.QueryResults.HasPlan);
        Assert.Contains(f.Shell.QueryResults.Plan, n => n.Operation == "Scan");
        Assert.Equal(2, f.Shell.QueryResults.SelectedTab);
        NavigationDepthTests.Screenshot(f, "data-plan");

        // An error goes to the messages; the history keeps every run.
        editor.Model.Text.Text = "SELECT * FROM Nowhere";
        await f.Shell.ExecuteQueryAsync();
        Assert.Contains("no such table", f.Shell.QueryResults.Messages, StringComparison.Ordinal);
        Assert.Equal(1, f.Shell.QueryResults.SelectedTab);
        Assert.True(f.Shell.QueryResults.History.Count >= 3);
        Assert.Equal("SELECT * FROM Nowhere", f.Shell.QueryResults.History[0].Entry.Text);

        // A table made with a query is offered at once: the schema is read again after it (found by hand, DuckDB).
        editor.Model.Text.Text = "CREATE TABLE Shipments (ShipmentId INTEGER PRIMARY KEY, Carrier TEXT);";
        await f.Shell.ExecuteQueryAsync();
        editor.Model.Text.Text = "SELECT * FROM Ship";
        await ShellFixture.PumpUntil(() => client.CompletionAsync(editor.Model.Uri, new Position(0, "SELECT * FROM Ship".Length), null, ShellFixture.RequestTimeout()).GetAwaiter().GetResult()
            .Items.Any(i => i.Label == "Shipments"), seconds: 60);
        Assert.True(ShellHost.ChangesSchema("drop view v;"));
        Assert.True(ShellHost.ChangesSchema("ALTER TABLE t RENAME TO u"));
        Assert.False(ShellHost.ChangesSchema("SELECT created_at, dropped FROM t"));

        // The statement at the caret.
        Assert.Equal("SELECT 2;", ShellHost.StatementAt("SELECT 1;\nSELECT 2;\nSELECT 3", 12));
        Assert.Equal("SELECT 3", ShellHost.StatementAt("SELECT 1;\nGO\nSELECT 3\n", 14));
        Assert.Equal("SELECT ';'", ShellHost.StatementAt("SELECT ';'", 3));
    }

    [AvaloniaFact]
    public async Task The_solutions_connection_strings_are_listed()
    {
        await using var f = ShellFixture.Create();
        var folder = f.CopySample("Data");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "Data.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 1 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 180);
        f.Shell.ShowDatabaseExplorer();
        await ShellFixture.PumpUntil(() => f.Shell.DbExplorer.Roots.Any(r => r.Kind == DbNodeKinds.Group), seconds: 60);
        var group = f.Shell.DbExplorer.Roots.Single(r => r.Kind == DbNodeKinds.Group);
        var blogging = group.Children.Single(c => c.Label == "Blogging: Blogging");
        Assert.Contains("appsettings.json", blogging.Description, StringComparison.Ordinal);
        Assert.Contains(group.Children, c => c.Label == "Blogging: BloggingTest");
        var connection = f.Shell.Data.Find(blogging.ConnectionId!)!;
        Assert.Equal(DataEngines.Sqlite, connection.Engine);
        Assert.Equal("Data Source=" + Path.Combine(folder, "Blogging", "blogging.db"), connection.ConnectionString); // relative to the project
        Assert.False(File.Exists(Path.Combine(f.UserData, "state", "data-connections.json")) && File.ReadAllText(Path.Combine(f.UserData, "state", "data-connections.json")).Contains("blogging", StringComparison.OrdinalIgnoreCase));

        // Copy to My Connections (#676): the solution's connection as one of the user's, editable (and able to go through a tunnel).
        f.Shell.DbExplorer.Selected = blogging;
        Assert.Equal(true, f.Shell.Workbench.Context.GetValue("dataConnectionDiscovered"));
        await f.Shell.Workbench.Commands.ExecuteAsync("data.copyConnection", TestContext.Current.CancellationToken);
        var form = Assert.IsType<ConnectionFormDocument>(f.Shell.Layout.ActiveDocument).ViewModel;
        Assert.True(form.IsNew);
        Assert.Equal(connection.ConnectionString, form.ConnectionString);
        Assert.Equal(DataEngines.Sqlite, form.Engine);
        await form.SaveAsync();
        Assert.Contains(f.Shell.Data.UserConnections, c => c.Name == "Blogging: Blogging" && c.ConnectionString == connection.ConnectionString && !c.IsDiscovered);
    }

    [AvaloniaFact]
    public async Task A_connection_through_kubernetes_or_ssh_in_the_form()
    {
        await using var f = ShellFixture.Create();
        var root = Path.Combine(f.UserData, "kubectl");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "get.json"), """
            { "kind": "List", "items": [
              { "kind": "Service", "metadata": { "name": "postgres" }, "spec": { "ports": [ { "port": 15432, "protocol": "TCP" } ] } },
              { "kind": "Pod", "metadata": { "name": "postgres-0" }, "spec": { "containers": [ { "ports": [ { "containerPort": 5432 } ] } ] }, "status": { "phase": "Running" } } ] }
            """);
        var kubectl = Path.Combine(root, OperatingSystem.IsWindows() ? "kubectl.cmd" : "kubectl");
        Codalus.Tests.StandInScript.Write(kubectl, OperatingSystem.IsWindows()
            ? $"@echo off\r\necho %*>\"{root}\\arguments.txt\"\r\ntype \"{root}\\get.json\"\r\n"
            : $"#!/bin/sh\necho \"$@\" > '{root}/arguments.txt'\ncat '{root}/get.json'\n");
        f.Shell.Data.Tunnels.KubectlProgram = kubectl;

        var document = f.Shell.OpenConnectionForm();
        var form = document.ViewModel;
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<ConnectionView>().Any());
        form.EngineName = "PostgreSQL";
        Assert.Equal(3, form.TunnelKinds.Count);
        Assert.True(form.ShowsServerName);
        Assert.False(form.UsesTunnel);
        form.Host = "db.example.com";
        form.Database = "shop";
        form.User = "app";
        NavigationDepthTests.Screenshot(f, "data-connection-direct");
        form.TunnelKindDisplay = form.TunnelKinds[2];
        Assert.Equal(DataTunnel.Kubernetes, form.TunnelKind);
        Assert.True(form.IsKubernetesTunnel);
        Assert.False(form.ShowsServerName);
        Assert.NotNull(form.TunnelHint);
        form.Host = string.Empty;
        form.Database = "shop";
        form.User = "app";
        await form.SaveAsync();
        Assert.Contains("Kubernetes resource", form.Result, StringComparison.Ordinal);

        // Browse lists the namespace's services and pods; picking one fills the resource and its port.
        form.KubeNamespace = "shop";
        form.BrowseKubernetesCommand.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Palette.IsOpen && f.Shell.Palette.Rows.Count == 2);
        Assert.Equal("--namespace shop get services,pods --output json", File.ReadAllText(Path.Combine(root, "arguments.txt")).Trim());
        f.Shell.Palette.Accept(f.Shell.Palette.Rows.Single(r => r.Label == "svc/postgres"));
        await ShellFixture.PumpUntil(() => form.KubeResource == "svc/postgres" && !form.IsBusy);
        Assert.Equal("15432", form.Port);
        Assert.Equal("Host=localhost;Port=15432;Database=shop;Username=app", form.BuildConnectionString());
        Assert.Equal(new DataTunnel(DataTunnel.Kubernetes, Namespace: "shop", Resource: "svc/postgres"), form.BuildTunnel());
        Assert.Equal("shop on svc/postgres", form.DefaultName());
        Assert.True(form.UsesTunnel);
        form.LocalPort = "54321x";
        await form.SaveAsync();
        Assert.Contains("local port", form.Result, StringComparison.Ordinal);
        form.LocalPort = "25432";
        Assert.Equal(new DataTunnel(DataTunnel.Kubernetes, Namespace: "shop", Resource: "svc/postgres", LocalPort: 25432), form.BuildTunnel());
        NavigationDepthTests.Screenshot(f, "data-connection-kubernetes");
        await form.SaveAsync();
        var saved = Assert.Single(f.Shell.Data.UserConnections);
        Assert.Equal(form.BuildTunnel(), saved.Tunnel);
        Assert.Contains("kubectl svc/postgres (shop)", Assert.Single(f.Shell.DbExplorer.Roots).Description, StringComparison.Ordinal);

        // Editing it shows the tunnel again, and the password given this session in its box; an SSH host instead.
        f.Shell.Data.RememberPassword(saved.Id, "s3cret");
        f.Shell.DbExplorer.Selected = f.Shell.DbExplorer.Roots[0];
        Assert.Equal(false, f.Shell.Workbench.Context.GetValue("dataConnectionDiscovered"));
        f.Shell.EditConnection();
        var edit = Assert.IsType<ConnectionFormDocument>(f.Shell.Layout.ActiveDocument).ViewModel;
        await ShellFixture.PumpUntil(() => edit.PasswordIsLoaded);
        Assert.Equal("s3cret", edit.Password);
        Assert.Equal("svc/postgres", edit.KubeResource);
        Assert.Equal("shop", edit.KubeNamespace);
        Assert.Equal("25432", edit.LocalPort);
        // It opens in the fields it was made with, not as its connection string.
        Assert.False(edit.UseConnectionString);
        Assert.Equal(("localhost", "15432", "shop", "app"), (edit.Host, edit.Port, edit.Database, edit.User));
        Assert.Equal("Host=localhost;Port=15432;Database=shop;Username=app", edit.BuildConnectionString());
        Assert.False(form.PasswordIsLoaded);
        edit.TunnelKindDisplay = edit.TunnelKinds[1];
        Assert.True(edit.IsSshTunnel);
        Assert.True(edit.ShowsServerName);
        // The answer is under the buttons, below a short window's fold: it's scrolled into view (found by hand).
        ConnectionView? view = null;
        await ShellFixture.PumpUntil(() => (view = f.Window.GetVisualDescendants().OfType<ConnectionView>().FirstOrDefault(v => v.IsEffectivelyVisible && v.DataContext == edit)) is not null);
        var height = f.Window.Height;
        f.Window.Height = 420;
        ShellFixture.RenderFrame(f.Window);
        edit.SshHost = "-oProxyCommand=x";
        await edit.SaveAsync();
        Assert.Contains("SSH host", edit.Result, StringComparison.Ordinal);
        var answer = view!.FindControl<TextBlock>("ResultText")!;
        var scroller = answer.FindAncestorOfType<ScrollViewer>()!;
        await ShellFixture.PumpUntil(() =>
        {
            ShellFixture.RenderFrame(f.Window);
            return answer.TranslatePoint(default, scroller) is { } at && at.Y >= 0 && at.Y + answer.Bounds.Height <= scroller.Viewport.Height + 1;
        });
        f.Window.Height = height;
        edit.SshHost = "deploy@bastion.example.com";
        edit.Host = "db.internal";
        edit.SshKeyFile = "~/.ssh/db_ed25519";
        edit.LocalPort = string.Empty;
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<ConnectionView>().Any(v => v.IsEffectivelyVisible && v.DataContext == edit));
        NavigationDepthTests.Screenshot(f, "data-connection-ssh");
        await edit.SaveAsync();
        Assert.Equal(new DataTunnel(DataTunnel.Ssh, SshHost: "deploy@bastion.example.com", KeyFile: "~/.ssh/db_ed25519"), Assert.Single(f.Shell.Data.UserConnections).Tunnel);
        Assert.Equal("s3cret", await f.Shell.Data.KnownPasswordAsync(saved.Id, TestContext.Current.CancellationToken));

        // Emptying the box removes the password.
        f.Shell.DbExplorer.Selected = f.Shell.DbExplorer.Roots[0];
        f.Shell.EditConnection();
        var again = Assert.IsType<ConnectionFormDocument>(f.Shell.Layout.ActiveDocument).ViewModel;
        await ShellFixture.PumpUntil(() => again.PasswordIsLoaded);
        Assert.Equal("s3cret", again.Password);
        again.Password = string.Empty;
        await again.SaveAsync();
        Assert.Null(await f.Shell.Data.KnownPasswordAsync(saved.Id, TestContext.Current.CancellationToken));

        // dotnet ef connects by itself, so Reverse Engineer doesn't start on a tunnelled connection: it says why.
        f.Shell.DbExplorer.Selected = f.Shell.DbExplorer.Roots[0];
        var documents = f.Shell.Layout.Documents.Count();
        await f.Shell.ReverseEngineerFromDatabaseAsync();
        Assert.Contains(f.Shell.Workbench.Notifications.Items, n => n.Message.Contains("dotnet ef doesn't go through the connection's tunnel", StringComparison.Ordinal));
        Assert.Equal(documents, f.Shell.Layout.Documents.Count());

        // A SQLite file never goes through a tunnel.
        var sqlite = f.Shell.OpenConnectionForm().ViewModel;
        sqlite.TunnelKind = DataTunnel.Ssh;
        sqlite.EngineName = "SQLite";
        Assert.False(sqlite.IsSshTunnel);
        Assert.False(sqlite.ShowsServerName);
        Assert.False(sqlite.ShowsSavePassword);
        sqlite.UseConnectionString = true;
        Assert.True(sqlite.ShowsSavePassword);
        Assert.Null(sqlite.BuildTunnel());
    }

    [AvaloniaFact]
    public async Task Another_engine_in_the_form_shows_its_own_authentication_and_no_localhost_for_a_cloud_one()
    {
        // Found by hand: SQL Server's form switched to DynamoDB showed an empty Authentication box, and "localhost" as
        // the region.
        await using var f = ShellFixture.Create();
        var form = f.Shell.OpenConnectionForm().ViewModel;
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<ConnectionView>().Any(v => v.IsEffectivelyVisible));
        var view = f.Window.GetVisualDescendants().OfType<ConnectionView>().First(v => v.IsEffectivelyVisible);
        var box = view.GetVisualDescendants().OfType<Avalonia.Controls.ComboBox>().Single(c => c.Name == "AuthenticationBox");
        Assert.Equal("User and password", box.SelectedItem);

        foreach (var (engine, own, host) in new[] { ("Amazon DynamoDB", "Access key", ""), ("Azure Cosmos DB", "Account key", ""), ("PostgreSQL", "User and password", "localhost"), ("Amazon Redshift", "User and password", "localhost") })
        {
            form.EngineName = engine;
            ShellFixture.Pump();
            Assert.Equal((engine, own, host), (engine, box.SelectedItem as string, form.Host));
        }

        // An AWS sign-in chosen for Redshift stays for DynamoDB, which takes it too, and the box shows it.
        form.AuthenticationDisplay = form.Authentications[1];
        Assert.Equal(SignInMethods.AwsProfile, form.SignInMethod);
        form.EngineName = "Amazon DynamoDB";
        ShellFixture.Pump();
        Assert.Equal((SignInMethods.AwsProfile, form.Authentications[1]), (form.SignInMethod, box.SelectedItem as string));

        // A server typed in stays.
        form.Host = "db.contoso.com";
        form.EngineName = "Amazon DynamoDB";
        Assert.Equal("db.contoso.com", form.Host);
    }

    [Fact]
    public void A_databases_folders_are_the_engines_own()
    {
        // Found by hand: Cosmos DB's containers were under "Tables", and Cosmos DB and DynamoDB showed a "Views 0" folder.
        DbObjectInfo[] none = [];
        string[] Folders(string engine, DbObjectInfo[] objects) => [.. ShellHost.ObjectFolders(engine, objects).Select(f => f.Title)];
        Assert.Equal(["Tables", "Views"], Folders(DataEngines.PostgreSql, none));
        Assert.Equal(["Collections", "Views"], Folders(DataEngines.MongoDb, none));
        Assert.Equal(["Containers"], Folders(DataEngines.CosmosDb, none));
        Assert.Equal(["Tables"], Folders(DataEngines.DynamoDb, none));
        Assert.Equal(["Tables", "Views", "Procedures"], Folders(DataEngines.SqlServer, [new DbObjectInfo("dbo", "Restock", DbObjectKinds.Procedure, [], [], [])]));
    }

    [Fact]
    public void The_connect_prompt_asks_for_the_engines_own_secret()
    {
        // Found by hand: DynamoDB's prompt asked for "the password", which its form calls the secret access key.
        Assert.Equal("The secret access key for eu-west-1:", ShellHost.PasswordPrompt(new DataConnection("d", "eu-west-1", DataEngines.DynamoDb, "Region=eu-west-1;AccessKeyId=app")));
        Assert.Equal("The account key for shop:", ShellHost.PasswordPrompt(new DataConnection("c", "shop", DataEngines.CosmosDb, "AccountEndpoint=https://contoso.documents.azure.com:443/")));
        Assert.Equal("The password for app:", ShellHost.PasswordPrompt(new DataConnection("p", "app", DataEngines.PostgreSql, "Host=db;Username=app")));
    }

    [Theory]
    [InlineData(DataEngines.DynamoDb, "Orders", "SELECT * FROM \"Orders\";\n")]
    [InlineData(DataEngines.CosmosDb, "Orders", "SELECT TOP 100 * FROM Orders c\n")]
    [InlineData(DataEngines.CosmosDb, "order-lines", "-- container: order-lines\nSELECT TOP 100 * FROM c\n")]
    [InlineData(DataEngines.CosmosDb, "Order", "-- container: Order\nSELECT TOP 100 * FROM c\n")]
    [InlineData(DataEngines.Cassandra, "Orders", "SELECT * FROM \"Orders\" LIMIT 100;\n")]
    public void A_new_query_on_a_table_is_in_the_engines_own_language(string engine, string table, string expected)
    {
        // Found by hand: DynamoDB's said LIMIT, which PartiQL hasn't, and Cosmos DB's was SQL's.
        Assert.Equal(expected, ShellHost.NewQueryText(engine, new DbTableRef(null, table)));
    }

    [Theory]
    [InlineData(DataEngines.DynamoDb, "PartiQL")]
    [InlineData(DataEngines.CosmosDb, "c.status")]
    [InlineData(DataEngines.Sqlite, "WHERE")]
    public void The_filter_says_what_the_engine_takes(string engine, string expected)
    {
        // Found by hand: DynamoDB's and Cosmos DB's filters asked for MongoDB's query document.
        var table = new TableDataViewModel(null!, "c", null, new DbTableRef(null, "Orders"), "c", (_, _) => Task.CompletedTask) { Engine = engine };
        Assert.Contains(expected, table.FilterPlaceholder, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cloud_connection_names_its_own_secret_and_its_host()
    {
        // Found by hand: the save box said "the password" for a key, and a Cosmos DB connection was named after its whole URL.
        var form = new ConnectionFormViewModel(null, _ => Task.FromResult(string.Empty), _ => Task.CompletedTask) { Engine = DataEngines.CosmosDb };
        Assert.Equal("Save the account key in the operating system's credential store", form.SavePasswordLabel);
        form.Host = "https://contoso.documents.azure.com:443/";
        form.Database = "shop";
        Assert.Equal("shop on contoso.documents.azure.com", form.DefaultName());
        form.Host = "http://127.0.0.1:8081/";
        Assert.Equal("shop on 127.0.0.1:8081", form.DefaultName());
        form.EngineName = "Amazon DynamoDB";
        Assert.Equal("Save the secret access key in the operating system's credential store", form.SavePasswordLabel);
        form.EngineName = "PostgreSQL";
        Assert.Equal("Save the password in the operating system's credential store", form.SavePasswordLabel);
        form.Host = "db.contoso.com";
        Assert.Equal("shop on db.contoso.com", form.DefaultName());
    }

    [Fact]
    public void Each_engine_shows_its_own_fields()
    {
        var form = new ConnectionFormViewModel(null, _ => Task.FromResult(string.Empty), _ => Task.CompletedTask) { Engine = DataEngines.Snowflake };
        Assert.Equal("Account", form.ServerLabel);
        Assert.False(form.ShowsPort);
        Assert.False(form.SupportsTunnel);
        form.TunnelKind = DataTunnel.Ssh;
        Assert.Null(form.BuildTunnel());
        form.Host = "contoso-main";
        form.User = "APP";
        form.KeyPair = true;
        Assert.Equal("Passphrase", form.PasswordLabel);
        Assert.Contains("private key", form.Validate(), StringComparison.Ordinal);
        form.KeyFile = "/keys/rsa_key.p8";
        Assert.Null(form.Validate());
        Assert.Equal("Account=contoso-main;User=APP;Authenticator=snowflake_jwt;Private_Key_File=/keys/rsa_key.p8", form.BuildConnectionString());

        // Cassandra: contact points and a keyspace, and no user needed.
        form.TunnelKind = null;
        form.Engine = DataEngines.Cassandra;
        Assert.Equal("Contact points", form.ServerLabel);
        Assert.Equal("Keyspace", form.DatabaseLabel);
        Assert.Equal("Password", form.PasswordLabel);
        form.User = string.Empty;
        form.Database = "shop";
        Assert.Null(form.Validate());
        Assert.Equal("Contact Points=contoso-main;Keyspace=shop", form.BuildConnectionString());
        Assert.True(form.SupportsTunnel);

        // DuckDB: a file, like SQLite.
        form.Engine = DataEngines.DuckDb;
        Assert.True(form.IsFile);
        Assert.False(form.SupportsTunnel);
        Assert.Contains("*.duckdb", form.FilePatterns, StringComparison.Ordinal);
    }

    [Theory]
    // In the fields, written again as they were: a port, options kept as written, quoted ones too.
    [InlineData(DataEngines.SqlServer, "Server=db.example.com,1433;Database=shop;User ID=app;TrustServerCertificate=true", "Server=db.example.com,1433;Database=shop;User ID=app;TrustServerCertificate=true")]
    [InlineData(DataEngines.SqlServer, "Data Source=db;Initial Catalog=shop;Integrated Security=SSPI", "Server=db;Database=shop;Integrated Security=true")]
    [InlineData(DataEngines.PostgreSql, "Host=localhost;Port=15432;Database=shop;Username=app", "Host=localhost;Port=15432;Database=shop;Username=app")]
    [InlineData(DataEngines.PostgreSql, "host=db;user id=app;Search Path='sales;audit';Timeout = 30", "Host=db;Username=app;Search Path='sales;audit';Timeout = 30")]
    [InlineData(DataEngines.MySql, "Server=db;Port=3306;Database=shop;Uid=app;SslMode=Required", "Server=db;Port=3306;Database=shop;User ID=app;SslMode=Required")]
    [InlineData(DataEngines.Sqlite, "Data Source=/data/shop.db;Mode=ReadOnly", "Data Source=/data/shop.db;Mode=ReadOnly")]
    [InlineData(DataEngines.DuckDb, "Data Source=/data/shop.duckdb;ACCESS_MODE=READ_ONLY", "Data Source=/data/shop.duckdb;ACCESS_MODE=READ_ONLY")]
    [InlineData(DataEngines.Redshift, "Host=shop.abc.us-east-1.redshift.amazonaws.com;Port=5439;Database=dev;Username=app", "Host=shop.abc.us-east-1.redshift.amazonaws.com;Port=5439;Database=dev;Username=app")]
    [InlineData(DataEngines.ClickHouse, "Host=ch.internal;Port=8123;Database=shop", "Host=ch.internal;Port=8123;Database=shop")]
    [InlineData(DataEngines.ClickHouse, "Host=ch.internal;Username=app;Protocol=https", "Host=ch.internal;Username=app;Protocol=https")]
    [InlineData(DataEngines.Cassandra, "Contact Points=cass.internal;Keyspace=shop", "Contact Points=cass.internal;Keyspace=shop")]
    [InlineData(DataEngines.Snowflake, "account=contoso-main;db=SHOP;user=APP;warehouse=WH", "Account=contoso-main;Db=SHOP;User=APP;Warehouse=WH")]
    [InlineData(DataEngines.Snowflake, "Account=contoso-main;User=APP;Authenticator=snowflake_jwt;Private_Key_File=/keys/rsa_key.p8;Role=ANALYST", "Account=contoso-main;User=APP;Authenticator=snowflake_jwt;Private_Key_File=/keys/rsa_key.p8;Role=ANALYST")]
    [InlineData(DataEngines.MongoDb, "mongodb://app@mongo.internal:27017/shop?authSource=admin", "mongodb://app@mongo.internal:27017/shop?authSource=admin")]
    [InlineData(DataEngines.MongoDb, "mongodb://mongo.internal/shop", "mongodb://mongo.internal/shop")]
    [InlineData(DataEngines.Redis, "Host=cache.internal;Port=6380;Database=2;Ssl=true", "Host=cache.internal;Port=6380;Database=2;Ssl=true")]
    [InlineData(DataEngines.Redis, "host=cache.internal;user=app", "Host=cache.internal;User=app")]
    [InlineData(DataEngines.Snowflake, "Account=contoso-main;User=APP;Authenticator=externalbrowser", "Account=contoso-main;User=APP;Authenticator=externalbrowser")]
    [InlineData(DataEngines.CosmosDb, "AccountEndpoint=https://contoso.documents.azure.com:443/;Database=shop", "AccountEndpoint=https://contoso.documents.azure.com:443/;Database=shop")]
    [InlineData(DataEngines.DynamoDb, "Region=eu-west-1;AccessKeyId=AKIDEXAMPLE;ServiceURL=http://localhost:8000", "Region=eu-west-1;AccessKeyId=AKIDEXAMPLE;ServiceURL=http://localhost:8000")]
    // As the connection string: what the fields don't write.
    [InlineData(DataEngines.SqlServer, "Server=tcp:db,1433;User ID=app", null)]
    [InlineData(DataEngines.SqlServer, @"Server=.\SQLEXPRESS;User ID=app", null)]
    [InlineData(DataEngines.SqlServer, @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true", null)]
    [InlineData(DataEngines.SqlServer, "Server=db;Integrated Security=true;User ID=app", null)]
    [InlineData(DataEngines.PostgreSql, "Host=primary,replica;Username=app", null)]
    [InlineData(DataEngines.PostgreSql, "Host=/var/run/postgresql;Username=app", null)]
    [InlineData(DataEngines.PostgreSql, "Host=db;Server=other;Username=app", null)]
    [InlineData(DataEngines.PostgreSql, "Host=db;Username=app;Password=secret", null)]
    [InlineData(DataEngines.PostgreSql, "Host=db;Database=shop", null)]
    [InlineData(DataEngines.MySql, "Server=db;Database='shop';User ID=app", null)]
    [InlineData(DataEngines.MySql, "Server='db;User ID=app", null)]
    [InlineData(DataEngines.Cassandra, "Contact Points=a.internal,b.internal;Keyspace=shop", null)]
    [InlineData(DataEngines.Snowflake, "Account=contoso-main;User=APP;Private_Key_Pwd=secret;Authenticator=snowflake_jwt;Private_Key_File=k.p8", null)]
    [InlineData(DataEngines.Snowflake, "Account=contoso-main;Db=SHOP", null)]
    [InlineData(DataEngines.MongoDb, "mongodb+srv://cluster0.example.net/shop", null)]
    [InlineData(DataEngines.MongoDb, "mongodb://a.internal,b.internal/shop?replicaSet=rs0", null)]
    [InlineData(DataEngines.MongoDb, "mongodb://app:secret@mongo.internal/shop", null)]
    [InlineData(DataEngines.Redis, "redis://cache.internal:6379/0", null)]
    [InlineData(DataEngines.CosmosDb, "AccountEndpoint=https://contoso.documents.azure.com:443/;AccountKey=c2VjcmV0", null)]
    public void A_stored_connection_string_opens_in_the_fields_when_they_make_it_again(string engine, string stored, string? fromFields)
    {
        var form = new ConnectionFormViewModel("id", _ => Task.FromResult(string.Empty), _ => Task.CompletedTask) { Engine = engine };
        form.LoadConnectionString(stored);
        Assert.Equal(fromFields is null, form.UseConnectionString);
        Assert.Equal(stored, form.ConnectionString);
        Assert.Equal(fromFields ?? stored, form.BuildConnectionString());
    }
}
