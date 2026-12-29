using System.Text.Json;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Ai.Activity;
using Codalus.Workbench.Ai.Cli;
using Codalus.Workbench.Git;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Commands;
using Codalus.Workbench.Settings;
using Codalus.Workbench.StatusBar;

namespace Codalus.Shell;

/// <summary>
/// What the running agents are doing (M91, ADR 0150): AI Console's CLIs through their hooks, AI Chat's agents and agent
/// mode through their tool calls, and for both the files that change on the disk. The files they read and change are
/// marked in Solution Explorer and on the tabs, changed lines light up in the open editors, Follow Agent opens the file
/// an agent is on, its plan shows beside its console or chat, and the status bar says what each does and when it waits.
/// It follows their turns whether or not Agent Changes records them.
/// </summary>
public sealed partial class ShellHost
{
    /// <summary>Follow Agent (off by default): the file a running agent reads or changes opens in the preview tab.</summary>
    public const string FollowAgentSetting = "ai.followAgent";

    private const string AgentStatusPrefix = "codalus.agent.";

    /// <summary>Follow Agent leaves the editors alone this long after a key or a mouse button was pressed in one.</summary>
    private static readonly TimeSpan s_followAfterUse = TimeSpan.FromSeconds(5);

    private readonly ChatActivity _chatActivity = new();
    private readonly HashSet<string> _agentStatusItems = new(StringComparer.Ordinal);
    private UiDebouncer _agentActivityChanged = null!;
    private UiDebouncer _agentFollow = null!;
    private UiDebouncer _agentDiskChanges = null!;
    private AgentFileEvent? _follow;
    private string? _followed;

    /// <summary>The files Follow Agent showed while agents run, as the user last saw them: what changed since lights up.</summary>
    private readonly Dictionary<string, string> _followSeen = new(AgentActivity.PathComparer);
    private long _usedEditor = long.MinValue / 2;
    private int _agentEditing;
    private bool _readingDiskChanges;

    /// <summary>The running agents, the files they touch and their plans.</summary>
    public AgentActivity AgentActivity { get; } = new();

    public bool FollowsAgent => Workbench.Settings.GetBoolean(FollowAgentSetting, false);

    public Task ToggleFollowAgentAsync() => Workbench.Settings.SetAsync(FollowAgentSetting, !FollowsAgent, SettingScope.User, CancellationToken.None);

    private void InitializeAgentActivity()
    {
        // An agent's reports come in bursts, on any thread: the marks and the status bar follow a few times a second.
        _agentActivityChanged = Debouncer(ShowAgentActivity, TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(250));
        _agentFollow = Debouncer(() => _ = FollowAgentAsync(), TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(700));
        _agentDiskChanges = Debouncer(() => _ = ReadAgentDiskChangesAsync(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4));
        AgentActivity.Changed += (_, _) =>
        {
            _agentActivityChanged.Request();
            if (AgentActivity.Running.Count == 0)
            {
                Ui.Post(_followSeen.Clear); // the user edits between turns: the next one starts from its checkpoint
            }
        };
        AgentActivity.FileTouched += (_, e) => Ui.Post(() =>
        {
            if (FollowsAgent)
            {
                // A change read again before it was shown is still to show.
                if (_follow is not { Mark: AgentFileMark.Changed } next || e.Mark == AgentFileMark.Changed || !AgentActivity.PathComparer.Equals(next.Path, e.Path))
                {
                    _follow = e;
                }

                _agentFollow.Request();
            }
        });
        AiChat.Chat.TurnChanged += (_, turn) => Ui.Post(() => ReportChatActivity(turn));
        Workbench.Settings.Changed += (_, e) =>
        {
            if (e.Affects(FollowAgentSetting))
            {
                Ui.Post(UpdateFollowAgent);
            }
        };
        UpdateFollowAgent();
    }

    private void UpdateFollowAgent()
    {
        var follows = FollowsAgent;
        Workbench.Context.Set("followAgent", follows);
        AiConsole?.OnFollowAgentChanged();
        AiChat.OnFollowAgentChanged();
        if (!follows)
        {
            (_follow, _followed) = (null, null);
            _followSeen.Clear();
        }
    }

    /// <summary>A tab opened while an agent runs (Follow Agent's too) gets its file's mark at once, not with the next report.</summary>
    private void MarkForAgents(Docking.ShellDocument? document)
    {
        if (document?.FilePath is { } path)
        {
            document.AgentMark = AgentActivity.MarkOf(path);
        }
    }

