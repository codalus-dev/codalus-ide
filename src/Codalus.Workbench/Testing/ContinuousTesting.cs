using System.Diagnostics;
using Codalus.LanguageServices.Protocol;
using Codalus.Workbench.Git;

namespace Codalus.Workbench.Testing;

/// <summary>What continuous testing is doing (M74a).</summary>
public enum ContinuousTestingState
{
    Off,
    Idle,

    /// <summary>A save is waiting: for the analysis, or for the user's build or debug session to end.</summary>
    Waiting,
    Analyzing,
    Running,
}

/// <summary>
/// Continuous testing (M74a, ADR 0138): on save, the tests the saved edits reach run in the background. The changed lines
/// are the saved text's against its text at the last run that finished (so an edit a cancelled run didn't test is tested
/// by the next); the language host follows them up the call graph (<c>codalus/tests/impacted</c>); its tests, found in the
/// Test Explorer by their declaration, run through <see cref="TestService"/>, which builds first. An edit the analysis
/// can't bound (a project file, a resource, a change outside a type) runs the tests of the test projects that depend on
/// its project. One run at a time: a later save cancels it and runs again with both saves' edits. Nothing runs while
/// <see cref="Blocked"/> gives a reason (an untrusted folder, projects still loading, the user's build or test run, a
/// debug session); a save waits for it to clear. Events are raised on any thread.
/// </summary>
public sealed class ContinuousTesting : IDisposable
{
    /// <summary>How long after a save the analysis starts: saving several files at once runs once.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(300);

    /// <summary>How long a save waits for the Test Explorer to list the tests to run.</summary>
    internal TimeSpan ListingTime { get; init; } = TimeSpan.FromSeconds(15);

    private readonly TestService _tests;
    private readonly Func<ImpactedTestsParams, CancellationToken, Task<ImpactedTestsResult?>> _impact;
    private readonly Func<string, IReadOnlyList<string>> _testProjectsOf;
    private readonly Lock _gate = new();

    // The text each file had at the last run that finished (or when it was first seen), and the texts of the saves since.
    private readonly Dictionary<string, string> _baselines = new(PathComparer);
    private readonly Dictionary<string, string> _saved = new(PathComparer);
    private CancellationTokenSource? _current;
    private ContinuousTestingState _state = ContinuousTestingState.Off;
    private bool _enabled;

    public ContinuousTesting(TestService tests, Func<ImpactedTestsParams, CancellationToken, Task<ImpactedTestsResult?>> impact, Func<string, IReadOnlyList<string>> testProjectsOf)
    {
        _tests = tests;
        _impact = impact;
        _testProjectsOf = testProjectsOf;
    }

    private static StringComparer PathComparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>Why nothing may run now (null: it may): an untrusted folder, projects still loading, the user's build, a debug session.</summary>
    public Func<string?> Blocked { get; init; } = () => null;

    /// <summary>The state changed, or a run finished (<see cref="LastRun"/>).</summary>
    public event EventHandler? Changed;

    public ContinuousTestingState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>The last run's summary (null until one ran): what it ran and why, and how it went.</summary>
    public ContinuousRun? LastRun { get; private set; }

    /// <summary>What a save waits for (<see cref="Blocked"/>'s reason) while <see cref="State"/> is Waiting.</summary>
    public string? WaitingFor { get; private set; }

    /// <summary>Why the last save ran nothing, when it didn't.</summary>
    public ContinuousSkip Skipped { get; private set; }

