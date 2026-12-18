using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Codalus.Debugging;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Debugging;

namespace Codalus.Shell.Tests;

/// <summary>
/// The debugger's tables (Modules, Processes, Threads, Parallel Watch) on the shared table header (1.4): the header's
/// columns are the rows' columns, its splitters resize them, and a title sorts the rows by its column, again the other way.
/// </summary>
[Collection(TableStatesSerial.Name)]
public sealed class TableWindowsDebuggerTests
{
    /// <summary>
    /// Shows <paramref name="view"/> (which reads its rows from the debugger, none, as it's shown), then gives it
    /// <paramref name="rows"/> and checks its header against them; returns the header and the list.
    /// </summary>
    private static (TableHeader Header, ListBox List, Window Window) Show(Control view, int columns, Action fill, int rows)
    {
        var window = new Window { Width = 900, Height = 400, Content = view };
        window.Show();
        ShellFixture.Pump();
        fill();
        ShellFixture.Pump();
        var header = view.GetVisualDescendants().OfType<TableHeader>().Single();
        var list = view.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "List");
        Assert.Same(list, header.Target);
        Assert.Equal(columns, header.Columns.Count);
        Assert.Equal(1, header.Widths.Count(double.IsNaN)); // one column fills
        var items = list.GetVisualDescendants().OfType<ListBoxItem>().ToList();
        Assert.Equal(rows, items.Count);
        var panel = items[0].GetVisualDescendants().OfType<ColumnsPanel>().First();
        Assert.Equal(header.Widths, ColumnsPanel.GetWidths(panel));
        Assert.All(panel.Children, c => Assert.InRange(ColumnsPanel.GetColumn(c), 0, columns - 1));

