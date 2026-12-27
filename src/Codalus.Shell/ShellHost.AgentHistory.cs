using Codalus.Shell.Docking;
using Codalus.Shell.Editor;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai.Activity;
using Codalus.Workbench.Ai.Cli;
using Codalus.Workbench.Ai.History;
using Codalus.Workbench.Ai.Tasks;
using Codalus.Workbench.Ai.Turns;
using Codalus.Workbench.Git;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Settings;

namespace Codalus.Shell;

/// <summary>
/// Agent History (M92, ADR 0160): the sessions of AI Console's CLIs, AI Chat's agents and the Agents window's tasks, kept
/// with their prompts, steps and changes and linked to the commits that have them; the window that lists them; and the way
/// from a line's blame or a commit's details to the turn that wrote it.
/// </summary>
public sealed partial class ShellHost : IAgentHistoryHost, IEditorAgentHistory
{
    private AgentHistory? _agentHistory;
    private UiDebouncer _agentHistoryCommits = null!;
    private EventHandler? _editorAgentHistory;

    public AgentHistoryViewModel AgentHistory { get; private set; } = null!;

    public AgentHistory? CurrentAgentHistory => Volatile.Read(ref _agentHistory);

    /// <summary>
    /// Why no sessions are kept here. Not the agents' own gate: what was kept stays there to read with AI off, and nothing
    /// is recorded where no agent runs.
    /// </summary>
    public string? AgentHistoryWhyNot =>
        !Workbench.Settings.GetBoolean(Codalus.Workbench.Ai.History.AgentHistory.EnabledSetting, true)
            ? Localizer.Get("agentHistory.off", "Agent History is turned off (Tools → Options → AI → Agent History): agent sessions aren't kept.")
            : Remote is not null ? Localizer.Get("agentHistory.remote", "Agent sessions are kept in local folders only.")
            : Ai.WorkspaceRoot is null ? Localizer.Get("agentHistory.noFolder", "Open a folder or a solution: its agent sessions are listed here.")
            : null;

    private void InitializeAgentHistory()
    {
        AgentHistory = new AgentHistoryViewModel(this);
        _agentHistoryCommits = Debouncer(() => _ = LinkAgentCommitsAsync(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));
        AiChat.Cleared += (_, _) => CurrentAgentHistory?.Close(ChatTurnSource);
        Ai.Changed += (_, _) => Ui.Post(UpdateAgentHistory);
        Solutions.SolutionChanged += (_, _) => Ui.Post(UpdateAgentHistory);
        Git.StatusChanged += (_, _) => _agentHistoryCommits.Request();
        Git.SiblingStatusChanged += (_, _) => _agentHistoryCommits.Request();
        Workbench.Settings.Changed += (_, e) =>
        {
            if (e.Affects(Codalus.Workbench.Ai.History.AgentHistory.EnabledSetting) || e.Affects(Codalus.Workbench.Ai.History.AgentHistory.KeepDaysSetting))
            {
                Ui.Post(UpdateAgentHistory);
            }
        };
        UpdateAgentHistory();
    }

