using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Codalus.Data.Protocol;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>
/// The Git Changes list, the Git history and the data grid on the shared table header (1.4): their headers' columns are
/// their rows' columns, a splitter resizes a row's cell, Git Changes' titles still sort, the history's graph column follows
/// its lanes, and the data grid's columns start at their measured widths.
/// </summary>
[Collection(TableStatesSerial.Name)]
public sealed class TableWindowsGitDataTests
{
    private static string Git(string directory, params string[] arguments) => DiffDocumentTests.Git(directory, arguments);

    private static ShellFixture Repository(out string folder)
    {
        var f = ShellFixture.Create();
        folder = f.CopySample("BuildAndRun");
        Git(folder, "init", "-q", "-b", "main");
        Git(folder, "config", "user.name", "Ada Tester");
        Git(folder, "config", "user.email", "ada@example.com");
        Git(folder, "config", "commit.gpgsign", "false");
        Git(folder, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(folder, ".gitignore"), "bin/\nobj/\n");
        Git(folder, "add", ".");
        Git(folder, "commit", "-q", "-m", "initial");
        return f;
    }

    /// <summary>The cell of <paramref name="row"/> in <paramref name="column"/>, with its margin (its column's width).</summary>
    private static double CellWidth(ColumnsPanel row, int column) =>
        row.Children.Where(c => ColumnsPanel.GetColumn(c) == column).Select(c => c.Bounds.Width + c.Margin.Left + c.Margin.Right).Single();

    /// <summary>
    /// <paramref name="row"/>'s cell in <paramref name="column"/> is as wide as the header's widths make it in a row of
    /// its width (a narrow pane squeezes the columns), to the layout's rounding.
    /// </summary>
    private static void AssertCell(TableHeader header, ColumnsPanel row, int column)
    {
        var expected = ColumnsPanel.Layout(header.Widths, row.Bounds.Width, ColumnsPanel.GetFixed(row))[column].Width;
        Assert.InRange(CellWidth(row, column), expected - 1, expected + 1);
    }

    [AvaloniaFact]
    public async Task Git_changes_lists_resize_together_and_their_titles_sort()
    {
        TableStates.Restore(null);
        var f = Repository(out var folder);
        await using var fixture = f;
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "BuildAndRun.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Git.Status is { Branch: "main" });
        File.WriteAllText(Path.Combine(folder, "Zeta.txt"), "z\n");
        File.WriteAllText(Path.Combine(folder, "Alpha.txt"), "a\n");
        File.WriteAllText(Path.Combine(folder, "Staged.txt"), "s\n");
        Git(folder, "add", "Staged.txt");
        await f.Shell.Git.RefreshAsync(TestContext.Current.CancellationToken);
        var vm = f.Shell.GitChanges;
        f.Shell.Layout.ShowToolWindow(GitChangesViewModel.ToolWindowId);
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<GitChangesView>().Any(v => v.IsEffectivelyVisible));
        var view = f.Window.GetVisualDescendants().OfType<GitChangesView>().First(v => v.IsEffectivelyVisible);
        vm.IsTreeView = false;
        await ShellFixture.PumpUntil(() => vm.ChangesItems.Count == 2 && vm.StagedItems.Count == 1);
        var changes = view.FindControl<TableHeader>("ChangesHeader")!;
        var staged = view.FindControl<TableHeader>("StagedHeader")!;
        var list = view.FindControl<ListBox>("ChangesList")!;
        await ShellFixture.PumpUntil(() => list.GetVisualDescendants().OfType<ColumnsPanel>().Count() == 2);

        // Name, Path (the fill), and the row's hover actions and status letter: fixed, so Name's is the one splitter.
        Assert.Equal(4, changes.Columns.Count);
        Assert.True(double.IsNaN(changes.Widths[1]));
        Assert.Single(changes.GetVisualDescendants().OfType<Thumb>());
        var row = list.GetVisualDescendants().OfType<ColumnsPanel>().First();
        Assert.Equal(changes.Widths, ColumnsPanel.GetWidths(row));
        AssertCell(changes, row, 0);

        // Name's splitter widens Name in every row of both lists.
        var splitter = changes.GetVisualDescendants().OfType<Thumb>().Single();
        splitter.RaiseEvent(new Avalonia.Input.VectorEventArgs { RoutedEvent = Thumb.DragDeltaEvent, Source = splitter, Vector = new Avalonia.Vector(40, 0) });
        ShellFixture.Pump();
        Assert.Equal(160, changes.Widths[0]);
        Assert.Equal(160, staged.Widths[0]);
        AssertCell(changes, list.GetVisualDescendants().OfType<ColumnsPanel>().First(), 0);

        // Name's title sorts (by name, ascending at first: again, the other way); Path's sorts by path.
        Assert.Equal(("name", false), (changes.SortKey, changes.SortDescending));
        var name = changes.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Sort by name");
        name.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await ShellFixture.PumpUntil(() => vm.ChangesItems.Select(r => r.Name).SequenceEqual(["Zeta.txt", "Alpha.txt"]));
        Assert.True(vm.SortDescending);
        Assert.Equal(("name", true), (staged.SortKey, staged.SortDescending)); // one sort for both lists
        Assert.Contains(name.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "▼");
        name.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await ShellFixture.PumpUntil(() => vm.ChangesItems.Select(r => r.Name).SequenceEqual(["Alpha.txt", "Zeta.txt"]));
        var path = changes.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Sort by path");
        path.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(vm.SortByPath);
        Assert.Equal(("path", false), (vm.SortKey, vm.SortDescending));

