using Codalus.Shell.Editor;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai.Turns;
using Codalus.Workbench.Git;
using Codalus.Workbench.Localization;

namespace Codalus.Shell;

/// <summary>
/// Agent changes in the editors (M88b, ADR 0144): each editor marks the changes the newest turn made to its file that are
/// still to review, opens them in the change peek with Keep and Undo, and keeps or undoes the file's from its bar.
/// </summary>
public sealed partial class ShellHost : IEditorAgentChanges
{
    private EventHandler? _editorAgentChanges;

    IEditorAgentChanges? IEditorServices.AgentChanges => this;

    event EventHandler? IEditorAgentChanges.Changed
    {
        add => _editorAgentChanges += value;
        remove => _editorAgentChanges -= value;
    }

    async Task<EditorAgentFile?> IEditorAgentChanges.ForAsync(string path, CancellationToken cancellationToken)
    {
        if (CurrentAgentTurns is not { } turns || turns.PendingFor(path) is not var (turn, file))
        {
            return null;
        }

        try
        {
            var (left, right) = await turns.ReviewAsync(turn, file, cancellationToken).ConfigureAwait(false);
            return AgentTurns.AsText(left ?? []) is { } leftText && AgentTurns.AsText(right ?? []) is { } rightText
                ? new EditorAgentFile(turn, file, leftText, rightText)
                : null; // not UTF-8 text: the window keeps or undoes it whole
        }
        catch (Exception ex) when (ex is GitException or IOException or InvalidOperationException)
        {
            Ai.LogAgent("turns", "the editor couldn't read a turn's checkpoint: " + ex.Message);
            return null;
        }
    }

    DiffViewModel IEditorAgentChanges.NewPeekDiff(EditorAgentFile file)
    {
        var turns = CurrentAgentTurns ?? throw new InvalidOperationException("Agent turns aren't recorded here.");
        var viewModel = NewAgentTurnDiff(turns, file.Turn, file.File);
        ConfigureDiff(viewModel);
        return viewModel;
    }

    Task IEditorAgentChanges.KeepFileAsync(EditorAgentFile file) => KeepAgentTurnAsync(file.Turn, file.File);

    Task IEditorAgentChanges.UndoFileAsync(EditorAgentFile file) => UndoAgentTurnAsync(file.Turn, file.File);

    Task IEditorAgentChanges.ReviewAsync(EditorAgentFile file) => OpenAgentTurnFileAsync(file.Turn, file.File);

    /// <summary>The active editor's agent changes, for the palette's Keep and Undo (null when it has none).</summary>
    private EditorAgentFile? ActiveEditorAgentFile => ActiveEditor?.View?.AttachedController?.AgentFile;

    /// <summary>Keep or Undo of every agent change in the active editor's file (the palette and the editor's bar).</summary>
    public Task ActiveEditorAgentFileAsync(bool keep) =>
        ActiveEditorAgentFile is { } file
            ? keep ? KeepAgentTurnAsync(file.Turn, file.File) : UndoAgentTurnAsync(file.Turn, file.File)
            : Task.CompletedTask;

    /// <summary>The caret goes to the active editor's next or previous agent change.</summary>
    public void GoToActiveEditorAgentChange(int direction)
    {
        if (ActiveEditor?.View is not { AttachedController: not null } view || !view.GoToAgentChange(direction))
        {
            ShowMessage(Localizer.Get("msg.agentEdits.none", "This file has no agent changes to review."));
        }
    }

    /// <summary>Opens the agent change at the caret in the change peek (or closes it), as a click on its mark does.</summary>
    public void PeekActiveEditorAgentChange()
    {
        if (ActiveEditor?.View is not { AttachedController: not null } view || !view.ChangePeek.ToggleAgentAtCaret())
        {
            StatusBar.ShowMessage(Localizer.Get("msg.agentEdits.noChangeOnThisLine", "This line has no agent change to peek at."), TimeSpan.FromSeconds(4));
        }
    }

    /// <summary>Whether the active editor has agent changes to review: the palette offers their commands then.</summary>
    private void UpdateEditorAgentContext() =>
        Workbench.Context.Set("editorAgentChanges", ActiveEditor?.View?.AttachedController?.AgentEdits.Count > 0);

    void IEditorAgentChanges.EditsUpdated() => UpdateEditorAgentContext();
}
