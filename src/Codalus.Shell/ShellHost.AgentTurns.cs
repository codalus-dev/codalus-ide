using System.Text.Json;
using Codalus.Shell.Editor;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai.Activity;
using Codalus.Workbench.Ai.Turns;
using Codalus.Workbench.Git;
using Codalus.Workbench.Localization;

namespace Codalus.Shell;

/// <summary>
/// Agent Changes (M88, ADR 0144): a checkpoint of the workspace before and after each agent turn (AI Console's CLIs, AI
/// Chat's agents and agent mode), the files each turn changed, their review in a diff with Keep and Undo for each change,
/// and Rewind to before a turn. Recorded where agents may run (AI on, a trusted folder, not a remote window) while
/// <c>ai.turns.enabled</c> is on; the checkpoints are kept in the user's state, per workspace.
/// </summary>
public sealed partial class ShellHost : IAgentChangesHost, IAgentTurnFiles
{
    private GitService _turnsGit = null!;
    private AgentTurns? _agentTurns;

    public AgentChangesViewModel AgentChanges { get; private set; } = null!;

    private void InitializeAgentTurns()
    {
        _turnsGit = new GitService(watch: false);
        AgentChanges = new AgentChangesViewModel(this);
        AiChat.Chat.AgentTurnStarting = (turn, agent) => BeginAgentTurnAsync(ChatTurnSource, agent ?? Localizer.Get("agentChanges.aiChat", "AI Chat"), agent, turn.Question);
        AiChat.Chat.AgentTurnEnded = (turn, _) =>
        {
            if (Ai.WorkspaceRoot is { } root)
            {
                foreach (var step in turn.Steps.Select(s => ChatActivity.Step(s, root)).OfType<AgentReport>())
                {
                    AddAgentHistoryStep(ChatTurnSource, step);
                }
            }

            return EndAgentTurnAsync(ChatTurnSource);
        };
        Ai.Changed += (_, _) => Ui.Post(UpdateAgentTurns);
        Solutions.SolutionChanged += (_, _) => Ui.Post(UpdateAgentTurns);
        Workbench.Settings.Changed += (_, e) =>
        {
            if (e.Affects(AgentTurns.EnabledSetting) || e.Affects(AgentTurns.KeepDaysSetting) || e.Affects(AgentTurns.MaxSizeSetting))
            {
                Ui.Post(UpdateAgentTurns);
            }
        };
        UpdateAgentTurns();
    }

    private const string ChatTurnSource = "chat";

    /// <summary>Why turns aren't recorded here; null when they are.</summary>
    public string? AgentTurnsWhyNot =>
        !Workbench.Settings.GetBoolean(AgentTurns.EnabledSetting, true)
            ? Localizer.Get("agentChanges.off", "Agent Changes is turned off (Tools → Options → AI → Agent Changes): agent turns aren't recorded.")
            : ExternalAgents.WhyNot() is { } why
                ? Localizer.Format("agentChanges.whyNot", "Agent turns are recorded where agents can run. {0}", why)
                : null;

    public AgentTurns? CurrentAgentTurns => Volatile.Read(ref _agentTurns);

