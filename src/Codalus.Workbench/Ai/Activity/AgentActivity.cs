namespace Codalus.Workbench.Ai.Activity;

/// <summary>What a running agent did to a file in its turn: read it, or changed it (which wins over a read).</summary>
public enum AgentFileMark
{
    Read,
    Changed,
}

/// <summary>What a running agent does now, for the status bar and its console: the words are the shell's.</summary>
public enum AgentDoing
{
    Thinking,
    Reading,
    Editing,
    Running,
    UsingTool,

    /// <summary>It waits for the user: a permission or a question.</summary>
    Waiting,
}

/// <summary>One thing an agent reported (a hook, an ACP tool call, an IDE tool, a file changed on the disk).</summary>
/// <param name="Doing">What it does from now on; null leaves what it was doing.</param>
/// <param name="Target">The file's path, the command or the tool's name, or what it waits for.</param>
public sealed record AgentReport(AgentDoing? Doing, string? Target = null)
{
    /// <summary>The files it read or changed, by full path, with the 1-based line it's on when known.</summary>
    public IReadOnlyList<(string Path, AgentFileMark Mark, int? Line)> Files { get; init; } = [];

    /// <summary>
    /// The tool that finished, as it was reported when it began: the agent thinks again, unless it's on another one by now
    /// (tools run side by side, and their hooks come in any order) or waits for the user about another one.
    /// </summary>
    public (AgentDoing Doing, string? Target)? Finished { get; init; }

    /// <summary>Its whole plan, in place of the one before; null leaves it.</summary>
    public IReadOnlyList<AiPlanEntry>? Plan { get; init; }

    /// <summary>One entry of its plan, by the agent's own id: added, or its text or status changed.</summary>
    public (string Id, string? Content, string? Status)? PlanEntry { get; init; }
}

/// <summary>A running agent as it is now: an immutable picture of one turn.</summary>
public sealed record AgentRun(string Source, string Title, AgentDoing Doing, string? Target, IReadOnlyList<AiPlanEntry> Plan, DateTimeOffset Started);

/// <summary>A file an agent just read or changed.</summary>
public sealed record AgentFileEvent(string Source, string Path, AgentFileMark Mark, int? Line);

/// <summary>
/// What the running agents are doing (M91): from a turn's begin to its end, the files each read and changed, what it does
/// now, whether it waits for the user, and its plan. It only keeps what it's told; the sources are AI Console's hooks and
/// AI Chat's agents. A report of an agent with no turn running is dropped: hooks run beside the CLI and can come late.
/// Any thread; the events are raised on the caller's.
/// </summary>
public sealed class AgentActivity
{
    private sealed class Turn(string title, DateTimeOffset started)
    {
        public string Title { get; } = title;
        public DateTimeOffset Started { get; } = started;
        public AgentDoing Doing { get; set; }
        public string? Target { get; set; }

        /// <summary>What it did before it waited for the user: what it does once answered.</summary>
        public (AgentDoing Doing, string? Target) Tool { get; set; }

        public Dictionary<string, AgentFileMark> Files { get; } = new(PathComparer);
        public List<(string? Id, AiPlanEntry Entry)> Plan { get; set; } = [];
    }

    private readonly Lock _gate = new();
    private readonly List<(string Source, Turn Turn)> _running = [];

    /// <summary>The plans the sources' last turns left, for the turns after them.</summary>
    private readonly Dictionary<string, List<(string? Id, AiPlanEntry Entry)>> _plans = new(StringComparer.Ordinal);

    /// <summary>File names compare as the file system does (Linux: by case).</summary>
    public static StringComparer PathComparer { get; } = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>The clock (tests set it).</summary>
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;

    /// <summary>A turn began or ended, or what an agent does, its marks or its plan changed.</summary>
    public event EventHandler? Changed;

    /// <summary>An agent read or changed a file, each time it does.</summary>
    public event EventHandler<AgentFileEvent>? FileTouched;

    /// <summary>The running agents, the one that began first at the start.</summary>
    public IReadOnlyList<AgentRun> Running
    {
        get
        {
            lock (_gate)
            {
                return [.. _running.Select(r => new AgentRun(r.Source, r.Turn.Title, r.Turn.Doing, r.Turn.Target, [.. r.Turn.Plan.Select(p => p.Entry)], r.Turn.Started))];
            }
        }
    }

    public bool IsRunning(string source)
    {
        lock (_gate)
        {
            return _running.Exists(r => r.Source == source);
        }
    }

    /// <summary>The mark of a file, over every running agent; null when none touched it.</summary>
    public AgentFileMark? MarkOf(string path)
    {
        lock (_gate)
        {
            AgentFileMark? mark = null;
            foreach (var (_, turn) in _running)
            {
                if (turn.Files.TryGetValue(path, out var one) && (mark is null || one > mark))
                {
                    mark = one;
                }
            }

            return mark;
        }
    }

