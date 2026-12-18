using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Data.Protocol;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Data;

namespace Codalus.Shell.Tests;

/// <summary>
/// Schema compare in the shell (M70d): Compare Schemas picks two SQLite databases, the page lists the differences,
/// Compare Definitions opens a diff, and Generate Script opens the checked differences' script in a query editor on
/// the target.
/// </summary>
public sealed class SchemaCompareShellTests
{
    [AvaloniaFact]
    public async Task Compare_Schemas_lists_the_differences_and_scripts_the_checked_ones_into_a_query_on_the_target()
    {
        await using var f = ShellFixture.Create();
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(f.UserData, "dbs"));
        await f.Shell.Data.SaveAsync(new DataConnection("source", "Source", DataEngines.Sqlite, "Data Source=" + Path.Combine(f.UserData, "dbs", "source.db")), null, ct);
        await f.Shell.Data.SaveAsync(new DataConnection("target", "Target", DataEngines.Sqlite, "Data Source=" + Path.Combine(f.UserData, "dbs", "target.db")), null, ct);
        await f.Shell.Data.ExecuteAsync(new ExecuteParams("source", """
            CREATE TABLE Customers (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, Email TEXT);
            CREATE TABLE Products (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL);
            CREATE VIEW Named AS SELECT Name FROM Customers WHERE Name <> '';
            """), ct);
        await f.Shell.Data.ExecuteAsync(new ExecuteParams("target", """
            CREATE TABLE Customers (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL);
            CREATE TABLE Old (Id INTEGER PRIMARY KEY);
            CREATE VIEW Named AS SELECT Name FROM Customers;
            """), ct);