    private void ReportChatActivity(AiChatTurn turn)
    {
        if (Ai.WorkspaceRoot is { } root && AgentActivity.IsRunning(ChatTurnSource) && AiChat.Chat.Turns is [.., var last] && last == turn)
        {
            AgentActivity.Report(ChatTurnSource, _chatActivity.Read(turn, root));
        }
    }

    /// <summary>What a console's CLI said through its tool hook (<c>$turn/tool</c>).</summary>
    private void ReportConsoleActivity(string source, string hook)
    {
        if (ClaudeToolHook.Read(hook) is { } report)
        {
            AgentActivity.Report(source, report);
            AddAgentHistoryStep(source, report);
        }
    }

    /// <summary>An agent asks the user something in a dialog: it waits until <paramref name="ask"/> is answered.</summary>
    private async Task<T> WhileAgentWaitsAsync<T>(string? about, Func<Task<T>> ask)
    {
        AgentActivity.Report(ChatTurnSource, new AgentReport(AgentDoing.Waiting, about));
        try
        {
            return await ask().ConfigureAwait(true);
        }
        finally
        {
            AgentActivity.Report(ChatTurnSource, new AgentReport(AgentDoing.Thinking));
        }
    }

    /// <summary>Applies an agent's edit: the lines it changes in open editors light up.</summary>
    private async Task<T> AsAgentEditAsync<T>(Func<Task<T>> apply)
    {
        _agentEditing++;
        try
        {
            return await apply().ConfigureAwait(true);
        }
        finally
        {
            _agentEditing--;
        }
    }

