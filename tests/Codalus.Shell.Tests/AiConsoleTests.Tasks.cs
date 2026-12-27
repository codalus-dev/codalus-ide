using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Ai.Mcp;
using Codalus.Workbench.Ai.Tasks;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Tests;

/// <summary>
/// The Agents window (M89, ADR 0158) with the same stand-in CLI: a task's agent in a worktree of its own, with its hooks
/// and without the IDE's tools, followed by its state, then merged as one commit, resolved, or discarded.
/// </summary>
public sealed partial class AiConsoleTests
{
    private static string Git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)} (exit code {process.ExitCode}): {error.Result}");
        return output.Trim();
    }

    /// <summary>The set-up with a solution in a repository of its own, and the Agents window open.</summary>
    private static async Task<Setup> SetUpTasksAsync(ShellFixture f, string extraAgents = "")
    {
        var setup = await SetUpAsync(f, open: false, extraAgents);
        var folder = f.CopySample("BuildAndRun");
        File.WriteAllText(Path.Combine(folder, ".gitignore"), "bin/\nobj/\n");
        Git(folder, "init", "-q", "-b", "main");
        Git(folder, "config", "user.name", "Ada Tester");
        Git(folder, "config", "user.email", "ada@example.com");
        Git(folder, "config", "commit.gpgsign", "false");
        Git(folder, "config", "core.autocrlf", "false");
        Git(folder, "add", ".");
        Git(folder, "commit", "-q", "-m", "Start");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "BuildAndRun.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.CurrentAgentTasks is not null, 60, () => $"{f.Shell.WhyAgentTasksCantRun}");
        await f.RunAsync("ai.tasks.show");
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<AgentTasksView>().Any());
        return setup with { Folder = folder };
    }

    /// <summary>New Task's form filled and started.</summary>
    private static async Task<AgentTaskItemViewModel> StartTaskAsync(ShellFixture f, string prompt)
    {
        var window = f.Shell.AgentTasksWindow;
        await window.ShowNewAsync();
        Assert.True(window.ShowsNew);
        Assert.False(window.CreateCommand.CanExecute(null)); // no prompt yet
        window.Prompt = prompt;
        Assert.Equal(("claude", "main"), (window.Agent?.Name, window.Base));
        window.CreateCommand.Execute(null);
        await ShellFixture.PumpUntil(() => !window.IsBusy && window.Items.Any(i => i.Task.Prompt == prompt), 60, () => window.Error ?? "no error");
        Assert.True(window.ShowsTask);
        Assert.Equal(prompt, window.Selected?.Task.Prompt);
        return window.Selected!;
    }

    private static string TaskScreen(AgentTaskItemViewModel item)
    {
        if (item.Session is not { } session)
        {
            return string.Empty;
        }

        lock (session.Terminal.SyncRoot)
        {
            return string.Join('\n', Enumerable.Range(0, session.Terminal.TotalRows).Select(i => session.Terminal.GetRow(i).GetText().TrimEnd()));
        }
    }

    /// <summary>A hook's command of the last start.</summary>
    private static string LastHook(Setup setup, string name)
    {
        var args = Starts(setup.Log)[^1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return JsonElement.Parse(File.ReadAllText(args[Array.IndexOf(args, "--settings") + 1].Trim('"'))).GetProperty("hooks").GetProperty(name)[0].GetProperty("hooks")[0].GetProperty("command").GetString()!;
    }

    [AvaloniaFact]
    public async Task A_task_works_in_a_worktree_says_where_it_is_and_is_merged_as_one_commit()
    {
        await using var f = ShellFixture.Create();
        var setup = await SetUpTasksAsync(f);
        var window = f.Shell.AgentTasksWindow;
        Assert.True(window.ShowsEmpty);

        var item = await StartTaskAsync(f, "Greet politely");
        var worktree = Path.Combine(setup.Folder + "-worktrees", "greet-politely");
        Assert.Equal((worktree, "agent/greet-politely", AgentTaskState.Working), (item.Task.Worktree, item.Task.Branch, item.Task.State));
        await ShellFixture.PumpUntil(() => TaskScreen(item).Contains("fake-cli ready", StringComparison.Ordinal), 60, () => $"{window.StatusText} {TaskScreen(item)}");
        Assert.Equal(worktree, item.Session!.InitialDirectory);

        // Its prompt and its hooks, not the IDE's tools: those act on this window's folder.
        var started = Assert.Single(Starts(setup.Log));
        Assert.Contains("Greet politely", started, StringComparison.Ordinal);
        Assert.Contains("--settings", started, StringComparison.Ordinal);
        Assert.DoesNotContain("--mcp-config", started, StringComparison.Ordinal);
        var hook = LastHook(setup, "UserPromptSubmit");
        var token = hook.Split('"', ' ').SkipWhile(p => p != "--agent-session").Skip(1).First(p => p.Length > 0);
        var refused = await Record.ExceptionAsync(async () =>
        {
            var call = McpBridge.CallAsync(McpBridge.SessionPipeName(Codalus.Shell.Infrastructure.SingleInstance.PipeName(f.Shell.Paths.State), token), "read_file", JsonElement.Parse("""{ "path": "README.md" }"""), TestContext.Current.CancellationToken);
            await ShellFixture.PumpUntil(() => call.IsCompleted);
            await call;
        });
        Assert.Contains("aren't available to an agent's task", refused?.Message ?? "", StringComparison.Ordinal);

        // Its state follows the hooks; Agent Changes and the status bar's agents are the window's own agents'.
        await RunHookAsync(hook, """{ "prompt": "Greet politely" }""");
        Assert.True(item.Task.Begun);
        Assert.Empty(f.Shell.AgentActivity.Running);
        Assert.Empty(f.Shell.CurrentAgentTurns!.Turns);
        await RunHookAsync(LastHook(setup, "Notification"), """{ "hook_event_name": "Notification", "notification_type": "permission_prompt", "message": "Claude needs your permission" }""");
        Assert.Equal((AgentTaskState.Waiting, "Waiting for you: Claude needs your permission"), (item.Task.State, window.StatusText));
        Assert.Contains(f.Shell.Workbench.StatusBar.GetItems(Codalus.Workbench.StatusBar.StatusBarAlignment.Right), i => i.Text.Contains("1 waiting for you", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(worktree, "Polite.cs"), "// Good day\n");
        await RunHookAsync(LastHook(setup, "Stop"), "{}");
        Assert.Equal(AgentTaskState.Ready, item.Task.State);
        await ShellFixture.PumpUntil(() => window.Changes.Count == 1);
        Assert.Equal(("Polite.cs", "Changes (1)"), (window.Changes[0].Change.Path, window.ChangesText));
        await window.OpenChangeAsync(window.Changes[0]);
        Assert.Contains(f.Shell.Layout.Documents.OfType<DiffDocument>(), d => d.ViewModel.Rows.Any(r => r.IsChange));

        // Merge: the message suggested, one commit, and nothing left of the task.
        window.MergeCommand.Execute(null);
        await ShellFixture.PumpUntil(() => window.ShowsMerge, 60, () => window.Error ?? window.Page.ToString());
        Assert.Equal(("Merge into main", "Greet politely", false), (window.MergeTitle, window.Message, window.HasConflicts));
        window.Message = "Greet politely\n\nWith a good day.";
        window.FinishMergeCommand.Execute(null);
        await ShellFixture.PumpUntil(() => window.Items.Count == 0 && !window.IsBusy, 60, () => window.Error ?? "no error");
        Assert.Equal("Greet politely\n\nWith a good day.", Git(setup.Folder, "log", "-1", "--format=%B"));
        Assert.Equal("2", Git(setup.Folder, "rev-list", "--count", "HEAD"));
        Assert.False(Directory.Exists(worktree));
        Assert.Empty(Git(setup.Folder, "branch", "--list", "agent/*"));
        Assert.True(window.ShowsEmpty);
    }

    [AvaloniaFact]
    public async Task A_conflicting_task_is_given_back_to_its_agent_and_a_stopped_one_resumes_or_is_discarded()
    {
        await using var f = ShellFixture.Create();
        var setup = await SetUpTasksAsync(f);
        var window = f.Shell.AgentTasksWindow;
        await f.Shell.Workbench.Settings.SetAsync(AgentTasks.MaxRunningSetting, 1, SettingScope.User, CancellationToken.None);
        var item = await StartTaskAsync(f, "Rewrite the readme");
        var waiting = await StartTaskAsync(f, "Something else");
        Assert.Equal((AgentTaskState.Queued, false), (waiting.Task.State, window.MergeCommand.CanExecute(null)));
        Assert.Equal(("Queued · Claude", "Queued: it starts when another task is done."), (window.StatusText, window.ConsoleHint));
        window.Selected = item;
        await ShellFixture.PumpUntil(() => Starts(setup.Log).Length == 1);
        await RunHookAsync(LastHook(setup, "UserPromptSubmit"), "{}");
        File.WriteAllText(Path.Combine(item.Task.Worktree, "README.md"), "The task's\n");
        await RunHookAsync(LastHook(setup, "Stop"), "{}");
        await ShellFixture.PumpUntil(() => waiting.Task.State == AgentTaskState.Working && Starts(setup.Log).Length == 2); // its turn came
        await f.Shell.CurrentAgentTasks!.StopAsync(waiting.Task.Id);
        File.WriteAllText(Path.Combine(setup.Folder, "README.md"), "The user's\n");
        Git(setup.Folder, "commit", "-qam", "Mine");

        window.MergeCommand.Execute(null);
        await ShellFixture.PumpUntil(() => window.ShowsMerge, 60, () => window.Error ?? window.Page.ToString());
        Assert.Equal(["README.md"], window.Conflicts);
        Assert.Equal(("Ask Claude to Resolve Them", "Merge and Resolve Here"), (window.AskAgentText, window.FinishMergeText));
        window.AskAgentCommand.Execute(null);
        await ShellFixture.PumpUntil(() => Starts(setup.Log).Length == 3);
        Assert.Contains($"--resume {item.Task.Session} Merge the branch main into this branch", Starts(setup.Log)[2].Replace("\"", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(AgentTaskState.Working, item.Task.State);

        // Stop, then Resume goes on in the conversation, waiting for the user.
        window.StopCommand.Execute(null);
        await ShellFixture.PumpUntil(() => item.Task.State == AgentTaskState.Stopped && window.ResumeCommand.CanExecute(null));
        window.ResumeCommand.Execute(null);
        await ShellFixture.PumpUntil(() => Starts(setup.Log).Length == 4 && item.IsAlive);
        Assert.Equal(AgentTaskState.Ready, item.Task.State);
        Assert.False(window.ResumeCommand.CanExecute(null));

        // Discard asks, with what goes.
        window.DiscardCommand.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        Assert.Contains("the 1 file it changed", f.Shell.Dialogs.Message, StringComparison.Ordinal);
        f.Shell.Dialogs.Buttons.Single(b => b.Label == "Discard").Command.Execute(null);
        await ShellFixture.PumpUntil(() => window.Items.Count == 1, 60, () => window.Error ?? "no error");
        Assert.False(Directory.Exists(item.Task.Worktree));
        Assert.Equal(waiting, window.Selected);

        // AI off: the tasks are kept, and nothing of them runs.
        await f.Shell.Workbench.Settings.SetAsync(Codalus.Workbench.Ai.AiService.EnabledSetting, false, SettingScope.User, CancellationToken.None);
        await ShellFixture.PumpUntil(() => f.Shell.CurrentAgentTasks is null && window.HasNotice && window.Items.Count == 0);
        await f.Shell.Workbench.Settings.SetAsync(Codalus.Workbench.Ai.AiService.EnabledSetting, true, SettingScope.User, CancellationToken.None);
        await ShellFixture.PumpUntil(() => window.Items.Count == 1);
        Assert.Equal(AgentTaskState.Stopped, window.Items[0].Task.State);
    }

    [AvaloniaFact]
    public async Task The_agents_window_fits_a_narrow_pane()
    {
        await using var f = ShellFixture.Create();
        await SetUpTasksAsync(f);
        var item = await StartTaskAsync(f, "Greet politely");
        var view = f.Window.GetVisualDescendants().OfType<AgentTasksView>().First();
        T Named<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

        f.Window.Width = 1600;
        await ShellFixture.PumpUntil(() => view.Bounds.Width >= 860 && Named<ListBox>("ChangeList").IsEffectivelyVisible);
        Assert.False(Named<Codalus.Shell.Controls.SegmentedControl>("Switch").IsVisible);
        f.Window.Width = 640;
        var change = Named<Codalus.Shell.Controls.SegmentedControl>("Switch");
        await ShellFixture.PumpUntil(() => view.Bounds.Width < 860 && change.IsVisible && !Named<ListBox>("ChangeList").IsEffectivelyVisible);
        change.SelectedIndex = 1;
        await ShellFixture.PumpUntil(() => Named<ListBox>("ChangeList").IsEffectivelyVisible && !view.Terminal.IsEffectivelyVisible);
        Assert.NotNull(item);

        // Too narrow and low for New Task's rows, the form scrolls instead of drawing them over each other and the
        // toolbar; its button comes into view with the focus.
        await f.Shell.AgentTasksWindow.ShowNewAsync();
        f.Shell.AgentTasksWindow.Prompt = "Greet";
        var start = Named<Button>("CreateButton");
        var form = Named<ScrollViewer>("NewForm");
        var prompt = Named<TextBox>("PromptBox");
        double Top(Control c) => c.TranslatePoint(new Point(0, 0), view)!.Value.Y;
        await ShellFixture.PumpUntil(() => form.Extent.Height > form.Viewport.Height + 1, 20, () => $"the form is {form.Extent.Height} high in {form.Viewport.Height}");
        Assert.True(view.Bounds.Height < 300, $"the pane is {view.Bounds.Height} high");
        Assert.True(prompt.Bounds.Height >= prompt.MinHeight);
        Assert.True(Top(prompt) + prompt.Bounds.Height <= Top(start));
        start.Focus();
        await ShellFixture.PumpUntil(() => Top(start) >= Top(form) && Top(start) + start.Bounds.Height <= view.Bounds.Height, 20, () => $"the button is at {Top(start)} in {view.Bounds.Height}");
        Assert.True(Named<ListBox>("TaskList").TranslatePoint(new Point(0, 0), view)!.Value.X < start.TranslatePoint(new Point(0, 0), view)!.Value.X);
        Assert.InRange(Named<ListBox>("TaskList").Bounds.Width, 100, view.Bounds.Width / 2);

        // With the height for them, all rows show.
        f.Window.Height = 1400;
        await ShellFixture.PumpUntil(() => form.Extent.Height <= form.Viewport.Height + 1 && Top(start) + start.Bounds.Height <= view.Bounds.Height, 20, () => $"the form is {form.Extent.Height} high in {form.Viewport.Height}");
    }

    [AvaloniaFact]
    public async Task A_task_that_ends_behind_another_tab_says_so_and_Show_brings_it_up()
    {
        await using var f = ShellFixture.Create();
        var setup = await SetUpTasksAsync(f);
        var window = f.Shell.AgentTasksWindow;
        var item = await StartTaskAsync(f, "Greet politely");
        await ShellFixture.PumpUntil(() => Starts(setup.Log).Length == 1);
        await RunHookAsync(LastHook(setup, "UserPromptSubmit"), "{}");
        await RunHookAsync(LastHook(setup, "Stop"), "{}");
        Assert.Equal(AgentTaskState.Ready, item.Task.State);
        Assert.DoesNotContain(f.Shell.Workbench.Notifications.Items, n => n.Message.StartsWith("Agent task", StringComparison.Ordinal)); // it's in front of the user

        await RunHookAsync(LastHook(setup, "UserPromptSubmit"), "{}");
        await f.RunAsync("workbench.view.errorList");
        await ShellFixture.PumpUntil(() => !window.IsShown);
        await RunHookAsync(LastHook(setup, "Stop"), "{}");
        var note = Assert.Single(f.Shell.Workbench.Notifications.Items, n => n.Message == "Agent task ready to review: Greet politely");
        f.Shell.Workbench.Notifications.Choose(note, "Show");
        await ShellFixture.PumpUntil(() => window.IsShown && window.Selected == item);
    }
}
