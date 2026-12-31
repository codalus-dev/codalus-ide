using System.Globalization;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai.Tasks;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Testing;

namespace Codalus.Shell;

/// <summary>
/// Hand to Agent (M95, ADR 0161): TODO comments, failed tests and issues become tasks of the Agents window, whose New Task
/// shows each one's prompt to edit before anything starts. One task per selected row.
/// </summary>
public sealed partial class ShellHost
{
    /// <summary>The most tasks handed over at once: more is a slip of Select All, and each gets a worktree.</summary>
    internal const int MaxHandedOver = 20;

    /// <summary>Whether Hand to Agent has somewhere to go: the repository can have tasks, and an agent has a CLI.</summary>
    public bool CanHandToAgent => _agentTasks is not null && AiConsoleAgents.Count > 0;

    private void InitializeHandToAgent()
    {
        HandToAgentActions.CanHand = () => CanHandToAgent;
        HandToAgentActions.Hand = HandToAgentAsync;
    }

    /// <summary>
    /// Offers what <paramref name="view"/> (a window's id) has selected as new tasks; null: the pane that has the focus, or
    /// had it before a menu took it. In an editor that is the comment on the caret's line.
    /// </summary>
    public async Task HandToAgentAsync(string? view)
    {
        if (!CanHandToAgent)
        {
            ShowAgentTasks(); // says why
            return;
        }

        var repository = Git.Root!;
        var focused = view ?? Workbench.Context.GetValue("focusedView") as string ?? LastFocusedView;
        List<AgentTaskDraft> drafts;
        string? leftOut = null;
        try
        {
            (drafts, leftOut) = focused switch
            {
                TaskListViewModel.ToolWindowId => await CommentDraftsAsync(TaskList.SelectedRows, repository).ConfigureAwait(true),
                TestExplorerViewModel.ToolWindowId => (TestDrafts(TestExplorer.SelectedKeys, repository), null),
                WorkItemsViewModel.ToolWindowId => ([.. WorkItems.SelectedRows.Select(r => AgentTaskDraft.ForWorkItem(r.Item.Type, r.Item.Reference, r.Item.Title, r.Item.Description, r.Item.WebUrl))], null),
                _ => await CommentDraftsAsync(CommentAtCaret(), repository).ConfigureAwait(true),
            };
        }
        catch (OperationCanceledException)
        {
            return; // the IDE is closing
        }

        if (drafts.Count == 0)
        {
            ShowMessage(leftOut ?? Localizer.Get("msg.handToAgent.nothing", "Nothing to hand over: select a TODO, a failed test or an issue first."));
            return;
        }

        if (drafts.Count > MaxHandedOver)
        {
            leftOut = Localizer.Format("msg.handToAgent.tooMany", "Only the first {0} were taken: each task gets a folder of its own.", MaxHandedOver);
            drafts = drafts[..MaxHandedOver];
        }

        ShowAgentTasks();
        await AgentTasksWindow.ShowNewAsync(drafts).ConfigureAwait(true);
        if (leftOut is not null)
        {
            ShowMessage(leftOut);
        }
    }

    private IReadOnlyList<TaskRow> CommentAtCaret()
    {
        if (ActiveEditor is not { Controller: { } controller } editor)
        {
            return [];
        }

        var line = controller.Caret.Line;
        var document = controller.Editor.Document;
        return TaskList.RowAt(document.GetText(document.GetLineByNumber(line)), editor.Model.Path, line) is { } row ? [row] : [];
    }

    /// <summary>The comments' drafts, without those the agent can't have, and why the first of those was left out.</summary>
    private async Task<(List<AgentTaskDraft> Drafts, string? LeftOut)> CommentDraftsAsync(IReadOnlyList<TaskRow> rows, string repository)
    {
        var drafts = new List<AgentTaskDraft>();
        string? leftOut = null;
        foreach (var row in rows.Take(MaxHandedOver + 1))
        {
            if (!IsInWorkspace(row.Path, repository))
            {
                leftOut ??= Localizer.Format("msg.handToAgent.otherRepository", "{0} isn't in this repository, so a task here can't change it.", row.File);
            }
            else if (await Ai.Exclusions.ExclusionReasonAsync(row.Path, Ai.WorkspaceRoot, _lifetime.Token).ConfigureAwait(true) is { } reason)
            {
                leftOut ??= Localizer.Format("msg.sendToAgent.excluded", "{0} isn't sent to an agent: {1}", row.File, reason);
            }
            else
            {
                drafts.Add(AgentTaskDraft.ForComment(row.Token, row.HasText ? row.Text : string.Empty, Relative(row.Path, repository), row.Line));
            }
        }

        return (drafts, leftOut);
    }

    /// <summary>A task for each selected test, class or project with failed tests; one inside another that is selected too goes with it.</summary>
    internal List<AgentTaskDraft> TestDrafts(IReadOnlyList<string> keys, string repository)
    {
        var selected = new HashSet<string>(keys, StringComparer.Ordinal);
        var outer = Tests.Read(roots => roots.SelectMany(n => Outermost(n, selected)).Select(n => (n.Key, Title: Title(n, [.. FailedTests(roots, [n.Key])]))).ToList());
        return [.. outer.Select(n => (n.Title, Context: TestContext([n.Key], repository))).Where(n => n.Context is not null).Take(MaxHandedOver + 1)
            .Select(n => AgentTaskDraft.ForTests(n.Title, n.Context!.Value.Item3))];

        // The task's name and branch come from it, so it starts with what tells one from another: the details have the full names.
        static string Title(TestNode node, List<TestNode> failed) => failed.Count == 1
            ? "the test " + (failed[0].Parent is { } parent ? parent.Label + "." : string.Empty) + failed[0].Label
            : string.Create(CultureInfo.InvariantCulture, $"{failed.Count} failing tests in {node.Label}");

        static IEnumerable<TestNode> Outermost(TestNode node, HashSet<string> selected) =>
            selected.Contains(node.Key) ? [node] : node.Children.SelectMany(c => Outermost(c, selected));
    }
}
