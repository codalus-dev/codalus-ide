using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Tests;
using Codalus.Plugins.Protocol;
using Codalus.Workbench.Testing;
using Codalus.Workbench.Wcf;

namespace Codalus.Shell.Tests;

/// <summary>
/// The tables whose rows are a tree or groups (1.4): Find Results, Code Coverage Results, Code Metrics and the WCF Test
/// Client's request form take the shared header. Their splitters resize a column in every row; they don't sort, their
/// order being the tree's; and Code Metrics' nested rows keep their metrics under the header's titles.
/// </summary>
[Collection(TableStatesSerial.Name)]
public sealed class TableWindowsTreesTests
{
    private static Window Host(Control content, double width = 1100, double height = 600)
    {
        var window = new Window { Width = width, Height = height, Content = content };
        window.Show();
        ShellFixture.Pump();
        ShellFixture.Pump();
        return window;
    }

    /// <summary>A visual's left edge in its window.</summary>
    private static double Left(Visual visual) => visual.TranslatePoint(default, TopLevel.GetTopLevel(visual)!)!.Value.X;

    /// <summary>The rows' panels in <paramref name="target"/> that are shown.</summary>
    private static List<ColumnsPanel> Rows(Visual target) =>
        [.. target.GetVisualDescendants().OfType<ColumnsPanel>().Where(p => p.IsEffectivelyVisible && p.Bounds.Width > 0)];

    /// <summary>The header's title cell of <paramref name="column"/>.</summary>
    private static Control Title(TableHeader header, int column) =>
        header.GetVisualDescendants().OfType<ColumnsPanel>().First().Children.Single(c => ColumnsPanel.GetColumn(c) == column);

    /// <summary>A row's cell of <paramref name="column"/> (the first child that sits in it).</summary>
    private static Control Cell(ColumnsPanel row, int column) => row.Children.First(c => ColumnsPanel.GetColumn(c) == column);

    /// <summary>A cell's left edge with its margin: the column's.</summary>
    private static double CellLeft(Control cell) => Left(cell) - cell.Margin.Left;

    /// <summary>A cell's width with its margin: the column's.</summary>
    private static double Width(Control cell) => cell.Bounds.Width + cell.Margin.Left + cell.Margin.Right;

    /// <summary>
    /// The header has as many columns as the rows, one of them filling and none sorting; the rows' columns line up with
    /// the header's titles; and a splitter's drag widens <paramref name="column"/> in the header and every row.
    /// </summary>
    private static async Task AssertResizes(TableHeader header, Visual target, int fill, int column, double width)
    {
        await ShellFixture.PumpUntil(() => Rows(target).Count > 0);
        var row = Rows(target)[0];
        Assert.Equal(header.Columns.Count, header.Widths.Count);
        Assert.Equal(header.Widths, ColumnsPanel.GetWidths(row));
        Assert.Equal(fill, ColumnsPanel.FillColumn(header.Widths));
        Assert.All(header.Columns, c => Assert.Null(c.SortKey));
        Assert.DoesNotContain(header.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("tableColumn"));
        // The first row whose cell in the column shows (a group's header row spans the columns instead).
        ColumnsPanel Shown() => Rows(target).First(r => Cell(r, column).IsEffectivelyVisible);
        await ShellFixture.PumpUntil(() => Math.Abs(Left(Title(header, column)) - CellLeft(Cell(Shown(), column))) < 1.5,
            describe: () => $"title at {Left(Title(header, column))}, cell at {CellLeft(Cell(Shown(), column))}");

        Assert.Equal(width, header.Widths[column]);
        header.Resize(column, 40);
        ShellFixture.Pump();
        Assert.Equal(width + 40, header.Widths[column]);
        Assert.All(Rows(target).Where(r => Cell(r, column).IsEffectivelyVisible), r => Assert.Equal(width + 40, Width(Cell(r, column)), 1));
        Assert.Equal(width + 40, Title(header, column).Bounds.Width, 1);
    }