    /// <summary>Every marked file, by full path.</summary>
    public IReadOnlyDictionary<string, AgentFileMark> Marks
    {
        get
        {
            var marks = new Dictionary<string, AgentFileMark>(PathComparer);
            lock (_gate)
            {
                foreach (var (path, mark) in _running.SelectMany(r => r.Turn.Files))
                {
                    marks[path] = marks.TryGetValue(path, out var other) && other > mark ? other : mark;
                }
            }

            return marks;
        }
    }

    /// <summary>
    /// A turn begins: the source's marks start over. With <paramref name="keepPlan"/> (a CLI, whose to-do list outlives a
    /// turn) so does its plan only once all of it is done; an ACP agent sends its whole plan anew.
    /// </summary>
    public void Begin(string source, string title, bool keepPlan = false)
    {
        lock (_gate)
        {
            _running.RemoveAll(r => r.Source == source);
            var turn = new Turn(title, Now());
            if (_plans.Remove(source, out var plan) && keepPlan && plan.Exists(p => p.Entry.Status != "completed"))
            {
                turn.Plan = plan;
            }

            _running.Add((source, turn));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A turn ends: its marks go (what it changed is in Agent Changes).</summary>
    public void End(string source)
    {
        bool ended;
        lock (_gate)
        {
            var at = _running.FindIndex(r => r.Source == source);
            ended = at >= 0;
            if (ended)
            {
                _plans[source] = _running[at].Turn.Plan;
                _running.RemoveAt(at);
            }
        }

        if (ended)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>A source is gone (its console closed): its turn ends and its plan is forgotten.</summary>
    public void Forget(string source)
    {
        End(source);
        lock (_gate)
        {
            _plans.Remove(source);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The plan of a source: its running turn's, or as its last turn left it.</summary>
    public IReadOnlyList<AiPlanEntry> PlanOf(string source)
    {
        lock (_gate)
        {
            var plan = _running.Find(r => r.Source == source).Turn?.Plan ?? _plans.GetValueOrDefault(source);
            return plan is null ? [] : [.. plan.Select(p => p.Entry)];
        }
    }

    /// <summary>What a running agent reported; false when it has no turn running, or nothing changed.</summary>
    public bool Report(string source, AgentReport report)
    {
        var changed = false;
        lock (_gate)
        {
            if (_running.Find(r => r.Source == source).Turn is not { } turn)
            {
                return false;
            }

            if (report.Doing is { } doing)
            {
                changed = Do(turn, doing, report.Target);
            }
            else if (report.Finished is { } finished && finished == turn.Tool)
            {
                changed = Do(turn, AgentDoing.Thinking, null);
            }

            foreach (var (path, mark, _) in report.Files)
            {
                if (!turn.Files.TryGetValue(path, out var before) || mark > before)
                {
                    turn.Files[path] = mark;
                    changed = true;
                }
            }

            if (report.Plan is { } plan && !plan.SequenceEqual(turn.Plan.Select(p => p.Entry)))
            {
                turn.Plan = [.. plan.Select(e => ((string?)null, e))];
                changed = true;
            }

            if (report.PlanEntry is { } entry)
            {
                changed |= Apply(turn.Plan, entry);
            }
        }

        foreach (var (path, mark, line) in report.Files)
        {
            FileTouched?.Invoke(this, new AgentFileEvent(source, path, mark, line));
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return changed;
    }

    /// <summary>The user answered in the agent's console: it goes on with what it asked about.</summary>
    public void Answered(string source)
    {
        lock (_gate)
        {
            if (_running.Find(r => r.Source == source).Turn is not { Doing: AgentDoing.Waiting } turn)
            {
                return;
            }

            Do(turn, turn.Tool.Doing, turn.Tool.Target);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool Do(Turn turn, AgentDoing doing, string? target)
    {
        if (doing != AgentDoing.Waiting)
        {
            turn.Tool = (doing, target);
        }

        var changed = doing != turn.Doing || target != turn.Target;
        (turn.Doing, turn.Target) = (doing, target);
        return changed;
    }

    private static bool Apply(List<(string? Id, AiPlanEntry Entry)> plan, (string Id, string? Content, string? Status) change)
    {
        var at = plan.FindIndex(p => p.Id == change.Id);
        if (change.Status == "deleted")
        {
            if (at >= 0)
            {
                plan.RemoveAt(at);
            }

            return at >= 0;
        }

        if (at < 0)
        {
            // An entry of an earlier turn, changed without its text: nothing to show for it.
            if (change.Content is not { Length: > 0 } content)
            {
                return false;
            }

            plan.Add((change.Id, new AiPlanEntry(content, change.Status ?? "pending")));
            return true;
        }

        var before = plan[at].Entry;
        var after = new AiPlanEntry(change.Content is { Length: > 0 } text ? text : before.Content, change.Status ?? before.Status);
        plan[at] = (change.Id, after);
        return after != before;
    }
}