        // A key-value store has no comparable DDL, and EF Core doesn't scaffold it: neither is on its menu, its
        // connection isn't offered as a side, and Reverse Engineer from the palette says why (a hand check, 2026-12-17).
        await f.Shell.Data.SaveAsync(new DataConnection("cache", "Cache", DataEngines.Redis, "Host=127.0.0.1;Port=1"), null, ct);
        f.Shell.ShowDatabaseExplorer();
        await ShellFixture.PumpUntil(() => f.Shell.DbExplorer.Roots.Any(r => r.ConnectionId == "cache") && f.Shell.DbExplorer.Roots.Any(r => r.ConnectionId == "source"));
        f.Shell.DbExplorer.Selected = f.Shell.DbExplorer.Roots.First(r => r.ConnectionId == "cache");
        Assert.False((bool?)f.Shell.Workbench.Context.GetValue("dataComparesSchemas"));
        Assert.False((bool?)f.Shell.Workbench.Context.GetValue("dataScaffolds"));
        var documents = f.Shell.Layout.Documents.Count();
        await f.Shell.ReverseEngineerFromDatabaseAsync();
        Assert.StartsWith("EF Core can't reverse engineer Redis databases", f.Shell.StatusBar.Message ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(documents, f.Shell.Layout.Documents.Count());
        f.Shell.DbExplorer.Selected = f.Shell.DbExplorer.Roots.First(r => r.ConnectionId == "source");
        Assert.True((bool?)f.Shell.Workbench.Context.GetValue("dataComparesSchemas"));
        Assert.True((bool?)f.Shell.Workbench.Context.GetValue("dataScaffolds"));
        f.Shell.DbExplorer.Selected = null;

        // The source, then the target, from the palette.
        var compare = f.Shell.CompareSchemasAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Palette.IsOpen && f.Shell.Palette.Rows.Any(r => r.Label == "Source"));
        Assert.Contains(f.Shell.Palette.Rows, r => r.Label.Contains(".sqlproj", StringComparison.Ordinal));
        Assert.DoesNotContain(f.Shell.Palette.Rows, r => r.Label == "Cache");
        f.Shell.Palette.Accept(f.Shell.Palette.Rows.Single(r => r.Label == "Source"));
        await ShellFixture.PumpUntil(() => f.Shell.Palette.IsOpen && f.Shell.Palette.Rows.Any(r => r.Label == "Target"));
        Assert.DoesNotContain(f.Shell.Palette.Rows, r => r.Label.Contains(".sqlproj", StringComparison.Ordinal));
        Assert.DoesNotContain(f.Shell.Palette.Rows, r => r.Label == "Source"); // a file database isn't its own target
        Assert.DoesNotContain(f.Shell.Palette.Rows, r => r.Label == "Cache");
        f.Shell.Palette.Accept(f.Shell.Palette.Rows.Single(r => r.Label == "Target"));
        var document = await compare;
        Assert.NotNull(document);
        var vm = document.ViewModel;
        Assert.Equal("Source → Target", document.Title);
        Assert.True(vm.CanScript);
        Assert.Equal(["Customers", "Products", "Old", "Named"], vm.Differences.Select(d => d.Name));
        Assert.Equal("4 difference(s): 1 to create, 2 to change, 1 to drop.", vm.Summary);
        Assert.Contains("Column Email: add TEXT null", vm.DetailsText, StringComparison.Ordinal);
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<SchemaCompareView>().Any());
        NavigationDepthTests.Screenshot(f, "data-schema-compare");

        // Compare Definitions: the view's two definitions in a diff, the target's on the left.
        vm.Selected = vm.Differences.Single(d => d.Name == "Named");
        Assert.Contains("Its definition differs", vm.DetailsText, StringComparison.Ordinal);
        vm.CompareDefinitionsCommand.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Layout.ActiveDocument is DiffDocument);
        var diff = (DiffDocument)f.Shell.Layout.ActiveDocument!;
        Assert.Contains("Named.sql", diff.Title, StringComparison.Ordinal);

        // The dropped table left out: the script has the rest, in a query editor on the target.
        vm.Differences.Single(d => d.Name == "Old").IsChecked = false;
        Assert.DoesNotContain("DROP TABLE \"Old\"", vm.Script(), StringComparison.Ordinal);
        vm.GenerateScriptCommand.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Model.LanguageId == "sql" && f.Shell.ActiveEditor.Model.Text.Text.Contains("CREATE TABLE \"Products\"", StringComparison.Ordinal));
        var script = f.Shell.ActiveEditor!.Model.Text.Text;
        Assert.StartsWith("PRAGMA foreign_keys = OFF;", script, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Old\"", script, StringComparison.Ordinal);
        Assert.Contains("ALTER TABLE \"Customers\" ADD COLUMN \"Email\" TEXT", script, StringComparison.Ordinal);

        // Run, it brings the target level.
        await f.Shell.ExecuteQueryAsync();
        await ShellFixture.PumpUntil(() => !f.Shell.QueryResults.IsRunning, seconds: 60);
        vm.CompareCommand.Execute(null);
        await ShellFixture.PumpUntil(() => !vm.IsBusy && vm.Differences.Count == 1, seconds: 60);
        Assert.Equal("Old", Assert.Single(vm.Differences).Name);
    }

    [AvaloniaFact]
    public async Task The_page_opened_before_its_compare_ends_does_not_focus_its_divider()
    {
        await using var f = ShellFixture.Create();
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(f.UserData, "dbs"));
        await f.Shell.Data.SaveAsync(new DataConnection("a", "A", DataEngines.Sqlite, "Data Source=" + Path.Combine(f.UserData, "dbs", "a.db")), null, ct);
        await f.Shell.Data.SaveAsync(new DataConnection("b", "B", DataEngines.Sqlite, "Data Source=" + Path.Combine(f.UserData, "dbs", "b.db")), null, ct);

        // The page as Compare Schemas opens it, focused, while its list is still empty (the compare hasn't answered).
        var vm = new SchemaCompareViewModel(f.Shell.Data, new SchemaSide("a"), new SchemaSide("b"), "A", "B");
        f.Shell.Layout.OpenDocument(new SchemaCompareDocument(vm), focus: true);
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<SchemaCompareView>().Any(v => v.IsKeyboardFocusWithin || Controls.PaneHost.Of(v) is { IsKeyboardFocusWithin: true }));
        Assert.Empty(vm.Differences);
        var focused = f.Window.FocusManager?.GetFocusedElement();
        Assert.False(focused is Avalonia.Controls.GridSplitter, "the divider between the differences and the details took the focus and drew its focus border");
        Assert.IsType<Controls.PaneHost>(focused); // nothing that draws a border (the details' scroller did) until there's a difference

        // The differences come: the first takes the focus, for the arrow keys.
        await f.Shell.Data.ExecuteAsync(new ExecuteParams("a", "CREATE TABLE T (Id INTEGER PRIMARY KEY);"), ct);
        var page = f.Window.GetVisualDescendants().OfType<SchemaCompareView>().Single();
        page.ViewModel.CompareCommand.Execute(null);
        await ShellFixture.PumpUntil(() => f.Window.FocusManager?.GetFocusedElement() is Avalonia.Controls.ListBoxItem, seconds: 30);
    }
}