    private void UpdateAgentHistory()
    {
        if (_lifetime.IsCancellationRequested)
        {
            return;
        }

        var root = AgentHistoryWhyNot is null ? Ai.WorkspaceRoot : null;
        var current = _agentHistory;
        if (root is null ? current is not null : current is null || !SolutionPaths.Comparer.Equals(current.WorkspaceRoot, Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))))
        {
            if (current is not null)
            {
                current.Changed -= OnAgentHistoryChanged;
                Volatile.Write(ref _agentHistory, null);
                current.Dispose();
            }

            if (root is not null)
            {
                current = new AgentHistory(_turnsGit, Paths.State, root);
                current.Changed += OnAgentHistoryChanged;
                Volatile.Write(ref _agentHistory, current);
            }
        }

        if (_agentHistory is { } history)
        {
            history.KeepUnlinked = TimeSpan.FromDays(Math.Max(1, Workbench.Settings.GetInt32(Codalus.Workbench.Ai.History.AgentHistory.KeepDaysSetting, 90)));
            _ = AgentTurnStepAsync(async () =>
            {
                await history.LoadAsync(_lifetime.Token).ConfigureAwait(false);
                await history.PruneAsync(_lifetime.Token).ConfigureAwait(false);
                _agentHistoryCommits.Request();
            });
        }

        ShowAgentHistoryChanges();
    }

    private void OnAgentHistoryChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        if (sender == _agentHistory)
        {
            ShowAgentHistoryChanges();
        }
    });

    private void ShowAgentHistoryChanges()
    {
        Workbench.Context.Set("agentSessions", _agentHistory?.Sessions.Count > 0);
        AgentHistory.Refresh();
        _editorAgentHistory?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ recording

    /// <summary>A turn begins, in the conversation of its console where its CLI has one.</summary>
    private void BeginAgentHistoryTurn(string source, string title, string? agent, string? prompt)
    {
        var tab = source == ChatTurnSource ? null : AiConsole.Tabs.FirstOrDefault(t => t.TurnSource == source); // a console's is on the UI thread
        CurrentAgentHistory?.Begin(source, title, agent, tab?.SessionId, prompt, tab?.SessionId is null ? null : tab.Agent);
    }

    private void AddAgentHistoryStep(string source, AgentReport report, Func<string, string>? path = null)
    {
        AgentStepKind? kind = report.Doing switch
        {
            AgentDoing.Reading => AgentStepKind.Read,
            AgentDoing.Editing => AgentStepKind.Edit,
            AgentDoing.Running => AgentStepKind.Run,
            AgentDoing.UsingTool => AgentStepKind.Tool,
            _ => null,
        };
        if (kind is { } step && report.Finished is null && report.Target is { } target)
        {
            CurrentAgentHistory?.Step(source, step, path is not null && step is AgentStepKind.Read or AgentStepKind.Edit ? path!(target) : target);
        }
    }

    /// <summary>Keeps an ended turn, then reads the commits made while it ran.</summary>
    private static async Task KeepAgentHistoryTurnAsync(AgentHistory history, AgentHistory.Running ended, IReadOnlyList<AgentChangedFile> changed, bool sinceStart, UiDebouncer commits)
    {
        await history.KeepAsync(ended, changed, sinceStart, CancellationToken.None).ConfigureAwait(false);
        commits.Request();
    }

    /// <summary>
    /// A task of the Agents window begins a turn: its worktree isn't the workspace, so its files are named as the
    /// repository's, which its commit has them as.
    /// </summary>
    private void BeginTaskHistoryTurn(AgentTasks tasks, string id, string? prompt)
    {
        if (tasks.Find(id) is not { } task || CurrentAgentHistory is not { } history)
        {
            return;
        }

        EndTaskHistoryTurn(tasks, task); // a CLI that doesn't say when a turn ends
        var agent = ExternalAgents.Configured.TryGetValue(task.Agent, out var config) ? AgentDisplayName(task.Agent, config) : task.Agent;
        history.Begin(TaskSource(id), Localizer.Format("agentHistory.taskTitle", "{0} (Agents)", agent), agent, task.Session ?? task.Id, prompt);
    }

    private static string TaskSource(string id) => "task:" + id;

    private void AddTaskHistoryStep(AgentTasks tasks, string id, AgentReport report)
    {
        if (tasks.Find(id) is { } task)
        {
            AddAgentHistoryStep(TaskSource(id), report, target =>
            {
                var relative = Path.GetRelativePath(task.Worktree, Path.GetFullPath(target, task.Worktree));
                return relative.StartsWith("..", StringComparison.Ordinal) ? target : Path.Combine(tasks.Repository, relative);
            });
        }
    }

    private void EndTaskHistoryTurn(AgentTasks tasks, AgentTask task)
    {
        if (CurrentAgentHistory is not { } history || history.Take(TaskSource(task.Id)) is not { } ended)
        {
            return;
        }

        _ = AgentTurnStepAsync(async () =>
        {
            IReadOnlyList<AgentChangedFile> changed = [];
            try
            {
                var changes = await tasks.Git.ChangesAsync(task, _lifetime.Token).ConfigureAwait(false);
                var files = new List<AgentChangedFile>();
                foreach (var file in changes.Files)
                {
                    var path = Path.Combine(task.Worktree, file.Path);
                    if (await Ai.Exclusions.IsExcludedAsync(path, task.Worktree, _lifetime.Token).ConfigureAwait(false))
                    {
                        continue; // as Agent Changes leaves secrets out of its checkpoints
                    }

                    // Read now: a merge may remove the worktree next.
                    var before = file.Status == 'A' ? null : await tasks.Git.ShowAsync(task, changes.Base, file.Path, _lifetime.Token).ConfigureAwait(false);
                    var after = File.Exists(path) ? await File.ReadAllBytesAsync(path, _lifetime.Token).ConfigureAwait(false) : null;
                    var relative = Path.GetRelativePath(history.WorkspaceRoot, Path.Combine(tasks.Repository, file.Path)).Replace('\\', '/');
                    files.Add(new AgentChangedFile(relative, file.Status, _ => Task.FromResult((before is null ? null : System.Text.Encoding.UTF8.GetBytes(before), after))));
                }

                changed = files;
            }
            finally
            {
                await KeepAgentHistoryTurnAsync(history, ended, changed, sinceStart: true, _agentHistoryCommits).ConfigureAwait(false);
            }
        });
    }

    // ------------------------------------------------------------------ commits

    /// <summary>The commits made since the last time, in each open repository whose HEAD moved, linked to the turns they have.</summary>
    private async Task LinkAgentCommitsAsync()
    {
        if (CurrentAgentHistory is not { } history)
        {
            return;
        }

        foreach (var git in new[] { Git }.Concat(Git.Siblings).ToList())
        {
            if (git.Root is { } root && history.NeedsLink(root, git.Status?.Head))
            {
                await AgentTurnStepAsync(() => history.LinkAsync(root, _lifetime.Token)).ConfigureAwait(true);
            }
        }
    }

    /// <summary>A commit's message, with the line that names its agent sessions when <c>ai.history.commitLine</c> is on.</summary>
    private async Task<string> WithAgentSessionLineAsync(GitService git, string message, bool all)
    {
        if (CurrentAgentHistory is not { } history || git.Root is not { } root || !Workbench.Settings.GetBoolean(Codalus.Workbench.Ai.History.AgentHistory.CommitLineSetting, false))
        {
            return message;
        }

        try
        {
            return Codalus.Workbench.Ai.History.AgentHistory.WithCommitLine(message, await history.OfChangesAsync(root, all, _lifetime.Token).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            Ai.LogAgent("history", "Agent History: " + ex.Message); // the commit goes on without it
            return message;
        }
    }

    string IAgentTasksHost.AgentTaskMessage(AgentTask task, string message) =>
        CurrentAgentHistory is { } history && Workbench.Settings.GetBoolean(Codalus.Workbench.Ai.History.AgentHistory.CommitLineSetting, false)
            ? Codalus.Workbench.Ai.History.AgentHistory.WithCommitLine(message, [.. history.Sessions.Where(s => s.Conversation == (task.Session ?? task.Id))])
            : message;

    // ------------------------------------------------------------------ the window

    public void ShowAgentHistory()
    {
        Layout.ShowToolWindow(AgentHistoryViewModel.ToolWindowId, focus: true);
        AgentHistory.Refresh();
    }

    /// <summary>Opens the window at a turn.</summary>
    public void ShowAgentTurn(AgentSessionTurn turn)
    {
        AgentHistory.Show(turn);
        Layout.ShowToolWindow(AgentHistoryViewModel.ToolWindowId, focus: true);
    }

    /// <summary>The turn that wrote the caret's line, committed or not.</summary>
    public Task ShowAgentSessionAtCaretAsync() => GitActionAsync(async () =>
    {
        if (ActiveEditor is not { Controller: { } controller, Model: { } model } || CurrentAgentHistory is not { } history)
        {
            return;
        }

        var line = controller.Editor.TextArea.Caret.Line;
        var blame = await Git.BlameInRepositoryAsync(model.Path, model.Text.Text).ConfigureAwait(true);
        var range = blame.FirstOrDefault(r => line >= r.StartLine && line < r.StartLine + r.LineCount);
        var document = controller.Editor.Document;
        var first = range?.StartLine ?? line;
        var lines = Enumerable.Range(first, Math.Min(range?.LineCount ?? 1, document.LineCount - first + 1)).Select(n => document.GetText(document.GetLineByNumber(n))).ToList();
        if (history.Wrote(range is null or { IsUncommitted: true } ? null : range.Commit, model.Path, lines)[line - first] is { } turn)
        {
            ShowAgentTurn(turn);
        }
        else
        {
            StatusBar.ShowMessage(Localizer.Get("msg.agentHistory.noSessionWroteThisLine", "No kept agent session wrote this line."), TimeSpan.FromSeconds(4));
        }
    });

    async Task IAgentHistoryHost.OpenAgentHistoryFileAsync(AgentHistoryTurn turn, AgentHistoryFile file)
    {
        if (CurrentAgentHistory is not { } history)
        {
            return;
        }

        (string Before, string After)? texts = null;
        try
        {
            texts = await history.TextsAsync(file, _lifetime.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            Ai.LogAgent("history", "Agent History: " + ex.Message);
        }

        if (texts is not var (before, after))
        {
            ShowMessage(Localizer.Format("msg.agentHistory.couldNotRead", "The kept text of {0} couldn't be read.", Path.GetFileName(file.Path)));
            return;
        }

        var key = $"agentHistory:{turn.Id}:{file.Path}";
        if (Layout.FindDocument<DiffDocument>("diff:revisions:" + key) is { } open)
        {
            Layout.OpenDocument(open, focus: true);
            return;
        }

        var viewModel = new DiffViewModel(history.FullPath(file.Path), key,
            Localizer.Get("agentChanges.before", "Before"), () => Task.FromResult(before),
            Localizer.Format("agentHistory.after", "After {0}", AgentHistorySessionViewModel.When(turn.Ended ?? turn.Started)), () => Task.FromResult(after));
        var document = NewDiffDocument(viewModel);
        await viewModel.LoadAsync().ConfigureAwait(true);
        Layout.OpenDocument(document, focus: true);
    }

    async Task IAgentHistoryHost.OpenAgentHistoryPathAsync(string path)
    {
        if (CurrentAgentHistory is not { } history)
        {
            return;
        }

        var full = history.FullPath(path);
        if (File.Exists(full))
        {
            await OpenFileAsync(full).ConfigureAwait(true);
        }
        else
        {
            StatusBar.ShowMessage(Localizer.Format("msg.agentHistory.fileIsGone", "{0} isn't there any more.", path), TimeSpan.FromSeconds(4));
        }
    }

    Task IAgentHistoryHost.OpenAgentHistoryCommitAsync(string repository, string commit) =>
        GitActionAsync(() => ShowCommitAsync(commit, new[] { Git }.Concat(Git.Siblings).FirstOrDefault(g => g.Root == repository)));

    bool IAgentHistoryHost.CanResumeAgentSession(AgentSession session) =>
        session is { Cli: { } agent, Conversation: not null } && AiConsoleAgents.Any(a => a.Name == agent)
        && ExternalAgents.Configured.TryGetValue(agent, out var config) && AgentClis.For(agent, config)?.ResumeSessionFlag is not null;

    /// <summary>Goes on with a session's conversation: its console when it's open, else a new one that resumes it.</summary>
    async Task IAgentHistoryHost.ResumeAgentSessionAsync(AgentSession session)
    {
        Layout.ShowToolWindow(AiConsoleViewModel.ToolWindowId, focus: true);
        AiConsole.Refresh();
        if (AiConsole.Tabs.FirstOrDefault(t => t.SessionId == session.Conversation && !t.Exited) is { } open)
        {
            AiConsole.Selected = open;
            return;
        }

        if (ExternalAgents.WhyNot() is null)
        {
            _consoleStartedRoot = Ai.WorkspaceRoot;
            await StartAiConsoleAsync(session.Cli!, AgentConsoleStart.ResumeOwn, session.Conversation, null).ConfigureAwait(true);
        }
    }

    async Task IAgentHistoryHost.DeleteAgentSessionsAsync(IReadOnlyList<AgentSession> sessions, bool all)
    {
        if (CurrentAgentHistory is not { } history || sessions.Count == 0)
        {
            return;
        }

        var delete = Localizer.Get("msg.agentHistory.delete", "Delete");
        var cancel = Localizer.Get("msg.ai.cancel", "Cancel");
        var choice = await Dialogs.ShowAsync(new DialogRequest(
            all ? Localizer.Get("msg.agentHistory.deleteAllTitle", "Delete every agent session of this workspace?")
                : Localizer.Format("msg.agentHistory.deleteTitle", "Delete the session “{0}”?", new AgentHistorySessionViewModel(sessions[0], 0).Title),
            Localizer.Get("msg.agentHistory.deleteMessage", "Its prompts, steps and kept changes are deleted from this computer, and its commits and lines no longer lead to it. Your files and commits stay as they are."),
            [delete, cancel])
        {
            DefaultButton = cancel,
            IsDanger = true,
        }).ConfigureAwait(true);
        if (choice.Button == delete)
        {
            await AgentTurnStepAsync(() => history.DeleteAsync(sessions, _lifetime.Token)).ConfigureAwait(true);
        }
    }

    // ------------------------------------------------------------------ blame

    IEditorAgentHistory? IEditorServices.AgentHistory => this;

    event EventHandler? IEditorAgentHistory.Changed
    {
        add => _editorAgentHistory += value;
        remove => _editorAgentHistory -= value;
    }

    IReadOnlyList<AgentSessionTurn?> IEditorAgentHistory.Wrote(string? commit, string path, IReadOnlyList<string> lines) => CurrentAgentHistory?.Wrote(commit, path, lines) ?? [];

    void IEditorAgentHistory.Show(AgentSessionTurn turn) => ShowAgentTurn(turn);
}
