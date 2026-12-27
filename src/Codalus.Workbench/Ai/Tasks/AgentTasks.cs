using Codalus.Workbench.Git;

namespace Codalus.Workbench.Ai.Tasks;

/// <summary>Runs the CLI of a task's agent in its worktree (the shell: AI Console's launch and a terminal).</summary>
public interface IAgentTaskRunner
{
    /// <summary>
    /// Starts it: a new conversation (<paramref name="fresh"/>) or the task's, asking <paramref name="prompt"/> (null: it
    /// waits for the user to type). Null when it runs, else why it doesn't.
    /// </summary>
    Task<string?> StartAsync(AgentTask task, bool fresh, string? prompt, CancellationToken cancellationToken);

    /// <summary>Ends it, when it runs. Done when its process is gone, which on Windows holds the worktree until then.</summary>
    Task StopAsync(AgentTask task);
}

/// <summary>What a task's CLI said.</summary>
public enum AgentTaskReport
{
    /// <summary>A prompt was sent: it works.</summary>
    Began,

    /// <summary>It does something: what it waited for was answered.</summary>
    Active,

    /// <summary>It asks the user something.</summary>
    Waits,

    /// <summary>It answered.</summary>
    Ended,
}

/// <summary>
/// The tasks of one repository (ADR 0158): made, queued while <paramref name="maxRunning"/> run, started oldest first,
/// followed by what their CLIs report, and kept. Not thread-safe: the shell uses it on the UI thread, and
/// <see cref="Changed"/> comes on the thread that made the change.
/// </summary>
public sealed class AgentTasks(string repository, AgentTaskGit git, AgentTaskStore store, IAgentTaskRunner runner, Func<int> maxRunning, TimeProvider time) : IDisposable
{
    /// <summary>How many tasks work at once (3).</summary>
    public const string MaxRunningSetting = "ai.tasks.maxRunning";

    public const int DefaultMaxRunning = 3;

    private readonly List<AgentTask> _tasks = [.. store.Load(repository)];
    private readonly SemaphoreSlim _creating = new(1, 1);
    private readonly CancellationTokenSource _closed = new();

    /// <summary>A task was added, removed or changed (its id).</summary>
    public event Action<string>? Changed;

    public string Repository { get; } = repository;

    public AgentTaskGit Git { get; } = git;

    public IReadOnlyList<AgentTask> Tasks => _tasks;

    public AgentTask? Find(string id) => _tasks.Find(t => t.Id == id);

    /// <summary>Makes a task's branch and worktree, and starts it or queues it.</summary>
    public async Task<AgentTask> AddAsync(string agent, string prompt, string baseBranch, CancellationToken cancellationToken, string? summary = null)
    {
        AgentTask task;
        await _creating.WaitAsync(cancellationToken).ConfigureAwait(true); // two at once would find the same name free
        try
        {
            task = (await Git.CreateAsync(agent, prompt, baseBranch, time.GetUtcNow(), cancellationToken).ConfigureAwait(true)) with { Summary = summary };
        }
        finally
        {
            _creating.Release();
        }

        if (_closed.IsCancellationRequested)
        {
            // The window closed the repository meanwhile: the task is there, stopped, when it opens again.
            store.Put(Repository, task with { State = AgentTaskState.Stopped });
            return task;
        }

        Set(task with { State = AgentTaskState.Queued });
        await StartQueuedAsync().ConfigureAwait(true);
        return Find(task.Id) ?? task;
    }

    /// <summary>
    /// Starts a task that doesn't run: its conversation goes on (waiting for the user to type), or its prompt is given
    /// again when no conversation began.
    /// </summary>
    public async Task ResumeAsync(string id)
    {
        if (Find(id) is not { State: AgentTaskState.Stopped or AgentTaskState.Failed or AgentTaskState.Ready } task)
        {
            return;
        }

        if (!task.Begun)
        {
            Set(task with { State = AgentTaskState.Queued, Note = null });
            await StartQueuedAsync().ConfigureAwait(true);
            return;
        }

        // Nothing is asked of the agent yet, so it takes no turn from the queued ones.
        Set(task with { State = AgentTaskState.Ready, Note = null, Next = null });
        await StartAsync(id, fresh: false, prompt: null, stays: AgentTaskState.Ready).ConfigureAwait(true);
    }