    /// <summary>An IDE tool read a file for an agent: the CLIs without hooks say what they read only this way.</summary>
    private void ReportIdeToolFile(string source, JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("path", out var value) || value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } relative)
        {
            return;
        }

        try
        {
            var path = WorkspacePath(relative, Solutions.Solution?.Directory);
            if (File.Exists(path))
            {
                if (source != ChatTurnSource)
                {
                    AddAgentHistoryStep(source, new AgentReport(AgentDoing.Reading, path)); // AI Chat's own steps have it
                }

                AgentActivity.Report(source, new AgentReport(null) { Files = [(path, AgentFileMark.Read, args.TryGetProperty("line", out var line) && line.ValueKind == JsonValueKind.Number && line.TryGetInt32(out var at) && at > 0 ? at : null)] });
            }
        }
        catch (Codalus.Workbench.Ai.Ide.IdeToolException)
        {
            // Outside the workspace.
        }
    }

    /// <summary>
    /// The repository's files changed while agents run: what each turn changed so far, compared with its checkpoint. It
    /// finds what no agent says: the changes of a command it ran, and of the CLIs without hooks. One at a time.
    /// </summary>
    private async Task ReadAgentDiskChangesAsync()
    {
        if (_readingDiskChanges || CurrentAgentTurns is not { } turns)
        {
            return;
        }

        _readingDiskChanges = true;
        try
        {
            foreach (var run in AgentActivity.Running)
            {
                if (turns.Turns.LastOrDefault(t => t.Source == run.Source && t.IsRunning) is not { } turn)
                {
                    continue;
                }

                var changes = await turns.ChangesSoFarAsync(turn, _lifetime.Token).ConfigureAwait(true);
                var marks = AgentActivity.Marks;
                var files = changes.Select(c => turns.FullPath(c.Path))
                    .Where(p => marks.GetValueOrDefault(p) != AgentFileMark.Changed)
                    .Select(p => (p, AgentFileMark.Changed, (int?)null))
                    .ToList();
                if (files.Count > 0)
                {
                    AgentActivity.Report(run.Source, new AgentReport(null) { Files = files });
                }
            }
        }
        catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException)
        {
            // The turn's end records its changes; the marks only miss some until then.
        }
        finally
        {
            _readingDiskChanges = false;
        }
    }

    private void OnRepositoryChangedForAgents()
    {
        if (AgentActivity.Running.Count > 0)
        {
            _agentDiskChanges.Request();
        }
    }

    /// <summary>The marks, the plans and the status bar, as the agents are now.</summary>
    private void ShowAgentActivity()
    {
        var marks = AgentActivity.Marks;
        Explorer.ShowAgentMarks(marks);
        foreach (var document in Layout.Documents)
        {
            document.AgentMark = document.FilePath is { } path && marks.TryGetValue(path, out var mark) ? mark : null;
        }

        foreach (var tab in AiConsole.Tabs)
        {
            tab.Plan = AgentActivity.PlanOf(tab.TurnSource);
        }

        var running = AgentActivity.Running;
        AiChat.ShowPlan(running.FirstOrDefault(r => r.Source == ChatTurnSource)?.Plan ?? []);
        Workbench.Context.Set("agentRunning", running.Count > 0);
        foreach (var ended in _agentStatusItems.Where(id => running.All(r => AgentStatusPrefix + r.Source != id)).ToList())
        {
            _agentStatusItems.Remove(ended);
            Workbench.StatusBar.Remove(ended);
        }

        foreach (var run in running)
        {
            var id = AgentStatusPrefix + run.Source;
            _agentStatusItems.Add(id);
            var text = AgentStatusText(run);
            Workbench.StatusBar.Set(new StatusBarItem(id, (run.Doing == AgentDoing.Waiting ? "$(warning) " : "$(bot) ") + text, StatusBarAlignment.Right, 61, ContributionSource.Shell.Id)
            {
                Tooltip = AgentStatusTip(run),
                AccessibleName = text,
                Command = "ai.agents.showRunning",
                Argument = run.Source,
            });
        }
    }

    /// <summary>The status bar's words: the agent, and what it does (short: a file's name, a command's start).</summary>
    internal static string AgentStatusText(AgentRun run)
    {
        var target = run.Target is { Length: > 0 } t ? Cut(run.Doing is AgentDoing.Reading or AgentDoing.Editing ? Path.GetFileName(t) : t, 32) : null;
        return run.Doing switch
        {
            AgentDoing.Waiting => Localizer.Format("agentActivity.waiting", "{0} is waiting for you", run.Title),
            AgentDoing.Reading when target is not null => Localizer.Format("agentActivity.reading", "{0}: reading {1}", run.Title, target),
            AgentDoing.Editing when target is not null => Localizer.Format("agentActivity.editing", "{0}: editing {1}", run.Title, target),
            AgentDoing.Running when target is not null => Localizer.Format("agentActivity.running", "{0}: running {1}", run.Title, target),
            AgentDoing.UsingTool when target is not null => Localizer.Format("agentActivity.usingTool", "{0}: using {1}", run.Title, target),
            _ => Localizer.Format("agentActivity.working", "{0}: working…", run.Title),
        };
    }

    private static string AgentStatusTip(AgentRun run)
    {
        var lines = new List<string>();
        if (run.Target is { Length: > 0 } target)
        {
            lines.Add(target);
        }

        if (run.Plan.Count > 0)
        {
            var now = run.Plan.FirstOrDefault(p => p.Status == "in_progress")?.Content;
            lines.Add(Localizer.Get("agentPlan.title", "Plan") + ": " + Controls.AgentPlanView.Progress(run.Plan) + (now is null ? "" : " · " + now));
        }

        lines.Add(Localizer.Format("agentActivity.clickToShow", "Working since {0}. Click to show {1}.", run.Started.ToString("t", System.Globalization.CultureInfo.CurrentCulture), run.Title));
        return string.Join('\n', lines);
    }

    private static string Cut(string text, int most) =>
        text.Length <= most ? text : text[..(char.IsHighSurrogate(text[most - 1]) ? most - 1 : most)].TrimEnd() + "…";

    /// <summary>Shows a running agent's console or AI Chat: the given one, else one that waits for the user, else the first.</summary>
    public void ShowRunningAgent(string? source)
    {
        var running = AgentActivity.Running;
        source ??= (running.FirstOrDefault(r => r.Doing == AgentDoing.Waiting) ?? (running.Count > 0 ? running[0] : null))?.Source;
        if (source is null)
        {
            ShowMessage(Localizer.Get("agentActivity.none", "No agent is working now."));
        }
        else if (AiConsole.Tabs.FirstOrDefault(t => t.TurnSource == source) is { } tab)
        {
            AiConsole.Selected = tab;
            ShowAiConsole();
        }
        else
        {
            ShowAiChat();
        }
    }

    // ------------------------------------------------------------------ Follow Agent and the changed lines

    bool Editor.IEditorAgentChanges.IsAgentEdit(bool reload) => _agentEditing > 0 || (reload && AgentActivity.Running.Count > 0);

    void Editor.IEditorAgentChanges.NoteUse() => _usedEditor = Environment.TickCount64;

    bool Editor.IEditorAgentChanges.IsFollowed(string path) => FollowsAgent && _followed is { } followed && Editor.SolutionPaths.Comparer.Equals(followed, path);

    void Editor.IEditorAgentChanges.NoteSeen(string path, string text)
    {
        if (FollowsAgent)
        {
            _followSeen[path] = text;
        }
    }

    /// <summary>
    /// Opens the file the agent touched last, in the preview tab. The focus stays where it is, except in the editor whose
    /// tab the file takes: there it goes along, or keys would go nowhere. While the user types or clicks in an editor it
    /// waits, and what it waits for is dropped when the agent ends.
    /// </summary>
    private async Task FollowAgentAsync()
    {
        if (_follow is not { } file || !FollowsAgent || !AgentActivity.IsRunning(file.Source))
        {
            _follow = null;
            return;
        }

        if (Environment.TickCount64 - _usedEditor < s_followAfterUse.TotalMilliseconds)
        {
            _agentFollow.Request();
            return;
        }

        _follow = null;
        if (!IsInWorkspace(file.Path, Solutions.Solution?.Directory) || !File.Exists(file.Path) || Views.ImageDocument.IsImage(file.Path)
            || (!_models.ContainsKey(file.Path) && Views.HexDocument.LooksBinary(file.Path)))
        {
            return;
        }

        // An open editor lights an agent's edit as it's made. A file opened after it, or one behind another tab, hasn't shown it.
        var shown = ActiveEditor is { Controller: not null } active && Editor.SolutionPaths.Comparer.Equals(active.Model.Path, file.Path);
        var used = _usedEditor;
        var before = file.Mark == AgentFileMark.Changed && !shown ? TextBeforeChangeAsync(file) : Task.FromResult<string?>(null);
        _followed = file.Path;
        var focused = ActiveEditor?.Controller?.Editor.TextArea.IsKeyboardFocusWithin == true;
        var opened = await OpenFileAsync(file.Path, preview: true, at: file.Line is { } line ? new LanguageServices.Protocol.Position(line - 1, 0) : null, textEditor: true, focus: focused).ConfigureAwait(true);
        if (focused && opened is not null && ActiveEditor == opened)
        {
            Layout.OpenDocument(opened, preview: true, focus: true); // a preview tab doesn't take the focus by itself
        }

        if (opened is null)
        {
            return;
        }

        if (shown)
        {
            // Lit before Follow Agent was on it: it scrolls there now.
            if (file.Mark == AgentFileMark.Changed && opened.Controller is { AgentFlash.Lit: [var lit, ..] } controller)
            {
                controller.Editor.ScrollToLine(lit.First);
            }

            return;
        }

        await ShowFollowedChangesAsync(opened, file, before, () => _usedEditor == used).ConfigureAwait(true);
    }

    /// <summary>Lights what the agent changed in a file Follow Agent just opened, and scrolls to it unless the user is in an editor by now.</summary>
    private async Task ShowFollowedChangesAsync(Editor.CodeEditorDocument opened, AgentFileEvent file, Task<string?> before, Func<bool> scrolls)
    {
        IReadOnlyList<LineChange> changes = [];
        if (await before.ConfigureAwait(true) is { } old && await opened.ControllerAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(true) is not null)
        {
            var text = opened.Model.Text.Text;
            changes = await Task.Run(() => LineDiff.Changes(LineDiff.Lines(old.TrimStart('\uFEFF')), LineDiff.Lines(text.TrimStart('\uFEFF')))).ConfigureAwait(true);
        }

        // The agent, or the user, may be on another file by now; and an edit made meanwhile lights itself.
        if (_followed is { } followed && Editor.SolutionPaths.Comparer.Equals(followed, file.Path) && ActiveEditor == opened)
        {
            _followSeen[file.Path] = opened.Model.Text.Text;
            opened.Controller?.ShowAgentChanges(changes, file.Line, scrolls());
        }
    }

    /// <summary>
    /// The file's text before the agent's change: as the user last saw it while following, else as it was before the turn.
    /// Null when neither is known (Agent Changes off, a file the checkpoints leave out).
    /// </summary>
    private async Task<string?> TextBeforeChangeAsync(AgentFileEvent file)
    {
        if (_followSeen.TryGetValue(file.Path, out var seen))
        {
            return seen;
        }

        if (CurrentAgentTurns is not { } turns || turns.Turns.LastOrDefault(t => t.Source == file.Source && t.IsRunning) is not { } turn)
        {
            return null;
        }

        try
        {
            return await turns.TextBeforeAsync(turn, file.Path, _lifetime.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException)
        {
            return null; // the file still opens, at the line the agent said
        }
    }
}
