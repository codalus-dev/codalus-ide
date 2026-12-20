using Codalus.LanguageServices.Protocol;
using Codalus.Plugins.Protocol;
using Codalus.Workbench.Godot;
using Codalus.Workbench.Testing;

namespace Codalus.Workbench.Tests;

/// <summary>
/// GdUnit4's and GUT's tests in the Test Explorer (M77c): the items, each framework's runner's arguments, and the results
/// read from the JUnit XML each wrote in a real run with Godot 4.8 (<c>TestData/Godot</c>: GdUnit4 7.0.0, GUT 9.6.1).
/// </summary>
public sealed class GodotTestControllerTests
{
    private const string Game = "/games/contoso";

    private static readonly GodotTestSuite s_calc = new(
        "file:///games/contoso/test/calc_test.gd", "res://test/calc_test.gd", "calc_test", GodotTestController.GdUnit4, Range(0, 0),
        [new("test_adds", Range(2, 5)), new("test_fails", Range(5, 5)), new("test_params", Range(8, 5)), new("test_skipped", Range(11, 5))]);

    private static readonly GodotTestSuite s_inventory = new(
        "file:///games/contoso/test/test_inventory.gd", "res://test/test_inventory.gd", "test_inventory", GodotTestController.Gut, Range(0, 0),
        [new("test_adds_an_item", Range(2, 5)), new("test_fails", Range(5, 5)), new("test_pending", Range(8, 5)), new("test_adds_an_item_twice", Range(11, 5))]);

    private static Codalus.LanguageServices.Protocol.Range Range(int line, int character) => new(new Position(line, character), new Position(line, character + 4));

    private static string Recorded(string name) => Path.Combine(DataHostTests.Metadata("CodalusRepoRoot"), "tests", "Codalus.Workbench.Tests", "TestData", "Godot", name);

    private static TestNode Node(TestService service, string id) => service.Find(TestNode.KeyOf(GodotTestController.ControllerId, id))!;

    private static (TestService Service, GodotTestController Controller, List<GodotTestRun> Runs) Create(string[] frameworks, Func<GodotTestRun, int?>? run = null)
    {
        var service = new TestService();
        List<GodotTestRun> runs = [];
        var controller = new GodotTestController(
            service,
            _ => Task.FromResult<GodotTestsResult?>(new GodotTestsResult([new GodotTestProject(Game, frameworks, [s_calc, s_inventory])])),
            (r, _) =>
            {
                runs.Add(r);
                return Task.FromResult(run is null ? 0 : run(r));
            });
        return (service, controller, runs);
    }

    /// <summary>Writes the recorded results where the run's runner would have.</summary>
    private static int? Report(GodotTestRun run)
    {
        if (run.Framework == GodotTestController.GdUnit4)
        {
            Directory.CreateDirectory(Path.Combine(run.Report, "report_1"));
            File.Copy(Recorded("gdunit4-results.xml"), Path.Combine(run.Report, "report_1", "results.xml"));
            return 100;
        }

        File.Copy(Recorded("gut-results.xml"), run.Report);
        return 1;
    }

    [Fact]
    public async Task A_games_suites_and_tests_are_listed_under_it_and_nothing_without_them()
    {
        var (service, controller, _) = Create(["gdunit4", "gut"]);
        await controller.RefreshAsync(TestContext.Current.CancellationToken);

        var game = Node(service, GodotTestController.ProjectId(Game));
        Assert.Equal(("contoso", null), (game.Label, game.Error));
        Assert.Equal(["calc_test", "test_inventory"], game.Children.Select(c => c.Label));
        var calc = game.Children[0];
        Assert.Equal(("res://test/calc_test.gd", "GdUnit4"), (calc.Description, calc.Traits.Single(t => t.Name == "Framework").Value));
        Assert.Equal(["test_adds", "test_fails", "test_params", "test_skipped"], calc.Children.Select(c => c.Label));
        Assert.Equal(new RangeDto(5, 5, 5, 9), calc.Children[1].Range);

        // Without GUT in addons/, its suites say why they can't run.
        var (without, missing, _) = Create(["gdunit4"]);
        await missing.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Contains("addons/gut", Node(without, GodotTestController.ProjectId(Game)).Error, StringComparison.Ordinal);

        // A workspace without suites registers no Godot controller.
        var empty = new TestService();
        using var none = new GodotTestController(empty, _ => Task.FromResult<GodotTestsResult?>(new GodotTestsResult([])), (_, _) => Task.FromResult<int?>(0));
        await none.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Empty(empty.Read(roots => roots.ToList()));
    }

