using Codalus.LanguageServices.Protocol;
using Codalus.Plugins.Protocol;
using Codalus.Projects.Protocol;
using Codalus.Workbench.Plugins;
using Codalus.Workbench.Testing;
using Range = Codalus.LanguageServices.Protocol.Range;

namespace Codalus.Workbench.Tests;

/// <summary>
/// Continuous testing (M74a, ADR 0138): a save's changed lines against the last tested text, the tests the analysis
/// finds mapped to the Test Explorer's items, edits it can't bound run with their projects' tests, one run at a time.
/// </summary>
public sealed class ContinuousTestingTests : IDisposable
{
    private const string Controller = "codalus.dotnettest:dotnet";
    private static readonly string s_root = Path.Combine(Path.GetTempPath(), "codalus-continuous");
    private static readonly string s_library = Path.Combine(s_root, "App.Core", "Shapes.cs");
    private static readonly string s_testFile = Path.Combine(s_root, "App.Tests", "ShapeTests.cs");
    private static readonly string s_testProject = Path.Combine(s_root, "App.Tests", "App.Tests.csproj");
    private readonly TestService _tests = new();
    private readonly List<string[]?> _runs = [];
    private readonly List<ImpactedTestsParams> _asked = [];

    public ContinuousTestingTests()
    {
        _tests.ControllerCreated(new TestControllerParams("codalus.dotnettest", Controller, ".NET"), new Connection(_runs));
        _tests.ProfilesUpdated(new TestProfilesParams(Controller, [new TestProfileDto("p1", "Run", "run", true)], CanRefresh: true));
        var file = DocumentUris.FromPath(s_testFile);
        _tests.ItemsUpdated(new TestItemsUpdateParams(Controller,
        [
            new TestItemDto("P", null, "App.Tests", null, DocumentUris.FromPath(s_testProject), null, null, null, null),
            new TestItemDto("P|c:ShapeTests", "P", "ShapeTests", null, file, new RangeDto(2, 0, 20, 1), null, null, null),
            new TestItemDto("P|m:Area", "P|c:ShapeTests", "Area", null, file, new RangeDto(5, 4, 8, 5), null, null, null),
            new TestItemDto("P|m:Perimeter", "P|c:ShapeTests", "Perimeter", null, file, new RangeDto(11, 4, 14, 5), null, null, null),
        ], []));
    }

    public void Dispose() => _tests.Dispose();

    private ContinuousTesting Create(Func<ImpactedTestsParams, CancellationToken, Task<ImpactedTestsResult?>> impact, Func<string, IReadOnlyList<string>>? projects = null) =>
        new(_tests, async (p, ct) =>
        {
            lock (_asked)
            {
                _asked.Add(p);
            }

            return await impact(p, ct);
        }, projects ?? (_ => []))
        { IsEnabled = true };

    private static ImpactedTestsResult Found(params int[] lines) =>
        new([.. lines.Select(l => new ImpactedTest(DocumentUris.FromPath(s_testFile), new Range(new Position(l, 8), new Position(l, 12)), "ShapeTests.X"))], false, null, 1);

