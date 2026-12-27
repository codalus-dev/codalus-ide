using System.Collections.ObjectModel;
using System.Globalization;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.Terminal;
using Codalus.Workbench.Ai.Tasks;
using Codalus.Workbench.Git;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Terminal;

namespace Codalus.Shell.ViewModels;

/// <summary>What a new task can start from: the branches, the current one, and how many files have changes that won't be in it.</summary>
public sealed record AgentTaskBases(IReadOnlyList<string> Branches, string? Current, int Uncommitted);

/// <summary>What the Agents window asks of the shell (M89, ADR 0158).</summary>
public interface IAgentTasksHost
{
    /// <summary>Why no task can run here (the external agents' gate, no Git repository), or null.</summary>
    string? WhyAgentTasksCantRun { get; }

    /// <summary>The open repository's tasks, while they can run.</summary>
    AgentTasks? CurrentAgentTasks { get; }

    /// <summary>The connected agents that have a CLI.</summary>
    IReadOnlyList<AiConsoleAgentChoice> AiConsoleAgents { get; }

    /// <summary>The agent a new task starts with: the last one a console was started with.</summary>
    string? DefaultTaskAgent { get; }

    /// <summary>The branch a task is merged into: the current one of the open repository (a commit's short id when none is checked out).</summary>
    string CurrentBranchName { get; }

    /// <summary>The terminal session of a task's agent, also after it ended (what it printed); null: none in this window yet.</summary>
    TerminalSession? AgentTaskSession(string id);

    /// <summary>The task's CLI runs, also when it only waits for the next prompt.</summary>
    bool IsAgentTaskAlive(string id);

    Task<AgentTaskBases> AgentTaskBasesAsync();

    /// <summary>Asks before something that ends work or throws it away.</summary>
    Task<bool> ConfirmAgentTaskAsync(string title, string message, string button, bool danger);

    /// <summary>A file of a task against the commit its changes are shown against.</summary>
    Task OpenAgentTaskChangeAsync(AgentTask task, string from, AgentTaskChange change);

    /// <summary>A commit's message as it's made: with its agent session's line where the user turned that on (M92).</summary>
    string AgentTaskMessage(AgentTask task, string message) => message;

    /// <summary>A task was merged into the current branch (<paramref name="conflicts"/>: its files wait to be resolved, with this message to commit them with).</summary>
    Task AgentTaskMergedAsync(AgentTask task, string message, bool conflicts);

    /// <summary>The Create Pull Request form for the task's branch.</summary>
    Task CreateAgentTaskPullRequestAsync(AgentTask task);

    /// <summary>The task's worktree in a window of its own.</summary>
    void OpenAgentTaskWindow(AgentTask task);

    /// <summary>Connect to an Agent….</summary>
    Task ConnectAgentFromAiConsoleAsync();
}

/// <summary>One task in the list.</summary>
public sealed class AgentTaskItemViewModel(AgentTask task, string agentName) : ObservableObject
{
    private AgentTask _task = task;
    private TerminalSession? _session;

    public AgentTask Task
    {
        get => _task;
        internal set
        {
            if (_task != value)
            {
                _task = value;
                OnPropertyChanged(string.Empty);
            }
        }
    }

    public string AgentName { get; } = agentName;

    public string Title => _task.Title;

    /// <summary>The agent's console, also after it ended; null until it starts in this window.</summary>
    public TerminalSession? Session
    {
        get => _session;
        internal set => SetField(ref _session, value);
    }

    /// <summary>Its CLI runs, also when it only waits for the next prompt.</summary>
    internal bool IsAlive { get; set; }

    public string StateText => _task.State switch
    {
        AgentTaskState.Queued => Localizer.Get("agentTasks.queued", "Queued"),
        AgentTaskState.Working => Localizer.Get("agentTasks.working", "Working"),
        AgentTaskState.Waiting => Localizer.Get("agentTasks.waiting", "Waiting for you"),
        AgentTaskState.Ready => Localizer.Get("agentTasks.ready", "Ready"),
        AgentTaskState.Failed => Localizer.Get("agentTasks.failed", "Failed"),
        _ => Localizer.Get("agentTasks.stopped", "Stopped"),
    };