    /// <summary>The workspace's turns, opened, changed or closed with what the gate reads; old turns pruned on opening.</summary>
    private void UpdateAgentTurns()
    {
        var root = AgentTurnsWhyNot is null ? Ai.WorkspaceRoot : null;
        var current = _agentTurns;
        if (current is not null && root is not null && SolutionPaths.Comparer.Equals(current.WorkspaceRoot, Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))))
        {
            ApplyAgentTurnLimits(current);
            AgentChanges.Refresh();
            return;
        }

        if (current is not null)
        {
            current.Changed -= OnAgentTurnsChanged;
            Volatile.Write(ref _agentTurns, null);
            current.Dispose();
        }

        if (root is not null)
        {
            var turns = new AgentTurns(_turnsGit, Paths.State, root, [.. Codalus.Workbench.Ai.AiExclusions.SecretFiles, .. Workbench.Settings.GetStrings(Codalus.Workbench.Ai.AiService.ExcludeSetting)]);
            ApplyAgentTurnLimits(turns);
            turns.Changed += OnAgentTurnsChanged;
            Volatile.Write(ref _agentTurns, turns);
            _ = PruneAgentTurnsAsync(turns);
        }

        AgentChanges.Refresh();
        CloseStaleAgentTurnDiffs();
        _editorAgentChanges?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyAgentTurnLimits(AgentTurns turns)
    {
        turns.MaxAge = TimeSpan.FromDays(Math.Max(1, Workbench.Settings.GetInt32(AgentTurns.KeepDaysSetting, 30)));
        turns.MaxBytes = Math.Max(16, Workbench.Settings.GetInt32(AgentTurns.MaxSizeSetting, 1024)) * 1024L * 1024;
    }

    private void OnAgentTurnsChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        if (sender == _agentTurns)
        {
            AgentChanges.Refresh();
            CloseStaleAgentTurnDiffs();
            _editorAgentChanges?.Invoke(this, EventArgs.Empty);
        }
    });

    /// <summary>
    /// The reviews of turns no longer listed (cleared, pruned, another workspace) close: their checkpoints are gone, so
    /// their Keep and Undo have nothing to act on (found in QA, after Clear).
    /// </summary>
    private void CloseStaleAgentTurnDiffs()
    {
        const string Prefix = "diff:revisions:agentTurn:";
        if (Layout is null)
        {
            return; // the shell is starting: nothing is open yet
        }

        var listed = CurrentAgentTurns?.Turns.Select(t => t.Id).ToHashSet(StringComparer.Ordinal) ?? [];
        var stale = Layout.Documents.OfType<DiffDocument>()
            .Where(d => d.Id.StartsWith(Prefix, StringComparison.Ordinal) && !listed.Contains(d.Id[Prefix.Length..].Split(':')[0]))
            .ToList();
        if (stale.Count > 0)
        {
            Layout.CloseDocuments(stale);
        }
    }

    private async Task PruneAgentTurnsAsync(AgentTurns turns) =>
        await AgentTurnStepAsync(() => turns.PruneAsync(_lifetime.Token)).ConfigureAwait(false);

    /// <summary>A turn begins: its checkpoint first. A failure is logged and never stops the agent.</summary>
    private Task BeginAgentTurnAsync(string source, string title, string? agent, string? prompt)
    {
        // A CLI that doesn't say when a turn ends: the next one's prompt does, and what it changed is kept with its own.
        var ended = CurrentAgentHistory?.IsRunning(source) == true ? EndAgentTurnAsync(source) : Task.CompletedTask;
        AgentActivity.Begin(source, title, keepPlan: source != ChatTurnSource); // what it does is shown (M91) even where its turns aren't recorded
        BeginAgentHistoryTurn(source, title, agent, prompt);
        return ended.IsCompleted ? BeginRecordedTurnAsync(source, title, agent, prompt) : BeginAfterAsync();

        async Task BeginAfterAsync()
        {
            await ended.ConfigureAwait(false);
            await BeginRecordedTurnAsync(source, title, agent, prompt).ConfigureAwait(false);
        }
    }

    private Task BeginRecordedTurnAsync(string source, string title, string? agent, string? prompt)
    {
        return CurrentAgentTurns is { } turns
            ? AgentTurnStepAsync(() => turns.BeginAsync(source, title, agent, prompt, _lifetime.Token))
            : Task.CompletedTask;
    }

    /// <summary>A turn ends: its checkpoint after it, then the store's limits.</summary>
    private Task EndAgentTurnAsync(string source)
    {
        AgentActivity.End(source);
        var history = CurrentAgentHistory;
        var ended = history?.Take(source);
        var turns = CurrentAgentTurns is { } current && current.IsRunning(source) ? current : null;
        return turns is null && ended is null
            ? Task.CompletedTask
            : AgentTurnStepAsync(async () =>
            {
                AgentTurn? recorded = null;
                try
                {
                    recorded = turns is null ? null : await turns.EndAsync(source, _lifetime.Token).ConfigureAwait(false);
                }
                finally
                {
                    if (ended is not null)
                    {
                        // Before Agent Changes prunes: the history copies the texts it keeps.
                        await KeepAgentHistoryTurnAsync(history!, ended, Codalus.Workbench.Ai.History.AgentHistory.ChangesOf(recorded, turns?.Checkpoints), sinceStart: false, _agentHistoryCommits).ConfigureAwait(false);
                    }
                }

                if (turns is not null)
                {
                    await turns.PruneAsync(_lifetime.Token).ConfigureAwait(false);
                }
            });
    }

    private async Task AgentTurnStepAsync(Func<Task> step)
    {
        try
        {
            await step().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The IDE is closing.
        }
        catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Ai.LogAgent("turns", "Agent Changes: " + ex.Message);
        }
    }

    /// <summary>
    /// An AI Console CLI's turn, from its hook (<c>begin</c>, <c>end</c>) or from the prompt the user submitted in its
    /// terminal (<c>prompt</c>: the turn before it ends, this one begins).
    /// </summary>
    private Task ConsoleTurnAsync(string source, string title, string agent, string turnEvent, string? prompt) => turnEvent switch
    {
        "begin" or "prompt" => BeginAgentTurnAsync(source, title, agent, prompt),
        "end" => EndAgentTurnAsync(source),
        "file" when prompt is not null => Reported(() => ReportIdeToolFile(source, JsonElement.Parse(prompt))),
        "tool" when prompt is not null => Reported(() => ReportConsoleActivity(source, prompt)),
        _ => Task.CompletedTask,
    };

    private static Task Reported(Action report)
    {
        report();
        return Task.CompletedTask;
    }

    /// <summary>What was typed in a console: a submitted prompt begins a turn for a CLI without a begin hook.</summary>
    private void OnAiConsoleInput(AiConsoleTabViewModel tab, string input)
    {
        // A key that answers (Enter, a digit, Escape), not an arrow or what the terminal reports by itself.
        if (input.Length > 0 && !input.StartsWith("\e[", StringComparison.Ordinal) && !input.StartsWith("\eO", StringComparison.Ordinal))
        {
            AgentActivity.Answered(tab.TurnSource);
        }

        if (tab.Prompts is not { } prompts || !prompts.Take(input, out var prompt))
        {
            return;
        }

        // Codex says only when a turn ends: a prompt while one runs is part of it.
        if (tab.Turns == Codalus.Workbench.Ai.Cli.AgentCliTurns.CodexNotify && AgentActivity.IsRunning(tab.TurnSource))
        {
            return;
        }

        _ = ConsoleTurnAsync(tab.TurnSource, tab.Title, tab.DisplayName, "prompt", prompt);
    }

    public async Task OpenAgentTurnFileAsync(AgentTurn turn, AgentTurnFile file)
    {
        if (CurrentAgentTurns is not { } turns)
        {
            return;
        }

        var name = Path.GetFileName(file.Path);
        (byte[]? Left, byte[]? Right) sides;
        try
        {
            sides = await turns.ReviewAsync(turn, file, _lifetime.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            ShowMessage(Localizer.Format("msg.agentChanges.couldNotRead", "Could not read the turn's checkpoint of {0}: {1}", name, ex.Message));
            return;
        }

        if ((sides.Left is not null && AgentTurns.AsText(sides.Left) is null) || (sides.Right is not null && AgentTurns.AsText(sides.Right) is null))
        {
            ShowMessage(Localizer.Format("msg.agentChanges.binary", "{0} isn't UTF-8 text: keep or undo it as a whole from Agent Changes.", name));
            return;
        }

        var key = AgentTurnDiffKey(turn, file);
        if (Layout.FindDocument<DiffDocument>("diff:revisions:" + key) is { } open)
        {
            await open.ViewModel.LoadAsync().ConfigureAwait(true);
            Layout.OpenDocument(open, focus: true);
            return;
        }

        var viewModel = NewAgentTurnDiff(turns, turn, file);
        var document = NewDiffDocument(viewModel);
        await viewModel.LoadAsync().ConfigureAwait(true);
        Layout.OpenDocument(document, focus: true);
    }

    private static string AgentTurnDiffKey(AgentTurn turn, AgentTurnFile file) => "agentTurn:" + turn.Id + ":" + file.Path;

    /// <summary>A turn's review of a file: before the turn (and what was kept) against the agent's version (less what was undone).</summary>
    private DiffViewModel NewAgentTurnDiff(AgentTurns turns, AgentTurn turn, AgentTurnFile file)
    {
        async Task<string> Side(bool left)
        {
            var (l, r) = await turns.ReviewAsync(turn, file, _lifetime.Token).ConfigureAwait(true);
            return AgentTurns.AsText(left ? l : r) ?? string.Empty;
        }

        return new DiffViewModel(
            turns.FullPath(file.Path),
            AgentTurnDiffKey(turn, file),
            Localizer.Get("agentChanges.before", "Before"),
            () => Side(left: true),
            turn.Agent ?? turn.SourceTitle,
            () => Side(left: false))
        {
            TurnReview = (action, text) => ReviewAgentTurnFileAsync(turns, turn, file, action, text),
        };
    }

    /// <summary>Keep or Undo of chosen changes in a turn's review: the new left or right side.</summary>
    private async Task<bool> ReviewAgentTurnFileAsync(AgentTurns turns, AgentTurn turn, AgentTurnFile file, DiffAction action, string text)
    {
        try
        {
            if (action == DiffAction.Keep)
            {
                await turns.KeepAsync(turn, file, AgentTurns.AsBytes(text), _lifetime.Token).ConfigureAwait(true);
                return true;
            }

            return await turns.UndoAsync(turn, file, AgentTurns.AsBytes(text), this, _lifetime.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException)
        {
            ShowMessage(Localizer.Format("msg.agentChanges.failed", "Agent Changes: {0}", ex.Message));
            return false;
        }
    }

    public Task KeepAgentTurnAsync(AgentTurn turn, AgentTurnFile? file) => WholeAgentTurnFilesAsync(turn, file, keep: true);

    public Task UndoAgentTurnAsync(AgentTurn turn, AgentTurnFile? file) => WholeAgentTurnFilesAsync(turn, file, keep: false);

    /// <summary>Keep or Undo of whole files: the file's, or each file of the turn still to review.</summary>
    private async Task WholeAgentTurnFilesAsync(AgentTurn turn, AgentTurnFile? only, bool keep)
    {
        if (CurrentAgentTurns is not { } turns)
        {
            return;
        }

        try
        {
            foreach (var file in only is null ? [.. turn.Files.Where(f => !f.Reviewed)] : new[] { only })
            {
                var (left, right) = await turns.ReviewAsync(turn, file, _lifetime.Token).ConfigureAwait(true);
                if (keep)
                {
                    await turns.KeepAsync(turn, file, right, _lifetime.Token).ConfigureAwait(true);
                }
                else if (!await turns.UndoAsync(turn, file, left, this, _lifetime.Token).ConfigureAwait(true))
                {
                    return; // the user gave up a merge: the rest stays to review
                }
            }
        }
        catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException)
        {
            ShowMessage(Localizer.Format("msg.agentChanges.failed", "Agent Changes: {0}", ex.Message));
        }
        finally
        {
            await ReloadAgentTurnDiffsAsync(turn).ConfigureAwait(true);
        }
    }

    /// <summary>The turn's open reviews read again.</summary>
    private async Task ReloadAgentTurnDiffsAsync(AgentTurn turn)
    {
        foreach (var document in Layout.Documents.OfType<DiffDocument>().Where(d => d.Id.StartsWith("diff:revisions:agentTurn:" + turn.Id + ":", StringComparison.Ordinal)).ToList())
        {
            await document.ViewModel.LoadAsync().ConfigureAwait(true);
        }
    }

    public async Task RewindToAgentTurnAsync(AgentTurn turn)
    {
        if (CurrentAgentTurns is not { } turns || turn.IsRunning)
        {
            return;
        }

        if (turns.Turns.Any(t => t.IsRunning))
        {
            ShowMessage(Localizer.Get("msg.agentChanges.rewindRunning", "An agent turn is running: rewind once it ends."));
            return;
        }

        var rewind = Localizer.Get("msg.agentChanges.rewind", "Rewind");
        var cancel = Localizer.Get("msg.ai.cancel", "Cancel");
        var choice = await Dialogs.ShowAsync(new DialogRequest(
            Localizer.Get("msg.agentChanges.rewindTitle", "Rewind to before this turn?"),
            Localizer.Format("msg.agentChanges.rewindMessage", "The files agents changed since \"{0}\" go back to how they were before it. Your own edits since are merged in, and the rewind is listed as a turn you can undo.", turn.Prompt ?? turn.SourceTitle),
            [rewind, cancel])
        {
            DefaultButton = rewind,
            Icon = "history",
        }).ConfigureAwait(true);
        if (choice.Button != rewind)
        {
            return;
        }

        try
        {
            if (!await turns.RewindAsync(turn, Localizer.Get("agentChanges.rewindSource", "Rewind"), this, _lifetime.Token).ConfigureAwait(true))
            {
                ShowMessage(Localizer.Get("msg.agentChanges.rewindStopped", "Rewind stopped at a merge you closed: the files put back so far are listed in its turn."));
            }
        }
        catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException)
        {
            ShowMessage(Localizer.Format("msg.agentChanges.failed", "Agent Changes: {0}", ex.Message));
        }
    }

    public async Task ClearAgentTurnsAsync()
    {
        if (CurrentAgentTurns is not { } turns)
        {
            return;
        }

        var clear = Localizer.Get("msg.agentChanges.clear", "Clear");
        var cancel = Localizer.Get("msg.ai.cancel", "Cancel");
        var choice = await Dialogs.ShowAsync(new DialogRequest(
            Localizer.Get("msg.agentChanges.clearTitle", "Clear Agent Changes?"),
            Localizer.Get("msg.agentChanges.clearMessage", "Every turn is forgotten and its checkpoints deleted: you can no longer undo or rewind them. Your files stay as they are."),
            [clear, cancel])
        {
            DefaultButton = cancel,
            IsDanger = true,
        }).ConfigureAwait(true);
        if (choice.Button == clear)
        {
            await AgentTurnStepAsync(() => turns.ClearAsync(_lifetime.Token)).ConfigureAwait(true);
        }
    }

    /// <summary>Shows Agent Changes.</summary>
    public void ShowAgentChanges()
    {
        Layout.ShowToolWindow(AgentChangesViewModel.ToolWindowId, focus: true);
        AgentChanges.Refresh();
    }

    private string TurnFilePath(string path) => (CurrentAgentTurns ?? throw new InvalidOperationException("No workspace.")).FullPath(path);

    // The workspace's files for Undo and Rewind: an open editor's text where there is one, else the disk.
    Task<byte[]?> IAgentTurnFiles.ReadAsync(string path, CancellationToken cancellationToken) => Ui.RunAsync(() =>
    {
        var full = TurnFilePath(path);
        if (_models.TryGetValue(full, out var model) && !model.IsReadOnly)
        {
            return Task.FromResult<byte[]?>(TextFiles.Encode(model.Text.Text, model.Format));
        }

        return File.Exists(full) ? File.ReadAllBytesAsync(full, cancellationToken).ContinueWith(t => (byte[]?)t.Result, TaskScheduler.Default) : Task.FromResult<byte[]?>(null);
    }).Unwrap();

    /// <summary>
    /// Writes a file put back: into an open editor's buffer as one undo step (saved too when it had no unsaved edits),
    /// else on the disk; null deletes it and closes its editors.
    /// </summary>
    Task IAgentTurnFiles.WriteAsync(string path, byte[]? content, CancellationToken cancellationToken) => Ui.RunAsync(async () =>
    {
        var full = TurnFilePath(path);
        if (content is null)
        {
            Layout.CloseDocuments([.. Editors.Where(e => SolutionPaths.Comparer.Equals(e.Model.Path, full))]);
            if (File.Exists(full))
            {
                File.Delete(full);
            }

            return;
        }

        if (_models.TryGetValue(full, out var model) && !model.IsReadOnly)
        {
            var wasModified = model.IsModified;
            var (text, _) = TextFiles.Decode(content);
            model.Text.Replace(0, model.Text.TextLength, text);
            if (!wasModified)
            {
                await model.SaveAsync(cancellationToken).ConfigureAwait(true);
            }

            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllBytesAsync(full, content, cancellationToken).ConfigureAwait(true);
    });

    /// <summary>
    /// An overlap of the user's edits and an Undo or Rewind: the merge editor, the user's version on the left and the one
    /// put back on the right; a file that can't be merged asks which to keep.
    /// </summary>
    Task<string?> IAgentTurnFiles.ResolveAsync(AgentTurnConflict conflict, CancellationToken cancellationToken) => Ui.RunAsync(async () =>
    {
        var full = TurnFilePath(conflict.Path);
        var name = Path.GetFileName(full);
        if (conflict.Merged.Length == 0)
        {
            var restore = Localizer.Get("msg.agentChanges.putBack", "Put Back");
            var keep = Localizer.Get("msg.agentChanges.keepMine", "Keep Mine");
            var choice = await Dialogs.ShowAsync(new DialogRequest(
                Localizer.Format("msg.agentChanges.wholeTitle", "Put back {0}?", name),
                Localizer.Format("msg.agentChanges.wholeMessage", "{0} changed since the agent's turn and can't be merged line by line. Put back the version from before the turn, or keep yours?", name),
                [restore, keep])
            {
                DefaultButton = keep,
                IsDanger = true,
            }).ConfigureAwait(true);
            return choice.Button == restore ? string.Empty : null;
        }

        if (Layout.FindDocument<MergeEditorDocument>(MergeEditorDocument.IdFor(full)) is { } old)
        {
            Layout.CloseDocument(old);
        }

        return await MergeInEditorAsync(
            accept => new MergeEditorViewModel(full, conflict.Merged, conflict.Current, conflict.Target, conflict.Base, accept, Localizer.Get("agentChanges.yours", "Yours"), Localizer.Get("agentChanges.putBack", "Before the turn")),
            cancellationToken).ConfigureAwait(true);
    }).Unwrap();
}
