using System.Collections.ObjectModel;
using System.Globalization;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Ai.History;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

/// <summary>What the Agent History window asks of the shell (M92, ADR 0160).</summary>
public interface IAgentHistoryHost
{
    /// <summary>Why no sessions are kept here (turned off, no folder, a remote window); null when they are.</summary>
    string? AgentHistoryWhyNot { get; }

    AgentHistory? CurrentAgentHistory { get; }

    /// <summary>A file a turn changed, before and after it, in a diff.</summary>
    Task OpenAgentHistoryFileAsync(AgentHistoryTurn turn, AgentHistoryFile file);

    /// <summary>A file a step read or changed, as it is now.</summary>
    Task OpenAgentHistoryPathAsync(string path);

    Task OpenAgentHistoryCommitAsync(string repository, string commit);

    /// <summary>The session's conversation can go on in AI Console.</summary>
    bool CanResumeAgentSession(AgentSession session);

    Task ResumeAgentSessionAsync(AgentSession session);

    /// <summary>Deletes sessions, after asking.</summary>
    Task DeleteAgentSessionsAsync(IReadOnlyList<AgentSession> sessions, bool all);

    Task CopyTextAsync(string text);
}

/// <summary>
/// The Agent History window (M92, ADR 0160): the workspace's agent sessions, the last one first, with a search; and the
/// selected one's commits, prompts, changed files and steps, in the order they happened.
/// </summary>
public sealed class AgentHistoryViewModel : ObservableObject
{
    public const string ToolWindowId = "agentHistory";

    private readonly IAgentHistoryHost _host;
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private AgentHistorySessionViewModel? _selected;
    private AgentHistoryRowViewModel? _selectedRow;
    private string _search = string.Empty;
    private string? _message;
    private bool _refreshing;

    public AgentHistoryViewModel(IAgentHistoryHost host)
    {
        _host = host;
        OpenCommand = new RelayCommand(() => _ = OpenAsync(), () => SelectedRow is { CanOpen: true });
        OpenFileCommand = new RelayCommand(() => _ = _host.OpenAgentHistoryPathAsync(SelectedRow!.Path!), () => SelectedRow?.Path is not null);
        CopyCommand = new RelayCommand(() => _ = _host.CopyTextAsync(SelectedRow!.CopyText), () => SelectedRow is not null);
        ResumeCommand = new RelayCommand(() => _ = _host.ResumeAgentSessionAsync(Selected!.Session), () => Selected is { } s && _host.CanResumeAgentSession(s.Session));
        DeleteCommand = new RelayCommand(() => _ = _host.DeleteAgentSessionsAsync([Selected!.Session], all: false), () => Selected is not null);
        ClearCommand = new RelayCommand(() => _ = _host.DeleteAgentSessionsAsync(_host.CurrentAgentHistory!.Sessions, all: true), () => _host.CurrentAgentHistory?.Sessions.Count > 0);
    }

    /// <summary>The sessions the search finds.</summary>
    public ResettableCollection<AgentHistorySessionViewModel> Sessions { get; } = [];

    /// <summary>The selected session, row by row.</summary>
    public ResettableCollection<AgentHistoryRowViewModel> Rows { get; } = [];

    public RelayCommand OpenCommand { get; }

    /// <summary>The row's file as it is now.</summary>
    public RelayCommand OpenFileCommand { get; }

    public RelayCommand CopyCommand { get; }

    public RelayCommand ResumeCommand { get; }

    public RelayCommand DeleteCommand { get; }

    public RelayCommand ClearCommand { get; }

    /// <summary>Raised to bring a row into view: the turn a line's blame or a commit opened.</summary>
    public event Action<AgentHistoryRowViewModel>? RevealRequested;

    public string Search
    {
        get => _search;
        set
        {
            if (SetField(ref _search, value ?? string.Empty))
            {
                Refresh();
            }
        }
    }

    public AgentHistorySessionViewModel? Selected
    {
        get => _selected;
        set
        {
            if (_refreshing)
            {
                return; // the list clears its selection as its rows are replaced
            }

            if (SetField(ref _selected, value))
            {
                ShowRows();
            }
        }
    }

