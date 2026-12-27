using System.Text.Json;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Ai.Tasks;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// M89's smoke step (ADR 0158): two tasks in worktrees of their own beside the solution's repository, each with a
/// stand-in <c>claude</c> that writes a file and waits; their states are played by the step. Both are discarded.
/// Before them, M95's (ADR 0161): the Task List's TODOs handed over as new tasks.
/// </summary>
internal sealed partial class SmokeTest
{
    private async Task HandTodosOverAsync(AgentTasksViewModel agents)
    {
        var before = await File.ReadAllTextAsync(Greeter).ConfigureAwait(true);
        try
        {
            var end = before.LastIndexOf('}');
            await File.WriteAllTextAsync(Greeter, before[..end] + "\n    // TODO: greet people in their own language\n\n    // TODO: say goodbye too\n" + before[end..]).ConfigureAwait(true);
            await OpenAsync(Greeter).ConfigureAwait(true);
            await WaitAsync(() => shell.ActiveEditor?.Model.Text.Text.Contains("say goodbye too", StringComparison.Ordinal) == true, "the editor has the TODOs").ConfigureAwait(true);
            await shell.TaskList.RefreshAsync().ConfigureAwait(true);
            shell.TaskList.SelectedRows = [.. shell.TaskList.Rows.Where(r => r.Path == Greeter && r.Token == "TODO")];
            Check(shell.TaskList.SelectedRows.Count == 2, $"the Task List has the TODOs ({shell.TaskList.SelectedRows.Count})");
            await shell.HandToAgentAsync(TaskListViewModel.ToolWindowId).ConfigureAwait(true);
            await WaitAsync(() => agents is { ShowsNew: true, Drafts.Count: 2, Items.Count: 0, Base: not null }, () => $"New Task has them both, and none is started ({agents.Drafts.Count}, {agents.Items.Count})").ConfigureAwait(true);
            await SettleAsync().ConfigureAwait(true);
            await WebsiteScreenshotAsync("smoke-test-hand-to-agent.png", AgentTasksViewModel.ToolWindowId, 0.4, wide: true).ConfigureAwait(true);
        }
        finally
        {
            agents.CancelCommand.Execute(null);
            shell.TaskList.SelectedRows = [];
            await File.WriteAllTextAsync(Greeter, before).ConfigureAwait(true);
        }
    }