    public string Icon => _task.State switch
    {
        AgentTaskState.Queued => "clock",
        AgentTaskState.Working => "bot",
        AgentTaskState.Waiting => "warning",
        AgentTaskState.Ready => "check",
        AgentTaskState.Failed => "error",
        _ => "stop",
    };

    public string Detail => StateText + " · " + AgentName;

    public string Tooltip => $"{Title}\n{Detail}\n{_task.Branch}\n{_task.Worktree}";

    public string AccessibleName => $"{Title}, {StateText}, {AgentName}";
}

/// <summary>A file a task changed.</summary>
public sealed class AgentTaskChangeViewModel(AgentTaskChange change)
{
    public AgentTaskChange Change { get; } = change;

    public string Name => Path.GetFileName(Change.Path);

    public string Folder => Path.GetDirectoryName(Change.Path)?.Replace('\\', '/') ?? string.Empty;

    public string Icon => Change.Status switch { 'A' => "add", 'D' => "trash", _ => "edit" };

    public string AccessibleName => Change.Path + ", " + Change.Status switch
    {
        'A' => Localizer.Get("agentChanges.added", "added"),
        'D' => Localizer.Get("agentChanges.deleted", "deleted"),
        _ => Localizer.Get("agentTasks.changed", "changed"),
    };
}

/// <summary>A task the New Task form is about to start: typed there, or handed over from a window (M95).</summary>
public sealed class AgentTaskDraftViewModel(AgentTaskDraft? handed = null) : ObservableObject
{
    private string _prompt = handed?.Prompt ?? string.Empty;

    public AgentTaskDraft? Handed { get; } = handed;

    public string Prompt
    {
        get => _prompt;
        set
        {
            if (SetField(ref _prompt, value))
            {
                OnPropertyChanged(nameof(Title));
            }
        }
    }

    public bool HasPrompt => !string.IsNullOrWhiteSpace(_prompt);

    /// <summary>What the task will be called: its prompt's first line.</summary>
    public string Title => HasPrompt ? AgentTask.TitleOf(_prompt) : Localizer.Get("agentTasks.emptyDraft", "(no prompt)");
}

/// <summary>What the Agents window shows beside its list.</summary>
public enum AgentTasksPage
{
    /// <summary>The selected task's console and changes (or the hint to make the first).</summary>
    Task,
    New,
    Merge,
}

/// <summary>
/// The Agents window (M89, ADR 0158): tasks that agents work on in worktrees of their own. The list says where each is; the
/// selected one shows its console and its changes, and is merged as one commit, sent as a pull request or discarded.
/// </summary>
public sealed class AgentTasksViewModel : ObservableObject
{
    public const string ToolWindowId = "agentTasks";

    private readonly IAgentTasksHost _host;
    private AgentTasks? _tasks;
    private AgentTaskItemViewModel? _selected;
    private AgentTasksPage _page;
    private string? _notice;
    private string? _error;
    private bool _isBusy;
    private bool _noAgent;
    private AgentTaskDraftViewModel? _draft;
    private AiConsoleAgentChoice? _agent;
    private string? _base;
    private int _uncommitted;
    private string _message = string.Empty;
    private bool _removeAfterMerge = true;
    private AgentTaskMerge? _merge;
    private AgentTaskChanges? _changes;
    private int _loading;