    public AgentHistoryRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!_refreshing && SetField(ref _selectedRow, value))
            {
                UpdateCommands();
            }
        }
    }

    public bool HasSelected => Selected is not null;

    /// <summary>Why the list is empty; null with sessions listed.</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (SetField(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
            }
        }
    }

    public bool HasMessage => Message is not null;

    /// <summary>Lists the sessions again, keeping what was selected and expanded.</summary>
    public void Refresh()
    {
        var why = _host.AgentHistoryWhyNot;
        var history = why is null ? _host.CurrentAgentHistory : null;
        var sessions = history?.Find(Search) ?? [];
        var selected = Selected?.Session.Id;
        _refreshing = true;
        try
        {
            Sessions.Reset([.. sessions.Select(s => new AgentHistorySessionViewModel(s, history!.CommitsOf(s).Count))]);
        }
        finally
        {
            _refreshing = false;
        }

        _selected = Sessions.FirstOrDefault(s => s.Session.Id == selected) ?? Sessions.FirstOrDefault();
        OnPropertyChanged(nameof(Selected));
        Message = why ?? (Sessions.Count > 0 ? null
            : Search.Trim().Length > 0 ? Localizer.Get("agentHistory.noMatch", "No session has these words.")
            : Localizer.Get("agentHistory.empty", "Each agent session appears here once its first turn ends, with its prompts, what the agent did, the files it changed and the commits that have them."));
        ShowRows();
    }

    /// <summary>Shows a turn: its session selected (the search cleared when it hides it), its row selected and in view.</summary>
    public void Show(AgentSessionTurn turn)
    {
        if (Sessions.All(s => s.Session.Id != turn.Session.Id))
        {
            _search = string.Empty;
            OnPropertyChanged(nameof(Search));
            Refresh();
        }

        Selected = Sessions.FirstOrDefault(s => s.Session.Id == turn.Session.Id);
        if (Rows.FirstOrDefault(r => r.Kind == AgentHistoryRowKind.Prompt && r.Turn?.Id == turn.Turn.Id) is { } row)
        {
            SelectedRow = row;
            RevealRequested?.Invoke(row);
        }
    }

    /// <summary>What Enter and a double-click do: a file's diff, a commit, a step's file, or a turn's steps shown or hidden.</summary>
    public Task OpenAsync()
    {
        switch (SelectedRow)
        {
            case { Kind: AgentHistoryRowKind.Commit } row:
                return _host.OpenAgentHistoryCommitAsync(row.Repository!, row.Commit!);
            case { Kind: AgentHistoryRowKind.File, File.ContentLeftOut: false } row:
                return _host.OpenAgentHistoryFileAsync(row.Turn!, row.File!);
            case { Kind: AgentHistoryRowKind.File } row:
                return _host.OpenAgentHistoryPathAsync(row.File!.Path);
            case { Kind: AgentHistoryRowKind.Step, Step.Kind: AgentStepKind.Read or AgentStepKind.Edit } row:
                return _host.OpenAgentHistoryPathAsync(row.Step!.Target);
            case { Kind: AgentHistoryRowKind.Steps } row:
                Toggle(row);
                break;
        }

        return Task.CompletedTask;
    }

    /// <summary>Shows or hides a turn's steps.</summary>
    public void Toggle(AgentHistoryRowViewModel row)
    {
        if (row.Kind != AgentHistoryRowKind.Steps)
        {
            return;
        }

        if (!_expanded.Remove(row.Turn!.Id))
        {
            _expanded.Add(row.Turn.Id);
        }

        // The same rows with the steps among them or not: the list keeps its place and the focus stays on this one.
        row.IsExpanded = !row.IsExpanded;
        var at = Rows.IndexOf(row) + 1;
        ShowRows(row.IsExpanded
            ? [.. Rows.Take(at), .. StepRows(row.Turn), .. Rows.Skip(at)]
            : [.. Rows.Where(r => r.Kind != AgentHistoryRowKind.Step || r.Turn != row.Turn)]);
    }

    private void ShowRows()
    {
        List<AgentHistoryRowViewModel> rows = [];
        if (Selected?.Session is { } session && _host.CurrentAgentHistory is { } history)
        {
            foreach (var turn in session.Turns)
            {
                rows.Add(new AgentHistoryRowViewModel(AgentHistoryRowKind.Prompt) { Turn = turn });
                rows.AddRange(turn.Files.Select(f => new AgentHistoryRowViewModel(AgentHistoryRowKind.File) { Turn = turn, File = f }));
                if (turn.Steps.Count > 0)
                {
                    var open = _expanded.Contains(turn.Id);
                    rows.Add(new AgentHistoryRowViewModel(AgentHistoryRowKind.Steps) { Turn = turn, IsExpanded = open });
                    if (open)
                    {
                        rows.AddRange(StepRows(turn));
                    }
                }
            }

            rows.AddRange(history.CommitsOf(session).Select(c => new AgentHistoryRowViewModel(AgentHistoryRowKind.Commit) { Repository = c.Link.Repository, Commit = c.Commit, Subject = c.Link.Subject, At = c.Link.At }));
        }

        ShowRows(rows);
    }

    private static IEnumerable<AgentHistoryRowViewModel> StepRows(AgentHistoryTurn turn) =>
        turn.Steps.Select((s, i) => new AgentHistoryRowViewModel(AgentHistoryRowKind.Step) { Turn = turn, Step = s, Index = i });

    private void ShowRows(IReadOnlyList<AgentHistoryRowViewModel> rows)
    {
        var key = SelectedRow?.Key;
        _refreshing = true;
        try
        {
            Rows.Reset(rows);
        }
        finally
        {
            _refreshing = false;
        }

        _selectedRow = Rows.FirstOrDefault(r => r.Key == key);
        OnPropertyChanged(nameof(SelectedRow));
        OnPropertyChanged(nameof(HasSelected));
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        foreach (var command in new[] { OpenCommand, OpenFileCommand, CopyCommand, ResumeCommand, DeleteCommand, ClearCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }
}

/// <summary>A session in the list.</summary>
public sealed class AgentHistorySessionViewModel(AgentSession session, int commits) : ITreeRow
{
    int ITreeRow.Depth => 0;

    bool ITreeRow.HasChildren => false;

    bool ITreeRow.IsExpanded => false;

    public AgentSession Session { get; } = session;

    public string Icon => commits > 0 ? "check" : "bot";

    /// <summary>Its first prompt's first line.</summary>
    public string Title { get; } = FirstLine(session.Turns.Select(t => t.Prompt).FirstOrDefault(p => p is not null)) ?? Localizer.Get("agentHistory.noPrompt", "(no prompt kept)");

    public string Detail { get; } = string.Join(" · ", new[]
    {
        session.Title,
        When(session.LastUsed),
        session.Turns.Count == 1 ? Localizer.Get("agentHistory.onePrompt", "1 prompt") : Localizer.Format("agentHistory.prompts", "{0} prompts", session.Turns.Count.ToString(CultureInfo.CurrentCulture)),
        commits switch
        {
            0 => null,
            1 => Localizer.Get("agentHistory.oneCommit", "1 commit"),
            _ => Localizer.Format("agentHistory.commits", "{0} commits", commits.ToString(CultureInfo.CurrentCulture)),
        },
    }.OfType<string>());

    public string Tooltip => Title + "\n" + Detail;

    public string AccessibleName => Title + ", " + Detail;

    internal static string When(DateTimeOffset at) => at.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);

    internal static string? FirstLine(string? prompt) => prompt?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
}