    private async Task AgentTasksStepAsync()
    {
        const string Farewell = "Add a farewell to Greeter", Names = "Greet an empty name politely";
        var settings = shell.Workbench.Settings;
        var bin = Path.Combine(Work, "task-stand-ins");
        Directory.CreateDirectory(bin);
        var cli = Path.Combine(bin, OperatingSystem.IsWindows() ? "claude.cmd" : "claude");
        string[] says = ["  Read    src/Greetings/Greeter.cs", "  Write   src/Greetings/Farewell.cs", "", "  Farewell.For(name) says goodbye as Greeter says hello.", "  The solution builds and its tests pass."];
        await File.WriteAllTextAsync(cli, OperatingSystem.IsWindows()
            ? "@echo off\r\necho namespace Greetings; public static class Farewell { public static string For(string name) =^> \"Goodbye, \" + name; }> src\\Greetings\\Farewell.cs\r\n" + string.Concat(says.Select(s => s.Length == 0 ? "echo.\r\n" : "echo " + s + "\r\n")) + "set /p line=\r\n"
            : "#!/bin/sh\nprintf 'namespace Greetings;\\n\\npublic static class Farewell\\n{\\n    public static string For(string name) => $\"Goodbye, {name}!\";\\n}\\n' > src/Greetings/Farewell.cs\n" + string.Concat(says.Select(s => $"echo '{s}'\n")) + "read -r line\n").ConfigureAwait(true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var agents = shell.AgentTasksWindow;
        try
        {
            shell.AgentSearchPath = bin;
            await settings.SetAsync(Workbench.Ai.AiService.EnabledSetting, true, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            using (var connected = JsonDocument.Parse("""{ "claude": { "command": "npx", "args": ["-y", "@agentclientprotocol/claude-agent-acp@0.94.0"], "template": "claude@0.94.0" } }"""))
            {
                await settings.SetAsync(Workbench.Ai.Acp.AcpAgents.AgentsSetting, connected.RootElement.Clone(), SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            }

            await WaitAsync(() => shell.CurrentAgentTasks is not null, () => $"the repository can have tasks ({shell.WhyAgentTasksCantRun})", 60).ConfigureAwait(true);
            shell.Layout.CloseToolWindow(AiChatViewModel.ToolWindowId);
            await shell.Workbench.Commands.ExecuteAsync("ai.tasks.show", [], CancellationToken.None).ConfigureAwait(true);
            await WaitAsync(() => window.GetVisualDescendants().OfType<AgentTasksView>().Any(v => v.IsEffectivelyVisible), "the Agents window opens").ConfigureAwait(true);

            await HandTodosOverAsync(agents).ConfigureAwait(true);
            foreach (var prompt in new[] { Farewell, Names })
            {
                await agents.ShowNewAsync().ConfigureAwait(true);
                agents.Prompt = prompt;
                agents.CreateCommand.Execute(null);
                await WaitAsync(() => !agents.IsBusy && agents.Items.Any(i => i.Task.Prompt == prompt && i.Session?.Terminal.ScreenText().Contains("tests pass", StringComparison.Ordinal) == true), () => $"the task's agent runs ({agents.Error})", 60).ConfigureAwait(true);
            }

            var done = agents.Items.Single(i => i.Task.Prompt == Farewell);
            var other = agents.Items.Single(i => i.Task.Prompt == Names);
            Check(Directory.Exists(done.Task.Worktree) && Directory.Exists(other.Task.Worktree) && done.Task.Worktree != other.Task.Worktree, "each task has a folder of its own");
            Check(!File.Exists(Path.Combine(_folder, "src", "Greetings", "Farewell.cs")), "the open folder isn't touched");
            var tasks = shell.CurrentAgentTasks!;
            tasks.Report(done.Task.Id, AgentTaskReport.Began);
            tasks.Report(done.Task.Id, AgentTaskReport.Ended);
            tasks.Report(other.Task.Id, AgentTaskReport.Began);
            Check((done.Task.State, other.Task.State) == (AgentTaskState.Ready, AgentTaskState.Working), $"one is ready while the other works ({done.Task.State}, {other.Task.State})");
            agents.Selected = done;
            await WaitAsync(() => agents.Changes.Any(c => c.Change.Path == "src/Greetings/Farewell.cs"), () => $"its changes are listed ({string.Join(", ", agents.Changes.Select(c => c.Change.Path))})").ConfigureAwait(true);
            await agents.OpenChangeAsync(agents.Changes.Single(c => c.Change.Path == "src/Greetings/Farewell.cs")).ConfigureAwait(true);
            await WaitAsync(() => shell.Layout.ActiveDocument is DiffDocument { ViewModel.IsLoading: false }, "a change opens as a diff").ConfigureAwait(true);
            await SettleAsync().ConfigureAwait(true);
            await WebsiteScreenshotAsync("smoke-test-agent-tasks.png", AgentTasksViewModel.ToolWindowId, 0.4, wide: true).ConfigureAwait(true);

            agents.MergeCommand.Execute(null);
            await WaitAsync(() => agents.ShowsMerge, () => $"Merge asks for the message ({agents.Error})", 30).ConfigureAwait(true);
            Check(agents.Message == Farewell && !agents.HasConflicts, $"the message is suggested ({agents.Message})");
            agents.CancelCommand.Execute(null);
        }
        finally
        {
            shell.Layout.CloseDocuments([.. shell.Layout.Documents.OfType<DiffDocument>()]);
            if (shell.CurrentAgentTasks is { } tasks)
            {
                foreach (var item in agents.Items.ToList())
                {
                    await tasks.StopAsync(item.Task.Id).ConfigureAwait(true);
                    await tasks.RemoveAsync(item.Task.Id, null, CancellationToken.None).ConfigureAwait(true);
                }
            }

            shell.AgentSearchPath = null;
            await settings.SetAsync(Workbench.Ai.Acp.AcpAgents.AgentsSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(Workbench.Ai.AiService.EnabledSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            shell.Layout.CloseToolWindow(AgentTasksViewModel.ToolWindowId);
        }

        Check(!Directory.Exists(_folder + "-worktrees") || Directory.GetDirectories(_folder + "-worktrees").Length == 0, "discarded tasks leave no folder");
    }
}