    [Fact]
    public async Task A_run_reads_each_frameworks_junit_results_into_the_tests()
    {
        var (service, controller, runs) = Create(["gdunit4", "gut"], Report);
        await controller.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.True(await service.RunAsync(TestRunKind.Run, null, TestContext.Current.CancellationToken));

        Assert.Equal(["gdunit4", "gut"], runs.Select(r => r.Framework));
        Assert.All(runs, r => Assert.Equal((Game, false), (r.GameDirectory, r.Debug)));

        // GdUnit4: a parameterized test failed when one of its cases did; a failure says where.
        Assert.Equal(TestOutcome.Passed, Node(service, GodotTestController.TestId(s_calc, "test_adds")).Outcome);
        var fails = Node(service, GodotTestController.TestId(s_calc, "test_fails"));
        Assert.Equal(TestOutcome.Failed, fails.Outcome);
        var message = Assert.Single(fails.Result!.Messages);
        Assert.Contains("but was", message.Message, StringComparison.Ordinal);
        Assert.Equal((s_calc.Uri, 6), (message.Uri, message.Range!.StartLine));
        var parameters = Node(service, GodotTestController.TestId(s_calc, "test_params"));
        Assert.Equal(TestOutcome.Failed, parameters.Outcome);
        Assert.StartsWith("test_params:1 (2, 2, 5): ", Assert.Single(parameters.Result!.Messages).Message, StringComparison.Ordinal);
        Assert.Equal(TestOutcome.Skipped, Node(service, GodotTestController.TestId(s_calc, "test_skipped")).Outcome);

        // GUT: a failure's line, and a pending test skipped.
        Assert.Equal(TestOutcome.Passed, Node(service, GodotTestController.TestId(s_inventory, "test_adds_an_item")).Outcome);
        var gutFails = Assert.Single(Node(service, GodotTestController.TestId(s_inventory, "test_fails")).Result!.Messages);
        Assert.Equal((s_inventory.Uri, 6), (gutFails.Uri, gutFails.Range!.StartLine));
        Assert.Contains("two isn't three", gutFails.Message, StringComparison.Ordinal);
        Assert.Equal(TestOutcome.Skipped, Node(service, GodotTestController.TestId(s_inventory, "test_pending")).Outcome);
    }

    [Fact]
    public async Task Picking_tests_narrows_each_runners_arguments_and_only_they_get_results()
    {
        var (service, controller, runs) = Create(["gdunit4", "gut"], Report);
        await controller.RefreshAsync(TestContext.Current.CancellationToken);

        // One GdUnit4 test: its suite, with the suite's other tests left out.
        await service.RunAsync(TestRunKind.Run, [Node(service, GodotTestController.TestId(s_calc, "test_fails")).Key], TestContext.Current.CancellationToken);
        var gdunit = Assert.Single(runs).Arguments;
        Assert.Equal(["--headless", "-s", "res://addons/gdUnit4/bin/GdUnitCmdTool.gd", "-c", "-rd"], gdunit.Take(5));
        Assert.Equal(["-a", "res://test/calc_test.gd", "-i", "res://test/calc_test.gd:test_adds", "-i", "res://test/calc_test.gd:test_params", "-i", "res://test/calc_test.gd:test_skipped"], gdunit.Skip(6));

        // One GUT test: GUT matches names by substring, so test_adds_an_item_twice runs too, but only the picked one gets its result.
        runs.Clear();
        await service.RunAsync(TestRunKind.Run, [Node(service, GodotTestController.TestId(s_inventory, "test_adds_an_item")).Key], TestContext.Current.CancellationToken);
        var gut = Assert.Single(runs).Arguments;
        Assert.Equal(["--headless", "-s", "res://addons/gut/gut_cmdln.gd", "-gexit"], gut.Take(4));
        Assert.Equal(["-gtest=res://test/test_inventory.gd", "-gselect=test_inventory.gd", "-gunit_test_name=test_adds_an_item"], gut.Skip(5));
        Assert.Equal(TestOutcome.Passed, Node(service, GodotTestController.TestId(s_inventory, "test_adds_an_item")).Outcome);
        Assert.Equal(TestOutcome.None, Node(service, GodotTestController.TestId(s_inventory, "test_adds_an_item_twice")).Outcome);
    }

    [Fact]
    public async Task A_runner_that_wrote_nothing_or_a_missing_framework_errs_the_tests_with_why()
    {
        var (service, controller, runs) = Create(["gdunit4"], r =>
        {
            r.Output("\u001b[31mSCRIPT ERROR: Parse Error: Unexpected \"(\".\u001b[0m\n");
            return 1;
        });
        await controller.RefreshAsync(TestContext.Current.CancellationToken);
        await service.RunAsync(TestRunKind.Run, null, TestContext.Current.CancellationToken);

        var adds = Node(service, GodotTestController.TestId(s_calc, "test_adds"));
        Assert.Equal(TestOutcome.Errored, adds.Outcome);
        Assert.Equal("The test runner wrote no results (exit code 1). SCRIPT ERROR: Parse Error: Unexpected \"(\".", Assert.Single(adds.Result!.Messages).Message);

        // GUT isn't in addons/: its run doesn't start, and its tests say why.
        Assert.Equal(["gdunit4"], runs.Select(r => r.Framework));
        var gut = Node(service, GodotTestController.TestId(s_inventory, "test_fails"));
        Assert.Equal(TestOutcome.Errored, gut.Outcome);
        Assert.Contains("addons/gut", Assert.Single(gut.Result!.Messages).Message, StringComparison.Ordinal);

        // Debug runs the same runner, under the debugger.
        runs.Clear();
        await service.RunAsync(TestRunKind.Debug, [Node(service, GodotTestController.SuiteId(s_calc)).Key], TestContext.Current.CancellationToken);
        Assert.True(Assert.Single(runs).Debug);
    }
}