    private static async Task Until(Func<bool> condition, string what)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(20);
        }

        Assert.True(condition(), what);
    }

    private int RunCount
    {
        get
        {
            lock (_runs)
            {
                return _runs.Count;
            }
        }
    }

    [Fact]
    public void Changed_lines_are_0_based_and_a_deletion_is_the_lines_around_it()
    {
        Assert.Equal("1-1", Describe(ContinuousTesting.ChangedLines("a\nb\nc\n", "a\nB\nc\n")));
        Assert.Equal("2-3", Describe(ContinuousTesting.ChangedLines("a\nb\nc\n", "a\nb\nx\ny\nc\n")));
        Assert.Equal("0-1", Describe(ContinuousTesting.ChangedLines("a\nb\nc\n", "a\nc\n")));
        Assert.Equal("", Describe(ContinuousTesting.ChangedLines("a\nb\n", "a\nb\n")));

        static string Describe(IReadOnlyList<Range> ranges) => string.Join(",", ranges.Select(r => $"{r.Start.Line}-{r.End.Line}"));
    }

    [Fact]
    public async Task A_save_runs_the_tests_the_analysis_finds_and_only_them()
    {
        using var continuous = Create((_, _) => Task.FromResult<ImpactedTestsResult?>(Found(5)));
        continuous.Opened(s_library, "class A\n{\n  int X => 1;\n}\n");
        continuous.Saved(s_library, "class A\n{\n  int X => 2;\n}\n");
        await Until(() => continuous.LastRun is not null, "a run finished");

        var change = Assert.Single(Assert.Single(_asked).Changes);
        Assert.Equal(DocumentUris.FromPath(s_library), change.Uri);
        Assert.Equal(2, Assert.Single(change.Ranges).Start.Line);
        Assert.Equal(["P|m:Area"], Assert.Single(_runs)!);
        Assert.Empty(continuous.LastRun!.Projects);
        Assert.Equal(ContinuousTestingState.Idle, continuous.State);

        // The tested text is the next save's baseline: only the new edit is asked about.
        continuous.Saved(s_library, "class A\n{\n  int X => 2;\n  int Y => 3;\n}\n");
        await Until(() => RunCount == 2, "the second run");
        Assert.Equal(3, Assert.Single(_asked[1].Changes).Ranges.Single().Start.Line);
    }

    [Fact]
    public async Task Projects_that_load_during_the_analysis_are_waited_for_and_the_edit_is_analyzed_again()
    {
        // A restore ended: without the packages no method is a test, so the first answer has none.
        string? blocked = null;
        var asked = 0;
        using var continuous = new ContinuousTesting(_tests, (_, _) =>
        {
            if (Interlocked.Increment(ref asked) > 1)
            {
                return Task.FromResult<ImpactedTestsResult?>(Found(5));
            }

            Volatile.Write(ref blocked, "loading");
            return Task.FromResult<ImpactedTestsResult?>(Found());
        }, _ => [])
        { IsEnabled = true, Blocked = () => Volatile.Read(ref blocked) };
        continuous.Opened(s_library, "class A\n{\n  int X => 1;\n}\n");
        continuous.Saved(s_library, "class A\n{\n  int X => 2;\n}\n");
        await Until(() => continuous.WaitingFor == "loading", "the save waits");
        Assert.Equal(ContinuousSkip.None, continuous.Skipped);

        Volatile.Write(ref blocked, null);
        await Until(() => continuous.LastRun is not null, "a run finished");
        Assert.Equal(["P|m:Area"], Assert.Single(_runs)!);
        Assert.Equal(2, asked);
    }

    [Fact]
    public async Task Saves_close_together_run_once_and_a_later_save_cancels_a_run_without_losing_its_edits()
    {
        var first = new TaskCompletionSource<ImpactedTestsResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var continuous = Create((_, ct) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                ct.Register(() => first.TrySetCanceled(ct));
                return first.Task;
            }

            return Task.FromResult<ImpactedTestsResult?>(Found(12));
        });
        continuous.Opened(s_library, "a\nb\nc\nd\n");

        // Two saves within the settling time: one analysis.
        continuous.Saved(s_library, "a\nB\nc\nd\n");
        continuous.Saved(s_library, "a\nB\nC\nd\n");
        await Until(() => Volatile.Read(ref calls) == 1, "the analysis started");
        Assert.Equal("1-2", string.Join(",", _asked[0].Changes.Single().Ranges.Select(r => $"{r.Start.Line}-{r.End.Line}")));

        // A save while it's analyzing cancels it; the next analysis still has every edit since the last tested text.
        continuous.Saved(s_library, "a\nB\nC\nD\n");
        await Until(() => continuous.LastRun is not null, "the run after the cancelled one");
        Assert.Equal("1-3", string.Join(",", _asked[1].Changes.Single().Ranges.Select(r => $"{r.Start.Line}-{r.End.Line}")));
        Assert.Equal(["P|m:Perimeter"], Assert.Single(_runs)!);
    }

    [Fact]
    public async Task Nothing_runs_while_blocked_and_the_save_waits()
    {
        var reason = (string?)"Waiting for the build to end";
        var continuous = new ContinuousTesting(_tests, (_, _) => Task.FromResult<ImpactedTestsResult?>(Found(5)), _ => []) { Blocked = () => Volatile.Read(ref reason) };
        using (continuous)
        {
            continuous.IsEnabled = true;
            continuous.Opened(s_library, "x\n");
            continuous.Saved(s_library, "y\n");
            await Until(() => continuous.WaitingFor is not null, "waiting");
            Assert.Equal(ContinuousTestingState.Waiting, continuous.State);
            await Task.Delay(700, TestContext.Current.CancellationToken);
            Assert.Equal(0, RunCount);

            Volatile.Write(ref reason, null);
            await Until(() => RunCount == 1, "the run once unblocked");
        }
    }

    [Fact]
    public async Task An_edit_the_analysis_cant_bound_runs_its_projects_tests()
    {
        var project = Path.Combine(s_root, "App.Core", "App.Core.csproj");
        using var continuous = Create(
            (_, _) => Task.FromResult<ImpactedTestsResult?>(new ImpactedTestsResult([], true, "changes lines 1–1 outside a type (its usings or namespace)", 0)),
            path => [s_testProject]);
        continuous.Opened(s_library, "using A;\nclass B { }\n");
        continuous.Opened(project, "<Project />\n");
        continuous.Saved(s_library, "using C;\nclass B { }\n");
        await Until(() => continuous.LastRun is not null, "a run");
        Assert.Equal(["P"], Assert.Single(_runs)!);
        Assert.Equal([s_testProject], continuous.LastRun!.Projects);
        Assert.Equal("changes lines 1–1 outside a type (its usings or namespace)", continuous.LastRun.Why);

        // A project file isn't C#: no analysis, its dependents' tests.
        continuous.Saved(project, "<Project Sdk=\"x\" />\n");
        await Until(() => RunCount == 2, "the project file's run");
        Assert.Single(_asked);
        Assert.Null(continuous.LastRun!.Why);
        Assert.Equal([project], continuous.LastRun.Unbounded);
    }

    [Fact]
    public async Task A_save_that_reaches_no_test_runs_nothing()
    {
        using var continuous = Create((_, _) => Task.FromResult<ImpactedTestsResult?>(new ImpactedTestsResult([], false, null, 3)));
        continuous.Opened(s_library, "a\n");
        continuous.Saved(s_library, "b\n");
        await Until(() => continuous.Skipped == ContinuousSkip.NoTestReached, "skipped");
        Assert.Equal(0, RunCount);
        Assert.Equal(ContinuousTestingState.Idle, continuous.State);
    }

    [Fact]
    public async Task Tests_the_explorer_does_not_list_yet_are_waited_for_and_their_edit_is_kept()
    {
        using var tests = new TestService(); // no provider has started
        var projects = new[] { s_testProject };
        using var continuous = new ContinuousTesting(tests, (p, _) =>
        {
            lock (_asked)
            {
                _asked.Add(p);
            }

            return Task.FromResult<ImpactedTestsResult?>(Found(5));
        }, _ => projects)
        { IsEnabled = true, ListingTime = TimeSpan.Zero };
        continuous.Opened(s_library, "a\nb\nc\n");
        continuous.Saved(s_library, "a\nB\nc\n");
        await Until(() => continuous.Skipped == ContinuousSkip.NoController, "no provider listed them");
        Assert.Null(continuous.LastRun);

        // The next save asks about the first one's edit too: it wasn't tested.
        continuous.Saved(s_library, "a\nB\nC\n");
        await Until(() => _asked.Count == 2, "asked again");
        var range = Assert.Single(Assert.Single(_asked[1].Changes).Ranges);
        Assert.Equal((1, 2), (range.Start.Line, range.End.Line));

        // A provider that lists them while the save waits: they run.
        using var waiting = new ContinuousTesting(tests, (_, _) => Task.FromResult<ImpactedTestsResult?>(Found(5)), _ => projects) { IsEnabled = true };
        waiting.Opened(s_library, "a\n");
        waiting.Saved(s_library, "b\n");
        await Until(() => waiting.State == ContinuousTestingState.Analyzing, "the save looks for its tests");
        tests.ControllerCreated(new TestControllerParams("codalus.dotnettest", Controller, ".NET"), new Connection(_runs));
        tests.ProfilesUpdated(new TestProfilesParams(Controller, [new TestProfileDto("p1", "Run", "run", true)], CanRefresh: true));
        tests.ItemsUpdated(new TestItemsUpdateParams(Controller,
        [
            new TestItemDto("P", null, "App.Tests", null, DocumentUris.FromPath(s_testProject), null, null, null, null),
            new TestItemDto("P|m:Area", "P", "Area", null, DocumentUris.FromPath(s_testFile), new RangeDto(5, 4, 8, 5), null, null, null),
        ], []));
        await Until(() => waiting.LastRun is not null, "a run finished");
        Assert.Equal(["P|m:Area"], Assert.Single(_runs)!);
    }

    [Fact]
    public void The_test_projects_of_a_file_are_its_projects_dependents_through_references()
    {
        ProjectInfo Project(string name, bool test, params string[] references) =>
            new(Path.Combine(s_root, name, name + ".csproj"), name, "loaded", null, ["net10.0"], null, [], [.. references.Select(r => new ReferenceInfo(ReferenceKinds.Project, r, null, Path.Combine(s_root, r, r + ".csproj"), "net10.0", true))], [], true, test);
        ProjectInfo[] projects =
        [
            Project("App.Core", false),
            Project("App.Web", false, "App.Core"),
            Project("App.Core.Tests", true, "App.Core"),
            Project("App.Web.Tests", true, "App.Web"),
            Project("Other.Tests", true),
        ];

        Assert.Equal(
            ["App.Core.Tests", "App.Web.Tests"],
            ContinuousTesting.TestProjectsOf(projects, Path.Combine(s_root, "App.Core", "Shapes", "Circle.cs")).Select(Path.GetFileNameWithoutExtension).Order());
        Assert.Equal(["App.Web.Tests"], ContinuousTesting.TestProjectsOf(projects, Path.Combine(s_root, "App.Web", "App.Web.csproj")).Select(Path.GetFileNameWithoutExtension));
        Assert.Equal(["Other.Tests"], ContinuousTesting.TestProjectsOf(projects, Path.Combine(s_root, "Other.Tests", "T.cs")).Select(Path.GetFileNameWithoutExtension));
        Assert.Empty(ContinuousTesting.TestProjectsOf(projects, Path.Combine(s_root, "README.md")));
    }

    private sealed class Connection(List<string[]?> runs) : ITestControllerConnection
    {
        public Task<IReadOnlyList<string>> RunAsync(TestRunParams request, CancellationToken cancellationToken)
        {
            lock (runs)
            {
                runs.Add(request.Include);
            }

            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        public Task RefreshAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
