using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Plugins.Protocol;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>
/// Hand to Agent (M95, ADR 0161) with the same stand-in CLI: TODOs, failed tests and issues fill New Task's form, one
/// task each, and nothing starts before the user says so.
/// </summary>
public sealed partial class AiConsoleTests
{
    [AvaloniaFact]
    public async Task Todos_and_issues_fill_new_task_and_start_together()
    {
        await using var f = ShellFixture.Create();
        Assert.False(HandToAgentActions.IsAvailable); // AI is off: no window offers it
        var setup = await SetUpTasksAsync(f);
        Assert.True(HandToAgentActions.IsAvailable);
        var window = f.Shell.AgentTasksWindow;
        var file = Path.Combine(setup.Folder, "src", "Greetings", "Greeter.cs");
        var text = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(file, "// TODO: greet in French\n" + text + "\n// HACK: remove the pause\n", TestContext.Current.CancellationToken);

        // Nothing selected says what to select, and leaves the window as it is.
        await f.Shell.HandToAgentAsync(TaskListViewModel.ToolWindowId);
        Assert.StartsWith("Nothing to hand over", f.Shell.StatusBar.Message, StringComparison.Ordinal);
        Assert.False(window.ShowsNew);

        // The Task List's rows, one draft each, beside what the user had typed.
        await window.ShowNewAsync();
        window.Prompt = "Mine";
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Progress is { Completed: true }, 120); // it lists the projects' files (Linux CI, run 52548631190)
        await f.Shell.TaskList.RefreshAsync();
        var rows = f.Shell.TaskList.Rows.Where(r => r.Path == file).ToList();
        Assert.Equal(["TODO", "HACK"], rows.Select(r => r.Token));
        f.Shell.TaskList.SelectedRows = rows;
        Assert.Equal(["Go To", "Hand to Agent…"], Headers(new TaskListView { DataContext = f.Shell.TaskList }.MenuItems()));
        await f.Shell.HandToAgentAsync(TaskListViewModel.ToolWindowId);
        Assert.True(window.ShowsNew);
        Assert.Equal(["Mine", "TODO: greet in French", "HACK: remove the pause"], window.Drafts.Select(d => d.Title));
        Assert.Equal("Start 3 Tasks", window.StartText);
        Assert.StartsWith("TODO: greet in French\n\nThis comment is at src/Greetings/Greeter.cs:1.", window.Prompt, StringComparison.Ordinal);
        Assert.Empty(window.Items); // nothing starts by itself
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<AgentTasksView>().Any(v => v.DraftPane.IsEffectivelyVisible));

        // An edited one stays edited when it's handed over again, and isn't there twice.
        window.Prompt = "TODO: greet in Greek";
        await f.Shell.HandToAgentAsync(TaskListViewModel.ToolWindowId);
        Assert.Equal(["Mine", "TODO: greet in Greek", "HACK: remove the pause"], window.Drafts.Select(d => d.Title));

        // One is left out; Cancel drops what was handed over and keeps what was typed.
        window.SelectedDraft = window.Drafts[2];
        window.RemoveDraftCommand.Execute(null);
        Assert.Equal("TODO: greet in Greek", window.SelectedDraft?.Title);
        window.CancelCommand.Execute(null);
        Assert.False(window.ShowsNew);
        Assert.Equal((false, "Mine"), (window.HasDrafts, window.Prompt));
        window.Prompt = "";

        // The caret's line in the editor, whose comment needn't be saved.
        await f.Shell.OpenFileAsync(file);
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Controller is not null, 20);
        f.Shell.ActiveEditor!.Controller!.Editor.CaretOffset = 3;
        await f.Shell.HandToAgentAsync("editor");
        Assert.Equal((false, "Start"), (window.HasDrafts, window.StartText));
        Assert.StartsWith("TODO: greet in French", window.Prompt, StringComparison.Ordinal);

        // An issue with its text; both start, and the merge of each suggests what it was, not the whole prompt.
        f.Shell.WorkItems.SelectedRows = [new WorkItemRow(new WorkItemDto("12", "Greeter is rude", "#12", "https://example.com/12", "open", null, null, "It says Hey."))];
        await f.Shell.HandToAgentAsync(WorkItemsViewModel.ToolWindowId);
        Assert.Contains("<description>\nIt says Hey.\n</description>", window.Prompt, StringComparison.Ordinal);
        window.CreateCommand.Execute(null);
        await ShellFixture.PumpUntil(() => !window.IsBusy && window.Items.Count == 2, 60, () => window.Error ?? "no error");
        Assert.True(window.ShowsTask);
        Assert.Equal(["Greeter is rude (#12)", "greet in French"], window.Items.Select(i => i.Task.SuggestedMessage()).Order(StringComparer.Ordinal));
        Assert.Equal("", window.Prompt);
        Assert.StartsWith("TODO: greet in French", window.Selected?.Task.Prompt, StringComparison.Ordinal);

        // A file the AI boundary excludes isn't handed over.
        await File.WriteAllTextAsync(Path.Combine(setup.Folder, ".codalusignore"), "src/Greetings/Greeter.cs\n", TestContext.Current.CancellationToken);
        await f.Shell.HandToAgentAsync(TaskListViewModel.ToolWindowId);
        Assert.Contains("Greeter.cs isn't sent to an agent", f.Shell.StatusBar.Message, StringComparison.Ordinal);
        Assert.False(window.ShowsNew);
    }
}
