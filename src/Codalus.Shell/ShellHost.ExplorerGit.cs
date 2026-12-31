using Codalus.Shell.ViewModels;
using Codalus.Workbench.Git;
using Codalus.Workbench.Projects;

namespace Codalus.Shell;

/// <summary>
/// Discard Changes… in Solution Explorer's Git ▸ (#1016): Git Changes' own command on the selected file, with the same
/// question. Its context key, <c>explorerItemGitModified</c>, says whether there is something to discard.
/// </summary>
public sealed partial class ShellHost
{
    /// <summary>The selected item's git key, after the selection changes and after each status read.</summary>
    internal void UpdateExplorerItemGitKey() =>
        Workbench.Context.Set("explorerItemGitModified", DiscardableExplorerFile() is not null);

    /// <summary>
    /// Solution Explorer's selected file when it has changes that aren't staged, else null. Not a new file, which Delete is
    /// for (discarding it would leave it in a project that lists its files), nor a conflict, which the merge editor resolves.
    /// None with several rows selected (#1018): Git Changes discards several files.
    /// </summary>
    private string? DiscardableExplorerFile() =>
        Explorer.SingleSelected?.Node is { Kind: ExplorerNodeKind.File or ExplorerNodeKind.SolutionItem or ExplorerNodeKind.AgentRule, Path: { } path }
        && Git?.ServiceFor(path).Status is { } status
        && StatusOf(status, path) is { IsConflict: false, IsUntracked: false, WorkTree: 'M' or 'D' or 'T' }
            ? path
            : null;

    /// <summary>
    /// Discard Changes… with no arguments (Solution Explorer's menu, or a key): on the file selected there while it has the
    /// focus. With nothing to discard, the status bar says so.
    /// </summary>
    private Task DiscardExplorerFileAsync()
    {
        if (!Equals(Workbench.Context.GetValue("focusedView"), SolutionExplorerViewModel.ToolWindowId) || DiscardableExplorerFile() is not { } path)
        {
            ReportNotAvailable("git.discard");
            return Task.CompletedTask;
        }

        return DiscardAsync(path, unsavedEditsLost: OpenDocumentOf(path) is { IsModified: true });
    }
}