        // The first resizable fixed column's splitter widens it in the rows too.
        var column = Enumerable.Range(0, columns).First(i => !double.IsNaN(header.Widths[i]) && !header.Columns[i].IsFixed);
        var before = header.Widths[column];
        header.Resize(column, 30);
        Assert.Equal(before + 30, ColumnsPanel.GetWidths(panel)![column]);
        return (header, list, window);
    }

    /// <summary>Clicks the title of the column sorted by <paramref name="key"/>.</summary>
    private static void Click(TableHeader header, string key)
    {
        var index = header.Columns.IndexOf(header.Columns.Single(c => c.SortKey == key));
        var button = header.GetVisualDescendants().OfType<Button>().Single(b => ColumnsPanel.GetColumn((Control)b.GetVisualParent()!) == index);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ShellFixture.Pump();
    }

    private static List<T> Shown<T>(ListBox list) => [.. list.ItemsSource!.Cast<T>()];

    [AvaloniaFact]
    public async Task Modules_sort_by_each_title()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        var modules = new ModulesViewModel(f.Shell.Debugger);
        var (header, list, window) = Show(new ModulesView { DataContext = modules }, 5, () => modules.Rows.Reset(
        [
            new ModuleRow(new DebugModule("1", "System.Runtime.dll", "/dotnet/System.Runtime.dll", "Symbols loaded.", true, false, 0)),
            new ModuleRow(new DebugModule("2", "App.dll", "/app/App.dll", "No symbols: there's no PDB.", false, true, 1)),
            new ModuleRow(new DebugModule("3", "Lib.dll", "/app/Lib.dll", "Symbols loaded.", false, true, 10)),
        ]), 3);

        Assert.Same(modules.Rows, list.ItemsSource); // unsorted: the order they loaded in
        Click(header, "name");
        Assert.Equal(["App.dll", "Lib.dll", "System.Runtime.dll"], Shown<ModuleRow>(list).Select(r => r.Name));
        Click(header, "name");
        Assert.Equal(["System.Runtime.dll", "Lib.dll", "App.dll"], Shown<ModuleRow>(list).Select(r => r.Name));
        Click(header, "order");
        Assert.Equal(["1", "2", "11"], Shown<ModuleRow>(list).Select(r => r.Order)); // as numbers
        Click(header, "order");
        Assert.Equal(["11", "2", "1"], Shown<ModuleRow>(list).Select(r => r.Order));

        // A refresh's new rows come sorted.
        modules.Rows.Reset([.. modules.Rows, new ModuleRow(new DebugModule("4", "Zed.dll", "/app/Zed.dll", null, null, null, 5))]);
        ShellFixture.Pump();
        Assert.Equal(["11", "6", "2", "1"], Shown<ModuleRow>(list).Select(r => r.Order));
        window.Close();
        TableStates.Restore(null);
    }

    [AvaloniaFact]
    public async Task Processes_sort_by_each_title()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        var processes = new ProcessesViewModel(f.Shell.Debugger, _ => { });
        var (header, list, _) = Show(new ProcessesView { DataContext = processes }, 5, () => processes.Rows.Reset(
        [
            new ProcessRow(900, "web", "/app/web", "", "Running", "Launched"),
            new ProcessRow(42, "api", "/app/api", "", "Break", "Attached"),
        ]), 2);

        Click(header, "id");
        Assert.Equal([42, 900], Shown<ProcessRow>(list).Select(r => r.Id));
        Click(header, "id");
        Assert.Equal([900, 42], Shown<ProcessRow>(list).Select(r => r.Id));
        Click(header, "state");
        Assert.Equal(["Break", "Running"], Shown<ProcessRow>(list).Select(r => r.State));
        list.SelectedItem = processes.Rows[0];
        Click(header, "name");
        Assert.Equal(["api", "web"], Shown<ProcessRow>(list).Select(r => r.Name));
        Assert.Same(processes.Rows[0], list.SelectedItem); // the menu's row stays selected
        TableStates.Restore(null);
    }

    [AvaloniaFact]
    public async Task Threads_sort_by_each_title_and_flag()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        var threads = new ThreadsViewModel(f.Shell.Debugger);
        ThreadRow Row(int id, string name, string location, bool flagged) => new(new DapThread(id, name), location, id == 1, flagged, (_, _) => { });
        var (header, list, _) = Show(new ThreadsView { DataContext = threads }, 6,
            () => threads.Rows.Reset([Row(1, "Main Thread", "Program.Main", false), Row(12, "Worker", "Worker.Run", true), Row(3, "Ticker", "Ticker.Tick", false)]), 3);

        // The marker's column keeps its place and has no splitter; flagged and frozen sort by their tooltips' columns.
        Assert.True(header.Columns[0].IsFixed);
        Assert.Null(header.Columns[0].SortKey);
        Click(header, "id");
        Assert.Equal([1, 3, 12], Shown<ThreadRow>(list).Select(r => r.DisplayId));
        Click(header, "id");
        Assert.Equal([12, 3, 1], Shown<ThreadRow>(list).Select(r => r.DisplayId));
        Click(header, "location");
        Assert.Equal(["Program.Main", "Ticker.Tick", "Worker.Run"], Shown<ThreadRow>(list).Select(r => r.Location));
        Click(header, "flag");
        Assert.Equal("Worker", Shown<ThreadRow>(list)[0].Name); // flagged first
        TableStates.Restore(null);
    }

    [AvaloniaFact]
    public async Task Parallel_watch_sorts_by_each_title()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        var watch = new ParallelWatchViewModel(f.Shell.Debugger);
        var (header, list, _) = Show(new ParallelWatchView { DataContext = watch }, 3, () =>
        {
            watch.Rows.Clear();
            watch.Rows.Add(new ParallelWatchRow(20, "20 Worker", "Worker.Run", "7"));
            watch.Rows.Add(new ParallelWatchRow(3, "3 Main Thread", "Program.Main", "12"));
        }, 2);

        Click(header, "thread");
        Assert.Equal([3, 20], Shown<ParallelWatchRow>(list).Select(r => r.ThreadId));
        Click(header, "value");
        Assert.Equal(["7", "12"], Shown<ParallelWatchRow>(list).Select(r => r.Value)); // numbers in text, by value
        Click(header, "value");
        Assert.Equal(["12", "7"], Shown<ParallelWatchRow>(list).Select(r => r.Value));

        // A new evaluation's rows come sorted.
        watch.Rows.Add(new ParallelWatchRow(9, "9 Ticker", "Ticker.Tick", "30"));
        Assert.Equal(["30", "12", "7"], Shown<ParallelWatchRow>(list).Select(r => r.Value));
        TableStates.Restore(null);
    }
}
