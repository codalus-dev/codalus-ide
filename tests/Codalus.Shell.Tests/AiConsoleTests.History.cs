using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Codalus.Shell.Editor;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Ai.History;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Tests;

/// <summary>
/// Agent History (M92, ADR 0160) with the same stand-in CLI: a console's session kept with its prompt, steps and changes,
/// opened from its commit's details, from a line and from blame, resumed and deleted; and a task of the Agents window's.
/// </summary>
public sealed partial class AiConsoleTests
{
    private static string ToolHook(string name, string tool, string field, string value) =>
        $$"""{ "hook_event_name": "{{name}}", "tool_name": "{{tool}}", "tool_input": { "{{field}}": {{JsonSerializer.Serialize(value)}} } }""";

    [AvaloniaFact]
    public async Task A_consoles_session_is_kept_and_its_commit_its_line_and_blame_open_it()
    {
        await using var f = ShellFixture.Create();
        var setup = await SetUpTasksAsync(f);
        await f.RunAsync("ai.console.show");
        var tab = await ShownAsync(f);
        var readme = Path.Combine(setup.Folder, "README.md");
        await RunHookAsync(LastHook(setup, "UserPromptSubmit"), """{ "prompt": "Say what it is for\nin one line. password=hunter2secret" }""");
        await RunHookAsync(LastHook(setup, "PreToolUse"), ToolHook("PreToolUse", "Read", "file_path", readme));
        await RunHookAsync(LastHook(setup, "PostToolUse"), ToolHook("PostToolUse", "Read", "file_path", readme));
        await RunHookAsync(LastHook(setup, "PreToolUse"), ToolHook("PreToolUse", "Bash", "command", "dotnet test"));
        File.WriteAllText(readme, "# Build and run\n\nA sample that greets people politely.\n");
        await RunHookAsync(LastHook(setup, "Stop"), "{}");

        // The window: the session, its prompt without the secret, the file and the steps, closed.
        await f.RunAsync("ai.history.show");
        var window = f.Shell.AgentHistory;
        await ShellFixture.PumpUntil(() => window.Sessions.Count == 1 && f.Window.GetVisualDescendants().OfType<AgentHistoryView>().Any());
        Assert.Equal("Say what it is for", window.Sessions[0].Title);
        Assert.Equal([AgentHistoryRowKind.Prompt, AgentHistoryRowKind.File, AgentHistoryRowKind.Steps], window.Rows.Select(r => r.Kind));
        Assert.DoesNotContain("hunter2secret", window.Rows[0].Label, StringComparison.Ordinal);
        Assert.Equal("2 steps · Read 1 · Ran 1", window.Rows[2].Label);
        var rows = f.Window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "RowList");
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "SessionList").IsKeyboardFocusWithin);
        window.SelectedRow = window.Rows[2];
        rows.ContainerFromIndex(2)!.Focus();
        f.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal(["README.md", "dotnet test"], window.Rows.Where(r => r.Kind == AgentHistoryRowKind.Step).Select(r => r.Label));
        Assert.Equal(AgentHistoryRowKind.Steps, window.SelectedRow?.Kind); // still there, to close them
        await ShellFixture.PumpUntil(() => rows.IsKeyboardFocusWithin);
        f.Window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
        Assert.Equal(3, window.Rows.Count);

        // Its file, before and after the turn.
        window.SelectedRow = window.Rows[1];
        await window.OpenAsync();
        var diff = f.Shell.Layout.Documents.OfType<DiffDocument>().Single();
        Assert.Contains(diff.ViewModel.Rows, r => r.IsChange);

        // The commit, made in the IDE with the line that names the session; its details lead back.
        await f.Shell.Workbench.Settings.SetAsync(AgentHistory.CommitLineSetting, true, SettingScope.User, CancellationToken.None);
        f.Shell.GitChanges.Message = "Say what it is for";
        await f.Shell.GitChanges.CommitAsync(all: true);
        var session = window.Sessions[0].Session;
        Assert.Equal($"Say what it is for\n\nAgent-Session: {session.Id} (Claude)", Git(setup.Folder, "log", "-1", "--format=%B"));
        await ShellFixture.PumpUntil(() => window.Rows.Any(r => r.Kind == AgentHistoryRowKind.Commit), 60);
        Assert.Equal("check", window.Sessions[0].Icon);
        window.SelectedRow = window.Rows.Single(r => r.Kind == AgentHistoryRowKind.Commit);
        await window.OpenAsync();
        var commit = f.Shell.Layout.Documents.OfType<GitCommitDocument>().Single().ViewModel;
        await ShellFixture.PumpUntil(() => commit.HasAgentLinks);
        Assert.Equal("Say what it is for", Assert.Single(commit.AgentLinks).Text);
        window.SelectedRow = null;
        commit.AgentLinks[0].ShowCommand.Execute(null);
        Assert.Equal(AgentHistoryRowKind.Prompt, window.SelectedRow?.Kind);

        // Blame marks the agent's lines, and a click opens the turn; the command does it for the caret's line.
        await f.Shell.OpenFileAsync(readme);
        var editor = f.Shell.Editors.Single(e => e.Model.Path == readme);
        await ShellFixture.PumpUntil(() => editor.Controller is not null);
        await f.RunAsync("git.toggleBlame");
        var controller = editor.Controller!;
        await ShellFixture.PumpUntil(() => controller.Blame is { Agents.Count: > 0 });
        var first = controller.Blame!.Agents.Keys.First();
        var range = controller.Blame.Ranges.Single(r => r.StartLine == first);
        Assert.Contains("Claude", BlameMargin.Tip(range, controller.Blame.Agents[first]), StringComparison.Ordinal);
        window.SelectedRow = null;
        Assert.True(controller.Blame.Click(first));
        Assert.Equal(AgentHistoryRowKind.Prompt, window.SelectedRow?.Kind);
        window.SelectedRow = null;
        f.Shell.Layout.OpenDocument(editor, focus: true);
        controller.Editor.TextArea.Caret.Line = 3;
        await f.RunAsync("ai.history.showForLine");
        await ShellFixture.PumpUntil(() => window.SelectedRow is not null, 5, () => $"{f.Shell.ActiveEditor?.Model.Path} line {controller.Editor.TextArea.Caret.Line}, status '{f.Shell.StatusBar.Message}', agents {string.Join(", ", controller.Blame.Agents.Keys)}");
        Assert.Equal(AgentHistoryRowKind.Prompt, window.SelectedRow?.Kind);

        // Resume: the open console, and once it's closed a new one with the conversation.
        Assert.True(window.ResumeCommand.CanExecute(null));
        window.ResumeCommand.Execute(null);
        Assert.Same(tab, Assert.Single(f.Shell.AiConsole.Tabs));
        f.Shell.KillAiConsole(tab);
        window.ResumeCommand.Execute(null);
        await ShownAsync(f);
        Assert.Contains("--resume " + session.Conversation, Starts(setup.Log)[^1], StringComparison.Ordinal);
        await RunHookAsync(LastHook(setup, "UserPromptSubmit"), """{ "prompt": "And shorter" }""");
        await RunHookAsync(LastHook(setup, "Stop"), "{}");
        await ShellFixture.PumpUntil(() => window.Sessions is [{ Session.Turns.Count: 2 }]);

        // Deleted, after asking.
        window.DeleteCommand.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        f.Shell.Dialogs.Buttons.Single(b => b.Label == "Cancel").Command.Execute(null);
        await ShellFixture.PumpUntil(() => !f.Shell.Dialogs.IsOpen);
        Assert.Single(window.Sessions);
        window.DeleteCommand.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        f.Shell.Dialogs.Buttons.Single(b => b.Label == "Delete").Command.Execute(null);
        await ShellFixture.PumpUntil(() => window.HasMessage && window.Sessions.Count == 0 && controller.Blame.Agents.Count == 0);

        // Turned off: the window says so.
        await f.Shell.Workbench.Settings.SetAsync(AgentHistory.EnabledSetting, false, SettingScope.User, CancellationToken.None);
        await ShellFixture.PumpUntil(() => window.Message?.Contains("turned off", StringComparison.Ordinal) == true);
    }

    [AvaloniaFact]
    public async Task A_tasks_turns_are_kept_as_the_repositorys_files_and_its_merge_is_linked()
    {
        await using var f = ShellFixture.Create();
        var setup = await SetUpTasksAsync(f);
        var item = await StartTaskAsync(f, "Greet politely");
        var tasks = f.Shell.AgentTasksWindow;
        await ShellFixture.PumpUntil(() => TaskScreen(item).Contains("fake-cli ready", StringComparison.Ordinal), 60);
        var file = Path.Combine(item.Task.Worktree, "README.md");
        await RunHookAsync(LastHook(setup, "UserPromptSubmit"), """{ "prompt": "Greet politely" }""");
        await RunHookAsync(LastHook(setup, "PreToolUse"), ToolHook("PreToolUse", "Edit", "file_path", file));
        File.WriteAllText(file, "Have a good day, everybody\n");
        await RunHookAsync(LastHook(setup, "Stop"), "{}");
        var window = f.Shell.AgentHistory;
        await ShellFixture.PumpUntil(() => window.Sessions.Count == 1, 60);
        var turn = Assert.Single(window.Sessions[0].Session.Turns);
        Assert.Equal(["README.md"], turn.Files.Select(x => x.Path));
        Assert.Equal((AgentStepKind.Edit, "README.md"), (turn.Steps[0].Kind, turn.Steps[0].Target));

        tasks.MergeCommand.Execute(null);
        await ShellFixture.PumpUntil(() => tasks.ShowsMerge, 60, () => tasks.Error ?? tasks.Page.ToString());
        tasks.FinishMergeCommand.Execute(null);
        await ShellFixture.PumpUntil(() => tasks.Items.Count == 0 && !tasks.IsBusy, 60, () => tasks.Error ?? "no error");
        Assert.DoesNotContain("Agent-Session", Git(setup.Folder, "log", "-1", "--format=%B"), StringComparison.Ordinal); // off by default
        var head = Git(setup.Folder, "rev-parse", "HEAD");
        await ShellFixture.PumpUntil(() => f.Shell.CurrentAgentHistory!.OfCommit(head).Count == 1, 60);
    }
}