    public AgentTasksViewModel(IAgentTasksHost host, TerminalAppearance appearance, Action<TerminalLinkActivation> openLink)
    {
        _host = host;
        Appearance = appearance;
        OpenLink = openLink;
        NewCommand = new RelayCommand(() => _ = ShowNewAsync(), () => CanRun);
        CreateCommand = new RelayCommand(() => _ = CreateAsync(), () => CanRun && !IsBusy && Drafts.Any(d => d.HasPrompt) && Agent is not null && Base is not null);
        CancelCommand = new RelayCommand(Cancel, () => !IsBusy);
        RemoveDraftCommand = new RelayCommand(() => RemoveDraft(SelectedDraft!), () => !IsBusy && HasDrafts);
        StopCommand = new RelayCommand(() => _ = _tasks!.StopAsync(Selected!.Task.Id), () => Selected?.Task is { } t && (t.IsRunning || t.State == AgentTaskState.Queued));
        ResumeCommand = new RelayCommand(() => _ = _tasks!.ResumeAsync(Selected!.Task.Id), () => CanAct && CanResume(Selected!));
        MarkReadyCommand = new RelayCommand(() => _tasks!.MarkReady(Selected!.Task.Id), () => Selected?.Task.IsRunning == true);
        MergeCommand = new RelayCommand(() => _ = PrepareMergeAsync(), () => CanFinish);
        FinishMergeCommand = new RelayCommand(() => _ = MergeAsync(), () => !IsBusy && _merge is not null && Message.Trim().Length > 0);
        AskAgentCommand = new RelayCommand(() => _ = AskToResolveAsync(), () => !IsBusy && HasConflicts);
        PullRequestCommand = new RelayCommand(() => _ = PullRequestAsync(), () => CanFinish);
        DiscardCommand = new RelayCommand(() => _ = DiscardAsync(), () => CanAct);
        OpenWindowCommand = new RelayCommand(() => _host.OpenAgentTaskWindow(Selected!.Task), () => Selected is not null);
        RefreshCommand = new RelayCommand(() => _ = LoadChangesAsync(), () => Selected is not null);
        ConnectCommand = new RelayCommand(() => _ = _host.ConnectAgentFromAiConsoleAsync());
        Refresh();
    }

    public TerminalAppearance Appearance { get; }

    /// <summary>The window is on screen, not only open behind another tab of its group.</summary>
    public bool IsShown { get; private set; }

    internal void OnShown(bool shown)
    {
        IsShown = shown;
        if (shown)
        {
            _ = LoadChangesAsync(); // not followed while nobody looked
        }
    }

    public Action<TerminalLinkActivation> OpenLink { get; }

    public ObservableCollection<AgentTaskItemViewModel> Items { get; } = [];

    public ObservableCollection<AgentTaskChangeViewModel> Changes { get; } = [];

    public ObservableCollection<AiConsoleAgentChoice> Agents { get; } = [];

    public ObservableCollection<string> Branches { get; } = [];

    public ObservableCollection<string> Conflicts { get; } = [];

    public RelayCommand NewCommand { get; }

    public RelayCommand CreateCommand { get; }

    public RelayCommand CancelCommand { get; }

    /// <summary>Leaves the selected one of several new tasks out.</summary>
    public RelayCommand RemoveDraftCommand { get; }

    public RelayCommand StopCommand { get; }

    public RelayCommand ResumeCommand { get; }

    public RelayCommand MarkReadyCommand { get; }

    public RelayCommand MergeCommand { get; }

    public RelayCommand FinishMergeCommand { get; }

    public RelayCommand AskAgentCommand { get; }

    public RelayCommand PullRequestCommand { get; }

    public RelayCommand DiscardCommand { get; }

    public RelayCommand OpenWindowCommand { get; }

    public RelayCommand RefreshCommand { get; }

    public RelayCommand ConnectCommand { get; }

    /// <summary>The label a task's console has: AI Console's, for the same agents (ADR 0079).</summary>
    public static string Label => Localizer.Get("agentTasks.label", "Each task is an external agent's own CLI in a folder and a branch of its own: it uses its own provider and data policy, and changes files and runs commands itself, asking you in its console.");

    private bool CanRun => _tasks is not null && !_noAgent;

    private bool CanAct => _tasks is not null && Selected is not null && !IsBusy;

    /// <summary>Its CLI doesn't run: stopped, failed, or ended after its answer.</summary>
    private static bool CanResume(AgentTaskItemViewModel item) =>
        item.Task.State is AgentTaskState.Stopped or AgentTaskState.Failed || (item.Task.State == AgentTaskState.Ready && !item.IsAlive);

    private bool CanFinish => CanAct && Selected!.Task.State != AgentTaskState.Queued && Page != AgentTasksPage.Merge;