    public bool IsEnabled
    {
        get => _enabled;
        set
        {
            lock (_gate)
            {
                if (_enabled == value)
                {
                    return;
                }

                _enabled = value;
                if (!value)
                {
                    _current?.Cancel();
                    _current = null;
                    _saved.Clear();
                }

                _state = value ? ContinuousTestingState.Idle : ContinuousTestingState.Off;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The user starts a run of their own: the continuous run under way stops (its edits are tested at the next save).</summary>
    public void CancelRun()
    {
        lock (_gate)
        {
            _current?.Cancel();
            _current = null;
            _state = _enabled ? ContinuousTestingState.Idle : ContinuousTestingState.Off;
            WaitingFor = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A file's text as it was opened: the baseline of its first save's changes.</summary>
    public void Opened(string path, string text)
    {
        lock (_gate)
        {
            _baselines.TryAdd(path, text);
        }
    }

    /// <summary>A file was saved: the tests its edits reach run (after <see cref="Settle"/>), cancelling a run under way.</summary>
    public void Saved(string path, string text)
    {
        CancellationTokenSource cancellation;
        lock (_gate)
        {
            if (!_enabled)
            {
                _baselines[path] = text;
                return;
            }

            _saved[path] = text;
            _current?.Cancel();
            _current = cancellation = new CancellationTokenSource();
            _state = ContinuousTestingState.Waiting;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        _ = RunAsync(cancellation.Token);
    }

    /// <summary>The changed lines of a save (0-based, inclusive), as the analysis takes them: a deletion is the lines around it.</summary>
    public static IReadOnlyList<Codalus.LanguageServices.Protocol.Range> ChangedLines(string before, string after)
    {
        var ranges = new List<Codalus.LanguageServices.Protocol.Range>();
        foreach (var change in LineDiff.Changes(LineDiff.Lines(before), LineDiff.Lines(after)))
        {
            var (first, last) = change.Kind == LineChangeKind.Deleted
                ? (Math.Max(0, change.Line - 2), Math.Max(0, change.Line - 1))
                : (change.Line - 1, change.Line - 2 + change.Count);
            ranges.Add(new(new Position(first, 0), new Position(last, 0)));
        }

        return ranges;
    }

    /// <summary>
    /// The test projects an edit of <paramref name="path"/> can't be bounded within: the project that holds it (the one
    /// whose folder is the longest prefix of its path; the file itself for a project file) when it's a test project, and
    /// every test project that references it, directly or through other projects.
    /// </summary>
    public static IReadOnlyList<string> TestProjectsOf(IReadOnlyCollection<Codalus.Projects.Protocol.ProjectInfo> projects, string path)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var owner = projects.FirstOrDefault(p => string.Equals(p.Path, path, comparison))
            ?? projects
                .Where(p => Path.GetDirectoryName(p.Path) is { } folder && path.StartsWith(folder + Path.DirectorySeparatorChar, comparison))
                .OrderByDescending(p => p.Path.Length)
                .FirstOrDefault();
        if (owner is null)
        {
            return [];
        }

        // Who references whom: walk up from the owner.
        var reached = new HashSet<string>(PathComparer) { owner.Path };
        var queue = new Queue<string>([owner.Path]);
        while (queue.TryDequeue(out var current))
        {
            foreach (var project in projects)
            {
                if (!reached.Contains(project.Path)
                    && project.References.Any(r => r.Kind == Codalus.Projects.Protocol.ReferenceKinds.Project && string.Equals(r.Path, current, comparison)))
                {
                    reached.Add(project.Path);
                    queue.Enqueue(project.Path);
                }
            }
        }

        return [.. projects.Where(p => p.IsTestProject && reached.Contains(p.Path)).Select(p => p.Path)];
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(Settle, cancellationToken).ConfigureAwait(false);
            var started = Stopwatch.GetTimestamp();

        Analyze:
            // Wait while the projects load, or the user's build, test run or debug session goes on.
            // What it waited for must stay ended for a moment: a solution loads in steps (the restore, the evaluation, the
            // design-time builds) with short pauses between them.
            for (var waited = false; ;)
            {
                var reason = Blocked();
                if (reason is null && !waited)
                {
                    break;
                }

                waited = reason is not null;
                if (waited)
                {
                    started = Stopwatch.GetTimestamp();
                    SetState(ContinuousTestingState.Waiting, reason);
                }

                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }

            SetState(ContinuousTestingState.Analyzing, null);
            Dictionary<string, string> saved;
            List<ImpactedTestsChange> changes = [];
            List<string> unbounded = [];
            lock (_gate)
            {
                saved = new Dictionary<string, string>(_saved, PathComparer);
                foreach (var (path, text) in saved)
                {
                    var before = _baselines.GetValueOrDefault(path);
                    if (!Path.GetExtension(path).Equals(".cs", StringComparison.OrdinalIgnoreCase))
                    {
                        if (before != text)
                        {
                            unbounded.Add(path);
                        }

                        continue;
                    }

                    if (before is null)
                    {
                        // Never seen before this save: the whole file.
                        changes.Add(new ImpactedTestsChange(DocumentUris.FromPath(path), [new(new Position(0, 0), new Position(int.MaxValue / 2, 0))]));
                    }
                    else if (ChangedLines(before, text) is { Count: > 0 } ranges)
                    {
                        changes.Add(new ImpactedTestsChange(DocumentUris.FromPath(path), [.. ranges]));
                    }
                }
            }

            var keys = new HashSet<string>(StringComparer.Ordinal);
            string? why = null;
            if (changes.Count > 0)
            {
                var result = await _impact(new ImpactedTestsParams([.. changes]), cancellationToken).ConfigureAwait(false);
                if (result is null)
                {
                    unbounded.AddRange(changes.Select(c => DocumentUris.ToPath(c.Uri)!));
                }
                else if (result.Unbounded)
                {
                    why = result.Reason;
                    unbounded.AddRange(changes.Select(c => DocumentUris.ToPath(c.Uri)!));
                }
                else
                {
                    foreach (var test in result.Tests)
                    {
                        // The Test Explorer's item declared at the test's line (its cases under it). A test the explorer
                        // doesn't place in its source (discovered from a build alone) runs with its project's tests.
                        // One that classes inherit is an item in each, and all of them run.
                        if (_tests.FindAllAt(test.Uri, test.Range.Start.Line) is { Count: > 0 } nodes)
                        {
                            keys.UnionWith(nodes.Select(n => n.Key));
                        }
                        else if (DocumentUris.ToPath(test.Uri) is { } file)
                        {
                            unbounded.Add(file);
                        }
                    }
                }
            }

            if (Blocked() is not null)
            {
                // The projects began to load again meanwhile (a restore ended): without their packages no method is a
                // test, and an edit said to reach none would never be tested. Or a build began, which a run waits for.
                goto Analyze;
            }

            var projects = unbounded.SelectMany(_testProjectsOf).Distinct(PathComparer).ToList();
            foreach (var key in ProjectKeys(projects))
            {
                keys.Add(key);
            }

            if (keys.Count == 0 && projects.Count > 0)
            {
                // Tests to run that the Test Explorer doesn't list yet: its provider is still starting or reading them.
                if (Stopwatch.GetElapsedTime(started) < ListingTime)
                {
                    await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
                    goto Analyze;
                }

                Finish([], ContinuousSkip.NoController); // not tested: the next save's run has these edits too
                return;
            }

            if (keys.Count == 0)
            {
                Finish(saved, changes.Count == 0 && unbounded.Count == 0 ? ContinuousSkip.None : ContinuousSkip.NoTestReached);
                return;
            }

            SetState(ContinuousTestingState.Running, null);
            var ran = await _tests.RunContinuousAsync(TestRunKind.Run, [.. keys], cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var outcomes = keys.Select(_tests.Find).OfType<TestNode>().SelectMany(n => n.IsLeaf ? [n] : n.Leaves()).Select(n => n.Result?.Outcome ?? TestOutcome.None).ToList();
            LastRun = new ContinuousRun(DateTimeOffset.Now, keys.Count, outcomes.Count(o => o == TestOutcome.Passed), outcomes.Count(o => o.IsFailure()), [.. projects], [.. unbounded.Distinct(PathComparer)], why);
            Finish(saved, ran ? ContinuousSkip.None : ContinuousSkip.NoController);
        }
        catch (OperationCanceledException)
        {
            // A later save (or turning it off) took over: its run tests these edits too, since the baselines stay.
        }
    }

    /// <summary>The Test Explorer's root items (a test project each, for the .NET controller) of the given projects.</summary>
    private IEnumerable<string> ProjectKeys(List<string> projects)
    {
        if (projects.Count == 0)
        {
            return [];
        }

        var uris = projects.Select(DocumentUris.FromPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _tests.Read(roots => (IReadOnlyList<string>)[.. roots.Where(r => r.Uri is { } uri && uris.Contains(uri)).Select(r => r.Key)]);
    }

    private void SetState(ContinuousTestingState state, string? waitingFor)
    {
        lock (_gate)
        {
            if (_state == state && WaitingFor == waitingFor)
            {
                return;
            }

            _state = _enabled ? state : ContinuousTestingState.Off;
            WaitingFor = waitingFor;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The saves tested: their texts become the baselines (unless a later save changed them again).</summary>
    private void Finish(Dictionary<string, string> tested, ContinuousSkip skipped)
    {
        lock (_gate)
        {
            foreach (var (path, text) in tested)
            {
                _baselines[path] = text;
                if (_saved.TryGetValue(path, out var latest) && latest == text)
                {
                    _saved.Remove(path);
                }
            }

            _state = _enabled ? ContinuousTestingState.Idle : ContinuousTestingState.Off;
            WaitingFor = null;
            Skipped = skipped;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _current?.Cancel();
            _current = null;
        }
    }
}

/// <summary>
/// A continuous run: when it finished, how many Test Explorer items it ran, how many tests passed and failed, and when it
/// ran whole test projects (<paramref name="Projects"/>), the files the analysis couldn't bound and its reason (the
/// language host's, in English; null when the files aren't C# or the C# language service isn't running).
/// </summary>
public sealed record ContinuousRun(DateTimeOffset At, int Items, int Passed, int Failed, IReadOnlyList<string> Projects, IReadOnlyList<string> Unbounded, string? Why);

/// <summary>Why a save ran nothing.</summary>
public enum ContinuousSkip
{
    None,

    /// <summary>No test reaches the saved edits.</summary>
    NoTestReached,

    /// <summary>No test controller can run the tests.</summary>
    NoController,
}
