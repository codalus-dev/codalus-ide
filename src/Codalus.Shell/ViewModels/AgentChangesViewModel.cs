using System.Collections.ObjectModel;
using System.Globalization;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Ai.Turns;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

/// <summary>What the Agent Changes window asks of the shell (M88, ADR 0144).</summary>
public interface IAgentChangesHost
{
    /// <summary>Why turns aren't recorded here (AI off, no folder, not trusted, a remote window, turned off); null when they are.</summary>
    string? AgentTurnsWhyNot { get; }

    /// <summary>This workspace's turns, when they are recorded.</summary>
    AgentTurns? CurrentAgentTurns { get; }

    /// <summary>A turn's file in a diff: the review's two sides, with Keep and Undo for each change.</summary>
    Task OpenAgentTurnFileAsync(AgentTurn turn, AgentTurnFile file);

    /// <summary>Keep: a file's changes, or every file's of a turn.</summary>
    Task KeepAgentTurnAsync(AgentTurn turn, AgentTurnFile? file);

    /// <summary>Undo: a file's changes, or every file's of a turn, merged with the user's edits since.</summary>
    Task UndoAgentTurnAsync(AgentTurn turn, AgentTurnFile? file);

    /// <summary>Rewind: the workspace back to before the turn, after asking.</summary>
    Task RewindToAgentTurnAsync(AgentTurn turn);

    /// <summary>Clear: every turn forgotten and its checkpoints deleted, after asking.</summary>
    Task ClearAgentTurnsAsync();
}

/// <summary>
/// The Agent Changes window (M88, ADR 0144): each agent turn, newest first, with the files it changed; a file opens its
/// review (a diff with Keep and Undo for each change); Keep, Undo and Rewind act on the selected turn or file.
/// </summary>
public sealed class AgentChangesViewModel : ObservableObject
{
    public const string ToolWindowId = "agentChanges";

    private readonly IAgentChangesHost _host;
    private AgentChangeNodeViewModel? _selected;
    private string? _message;
    private bool _isBusy;

    public AgentChangesViewModel(IAgentChangesHost host)
    {
        _host = host;
        OpenCommand = new RelayCommand(() => _ = OpenAsync(), () => Selected?.File is not null && !IsBusy);
        KeepCommand = new RelayCommand(() => _ = RunAsync(n => _host.KeepAgentTurnAsync(n.Turn, n.File)), () => Selected is { CanReview: true } && !IsBusy);
        UndoCommand = new RelayCommand(() => _ = RunAsync(n => _host.UndoAgentTurnAsync(n.Turn, n.File)), () => Selected is { CanReview: true } && !IsBusy);
        RewindCommand = new RelayCommand(() => _ = RunAsync(n => _host.RewindToAgentTurnAsync(n.Turn)), () => Selected is { Turn.IsRunning: false } && !IsBusy);
        ClearCommand = new RelayCommand(() => _ = ClearAsync(), () => Roots.Count > 0 && !IsBusy);
        RefreshCommand = new RelayCommand(Refresh);
    }

    public ObservableCollection<AgentChangeNodeViewModel> Roots { get; } = [];

    public RelayCommand OpenCommand { get; }

    public RelayCommand KeepCommand { get; }

    public RelayCommand UndoCommand { get; }

    public RelayCommand RewindCommand { get; }

    public RelayCommand ClearCommand { get; }

    public RelayCommand RefreshCommand { get; }