    [AvaloniaFact]
    public async Task Find_results_resize_their_columns_with_code_taking_the_rest()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        var folder = Directory.CreateTempSubdirectory("codalus-find-table-").FullName;
        var window = (Window?)null;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "Program.cs"), "var person = new Person();\nSystem.Console.WriteLine(person);\n", TestContext.Current.CancellationToken);
            f.Shell.FindReplace.Query = "person";
            f.Shell.FindReplace.LookIn = folder;
            await f.Shell.FindReplace.FindAllAsync();
            var view = new FindResultsView { DataContext = f.Shell.FindResults };
            window = Host(view);
            var header = view.GetVisualDescendants().OfType<TableHeader>().Single();
            var list = view.FindControl<ListBox>("List")!;
            Assert.Same(list, header.Target);
            Assert.Equal(["Code", "File", "Line", "Col"], header.Columns.Select(c => c.Header));
            await AssertResizes(header, list, fill: 0, column: 1, width: 200);

            // A file's header row spans every column; a match sits in the first.
            await ShellFixture.PumpUntil(() => Rows(list).Any(r => r.DataContext is FindResultRow { IsHeader: true }));
            var fileRow = Rows(list).First(r => r.DataContext is FindResultRow { IsHeader: true });
            Assert.Equal(4, ColumnsPanel.GetColumnSpan(fileRow.Children[0]));
            Assert.Equal(fileRow.Bounds.Width, fileRow.Children[0].Bounds.Width + fileRow.Children[0].Margin.Left, 1);
        }
        finally
        {
            window?.Close();
            Directory.Delete(folder, recursive: true);
            TableStates.Restore(null);
        }
    }

    [AvaloniaFact]
    public async Task Coverage_results_resize_their_columns_with_the_names_taking_the_rest()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        var file = Path.Combine(f.UserData, "Calc.cs");
        await File.WriteAllTextAsync(file, "namespace Calc;\n", TestContext.Current.CancellationToken);
        var uri = DocumentUris.FromPath(file);
        f.Shell.Tests.RunCoverage(new TestRunCoverageParams(
            "run-1",
            [new FileCoverageDto(uri, [new(0, 1, 0, 0)])],
            [new MethodCoverageDto("Calc", "Calc", "Arithmetic", "Add(int, int)", uri, 0, 1, 1, 0, 0)]));
        var results = f.Shell.CoverageResults;
        await ShellFixture.PumpUntil(() => results.Rows.Count > 0);
        var view = new CoverageResultsView { DataContext = results };
        var window = Host(view);
        try
        {
            var header = view.GetVisualDescendants().OfType<TableHeader>().Single();
            var list = view.FindControl<TreeRowsList>("List")!;
            Assert.Same(list, header.Target);
            Assert.Equal(["Name", "Lines", "Covered", "Branches"], header.Columns.Select(c => c.Header));
            await AssertResizes(header, list, fill: 0, column: 2, width: 80);
            // The progress bar fills its column, whatever its width.
            var bar = Rows(list)[0].Children.OfType<ProgressBar>().Single();
            header.Resize(1, 30);
            ShellFixture.Pump();
            Assert.Equal(150, Width(bar), 1);
        }
        finally
        {
            window.Close();
            TableStates.Restore(null);
        }
    }

    [AvaloniaFact]
    public async Task Code_metrics_keep_a_nested_rows_metrics_under_the_titles_as_they_resize()
    {
        TableStates.Restore(null);
        static CodeMetricsItem Item(string name, string kind, params CodeMetricsItem[] children) => new(name, kind, 80, 3, 1, 4, 20, 10, children);
        var result = new CodeMetricsResult([Item("App", "project", Item("App.Core", "namespace", Item("Person", "type", Item("Greet()", "member"))))]);
        var metrics = new CodeMetricsViewModel((_, _) => Task.FromResult<CodeMetricsResult?>(result), _ => Task.CompletedTask, _ => Task.CompletedTask);
        await metrics.CalculateAsync(projectOnly: false);
        foreach (var node in metrics.Roots.SelectMany(r => r.DescendantsAndSelf()))
        {
            node.IsExpanded = true;
        }

        var view = new CodeMetricsView { DataContext = metrics };
        var window = Host(view);
        try
        {
            var header = view.GetVisualDescendants().OfType<TableHeader>().Single();
            var tree = view.FindControl<TreeView>("Tree")!;
            Assert.Same(tree, header.Target);
            await ShellFixture.PumpUntil(() => Rows(tree).Count == 4);
            await AssertResizes(header, tree, fill: 0, column: 1, width: 90);

            // Each metric of the member, three levels down, sits under its title and the project's, the hierarchy
            // narrowing by the indent instead.
            var rows = Rows(tree);
            var project = rows.Single(r => r.DataContext is MetricsNodeViewModel { Name: "App" });
            var member = rows.Single(r => r.DataContext is MetricsNodeViewModel { Name: "Greet()" });
            for (var column = 1; column < header.Columns.Count; column++)
            {
                Assert.Equal(Left(Title(header, column)), CellLeft(Cell(project, column)), 1);
                Assert.Equal(CellLeft(Cell(project, column)), CellLeft(Cell(member, column)), 1);
                Assert.Equal(Width(Cell(project, column)), Width(Cell(member, column)), 1);
            }

            Assert.True(Width(Cell(member, 0)) < Width(Cell(project, 0)), "the hierarchy narrows by the indent");
        }
        finally
        {
            window.Close();
            TableStates.Restore(null);
        }
    }

    [AvaloniaFact]
    public async Task The_wcf_request_form_resizes_name_and_type_with_the_value_taking_the_rest()
    {
        TableStates.Restore(null);
        var wsdl = Path.Combine(ShellFixture.RepoRoot, "samples", "Wcf", "contracts", "CalculatorService.wsdl");
        MockHttpServer? server = null;
        server = new MockHttpServer(_ => MockHttpResponse.Text(File.ReadAllText(wsdl).Replace("http://localhost:5280/", server!.BaseUrl + "/", StringComparison.Ordinal), contentType: "text/xml; charset=utf-8"));
        await using var _ = server;
        using var client = new WcfTestClient();
        var wcf = new WcfTestClientViewModel(client, server.BaseUrl + "/CalculatorService.svc", () => Task.FromResult<IReadOnlyList<DiscoveredService>>([]), () => Task.FromResult<string?>(null));
        await wcf.LoadAsync();
        Assert.True(wcf.Error is null, wcf.Error);
        var view = new WcfTestClientView { DataContext = wcf };
        var window = Host(view, 1100, 760);
        try
        {
            wcf.Select("Greet");
            ShellFixture.Pump();
            var header = view.GetVisualDescendants().OfType<TableHeader>().Single();
            var fields = view.FindControl<ItemsControl>("FieldList")!;
            Assert.Same(fields, header.Target);
            Assert.True(header.IsEffectivelyVisible);
            // Name and Type have splitters; Value fills; the actions and Nil keep their widths.
            Assert.Equal(2, header.GetVisualDescendants().OfType<Thumb>().Count());
            await AssertResizes(header, fields, fill: 2, column: 0, width: 180);

            // A nested field's name indents inside its column; its type and value stay under their titles.
            var rows = Rows(fields);
            var person = rows.Single(r => r.DataContext == wcf.Row("person"));
            var name = rows.Single(r => r.DataContext == wcf.Row("person.Name"));
            Assert.Equal(CellLeft(Cell(person, 1)), CellLeft(Cell(name, 1)), 1);
            Assert.Equal(Left(Title(header, 2)), CellLeft(Cell(name, 2)), 1);
        }
        finally
        {
            window.Close();
            TableStates.Restore(null);
        }
    }
}