    /// <summary>Asks the agent something more in the task's conversation, in its turn among the queued ones. Its CLI must have ended.</summary>
    public async Task AskAsync(string id, string prompt)
    {
        if (Find(id) is { IsRunning: false } task)
        {
            Set(task with { State = AgentTaskState.Queued, Next = prompt, Note = null });
            await StartQueuedAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Starts queued tasks, oldest first, while fewer run than may (one ended, or the setting changed).</summary>
    public async Task StartQueuedAsync()
    {
        while (!_closed.IsCancellationRequested && _tasks.Count(t => t.IsRunning) < Math.Max(1, maxRunning())
            && _tasks.Where(t => t.State == AgentTaskState.Queued).MinBy(t => t.Created) is { } next)
        {
            var fresh = !next.Begun;
            var prompt = fresh ? next.Prompt : next.Next;
            Set(next with
            {
                State = AgentTaskState.Working,
                Next = null,
                Note = null,
                Session = fresh ? Guid.NewGuid().ToString("D") : next.Session, // a CLI refuses an id it already has
            });
            await StartAsync(next.Id, fresh, prompt, AgentTaskState.Working).ConfigureAwait(true);
        }
    }

    private async Task StartAsync(string id, bool fresh, string? prompt, AgentTaskState stays)
    {
        var task = Find(id)!;
        string? problem;
        try
        {
            problem = await runner.StartAsync(task, fresh, prompt, _closed.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (Find(id) is not { } now || now.State is AgentTaskState.Stopped or AgentTaskState.Queued)
        {
            await runner.StopAsync(task).ConfigureAwait(true); // stopped or removed while it was starting
        }
        else if (problem is not null && (now.State == stays || now.IsRunning))
        {
            Set(now with { State = AgentTaskState.Failed, Note = problem });
        }
    }

    /// <summary>What a task's CLI reported; <paramref name="note"/> is what it waits for.</summary>
    public void Report(string id, AgentTaskReport report, string? note = null)
    {
        if (Find(id) is not { State: AgentTaskState.Working or AgentTaskState.Waiting or AgentTaskState.Ready } task)
        {
            return;
        }

        var next = report switch
        {
            AgentTaskReport.Began => task with { State = AgentTaskState.Working, Begun = true, Note = null },
            AgentTaskReport.Active when task.State == AgentTaskState.Waiting => task with { State = AgentTaskState.Working, Note = null },
            AgentTaskReport.Waits when task.IsRunning => task with { State = AgentTaskState.Waiting, Note = note },
            AgentTaskReport.Ended => task with { State = AgentTaskState.Ready, Begun = true, Note = null },
            _ => task,
        };
        if (next != task)
        {
            Set(next);
            _ = StartQueuedAsync();
        }
    }

    /// <summary>
    /// A task's CLI ended by itself. Without an error, what it did can be reviewed; <paramref name="note"/> says what went
    /// wrong. <paramref name="nothingToResume"/>: the conversation is gone, so the next start gives the prompt again.
    /// </summary>
    public void Exited(string id, int code, string note, bool nothingToResume = false)
    {
        if (Find(id) is not { } task || task.State is AgentTaskState.Stopped or AgentTaskState.Queued)
        {
            return;
        }

        if (nothingToResume)
        {
            Set(task with { State = AgentTaskState.Failed, Note = note, Begun = false });
        }
        else if (task.IsRunning)
        {
            Set(code == 0 ? task with { State = AgentTaskState.Ready, Note = null } : task with { State = AgentTaskState.Failed, Note = note });
        }

        _ = StartQueuedAsync();
    }

    /// <summary>The user says a task is done, for a CLI that doesn't.</summary>
    public void MarkReady(string id) => Report(id, AgentTaskReport.Ended);

    /// <summary>Ends a task's CLI, or takes the task out of the queue.</summary>
    public Task StopAsync(string id)
    {
        if (Find(id) is not { } task)
        {
            return Task.CompletedTask;
        }

        if (task.IsRunning || task.State == AgentTaskState.Queued)
        {
            Set(task with { State = AgentTaskState.Stopped, Next = null, Note = null });
        }

        var stopped = runner.StopAsync(task);
        _ = StartQueuedAsync();
        return stopped;
    }

    /// <summary>
    /// Ends a task and removes its worktree and branch: only while they are at <paramref name="merged"/> (false: there is
    /// newer work, and the task stays), or whatever they hold (null: discarded).
    /// </summary>
    public async Task<bool> RemoveAsync(string id, string? merged, CancellationToken cancellationToken)
    {
        if (Find(id) is not { } task)
        {
            return true;
        }

        await StopAsync(id).ConfigureAwait(true);
        if (!await Git.RemoveAsync(task, merged, cancellationToken).ConfigureAwait(true))
        {
            return false;
        }

        _tasks.RemoveAll(t => t.Id == id);
        store.Remove(Repository, id);
        Changed?.Invoke(id);
        return true;
    }

    /// <summary>Ends every CLI (the window closes, or opens something else): the tasks stay, stopped.</summary>
    public void Dispose()
    {
        if (_closed.IsCancellationRequested)
        {
            return;
        }

        _closed.Cancel();
        foreach (var task in _tasks.ToList())
        {
            _ = StopAsync(task.Id);
        }
    }

    private void Set(AgentTask task)
    {
        var index = _tasks.FindIndex(t => t.Id == task.Id);
        if (index < 0)
        {
            _tasks.Add(task);
        }
        else
        {
            _tasks[index] = task;
        }

        try
        {
            store.Put(Repository, task);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not kept this time: the task goes on, and its worktree and branch are in Git's own lists.
        }

        Changed?.Invoke(task.Id);
    }
}