public enum AgentHistoryRowKind
{
    Prompt,
    File,

    /// <summary>How many steps a turn had: opens and closes them.</summary>
    Steps,
    Step,
    Commit,
}

/// <summary>A row of the selected session.</summary>
public sealed class AgentHistoryRowViewModel(AgentHistoryRowKind kind) : ObservableObject, ITreeRow
{
    private bool _isExpanded;

    public AgentHistoryRowKind Kind { get; } = kind;

    public AgentHistoryTurn? Turn { get; init; }

    public AgentHistoryFile? File { get; init; }

    public AgentStep? Step { get; init; }

    public int Index { get; init; }

    public string? Repository { get; init; }

    public string? Commit { get; init; }

    public string? Subject { get; init; }

    public DateTimeOffset At { get; init; }

    /// <summary>A turn's steps are shown.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetField(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(Icon));
            }
        }
    }

    public bool HasChildren => Kind == AgentHistoryRowKind.Steps;

    public int Depth => Kind switch { AgentHistoryRowKind.File or AgentHistoryRowKind.Steps => 1, AgentHistoryRowKind.Step => 2, _ => 0 };

    /// <summary>The same row after the list was read again.</summary>
    internal string Key => $"{Kind}:{Turn?.Id}:{File?.Path}:{Index}:{Commit}";

    public bool IsPrompt => Kind == AgentHistoryRowKind.Prompt;

    public bool IsLine => !IsPrompt;

    public bool CanOpen => Kind switch
    {
        AgentHistoryRowKind.Prompt => false,
        AgentHistoryRowKind.Step => Step!.Kind is AgentStepKind.Read or AgentStepKind.Edit,
        _ => true,
    };

    /// <summary>The file it's about.</summary>
    public string? Path => File?.Path ?? (Step is { Kind: AgentStepKind.Read or AgentStepKind.Edit } step ? step.Target : null);

    public Avalonia.Thickness Indent => new(Depth * TreeMetrics.IndentPerLevel, 0, 0, 0);

    public string Icon => Kind switch
    {
        AgentHistoryRowKind.Prompt => "comment",
        AgentHistoryRowKind.File => File!.Status switch { 'A' => "add", 'D' => "trash", _ => "edit" },
        AgentHistoryRowKind.Steps => IsExpanded ? "chevron-down" : "chevron-right",
        AgentHistoryRowKind.Commit => "check",
        _ => Step!.Kind switch { AgentStepKind.Read => "file-code", AgentStepKind.Edit => "edit", AgentStepKind.Run => "terminal", _ => "tools" },
    };

    public string Label => Kind switch
    {
        AgentHistoryRowKind.Prompt => Turn!.Prompt ?? Localizer.Get("agentHistory.noPrompt", "(no prompt kept)"),
        AgentHistoryRowKind.File => System.IO.Path.GetFileName(File!.Path),
        AgentHistoryRowKind.Steps => StepsText(Turn!),
        AgentHistoryRowKind.Commit => Subject is { Length: > 0 } subject ? subject : Commit![..Math.Min(8, Commit!.Length)],
        _ => Step!.Target.ReplaceLineEndings(" "),
    };

    public string Detail => Kind switch
    {
        AgentHistoryRowKind.Prompt => AgentHistorySessionViewModel.When(Turn!.Started),
        AgentHistoryRowKind.File => string.Join(" · ", new[]
        {
            System.IO.Path.GetDirectoryName(File!.Path)?.Replace('\\', '/') is { Length: > 0 } folder ? folder : null,
            File.Status switch { 'A' => Localizer.Get("agentChanges.added", "added"), 'D' => Localizer.Get("agentChanges.deleted", "deleted"), _ => null },
            File.ContentLeftOut ? Localizer.Get("agentHistory.notKept", "text not kept") : null,
        }.OfType<string>()),
        AgentHistoryRowKind.Commit => string.Join(" · ", new[] { Subject is { Length: > 0 } ? Commit![..Math.Min(8, Commit!.Length)] : null, At == default ? null : AgentHistorySessionViewModel.When(At) }.OfType<string>()),
        _ => string.Empty,
    };

    public bool HasDetail => Detail.Length > 0;

    /// <summary>A label with nothing after it takes the whole row, so a long command trims at its end.</summary>
    public int LabelColumns => HasDetail ? 1 : 2;

    public string Tooltip => Kind switch
    {
        AgentHistoryRowKind.File => File!.Path,
        AgentHistoryRowKind.Step => Verb(Step!.Kind) + ": " + Step.Target,
        AgentHistoryRowKind.Commit => Commit!,
        _ => Label,
    };

    public string AccessibleName => (Kind switch
    {
        AgentHistoryRowKind.Prompt => Localizer.Get("agentHistory.prompt", "Prompt") + ": ",
        AgentHistoryRowKind.Commit => Localizer.Get("agentHistory.commit", "Commit") + ": ",
        AgentHistoryRowKind.Step => Verb(Step!.Kind) + ": ",
        _ => string.Empty,
    }) + Label + (HasDetail ? ", " + Detail : string.Empty);

    public string CopyText => Kind switch
    {
        AgentHistoryRowKind.File => File!.Path,
        AgentHistoryRowKind.Step => Step!.Target,
        AgentHistoryRowKind.Commit => Commit!,
        _ => Label,
    };

    private static string Verb(AgentStepKind kind) => kind switch
    {
        AgentStepKind.Read => Localizer.Get("agentHistory.read", "Read"),
        AgentStepKind.Edit => Localizer.Get("agentHistory.edited", "Edited"),
        AgentStepKind.Run => Localizer.Get("agentHistory.ran", "Ran"),
        _ => Localizer.Get("agentHistory.used", "Used"),
    };

    /// <summary>"12 steps · Read 5 · Edited 4 · Ran 3".</summary>
    private static string StepsText(AgentHistoryTurn turn)
    {
        var count = turn.Steps.Count + turn.MoreSteps;
        var text = count == 1 ? Localizer.Get("agentHistory.oneStep", "1 step") : Localizer.Format("agentHistory.steps", "{0} steps", count.ToString(CultureInfo.CurrentCulture));
        foreach (var group in turn.Steps.GroupBy(s => s.Kind).OrderBy(g => g.Key))
        {
            text += $" · {Verb(group.Key)} {group.Count().ToString(CultureInfo.CurrentCulture)}";
        }

        return turn.MoreSteps == 0 ? text : text + " · " + Localizer.Format("agentHistory.moreSteps", "the last {0} not kept", turn.MoreSteps.ToString(CultureInfo.CurrentCulture));
    }
}