    public AgentChangeNodeViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
            {
                UpdateCommands();
            }
        }
    }

    /// <summary>Why the list is empty, or why turns aren't recorded; null with turns listed.</summary>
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

    /// <summary>Lists the turns again, keeping what was expanded and selected.</summary>
    public void Refresh()
    {
        var expanded = Roots.Where(r => r.IsExpanded).Select(r => r.Turn.Id).ToHashSet(StringComparer.Ordinal);
        var selected = (Selected?.Turn.Id, Selected?.File?.Path);
        Roots.Clear();
        if (_host.AgentTurnsWhyNot is { } why)
        {
            Message = why;
            Selected = null;
            UpdateCommands();
            return;
        }

        var turns = _host.CurrentAgentTurns?.Turns ?? [];
        var newest = turns.Count > 0 ? turns[^1].Id : null;
        foreach (var turn in turns.Reverse())
        {
            // The newest turn opens; the others as they were.
            var node = new AgentChangeNodeViewModel(turn, null) { IsExpanded = expanded.Contains(turn.Id) || turn.Id == newest };
            foreach (var file in turn.Files)
            {
                node.Children.Add(new AgentChangeNodeViewModel(turn, file));
            }

            Roots.Add(node);
        }

        Message = Roots.Count == 0
            ? Localizer.Get("agentChanges.empty", "Each agent turn appears here with the files it changed: AI Console's agents and AI Chat's. Open a file to keep or undo each change, or rewind to before a turn.")
            : null;
        Selected = Roots.SelectMany(r => r.Children.Prepend(r)).FirstOrDefault(n => n.Turn.Id == selected.Item1 && n.File?.Path == selected.Item2);
        UpdateCommands();
    }

    /// <summary>Opens the selected file's review.</summary>
    public Task OpenAsync() => Selected is { File: { } file } node ? _host.OpenAgentTurnFileAsync(node.Turn, file) : Task.CompletedTask;

    private async Task RunAsync(Func<AgentChangeNodeViewModel, Task> action)
    {
        if (Selected is not { } node || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await action(node).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    private async Task ClearAsync()
    {
        IsBusy = true;
        try
        {
            await _host.ClearAgentTurnsAsync().ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    private void UpdateCommands()
    {
        foreach (var command in new[] { OpenCommand, KeepCommand, UndoCommand, RewindCommand, ClearCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }
}

/// <summary>A turn of the Agent Changes window, or one of its files.</summary>
public sealed class AgentChangeNodeViewModel(AgentTurn turn, AgentTurnFile? file) : ObservableObject
{
    private bool _isExpanded;

    public AgentTurn Turn { get; } = turn;

    public AgentTurnFile? File { get; } = file;

    public ObservableCollection<AgentChangeNodeViewModel> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    public bool IsTurn => File is null;

    /// <summary>Keep and Undo apply: an ended turn, or a file of one, with something left to review.</summary>
    public bool CanReview => !Turn.IsRunning && (File is { Reviewed: false } || (File is null && !Turn.IsReviewed));

    /// <summary>Reviewed: every change kept or undone (dimmed).</summary>
    public bool IsReviewed => File?.Reviewed ?? Turn.IsReviewed;

    public string Icon => File is { } f
        ? f.Reviewed ? "check" : f.Status switch { 'A' => "add", 'D' => "trash", _ => "edit" }
        : Turn.Source == AgentTurns.RewindSource ? "history" : Turn.IsRunning ? "clock" : "bot";

    public string Label => File is { } f
        ? System.IO.Path.GetFileName(f.Path)
        : Turn.Source == AgentTurns.RewindSource
            ? Localizer.Format("agentChanges.rewind", "Rewound to before “{0}”", Turn.Prompt ?? Localizer.Get("agentChanges.aTurn", "a turn"))
            : Turn.Prompt ?? Localizer.Get("agentChanges.noPrompt", "(a turn)");

    public string Description => File is { } f
        ? string.Join(" · ", new[]
        {
            System.IO.Path.GetDirectoryName(f.Path)?.Replace('\\', '/') is { Length: > 0 } folder ? folder : null,
            f.Status switch { 'A' => Localizer.Get("agentChanges.added", "added"), 'D' => Localizer.Get("agentChanges.deleted", "deleted"), _ => null },
            f.Reviewed ? Localizer.Get("agentChanges.reviewed", "reviewed") : null,
        }.OfType<string>())
        : string.Join(" · ", new[]
        {
            Turn.Source == AgentTurns.RewindSource ? null : Turn.SourceTitle,
            Turn.Started.ToLocalTime().ToString("t", CultureInfo.CurrentCulture),
            Turn.IsRunning ? Localizer.Get("agentChanges.running", "working…")
                : Turn.Files.Count == 1 ? Localizer.Get("agentChanges.oneFile", "1 file")
                : Localizer.Format("agentChanges.files", "{0} files", Turn.Files.Count.ToString(CultureInfo.CurrentCulture)),
            !Turn.IsRunning && Turn.Files.Count(f => !f.Reviewed) is var left and > 0 && left < Turn.Files.Count
                ? Localizer.Format("agentChanges.toReview", "{0} to review", left.ToString(CultureInfo.CurrentCulture))
                : null,
        }.OfType<string>());

    public bool HasDescription => Description.Length > 0;

    public string Tooltip => File is { } f ? f.Path : Turn.Prompt is { } prompt ? $"{prompt}\n{Description}" : Description;

    public string AccessibleName => $"{Label}, {Description}";
}
