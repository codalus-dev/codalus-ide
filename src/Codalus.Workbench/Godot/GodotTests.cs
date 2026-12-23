using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Codalus.LanguageServices.Protocol;
using Codalus.Platform;
using Codalus.Plugins.Protocol;
using Codalus.Workbench.Build;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Plugins;

namespace Codalus.Workbench.Godot;

/// <summary>
/// One run of a Godot game's tests with one framework's command-line runner (M77c): Godot's arguments after
/// <c>--path &lt;game&gt;</c>, and the JUnit XML file the runner writes (<see cref="Report"/>, or the
/// <c>results.xml</c> under it for GdUnit4's report folder).
/// </summary>
public sealed record GodotTestRun(string GameDirectory, string Framework, IReadOnlyList<string> Arguments, string Report, bool Debug, Action<string> Output);

/// <summary>
/// GdUnit4's and GUT's tests in the Test Explorer (M77c, ADR 0141): a test controller of the IDE's own, registered with
/// the Test Explorer as plugins' are. The GDScript host finds the suites in the source (<c>codalus/godotTests</c>); a run
/// starts headless Godot with each framework's own runner, once per game and framework, and reads the results from the
/// JUnit XML it writes. Debug runs the same under GDScript's debugger (the shell's <c>run</c>).
/// </summary>
public sealed partial class GodotTestController : ITestControllerConnection, IDisposable
{
    public const string ControllerId = "codalus.godot";
    public const string GdUnit4 = "gdunit4";
    public const string Gut = "gut";
    private const string RunProfile = "run";
    private const string DebugProfile = "debug";

    private readonly ITestSink _sink;
    private readonly Func<CancellationToken, Task<GodotTestsResult?>> _discover;
    private readonly Func<GodotTestRun, CancellationToken, Task<int?>> _run;
    private readonly Lock _gate = new();
    private GodotTestsResult _found = new([]);
    private bool _registered;

    /// <param name="sink">The Test Explorer's <c>TestService</c>.</param>
    /// <param name="discover">The GDScript host's <c>codalus/godotTests</c>; null when it isn't running.</param>
    /// <param name="run">Starts Godot for a run (under the debugger when <see cref="GodotTestRun.Debug"/>) and completes with its exit code when it ends.</param>
    public GodotTestController(ITestSink sink, Func<CancellationToken, Task<GodotTestsResult?>> discover, Func<GodotTestRun, CancellationToken, Task<int?>> run)
    {
        _sink = sink;
        _discover = discover;
        _run = run;
    }

    /// <summary>The suites the last discovery found.</summary>
    public GodotTestsResult Found
    {
        get
        {
            lock (_gate)
            {
                return _found;
            }
        }
    }

    public static string ProjectId(string root) => "godot:" + root;

    public static string SuiteId(GodotTestSuite suite) => suite.Uri;

    public static string TestId(GodotTestSuite suite, string test) => suite.Uri + "::" + test;