        // Letting go keeps both for the next window.
        splitter.RaiseEvent(new Avalonia.Input.VectorEventArgs { RoutedEvent = Thumb.DragCompletedEvent, Source = splitter });
        Assert.Equal(("path", 160.0), (TableStates.Get("gitChanges")!.Sort, TableStates.Get("gitChanges")!.Widths![0]));
        TableStates.Restore(null);
    }

    [AvaloniaFact]
    public async Task The_history_resizes_its_columns_and_its_graph_column_follows_the_lanes()
    {
        TableStates.Restore(null);
        var f = Repository(out var folder);
        await using var fixture = f;

        // Four branches off the first commit and one on main: five lanes, wider than the graph column's 44 px.
        foreach (var branch in new[] { "one", "two", "three", "four" })
        {
            Git(folder, "switch", "-q", "-c", branch, "main");
            File.WriteAllText(Path.Combine(folder, branch + ".txt"), branch + "\n");
            Git(folder, "add", ".");
            Git(folder, "commit", "-q", "-m", "On " + branch);
        }

        Git(folder, "switch", "-q", "main");
        File.WriteAllText(Path.Combine(folder, "main.txt"), "main\n");
        Git(folder, "add", ".");
        Git(folder, "commit", "-q", "-m", "On main");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "BuildAndRun.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Git.Status is { Branch: "main" } && Equals(f.Shell.Workbench.Context.GetValue("gitRepository"), true));
        await f.RunAsync("git.history");
        await ShellFixture.PumpUntil(() => f.Shell.Layout.Documents.OfType<GitRepositoryDocument>().Any(d => d.ViewModel.History is { IsLoading: false } h && h.Rows.Count >= 2));
        var history = f.Shell.Layout.Documents.OfType<GitRepositoryDocument>().Single().ViewModel.History!;
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<GitHistoryView>().Any(v => v.IsEffectivelyVisible));
        var view = f.Window.GetVisualDescendants().OfType<GitHistoryView>().First(v => v.IsEffectivelyVisible);
        var header = view.FindControl<TableHeader>("Header")!;
        var list = view.FindControl<ListBox>("List")!;
        await ShellFixture.PumpUntil(() => list.GetVisualDescendants().OfType<ColumnsPanel>().Any());

        // Branch / Tag, Graph (fixed: it follows the lanes), Message (the fill), Author, Date, ID; no sort.
        Assert.Equal(6, header.Columns.Count);
        Assert.All(header.Columns, c => Assert.Null(c.SortKey));
        Assert.True(double.IsNaN(header.Widths[2]));
        Assert.Equal(4, header.GetVisualDescendants().OfType<Thumb>().Count()); // none on the graph's or ID's (its right edge is the row's); the message's resizes Author
        var row = list.GetVisualDescendants().OfType<ColumnsPanel>().First();
        Assert.Equal(header.Widths, ColumnsPanel.GetWidths(row));

        // Author's splitter widens Author in the rows.
        header.Resize(3, 30);
        ShellFixture.Pump();
        Assert.Equal(160, header.Widths[3]);
        AssertCell(header, list.GetVisualDescendants().OfType<ColumnsPanel>().First(), 3);

        // All branches: more lanes, and the graph's column widens with them.
        Assert.Equal(44, header.Widths[GitHistoryView.GraphColumn]);
        history.AllBranches = true;
        await ShellFixture.PumpUntil(() => history is { IsLoading: false } && history.Lanes >= 4);
        Assert.True(history.GraphWidth > 44);
        await ShellFixture.PumpUntil(() => header.Widths[GitHistoryView.GraphColumn] == history.GraphWidth);
        TableStates.Restore(null);
    }

    [AvaloniaFact]
    public void The_data_grids_columns_start_at_their_measured_widths_and_resize()
    {
        var model = new DataGridModel([new ResultColumn("Id", "int"), new ResultColumn("Name", "nvarchar", true)], editable: false);
        model.Rows.Add(new DataRowViewModel(["1", "A rather long name for a row"]));
        model.Rows.Add(new DataRowViewModel(["2", null]));
        model.Measure();
        var grid = new DataGridView { Model = model };
        var window = new Window { Width = 800, Height = 400, Content = grid };
        window.Show();
        ShellFixture.Pump();

        // The row marker, a column per result column at its measured width, and an empty one for the rest of the pane.
        var header = grid.Header!;
        Assert.Equal([22, model.Widths[0], model.Widths[1], double.NaN], header.Widths);
        Assert.Equal(["", "Id", "Name", ""], header.Columns.Select(c => c.Header));
        Assert.Equal("Name (nvarchar, null)", header.Columns[2].ToolTip);
        Assert.All(header.Columns, c => Assert.Null(c.SortKey)); // a page's rows: not sorted here
        var row = grid.List.GetVisualDescendants().OfType<ColumnsPanel>().First();
        Assert.InRange(CellWidth(row, 2), model.Widths[1] - 1, model.Widths[1] + 1); // not squeezed: the grid scrolls instead

        // Name's splitter widens it in every row, and the grid, wider than the pane, scrolls sideways.
        header.Resize(2, 600);
        ShellFixture.Pump();
        Assert.InRange(CellWidth(grid.List.GetVisualDescendants().OfType<ColumnsPanel>().First(), 2), model.Widths[1] + 599, model.Widths[1] + 601);
        var scroll = grid.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.True(scroll.Extent.Width > scroll.Viewport.Width);

        // A new model, new columns: none kept from the last.
        var other = new DataGridModel([new ResultColumn("Total", "bigint")], editable: true);
        other.Rows.Add(new DataRowViewModel(["7"]));
        other.Measure();
        grid.Model = other;
        ShellFixture.Pump();
        Assert.Equal([22, other.Widths[0], double.NaN], grid.Header!.Widths);
        Assert.Single(grid.GetVisualDescendants().OfType<TableHeader>());
        Assert.NotNull(grid.List.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()); // editable: a text box per cell
        window.Close();
    }
}