    public AgentTaskItemViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
            {
                OnSelected();
            }
        }
    }

    private void OnSelected()
    {
        if (_selected is not null)
        {
            Page = AgentTasksPage.Task;
        }

        Error = null;
        _changes = null;
        Changes.Clear();
        OnTaskChanged();
        OnPropertyChanged(nameof(ChangesText));
        _ = LoadChangesAsync();
    }

    public AgentTasksPage Page
    {
        get => _page;
        private set
        {
            if (SetField(ref _page, value))
            {
                Error = null;
                OnPagesChanged();
            }
        }
    }

    private void OnPagesChanged()
    {
        OnPropertyChanged(nameof(ShowsNew));
        OnPropertyChanged(nameof(ShowsMerge));
        OnPropertyChanged(nameof(ShowsTask));
        OnPropertyChanged(nameof(ShowsEmpty));
        UpdateCommands();
    }

    public bool ShowsNew => CanRun && Page == AgentTasksPage.New;

    public bool ShowsMerge => Page == AgentTasksPage.Merge && Selected is not null;

    public bool ShowsTask => Page == AgentTasksPage.Task && Selected is not null;

    public bool ShowsEmpty => CanRun && Page != AgentTasksPage.New && Items.Count == 0;

    /// <summary>Why no task can run here; null when one can.</summary>
    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetField(ref _notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => _notice is not null;

    /// <summary>The notice offers Connect to an Agent….</summary>
    public bool CanConnect => _noAgent && _tasks is not null;

    /// <summary>What went wrong with the last thing asked here.</summary>
    public string? Error
    {
        get => _error;
        private set
        {
            if (SetField(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _error is not null;

    /// <summary>Git works on something asked here (a worktree, a merge).</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                UpdateCommands();
            }
        }
    }

    // ------------------------------------------------------------------ the selected task

    /// <summary>Its state and what goes with it, in a line.</summary>
    public string StatusText => Selected is not { } item ? string.Empty
        : item.Task.Note is { } note ? item.StateText + ": " + note
        : item.Detail;

    /// <summary>No console to show yet: why.</summary>
    public string ConsoleHint => Selected?.Task.State switch
    {
        AgentTaskState.Queued => Localizer.Get("agentTasks.queuedHint", "Queued: it starts when another task is done."),
        AgentTaskState.Working => Localizer.Get("agentTasks.starting", "Starting…"),
        _ => Localizer.Get("agentTasks.notRunning", "Its agent isn't running. Resume goes on with its conversation."),
    };

    public bool HasConsole => Selected?.Session is not null;

    public string ChangesText => _changes is null
        ? Localizer.Get("agentTasks.changes", "Changes")
        : Localizer.Format("agentTasks.changesCount", "Changes ({0})", _changes.Files.Count.ToString(CultureInfo.CurrentCulture));

    public bool HasNoChanges => _changes is { Files.Count: 0 };

    // ------------------------------------------------------------------ New Task

    /// <summary>The tasks the form is about to start: one, or those handed over together (M95), each with its prompt.</summary>
    public ObservableCollection<AgentTaskDraftViewModel> Drafts { get; } = [new()];

    /// <summary>The one whose prompt is in the box.</summary>
    public AgentTaskDraftViewModel? SelectedDraft
    {
        get => _draft ?? Drafts[0];
        set
        {
            if (value is not null && SetField(ref _draft, value)) // null: the list clears its selection as rows go
            {
                OnPropertyChanged(nameof(Prompt));
            }
        }
    }

    public bool HasDrafts => Drafts.Count > 1;

    public string StartText => Drafts.Count(d => d.HasPrompt) is > 1 and var count
        ? Localizer.Format("agentTasks.startMany", "Start {0} Tasks", count.ToString(CultureInfo.CurrentCulture))
        : Localizer.Get("agentTasks.start", "Start");

    public string Prompt
    {
        get => SelectedDraft!.Prompt;
        set
        {
            if (SelectedDraft!.Prompt != value)
            {
                SelectedDraft.Prompt = value ?? string.Empty;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StartText));
                CreateCommand.RaiseCanExecuteChanged();
            }
        }
    }

    private void OnDraftsChanged()
    {
        OnPropertyChanged(nameof(HasDrafts));
        OnPropertyChanged(nameof(StartText));
        OnPropertyChanged(nameof(SelectedDraft));
        OnPropertyChanged(nameof(Prompt));
        CreateCommand.RaiseCanExecuteChanged();
        RemoveDraftCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Adds what a window handed over to the form's tasks; what the user typed or edited there stays.</summary>
    private void AddDrafts(IReadOnlyList<AgentTaskDraft> handed)
    {
        AgentTaskDraftViewModel? first = null;
        foreach (var draft in handed)
        {
            var there = Drafts.FirstOrDefault(d => d.Handed == draft);
            if (there is null)
            {
                Drafts.Add(there = new AgentTaskDraftViewModel(draft));
            }

            first ??= there;
        }

        foreach (var empty in Drafts.Where(d => !d.HasPrompt && d.Handed is null).ToList())
        {
            Drafts.Remove(empty);
        }

        _draft = first;
        OnDraftsChanged();
    }

    /// <summary>Takes one out; the form always has one, if only an empty one.</summary>
    private void RemoveDraft(AgentTaskDraftViewModel draft)
    {
        var at = Drafts.IndexOf(draft);
        if (Drafts.Count == 1)
        {
            Drafts.Add(new AgentTaskDraftViewModel());
        }

        var next = Drafts[at + 1 < Drafts.Count ? at + 1 : at - 1];
        if (SelectedDraft == draft)
        {
            _draft = next;
            OnPropertyChanged(nameof(SelectedDraft));
        }

        Drafts.Remove(draft);
        OnDraftsChanged();
    }

    /// <summary>Back to the tasks. A prompt typed here is there the next time; what was handed over can be again.</summary>
    private void Cancel()
    {
        if (Page == AgentTasksPage.New)
        {
            foreach (var draft in Drafts.Where(d => d.Handed is not null).ToList())
            {
                RemoveDraft(draft);
            }
        }

        Page = AgentTasksPage.Task;
    }

    public AiConsoleAgentChoice? Agent
    {
        get => _agent;
        set
        {
            if (SetField(ref _agent, value))
            {
                CreateCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? Base
    {
        get => _base;
        set
        {
            if (SetField(ref _base, value))
            {
                CreateCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Uncommitted changes aren't in a task's folder.</summary>
    public string UncommittedNote => _uncommitted == 1
        ? Localizer.Get("agentTasks.uncommittedOne", "1 file here has uncommitted changes. The task starts from the branch's last commit, without them.")
        : Localizer.Format("agentTasks.uncommitted", "{0} files here have uncommitted changes. The task starts from the branch's last commit, without them.", _uncommitted.ToString(CultureInfo.CurrentCulture));

    public bool HasUncommitted => _uncommitted > 0;

    // ------------------------------------------------------------------ Merge

    public string MergeTitle => Localizer.Format("agentTasks.mergeInto", "Merge into {0}", _host.CurrentBranchName);

    public string MergeSummary => HasConflicts
        ? Localizer.Format("agentTasks.conflicts", "These files were changed on {0} too, and the two versions conflict:", _host.CurrentBranchName)
        : Localizer.Get("agentTasks.oneCommit", "The task's work becomes one commit with this message:");

    /// <summary>The one commit's message.</summary>
    public string Message
    {
        get => _message;
        set
        {
            if (SetField(ref _message, value))
            {
                FinishMergeCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool RemoveAfterMerge
    {
        get => _removeAfterMerge;
        set => SetField(ref _removeAfterMerge, value);
    }

    public bool HasConflicts => Conflicts.Count > 0;

    public string FinishMergeText => HasConflicts ? Localizer.Get("agentTasks.resolveHere", "Merge and Resolve Here") : Localizer.Get("agentTasks.mergeButton", "Merge");

    public string AskAgentText => Localizer.Format("agentTasks.askAgent", "Ask {0} to Resolve Them", Selected?.AgentName ?? string.Empty);

    // ------------------------------------------------------------------ following the tasks

    /// <summary>The gate, the repository and the agents, again.</summary>
    public void Refresh()
    {
        if (!ReferenceEquals(_tasks, _host.CurrentAgentTasks))
        {
            if (_tasks is not null)
            {
                _tasks.Changed -= OnChanged;
            }

            _tasks = _host.CurrentAgentTasks;
            Items.Clear();
            Selected = null;
            Page = AgentTasksPage.Task;
            if (_tasks is not null)
            {
                _tasks.Changed += OnChanged;
                foreach (var task in _tasks.Tasks.OrderByDescending(t => t.Created))
                {
                    Items.Add(NewItem(task));
                }

                Selected = Items.FirstOrDefault();
            }
        }

        var agents = _host.AiConsoleAgents;
        if (!Agents.SequenceEqual(agents))
        {
            var chosen = Agent;
            Agents.Clear();
            foreach (var agent in agents)
            {
                Agents.Add(agent);
            }

            Agent = agents.FirstOrDefault(a => a.Name == chosen?.Name);
        }

        _noAgent = agents.Count == 0;
        Notice = _host.WhyAgentTasksCantRun
            ?? (_noAgent ? Localizer.Get("agentTasks.noAgent", "No agent with a CLI of its own is connected. Connect one to give it tasks.") : null);
        OnPropertyChanged(nameof(CanConnect));
        OnPagesChanged();
    }

    private AgentTaskItemViewModel NewItem(AgentTask task) =>
        new(task, _host.AiConsoleAgents.FirstOrDefault(a => a.Name == task.Agent)?.DisplayName ?? task.Agent) { Session = _host.AgentTaskSession(task.Id), IsAlive = _host.IsAgentTaskAlive(task.Id) };

    private void OnChanged(string id)
    {
        var item = Items.FirstOrDefault(i => i.Task.Id == id);
        if (_tasks!.Find(id) is not { } task)
        {
            if (item is not null)
            {
                var index = Items.IndexOf(item);
                var wasSelected = Selected == item; // the list's own binding clears it as the item goes
                Items.Remove(item);
                if (wasSelected || Selected is null)
                {
                    Selected = Items.Count == 0 ? null : Items[Math.Min(index, Items.Count - 1)];
                }

                OnPagesChanged();
            }

            return;
        }

        if (item is null)
        {
            Items.Insert(0, NewItem(task));
            OnPagesChanged();
            return;
        }

        var ended = item.Task.IsRunning && !task.IsRunning;
        item.Task = task;
        ReadSession(item);
        if (item == Selected)
        {
            OnTaskChanged();
            if (ended)
            {
                _ = LoadChangesAsync();
            }
        }
    }

    /// <summary>The console of a task's agent started or ended.</summary>
    internal void OnSessionChanged(string id)
    {
        if (Items.FirstOrDefault(i => i.Task.Id == id) is { } item)
        {
            ReadSession(item);
            if (item == Selected)
            {
                OnTaskChanged();
            }
        }
    }

    private void ReadSession(AgentTaskItemViewModel item)
    {
        item.IsAlive = _host.IsAgentTaskAlive(item.Task.Id);
        item.Session = _host.AgentTaskSession(item.Task.Id);
    }

    private void OnTaskChanged()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ConsoleHint));
        OnPropertyChanged(nameof(HasConsole));
        OnPagesChanged();
    }

    /// <summary>Selects a task (the notification's Show).</summary>
    public void Select(string id)
    {
        if (Items.FirstOrDefault(i => i.Task.Id == id) is { } item)
        {
            Selected = item;
            Page = AgentTasksPage.Task;
        }
    }

    /// <summary>The selected task's changes, read again: the last request's are shown.</summary>
    public async Task LoadChangesAsync()
    {
        var loading = ++_loading;
        if (_tasks is not { } tasks || Selected?.Task is not { } task)
        {
            return;
        }

        AgentTaskChanges changes;
        try
        {
            changes = await tasks.Git.ChangesAsync(task, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            if (loading == _loading)
            {
                Error = ex.Message;
            }

            return;
        }

        if (loading != _loading)
        {
            return;
        }

        if (_changes is null || _changes.Base != changes.Base || !_changes.Files.SequenceEqual(changes.Files))
        {
            Changes.Clear();
            foreach (var change in changes.Files)
            {
                Changes.Add(new AgentTaskChangeViewModel(change));
            }
        }

        _changes = changes;
        OnPropertyChanged(nameof(ChangesText));
        OnPropertyChanged(nameof(HasNoChanges));
    }

    public Task OpenChangeAsync(AgentTaskChangeViewModel change) =>
        Selected is { } item && _changes is { } changes ? _host.OpenAgentTaskChangeAsync(item.Task, changes.Base, change.Change) : Task.CompletedTask;

    // ------------------------------------------------------------------ what the buttons do

    /// <summary>The New Task form, with the agent and the branch most likely wanted, and with what a window handed over.</summary>
    public async Task ShowNewAsync(IReadOnlyList<AgentTaskDraft>? handed = null)
    {
        if (!CanRun)
        {
            return; // the window says why
        }

        if (handed is not null)
        {
            AddDrafts(handed);
        }

        Page = AgentTasksPage.New;
        Agent ??= Agents.FirstOrDefault(a => a.Name == _host.DefaultTaskAgent) ?? Agents.FirstOrDefault();
        try
        {
            var bases = await _host.AgentTaskBasesAsync().ConfigureAwait(true);
            var chosen = Base;
            Branches.Clear();
            foreach (var branch in bases.Branches)
            {
                Branches.Add(branch);
            }

            Base = chosen is not null && Branches.Contains(chosen) ? chosen : bases.Current ?? Branches.FirstOrDefault();
            _uncommitted = bases.Uncommitted;
            OnPropertyChanged(nameof(UncommittedNote));
            OnPropertyChanged(nameof(HasUncommitted));
        }
        catch (GitException ex)
        {
            Error = ex.Message;
        }
    }

    private Task CreateAsync() => RunAsync(async () =>
    {
        var tasks = _tasks!;
        var (agent, from) = (Agent!.Name, Base!);
        AgentTask? first = null;
        foreach (var draft in Drafts.Where(d => d.HasPrompt).ToList())
        {
            var task = await tasks.AddAsync(agent, draft.Prompt.Trim(), from, CancellationToken.None, draft.Handed?.Summary).ConfigureAwait(true);
            RemoveDraft(draft); // when a later one fails, the form has what isn't started
            first ??= task;
        }

        foreach (var empty in Drafts.Where(d => !d.HasPrompt).ToList())
        {
            RemoveDraft(empty);
        }

        Base = null; // the next one starts from the branch that is current then
        Select(first!.Id);
    });

    /// <summary>Its agent is stopped, after asking when it works, before its work is taken.</summary>
    private async Task<bool> StopToFinishAsync(AgentTaskItemViewModel item)
    {
        if (item.Task.IsRunning && !await _host.ConfirmAgentTaskAsync(
            Localizer.Format("agentTasks.stopTitle", "Stop {0}?", item.AgentName),
            Localizer.Format("agentTasks.stopMessage", "“{0}” is still being worked on. It's stopped first, and what it has done so far is taken.", item.Title),
            Localizer.Get("agentTasks.stopButton", "Stop and Continue"), danger: false).ConfigureAwait(true))
        {
            return false;
        }

        await _tasks!.StopAsync(item.Task.Id).ConfigureAwait(true);
        return true;
    }

    private Task PrepareMergeAsync() => RunAsync(async () =>
    {
        var item = Selected!;
        if (!await StopToFinishAsync(item).ConfigureAwait(true))
        {
            return;
        }

        var merge = await _tasks!.Git.PrepareMergeAsync(item.Task, CancellationToken.None).ConfigureAwait(true);
        if (Selected != item)
        {
            return;
        }

        if (!merge.HasChanges && merge.Conflicts.Count == 0)
        {
            Error = Localizer.Format("agentTasks.nothingToMerge", "There is nothing to merge: {0} already has everything this task changed.", _host.CurrentBranchName);
            return;
        }

        _merge = merge;
        Conflicts.Clear();
        foreach (var path in merge.Conflicts)
        {
            Conflicts.Add(path);
        }

        Message = item.Task.SuggestedMessage();
        OnPropertyChanged(nameof(MergeTitle));
        OnPropertyChanged(nameof(MergeSummary));
        OnPropertyChanged(nameof(HasConflicts));
        OnPropertyChanged(nameof(FinishMergeText));
        OnPropertyChanged(nameof(AskAgentText));
        Page = AgentTasksPage.Merge;
    });

    private Task MergeAsync() => RunAsync(async () =>
    {
        var (item, merge, message, remove) = (Selected!, _merge!, Message.Trim(), RemoveAfterMerge);
        var merged = await _tasks!.Git.MergeAsync(merge, _host.AgentTaskMessage(item.Task, message), CancellationToken.None).ConfigureAwait(true);
        Page = AgentTasksPage.Task;
        _merge = null;
        if (merged && remove && !await _tasks.RemoveAsync(item.Task.Id, merge.Commit, CancellationToken.None).ConfigureAwait(true))
        {
            Error = Localizer.Get("agentTasks.newerWork", "It was merged. Its folder has newer work, so it wasn't removed.");
        }

        await _host.AgentTaskMergedAsync(item.Task, message, conflicts: !merged).ConfigureAwait(true);
    });

    private Task AskToResolveAsync() => RunAsync(async () =>
    {
        // The agent reads it, so it stays in English in every language, as the IDE's other prompts.
        var prompt = $"Merge the branch {_host.CurrentBranchName} into this branch with git. These files conflict: {string.Join(", ", Conflicts)}. Resolve the conflicts so that both sides' intent is kept, check that it still builds, and commit the merge.";
        Page = AgentTasksPage.Task;
        _merge = null;
        await _tasks!.AskAsync(Selected!.Task.Id, prompt).ConfigureAwait(true);
    });

    private Task PullRequestAsync() => RunAsync(async () =>
    {
        var item = Selected!;
        if (await StopToFinishAsync(item).ConfigureAwait(true))
        {
            await _tasks!.Git.CommitAsync(item.Task, _host.AgentTaskMessage(item.Task, item.Task.SuggestedMessage()), asUser: true, CancellationToken.None).ConfigureAwait(true);
            await _host.CreateAgentTaskPullRequestAsync(item.Task).ConfigureAwait(true);
        }
    });

    private Task DiscardAsync() => RunAsync(async () =>
    {
        var item = Selected!;
        var changes = await _tasks!.Git.ChangesAsync(item.Task, CancellationToken.None).ConfigureAwait(true);
        var files = changes.Files.Count;
        if (await _host.ConfirmAgentTaskAsync(
            Localizer.Format("agentTasks.discardTitle", "Discard “{0}”?", item.Title),
            files switch
            {
                0 => Localizer.Get("agentTasks.discardNone", "It changed nothing. Its folder and its branch are deleted."),
                1 => Localizer.Get("agentTasks.discardOne", "Its folder and its branch are deleted, with the 1 file it changed. This can't be undone."),
                _ => Localizer.Format("agentTasks.discardMany", "Its folder and its branch are deleted, with the {0} files it changed. This can't be undone.", files.ToString(CultureInfo.CurrentCulture)),
            },
            Localizer.Get("agentTasks.discardButton", "Discard"), danger: true).ConfigureAwait(true))
        {
            await _tasks.RemoveAsync(item.Task.Id, merged: null, CancellationToken.None).ConfigureAwait(true);
        }
    });

    /// <summary>One thing at a time; what fails is said in the window.</summary>
    private async Task RunAsync(Func<Task> action)
    {
        if (IsBusy || _tasks is null)
        {
            return;
        }

        IsBusy = true;
        Error = null;
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateCommands()
    {
        foreach (var command in new[] { NewCommand, CreateCommand, CancelCommand, StopCommand, ResumeCommand, MarkReadyCommand, MergeCommand, FinishMergeCommand, AskAgentCommand, PullRequestCommand, DiscardCommand, OpenWindowCommand, RefreshCommand, RemoveDraftCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }
}