    /// <summary>Asks the GDScript host for the suites, and shows them (registering the controller with the first ones).</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var found = await _discover(cancellationToken).ConfigureAwait(false) ?? new GodotTestsResult([]);
        Show(found);
    }

    /// <summary>Shows <paramref name="found"/> in the Test Explorer: the games with suites, their suites and tests.</summary>
    public void Show(GodotTestsResult found)
    {
        string[] removed;
        List<TestItemDto> items = [];
        var names = found.Projects.ToDictionary(p => p.Root, p => GameName(p.Root), StringComparer.Ordinal);
        lock (_gate)
        {
            var before = Ids(_found);
            _found = found;
            foreach (var project in found.Projects.Where(p => p.Suites.Length > 0))
            {
                var projectId = ProjectId(project.Root);
                items.Add(new TestItemDto(projectId, null, names[project.Root], Localizer.Get("testing.godot.game", "Godot"), DocumentUris.FromPath(Path.Combine(project.Root, "project.godot")), null, null, null,
                    project.Suites.Select(s => s.Framework).Distinct().FirstOrDefault(f => !project.Frameworks.Contains(f)) is { } missing ? Missing(missing) : null));
                foreach (var suite in project.Suites)
                {
                    items.Add(new TestItemDto(SuiteId(suite), projectId, suite.Name, suite.ResPath, suite.Uri, Dto(suite.Range), [new TestTraitDto("Framework", suite.Framework == GdUnit4 ? "GdUnit4" : "GUT")], null, null));
                    items.AddRange(suite.Tests.Select((t, i) => new TestItemDto(TestId(suite, t.Name), SuiteId(suite), t.Name, null, suite.Uri, Dto(t.Range), null, i.ToString("D5", CultureInfo.InvariantCulture), null)));
                }
            }

            removed = [.. before.Except(items.Select(i => i.Id), StringComparer.Ordinal)];
            if (!_registered && items.Count == 0)
            {
                return; // no Godot tests: the Test Explorer shows no Godot controller
            }

            if (!_registered)
            {
                _registered = true;
                _sink.ControllerCreated(new TestControllerParams("codalus", ControllerId, "Godot"), this);
                _sink.ProfilesUpdated(new TestProfilesParams(ControllerId,
                [
                    new TestProfileDto(RunProfile, Localizer.Get("testing.godot.run", "Run"), "run", true),
                    new TestProfileDto(DebugProfile, Localizer.Get("testing.godot.debug", "Debug"), "debug", true),
                ], CanRefresh: true));
            }
        }

        _sink.ItemsUpdated(new TestItemsUpdateParams(ControllerId, [.. items], removed));
    }

    /// <summary>The game's name (<c>config/name</c>), as the startup list shows it; its folder's when it has none.</summary>
    private static string GameName(string root) =>
        GodotProject.ReadName(Path.Combine(root, GodotProject.FileName)) ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(root));

    private static RangeDto Dto(LanguageServices.Protocol.Range range) => new(range.Start.Line, range.Start.Character, range.End.Line, range.End.Character);

    private static string Missing(string framework) => framework == GdUnit4
        ? Localizer.Get("testing.godot.noGdUnit4", "GdUnit4 isn't in the game's addons folder (addons/gdUnit4): its tests can't run.")
        : Localizer.Get("testing.godot.noGut", "GUT isn't in the game's addons folder (addons/gut): its tests can't run.");

    private static HashSet<string> Ids(GodotTestsResult found)
    {
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (var project in found.Projects.Where(p => p.Suites.Length > 0))
        {
            ids.Add(ProjectId(project.Root));
            foreach (var suite in project.Suites)
            {
                ids.Add(SuiteId(suite));
                ids.UnionWith(suite.Tests.Select(t => TestId(suite, t.Name)));
            }
        }

        return ids;
    }

    public async Task<IReadOnlyList<string>> RunAsync(TestRunParams request, CancellationToken cancellationToken)
    {
        var debug = request.ProfileId == DebugProfile;
        var found = Found;
        var include = request.Include is null ? null : new HashSet<string>(request.Include, StringComparer.Ordinal);
        var exclude = new HashSet<string>(request.Exclude, StringComparer.Ordinal);

        // What runs: each game's suites and their tests, as the request picks them (an item picks what's under it).
        List<(GodotTestProject Project, string Framework, List<(GodotTestSuite Suite, List<string> Tests)> Suites)> runs = [];
        foreach (var project in found.Projects)
        {
            var projectPicked = include is null || include.Contains(ProjectId(project.Root));
            foreach (var group in project.Suites.GroupBy(s => s.Framework))
            {
                List<(GodotTestSuite, List<string>)> suites = [];
                foreach (var suite in group)
                {
                    var suitePicked = projectPicked || include!.Contains(SuiteId(suite));
                    if (exclude.Contains(SuiteId(suite)) || exclude.Contains(ProjectId(project.Root)))
                    {
                        continue;
                    }

                    var tests = suite.Tests.Select(t => t.Name)
                        .Where(t => (suitePicked || include!.Contains(TestId(suite, t))) && !exclude.Contains(TestId(suite, t)))
                        .ToList();
                    if (tests.Count > 0)
                    {
                        suites.Add((suite, tests));
                    }
                }

                if (suites.Count > 0)
                {
                    runs.Add((project, group.Key, suites));
                }
            }
        }

        if (runs.Count == 0)
        {
            return [];
        }

        var runId = Guid.NewGuid().ToString("N");
        _sink.RunStarted(new TestRunStartedParams(ControllerId, runId, debug ? "Debug" : "Run", request.RequestId, debug ? "debug" : "run"));
        try
        {
            _sink.RunUpdated(new TestRunUpdateParams(runId,
                [.. runs.SelectMany(r => r.Suites).SelectMany(s => s.Tests.Select(t => new TestStateDto(TestId(s.Suite, t), TestStates.Enqueued, null, null)))], [], []));
            foreach (var (project, framework, suites) in runs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await RunOneAsync(runId, project, framework, suites, debug, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _sink.RunEnded(runId);
        }

        return [runId];
    }

    private async Task RunOneAsync(string runId, GodotTestProject project, string framework, List<(GodotTestSuite Suite, List<string> Tests)> suites, bool debug, CancellationToken cancellationToken)
    {
        var picked = suites.SelectMany(s => s.Tests.Select(t => TestId(s.Suite, t))).ToList();
        void State(IEnumerable<string> ids, string state, string? message = null) =>
            _sink.RunUpdated(new TestRunUpdateParams(runId, [.. ids.Select(id => new TestStateDto(id, state, null, message is null ? null : [new TestMessageDto(message, null, null, null, null, null)]))], [], []));

        if (!project.Frameworks.Contains(framework))
        {
            State(picked, TestStates.Errored, Missing(framework));
            return;
        }

        var folder = Path.Combine(Path.GetTempPath(), "codalus-godot-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var (arguments, report) = framework == GdUnit4 ? GdUnit4Arguments(suites, folder) : GutArguments(suites, folder);
            State(picked, TestStates.Started);
            var output = new System.Text.StringBuilder();
            int? exit;
            try
            {
                exit = await _run(new GodotTestRun(project.Root, framework, arguments, report, debug, text =>
                {
                    lock (output)
                    {
                        output.Append(text);
                    }

                    _sink.RunUpdated(new TestRunUpdateParams(runId, [], [new TestOutputDto(null, text)], []));
                }), cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                State(picked, TestStates.Errored, ex.Message); // Godot not found, the game's C# didn't build
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var file = framework != GdUnit4 ? report : !Directory.Exists(report) ? null : Directory.EnumerateFiles(report, "results.xml", SearchOption.AllDirectories).FirstOrDefault(); // a runner that died early made no folder
            XDocument? xml = null;
            try
            {
                xml = file is not null && File.Exists(file) ? XDocument.Load(file) : null;
            }
            catch (XmlException)
            {
            }

            var results = xml is null ? [] : framework == GdUnit4 ? ReadGdUnit4(xml, suites.Select(s => s.Suite)) : ReadGut(xml, suites.Select(s => s.Suite));
            var states = new List<TestStateDto>();
            foreach (var (suite, tests) in suites)
            {
                foreach (var test in tests)
                {
                    var id = TestId(suite, test);
                    states.Add(results.TryGetValue(id, out var result)
                        ? result
                        : new TestStateDto(id, TestStates.Errored, null, [new TestMessageDto(NotRun(xml is null, exit, output), null, null, null, null, null)]));
                }
            }

            _sink.RunUpdated(new TestRunUpdateParams(runId, [.. states], [], []));
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// <paramref name="plan"/> (Godot with <c>--path &lt;game&gt;</c>) running <paramref name="run"/>'s runner instead of the
    /// game's main scene.
    /// </summary>
    public static LaunchPlan PlanFor(LaunchPlan plan, GodotTestRun run)
    {
        List<string> arguments = [.. plan.ArgumentList ?? [], .. run.Arguments];
        return plan with
        {
            Arguments = string.Join(' ', arguments.Select(a => a.Length > 0 && !a.Any(c => char.IsWhiteSpace(c) || c == '"') ? a : "\"" + a.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"")),
            ArgumentList = arguments,
        };
    }

    /// <summary>
    /// Runs <paramref name="plan"/> without the debugger (Run Tests): each line of Godot's output to <paramref name="output"/>
    /// as it comes; Godot's exit code. Cancelling ends Godot.
    /// </summary>
    public static async Task<int> RunAsync(LaunchPlan plan, Action<string> output, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(plan.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = plan.WorkingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var argument in plan.ArgumentList ?? [])
        {
            start.ArgumentList.Add(argument);
        }

        ToolTelemetry.OptOut(start.Environment); // the tools' telemetry opt-outs (M59): a C# game's dotnet
        foreach (var (name, value) in plan.Environment)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException(Localizer.Format("msg.godot.couldNotStartGodot", "Godot ({0}) didn't start.", plan.FileName));
        process.StandardInput.Close();
        process.OutputDataReceived += (_, e) => Line(e.Data);
        process.ErrorDataReceived += (_, e) => Line(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ProcessTree.Kill(process);
            throw;
        }

        return process.ExitCode;

        void Line(string? line)
        {
            if (line is not null)
            {
                output(line + "\n");
            }
        }
    }

    private static string NotRun(bool noReport, int? exit, System.Text.StringBuilder output)
    {
        string last;
        lock (output)
        {
            last = output.ToString().Split('\n').Select(l => AnsiRegex().Replace(l, string.Empty).Trim()).LastOrDefault(l => l.Length > 0) ?? string.Empty;
        }

        return noReport
            ? Localizer.Format("testing.godot.noReport", "The test runner wrote no results (exit code {0}). {1}", exit?.ToString(CultureInfo.InvariantCulture) ?? "-", last).Trim()
            : Localizer.Get("testing.godot.notInReport", "The test runner's results don't have this test: it didn't run.");
    }

    /// <summary>
    /// GdUnit4's runner (<c>GdUnitCmdTool.gd</c>): the suites, the tests of a suite not picked left out with <c>-i</c>,
    /// every failure reported (<c>-c</c>), and the report in a folder of the run's own.
    /// </summary>
    internal static (IReadOnlyList<string> Arguments, string Report) GdUnit4Arguments(IEnumerable<(GodotTestSuite Suite, List<string> Tests)> suites, string folder)
    {
        List<string> arguments = ["--headless", "-s", "res://addons/gdUnit4/bin/GdUnitCmdTool.gd", "-c", "-rd", Path.Combine(folder, "reports")];
        foreach (var (suite, tests) in suites)
        {
            arguments.AddRange(["-a", suite.ResPath]);
            foreach (var other in suite.Tests.Select(t => t.Name).Where(t => !tests.Contains(t)))
            {
                arguments.AddRange(["-i", suite.ResPath + ":" + other]);
            }
        }

        return (arguments, Path.Combine(folder, "reports"));
    }

    /// <summary>
    /// GUT's runner (<c>gut_cmdln.gd</c>) with the game's <c>.gutconfig.json</c>: the suites with <c>-gtest</c>; for one
    /// suite, only it (<c>-gselect</c>), and for one test, only the tests whose name has it (<c>-gunit_test_name</c>).
    /// </summary>
    internal static (IReadOnlyList<string> Arguments, string Report) GutArguments(IReadOnlyList<(GodotTestSuite Suite, List<string> Tests)> suites, string folder)
    {
        var report = Path.Combine(folder, "results.xml");
        List<string> arguments = ["--headless", "-s", "res://addons/gut/gut_cmdln.gd", "-gexit", "-gjunit_xml_file=" + report, "-gtest=" + string.Join(',', suites.Select(s => s.Suite.ResPath))];
        if (suites is [var (suite, tests)])
        {
            arguments.Add("-gselect=" + Path.GetFileName(suite.ResPath));
            if (tests is [var test] && suite.Tests.Length > 1)
            {
                arguments.Add("-gunit_test_name=" + test);
            }
        }

        return (arguments, report);
    }

    /// <summary>
    /// GdUnit4's JUnit XML: a <c>testsuite</c> named as the suite's script (without <c>.gd</c>), its folder in
    /// <c>package</c>; a parameterized test's cases are <c>name:index (values)</c>, and the test failed if one did.
    /// A failure's <c>message</c> is <c>FAILED: res://…:line</c>.
    /// </summary>
    internal static Dictionary<string, TestStateDto> ReadGdUnit4(XDocument xml, IEnumerable<GodotTestSuite> suites)
    {
        var byName = suites.GroupBy(s => Path.GetFileNameWithoutExtension(s.ResPath), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var results = new Dictionary<string, TestStateDto>(StringComparer.Ordinal);
        foreach (var suiteElement in xml.Descendants("testsuite"))
        {
            var name = (string?)suiteElement.Attribute("name") ?? string.Empty;
            var package = ((string?)suiteElement.Attribute("package") ?? string.Empty).Trim('/');
            if (!byName.TryGetValue(name, out var candidates)
                || (candidates.FirstOrDefault(s => s.ResPath == "res://" + (package.Length > 0 ? package + "/" : string.Empty) + name + ".gd") ?? candidates[0]) is not { } suite)
            {
                continue;
            }

            foreach (var testcase in suiteElement.Elements("testcase"))
            {
                var test = ((string?)testcase.Attribute("name") ?? string.Empty).Split(':', 2)[0].Split(' ', 2)[0];
                Add(results, suite, test, testcase, LocationOf);
            }
        }

        return results;
    }

    /// <summary>
    /// GUT's JUnit XML: a <c>testsuite</c> named as the script's path without <c>res://</c>; a failure's text ends with
    /// <c>at line N</c>, and a pending test is skipped.
    /// </summary>
    internal static Dictionary<string, TestStateDto> ReadGut(XDocument xml, IEnumerable<GodotTestSuite> suites)
    {
        var byPath = suites.ToDictionary(s => s.ResPath, StringComparer.Ordinal);
        var results = new Dictionary<string, TestStateDto>(StringComparer.Ordinal);
        foreach (var suiteElement in xml.Descendants("testsuite"))
        {
            if (!byPath.TryGetValue("res://" + ((string?)suiteElement.Attribute("name") ?? string.Empty), out var suite))
            {
                continue;
            }

            foreach (var testcase in suiteElement.Elements("testcase"))
            {
                Add(results, suite, (string?)testcase.Attribute("name") ?? string.Empty, testcase, (_, text, s) =>
                    GutLineRegex().Match(text) is { Success: true } m ? (s.Uri, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)) : null);
            }
        }

        return results;
    }

    private static (string Uri, int Line)? LocationOf(string? message, string text, GodotTestSuite suite) =>
        GdUnit4LocationRegex().Match(message ?? string.Empty) is { Success: true } m && m.Groups[1].Value == suite.ResPath
            ? (suite.Uri, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))
            : null;

    private static void Add(Dictionary<string, TestStateDto> results, GodotTestSuite suite, string test, XElement testcase, Func<string?, string, GodotTestSuite, (string Uri, int Line)?> location)
    {
        if (!suite.Tests.Any(t => t.Name == test))
        {
            return; // GUT's -gunit_test_name matches by substring: a test that wasn't picked ran too
        }

        var id = TestId(suite, test);
        var seconds = double.TryParse((string?)testcase.Attribute("time"), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 0;
        var failure = testcase.Element("failure") ?? testcase.Element("error");
        var skipped = testcase.Element("skipped");
        var state = failure is not null ? (failure.Name.LocalName == "error" ? TestStates.Errored : TestStates.Failed) : skipped is not null ? TestStates.Skipped : TestStates.Passed;
        TestMessageDto[]? messages = null;
        if ((failure ?? skipped) is { } detail)
        {
            var text = detail.Value.Trim();
            var at = location((string?)detail.Attribute("message"), text, suite);
            var name = (string?)testcase.Attribute("name") ?? test;
            var message = name != test ? name + ": " + text : text;
            messages = [new TestMessageDto(message, null, null, null, at?.Uri, at is { } a ? new RangeDto(a.Line - 1, 0, a.Line - 1, 0) : null)];
        }

        // A parameterized test is one item: it failed if one of its cases did, and took them all's time.
        if (results.TryGetValue(id, out var earlier))
        {
            var worse = Rank(state) > Rank(earlier.State) ? state : earlier.State;
            state = worse;
            seconds += (earlier.DurationMs ?? 0) / 1000;
            messages = [.. earlier.Messages ?? [], .. messages ?? []];
        }

        results[id] = new TestStateDto(id, state, seconds * 1000, messages is { Length: > 0 } ? messages : null);
    }

    private static int Rank(string state) => state switch
    {
        TestStates.Errored => 3,
        TestStates.Failed => 2,
        TestStates.Passed => 1,
        _ => 0,
    };

    public void Dispose()
    {
        lock (_gate)
        {
            if (!_registered)
            {
                return;
            }

            _registered = false;
        }

        _sink.ControllerDisposed(ControllerId);
    }

    [GeneratedRegex(@"(res://[^\s:]+\.gd):(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex GdUnit4LocationRegex();

    [GeneratedRegex(@"at line (\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex GutLineRegex();

    [GeneratedRegex(@"\x1b\[[0-9;]*m", RegexOptions.CultureInvariant)]
    private static partial Regex AnsiRegex();
}
