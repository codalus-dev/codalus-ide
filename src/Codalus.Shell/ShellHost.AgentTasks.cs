using System.Diagnostics;
using Codalus.Shell.Docking;
using Codalus.Shell.Editor;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai.Activity;
using Codalus.Workbench.Ai.Cli;
using Codalus.Workbench.Ai.Tasks;
using Codalus.Workbench.Ai.Turns;
using Codalus.Workbench.Commands;
using Codalus.Workbench.Git;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Notifications;
using Codalus.Workbench.Projects;
using Codalus.Workbench.Settings;
using Codalus.Workbench.StatusBar;
using Codalus.Workbench.Terminal;

namespace Codalus.Shell;

/// <summary>
/// The Agents window (M89, ADR 0158): prompts that agents work on at the same time, each in a worktree and on a branch of
/// its own. A task's agent is the CLI AI Console would start, under the same gate, in the task's folder and without the
/// IDE's tools, which act on this window's; its hooks say where it is. A task is merged as one commit, sent as a pull
/// request, or discarded.
/// </summary>
public sealed partial class ShellHost : IAgentTasksHost, IAgentTaskRunner
{
    private const string TasksStatusItem = "codalus.agentTasks";

    /// <summary>An agent with hooks that hasn't taken its prompt by then waits for something in its console (trust, a sign-in).</summary>
    internal static TimeSpan TaskBeginGrace { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>A task's CLI in this window; it stays, ended, for what it printed.</summary>
    private sealed class TaskRun(AgentCliRun run, AgentConsoleStart start)
    {
        public AgentCliRun Run { get; } = run;

        public AgentConsoleStart Start { get; } = start;

        public DateTime Started { get; } = DateTime.UtcNow;

        public ConsolePrompts? Prompts { get; } = run.Launch.Turns == AgentCliTurns.ClaudeHooks ? null : new ConsolePrompts();

        public bool Ended { get; set; }
    }

    private readonly Dictionary<string, TaskRun> _taskRuns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Notification> _taskNotes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AgentTaskState> _taskStates = new(StringComparer.Ordinal);
    private AgentTasks? _agentTasks;
    private UiDebouncer _taskFilesChanged = null!;

    public AgentTasksViewModel AgentTasksWindow { get; private set; } = null!;

    public AgentTasks? CurrentAgentTasks => _agentTasks;

    private void InitializeAgentTasks()
    {
        AgentTasksWindow = new AgentTasksViewModel(this, TerminalLook, OpenTerminalLink);
        _taskFilesChanged = Debouncer(() => _ = AgentTasksWindow.LoadChangesAsync(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));
        Ai.Changed += (_, _) => Ui.Post(UpdateAgentTasks);
        Solutions.SolutionChanged += (_, _) => Ui.Post(UpdateAgentTasks);
        Git.StatusChanged += (_, _) => Ui.Post(UpdateAgentTasks); // the repository is found a moment after the solution opens
        Workbench.Settings.Changed += (_, e) =>
        {
            if (e.Affects(AgentTasks.MaxRunningSetting))
            {
                Ui.Post(() => _ = _agentTasks?.StartQueuedAsync());
            }
            else if (e.Keys.Contains(Codalus.Workbench.Ai.Acp.AcpAgents.AgentsSetting))
            {
                Ui.Post(UpdateAgentTasks);
            }
        };
        InitializeHandToAgent();
        UpdateAgentTasks();
    }

    public string? WhyAgentTasksCantRun => ExternalAgents.WhyNot()
        ?? (Git.Root is null ? Localizer.Get("agentTasks.noRepository", "The open folder isn't in a Git repository. Each task works on a branch of its own.") : null);

    public string? DefaultTaskAgent => AiConsoleAgents is { Count: > 0 } agents ? DefaultConsoleAgent(agents) : null;

    /// <summary>The repository's tasks while agents may run here; those of another one, or of a gate that closed, stop.</summary>
    private void UpdateAgentTasks()
    {
        if (_lifetime.IsCancellationRequested)
        {
            return;
        }

        var root = WhyAgentTasksCantRun is null ? Git.Root : null;
        if (!string.Equals(_agentTasks?.Repository, root, StringComparison.Ordinal))
        {
            CloseAgentTasks();
            if (root is not null)
            {
                _agentTasks = new AgentTasks(root, new AgentTaskGit(_turnsGit, root), new AgentTaskStore(Path.Combine(Paths.State, "agent-tasks.json")), this,
                    () => Workbench.Settings.GetInt32(AgentTasks.MaxRunningSetting, AgentTasks.DefaultMaxRunning), TimeProvider.System);
                foreach (var task in _agentTasks.Tasks)
                {
                    _taskStates[task.Id] = task.State;
                }

                _agentTasks.Changed += OnAgentTaskChanged;
            }
        }

        Workbench.Context.Set("canHandToAgent", CanHandToAgent);
        AgentTasksWindow.Refresh();
    }

    /// <summary>Stops the tasks' agents: this window is closing, or no longer has their repository.</summary>
    private void CloseAgentTasks()
    {
        if (_agentTasks is not { } tasks)
        {
            return;
        }

        tasks.Changed -= OnAgentTaskChanged;
        tasks.Dispose();
        _agentTasks = null;
        foreach (var note in _taskNotes.Values)
        {
            Workbench.Notifications.Dismiss(note);
        }

        _taskNotes.Clear();
        _taskRuns.Clear();
        _taskStates.Clear();
        Workbench.StatusBar.Remove(TasksStatusItem);
    }

    public void ShowAgentTasks()
    {
        Layout.ShowToolWindow(AgentTasksViewModel.ToolWindowId, focus: true);
        UpdateAgentTasks();
    }

    public Task NewAgentTaskAsync()
    {
        ShowAgentTasks();
        return AgentTasksWindow.ShowNewAsync();
    }

    // ------------------------------------------------------------------ the agents' CLIs

    async Task<string?> IAgentTaskRunner.StartAsync(AgentTask task, bool fresh, string? prompt, CancellationToken cancellationToken)
    {
        var tasks = _agentTasks;
        await EndTaskRunAsync(task.Id).ConfigureAwait(true);
        var cli = ExternalAgents.Configured.TryGetValue(task.Agent, out var config) ? AgentClis.For(task.Agent, config) : null;
        var start = fresh ? AgentConsoleStart.Fresh
            : cli?.ResumeSessionFlag is not null && task.Session is not null ? AgentConsoleStart.ResumeOwn
            : cli?.ContinueArgs.Count > 0 ? AgentConsoleStart.ContinueLast // its folder has only this task's conversation
            : AgentConsoleStart.Fresh;
        TaskRun? started = null;
        var (run, problem) = await RunAgentCliAsync(task.Agent, start, task.Session, task.Worktree, prompt, ideTools: false, (_, turnEvent, text) =>
        {
            if (started is null || IsCurrent(started))
            {
                OnTaskTurn(tasks!, task.Id, turnEvent, text);
            }

            return Task.CompletedTask;
        }).ConfigureAwait(true);
        if (run is null)
        {
            return problem?.Text ?? Localizer.Get("agentTasks.folderChanged", "The open folder changed while it was starting.");
        }

        started = new TaskRun(run, start);
        var current = started;
        bool IsCurrent(TaskRun r) => _taskRuns.GetValueOrDefault(task.Id) == r;
        if (cancellationToken.IsCancellationRequested || !ReferenceEquals(tasks, _agentTasks))
        {
            run.Resources?.Dispose();
            Terminals.Close(run.Session);
            return null;
        }

        _taskRuns[task.Id] = current;
        run.Session.Input += input => Ui.Post(() =>
        {
            if (IsCurrent(current))
            {
                OnTaskInput(tasks!, task.Id, current, input);
            }
        });
        run.Session.Exited += (_, code) => Ui.Post(() => OnTaskExited(tasks!, task, current, code));
        AgentTasksWindow.OnSessionChanged(task.Id);
        if (run.Session.ExitCode is { } early)
        {
            OnTaskExited(tasks!, task, current, early);
            return null;
        }

        if (prompt is null)
        {
            return null;
        }

        if (!run.Launch.PromptGiven)
        {
            await run.Session.WhenStartedAsync(TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(true);
            if (IsCurrent(current) && !current.Ended)
            {
                // Typed, not sent: what the CLI shows first may be a question, which Enter would answer.
                run.Session.Write(Codalus.Terminal.TerminalInput.Paste(prompt, run.Session.Terminal.BracketedPaste));
                tasks!.Report(task.Id, AgentTaskReport.Waits, Localizer.Get("agentTasks.pressEnter", "its prompt is typed in its console. Press Enter there to send it."));
            }
        }
        else if (run.Launch.Turns == AgentCliTurns.ClaudeHooks)
        {
            _ = NoteLateStartAsync(tasks!, task.Id, current);
        }
        else
        {
            BeginTaskHistoryTurn(tasks!, task.Id, prompt);
            tasks!.Report(task.Id, AgentTaskReport.Began); // it doesn't say so itself
        }

        return null;
    }

    private async Task NoteLateStartAsync(AgentTasks tasks, string id, TaskRun run)
    {
        await Task.Delay(TaskBeginGrace).ConfigureAwait(true);
        if (_taskRuns.GetValueOrDefault(id) == run && !run.Ended && tasks.Find(id) is { State: AgentTaskState.Working, Begun: false })
        {
            tasks.Report(id, AgentTaskReport.Waits, Localizer.Get("agentTasks.notBegun", "it hasn't begun. Its console may ask something first."));
        }
    }

    Task IAgentTaskRunner.StopAsync(AgentTask task) => EndTaskRunAsync(task.Id);

    /// <summary>Ends a task's CLI, and waits for its process: on Windows it holds the worktree's folder until it is gone.</summary>
    private async Task EndTaskRunAsync(string id)
    {
        if (!_taskRuns.TryGetValue(id, out var run) || run.Ended)
        {
            return;
        }

        run.Ended = true; // by this, not by itself
        run.Run.Resources?.Dispose();
        Process? process = null;
        try
        {
            process = Process.GetProcessById(run.Run.Session.ProcessId);
        }
        catch (ArgumentException)
        {
            // Gone already.
        }

        Terminals.Close(run.Run.Session);
        AgentTasksWindow.OnSessionChanged(id);
        if (process is not null)
        {
            using (process)
            {
                try
                {
                    await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // What needs its folder says so.
                }
            }
        }
    }

    private void OnTaskExited(AgentTasks tasks, AgentTask task, TaskRun run, int code)
    {
        if (run.Ended || _taskRuns.GetValueOrDefault(task.Id) != run || _lifetime.IsCancellationRequested)
        {
            return;
        }

        run.Ended = true;
        run.Run.Resources?.Dispose();
        var nothingToResume = run.Start != AgentConsoleStart.Fresh && code != 0 && DateTime.UtcNow - run.Started < ConsoleResumeGrace;
        tasks.Exited(task.Id, code, nothingToResume
            ? Localizer.Get("agentTasks.nothingToResume", "its conversation couldn't be continued. Resume starts it again with its prompt.")
            : Localizer.Format("agentTasks.exited", "{0} ended with exit code {1}. Its console has what it said.", run.Run.Name, code), nothingToResume);
        AgentTasksWindow.OnSessionChanged(task.Id);
    }

    /// <summary>What a task's CLI said through its hooks.</summary>
    private void OnTaskTurn(AgentTasks tasks, string id, string turnEvent, string? text)
    {
        switch (turnEvent)
        {
            case "begin":
                BeginTaskHistoryTurn(tasks, id, text);
                tasks.Report(id, AgentTaskReport.Began);
                break;
            case "end":
                tasks.Report(id, AgentTaskReport.Ended);
                break;
            case "tool" when text is not null && ClaudeToolHook.Read(text) is { } report:
                if (report.Doing == AgentDoing.Waiting)
                {
                    tasks.Report(id, AgentTaskReport.Waits, report.Target);
                    break;
                }

                tasks.Report(id, AgentTaskReport.Active);
                AddTaskHistoryStep(tasks, id, report);
                if (AgentTasksWindow.Selected?.Task.Id == id && AgentTasksWindow.IsShown)
                {
                    _taskFilesChanged.Request();
                }

                break;
        }
    }

    private void OnTaskInput(AgentTasks tasks, string id, TaskRun run, string input)
    {
        if (run.Prompts?.Take(input, out var prompt) == true)
        {
            BeginTaskHistoryTurn(tasks, id, prompt);
            tasks.Report(id, AgentTaskReport.Began);
        }
        else if (input.Contains('\r') || (input.Length == 1 && !char.IsControl(input[0])))
        {
            // An answer to what it asked, not an arrow or what the terminal reports by itself.
            if (run.Prompts is null)
            {
                tasks.Report(id, AgentTaskReport.Active);
            }
        }
    }

    // ------------------------------------------------------------------ what the user is told

    private void OnAgentTaskChanged(string id)
    {
        if (_agentTasks is not { } tasks)
        {
            return;
        }

        var task = tasks.Find(id);
        var before = _taskStates.TryGetValue(id, out var was) ? was : (AgentTaskState?)null;
        if (task is null)
        {
            _taskStates.Remove(id);
            _taskRuns.Remove(id);
        }
        else
        {
            _taskStates[id] = task.State;
            if (!task.IsRunning)
            {
                EndTaskHistoryTurn(tasks, task);
            }
        }

        if (before != task?.State && _taskNotes.Remove(id, out var old))
        {
            Workbench.Notifications.Dismiss(old);
        }

        if (task is not null && before is AgentTaskState.Working or AgentTaskState.Waiting && before != task!.State && !IsTaskShown(id))
        {
            NotifyTask(task);
        }

        UpdateTasksStatus(tasks);
    }

    private bool IsTaskShown(string id) =>
        AgentTasksWindow is { IsShown: true, Page: AgentTasksPage.Task } window && window.Selected?.Task.Id == id;

    private void NotifyTask(AgentTask task)
    {
        var show = Localizer.Get("agentTasks.show", "Show");
        var note = task.State switch
        {
            AgentTaskState.Ready => Workbench.Notifications.Info(Localizer.Format("agentTasks.readyNote", "Agent task ready to review: {0}", task.Title), show),
            AgentTaskState.Waiting => Workbench.Notifications.Warning(Localizer.Format("agentTasks.waitingNote", "Agent task waiting for you: {0}", task.Title), show),
            AgentTaskState.Failed => Workbench.Notifications.Error(Localizer.Format("agentTasks.failedNote", "Agent task failed: {0}", task.Title), show),
            _ => null,
        };
        if (note is null)
        {
            return;
        }

        _taskNotes[task.Id] = note;
        _ = note.Result.ContinueWith(t =>
        {
            if (t.Result == show)
            {
                Ui.Post(() =>
                {
                    AgentTasksWindow.Select(task.Id); // first, so the focus goes to its row
                    ShowAgentTasks();
                });
            }
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
    }

    /// <summary>The status bar's count of the tasks at work, and of those that wait for the user.</summary>
    private void UpdateTasksStatus(AgentTasks tasks)
    {
        var waiting = tasks.Tasks.Count(t => t.State == AgentTaskState.Waiting);
        var working = tasks.Tasks.Count(t => t.State == AgentTaskState.Working);
        if (waiting + working == 0)
        {
            Workbench.StatusBar.Remove(TasksStatusItem);
            return;
        }

        var text = waiting > 0 && working == 0
            ? Localizer.Format("agentTasks.statusOnlyWaiting", "Agents: {0} waiting for you", waiting)
            : waiting > 0 ? Localizer.Format("agentTasks.statusWaiting", "Agents: {0} working, {1} waiting for you", working, waiting)
            : Localizer.Format("agentTasks.statusWorking", "Agents: {0} working", working);
        Workbench.StatusBar.Set(new StatusBarItem(TasksStatusItem, (waiting > 0 ? "$(warning) " : "$(bot) ") + text, StatusBarAlignment.Right, 60, ContributionSource.Shell.Id)
        {
            AccessibleName = text,
            Command = "ai.tasks.show",
        });
    }

    // ------------------------------------------------------------------ what the window asks

    TerminalSession? IAgentTasksHost.AgentTaskSession(string id) => _taskRuns.GetValueOrDefault(id)?.Run.Session;

    bool IAgentTasksHost.IsAgentTaskAlive(string id) => _taskRuns.GetValueOrDefault(id) is { Ended: false };

    string IAgentTasksHost.CurrentBranchName => Git.Status?.Branch ?? "HEAD";

    async Task<AgentTaskBases> IAgentTasksHost.AgentTaskBasesAsync()
    {
        var branches = await Git.BranchesAsync(_lifetime.Token).ConfigureAwait(true);
        var status = Git.Status;
        return new AgentTaskBases([.. branches.Select(b => b.Name).Distinct(StringComparer.Ordinal)], status?.Branch, status?.Files.Count ?? 0);
    }

    async Task<bool> IAgentTasksHost.ConfirmAgentTaskAsync(string title, string message, string button, bool danger)
    {
        var cancel = Localizer.Get("msg.ai.cancel", "Cancel");
        var choice = await Dialogs.ShowAsync(new DialogRequest(title, message, [button, cancel])
        {
            DefaultButton = danger ? cancel : button,
            IsDanger = danger,
            Icon = danger ? null : "agents",
        }).ConfigureAwait(true);
        return choice.Button == button;
    }

    async Task IAgentTasksHost.OpenAgentTaskChangeAsync(AgentTask task, string from, AgentTaskChange change)
    {
        if (_agentTasks is not { } tasks)
        {
            return;
        }

        var path = Path.Combine(task.Worktree, change.Path);
        var key = $"agentTask:{task.Id}:{change.Path}";
        if (Layout.FindDocument<DiffDocument>("diff:revisions:" + key) is { } open)
        {
            Layout.CloseDocument(open); // the commit it was against may have changed
        }

        var viewModel = new DiffViewModel(path, key,
            Localizer.Get("agentChanges.before", "Before"),
            async () => await tasks.Git.ShowAsync(task, from, change.Path, _lifetime.Token).ConfigureAwait(true) ?? string.Empty,
            task.Title,
            async () => File.Exists(path) ? (await TextFiles.ReadAsync(path, _lifetime.Token).ConfigureAwait(true)).Text : string.Empty);
        var document = NewDiffDocument(viewModel);
        await viewModel.LoadAsync().ConfigureAwait(true);
        Layout.OpenDocument(document, focus: true);
    }

    async Task IAgentTasksHost.AgentTaskMergedAsync(AgentTask task, string message, bool conflicts)
    {
        await Git.RefreshAsync().ConfigureAwait(true);
        if (conflicts)
        {
            GitChanges.Message = message;
            Layout.ShowToolWindow(GitChangesViewModel.ToolWindowId, focus: true);
            StatusBar.ShowMessage(Localizer.Get("agentTasks.resolveInGitChanges", "Resolve the conflicted files in Git Changes, then commit."), TimeSpan.FromSeconds(8));
        }
        else
        {
            StatusBar.ShowMessage(Localizer.Format("agentTasks.merged", "Merged into {0}: {1}", ((IAgentTasksHost)this).CurrentBranchName, task.Title), TimeSpan.FromSeconds(5));
        }
    }

    Task IAgentTasksHost.CreateAgentTaskPullRequestAsync(AgentTask task) => CreatePullRequestAsync(task.Branch);

    Task IAgentTasksHost.ConnectAgentFromAiConsoleAsync() => ConnectExternalAgentAsync();

    void IAgentTasksHost.OpenAgentTaskWindow(AgentTask task) => StartNewWindow(task.Worktree);
}
