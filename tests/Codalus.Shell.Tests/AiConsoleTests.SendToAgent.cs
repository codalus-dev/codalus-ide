using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Debugging;
using Codalus.Diagnostics.Protocol;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Debugging;
using Codalus.Workbench.Diagnostics;
using Codalus.Workbench.Settings;
using Codalus.Workbench.Testing;

namespace Codalus.Shell.Tests;

/// <summary>
/// Send to Agent (M90, ADR 0159) with the same stand-in CLI: each window's problem typed into the prompt as a reference,
/// not sent, whose details the agent reads with the IDE's tool get_context; the text itself for a CLI without the tools,
/// and for AI Chat.
/// </summary>
public sealed partial class AiConsoleTests
{
    private static async Task<string> ContextAsync(ShellFixture f, string id)
    {
        using var args = JsonDocument.Parse($$"""{ "id": "{{id}}" }""");
        var result = await f.Shell.IdeToolAsync("get_context", args.RootElement, "Claude", CancellationToken.None);
        Assert.False(result.IsError, result.Text);
        return result.Text.ReplaceLineEndings("\n");
    }

    /// <summary>
    /// The screen without its line breaks: a prompt longer than the console's width wraps. All of it is there, as it's
    /// typed once the console has its size.
    /// </summary>
    private static string Unwrapped(AiConsoleTabViewModel tab) => Screen(tab).Replace("\n", "", StringComparison.Ordinal);

    private static async Task<AiConsoleTabViewModel> TypedAsync(ShellFixture f, string text)
    {
        var tab = await ShownAsync(f);
        await ShellFixture.PumpUntil(() => Unwrapped(tab).Contains(text, StringComparison.Ordinal), 20, () => $"{f.Shell.StatusBar.Message} | {Screen(tab)}");
        return tab;
    }

    private static List<string?> Headers(IEnumerable<Control> items) => [.. items.OfType<MenuItem>().Select(i => i.Header?.ToString())];

    [AvaloniaFact]
    public async Task Send_to_agent_types_a_reference_and_get_context_answers_with_the_details()
    {
        await using var f = ShellFixture.Create();
        var setup = await SetUpAsync(f);
        var file = Path.Combine(setup.Folder, "src", "Greetings", "Greeter.cs");

        // The Error List: the problem with the code around it.
        var row = new ErrorListRow("error", "CS0103", "The name 'x' does not exist", "Greetings", "Greeter.cs", 3, 5, file, new Position(2, 4));
        f.Shell.ErrorList.SelectedRow = row;
        Assert.Contains("Send to Agent", Headers(new ErrorListView { DataContext = f.Shell.ErrorList }.MenuItems(f.Shell.ErrorList, row)));
        await f.Shell.SendToAgentAsync(ErrorListViewModel.ToolWindowId);
        var tab = await TypedAsync(f, "Fix this problem: error CS0103 at src/Greetings/Greeter.cs:3: The name 'x' does not exist (details: the IDE's tool get_context, id ctx-1)");
        Assert.True(tab.IdeTools);
        Assert.DoesNotContain("got:", Screen(tab), StringComparison.Ordinal); // typed, for the user to edit and send
        var text = await ContextAsync(f, "ctx-1");
        Assert.Contains("At: src/Greetings/Greeter.cs:3\n", text, StringComparison.Ordinal);
        Assert.Contains(">     3  " + (await File.ReadAllLinesAsync(file, TestContext.Current.CancellationToken))[2], text, StringComparison.Ordinal);
        tab.Session!.Write("\r");

        // A file the AI boundary excludes: nothing is typed.
        await File.WriteAllTextAsync(Path.Combine(setup.Folder, ".codalusignore"), "src/Greetings/Greeter.cs\n", TestContext.Current.CancellationToken);
        await f.Shell.SendToAgentAsync(ErrorListViewModel.ToolWindowId);
        await ShellFixture.PumpUntil(() => f.Shell.StatusBar.Message?.Contains("Greeter.cs isn't sent to an agent", StringComparison.Ordinal) == true, 20, () => f.Shell.StatusBar.Message ?? "(no message)");
        Assert.Contains("There is no context 'ctx-2'", await ContextAsync(f, "ctx-2"), StringComparison.Ordinal);

        // Find Results: every result shown, without the excluded file's. The solution's search looks in the projects that
        // are loaded, so it waits for the file's.
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Values.Any(p => p.Items.Any(i => i.Path == file)), 60, () => $"{f.Shell.Solutions.Projects.Count} projects loaded");
        var find = f.Shell.FindReplace;
        f.Shell.FindInFiles();
        find.Query = "Greet";
        await find.FindAllAsync();
        await ShellFixture.PumpUntil(() => !f.Shell.FindResults.CurrentPage.IsSearching && f.Shell.FindResults.CurrentPage.HasMatches, 30);
        var matches = f.Shell.FindResults.CurrentPage.ShownMatches;
        Assert.Contains(matches, m => m.Path == file);
        await f.Shell.SendToAgentAsync(FindResultsViewModel.ToolWindowId);
        await TypedAsync(f, "id ctx-2)");
        text = await ContextAsync(f, "ctx-2");
        Assert.DoesNotContain("Greeter.cs:", text, StringComparison.Ordinal);
        Assert.Contains($"{matches.Count(m => m.Path == file)} of them in files excluded from AI", text, StringComparison.Ordinal);
        tab.Session.Write("\r");

        // The Output window: its channel's last lines without the colors, or what is selected.
        var channel = f.Shell.Workbench.Output.GetOrCreate("codalus.test", "Contoso");
        channel.AppendLine("\u001b[31mBoom\u001b[0m Password=hunter2hunter2");
        await ShellFixture.PumpUntil(() => f.Shell.Output.Channels.Contains(channel));
        f.Shell.Output.Selected = channel;
        await f.Shell.SendToAgentAsync(BuiltIns.OutputWindow);
        await TypedAsync(f, "Contoso output (details: ");
        Assert.StartsWith("Contoso output\n\nBoom Password=", await ContextAsync(f, "ctx-3"), StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", await ContextAsync(f, "ctx-3"), StringComparison.Ordinal);
        f.Shell.Output.SelectedText = () => "just this";
        await f.Shell.SendToAgentAsync(BuiltIns.OutputWindow);
        Assert.Equal("Contoso output\n\njust this", await ContextAsync(f, "ctx-4"));
        f.Shell.Output.SelectedText = null;

        // Nothing selected says what to select.
        await f.Shell.SendToAgentAsync(RequestsViewModel.ToolWindowId);
        Assert.StartsWith("Nothing to send", f.Shell.StatusBar.Message, StringComparison.Ordinal);

        // A request, with its commands.
        var monitor = new RequestMonitor(new DiagnosticsService(() => null), "r1", DiagnosticsTarget.Process(4242));
        f.Shell.Requests.Attach(new RequestTarget("Contoso", 4242, "/src/Contoso.csproj", RequestTarget.Run, "http://127.0.0.1:5174"), monitor);
        monitor.OnRequests([new AppRequest("a", DateTimeOffset.UtcNow, "GET", "/orders", null, 500, 1200, [new AppCommand(1, 900, "SELECT * FROM Orders", "main", "Microsoft.EntityFrameworkCore", 7)], [], [])]);
        await ShellFixture.PumpUntil(() => f.Shell.Requests.Rows.Count == 1, 10);
        f.Shell.Requests.Selected = f.Shell.Requests.Rows[0];
        Assert.Equal(["Go to Endpoint", "Copy as .http", "Copy", "Send to Agent"], Headers(new RequestsView { DataContext = f.Shell.Requests }.MenuItems()));
        await f.Shell.SendToAgentAsync(RequestsViewModel.ToolWindowId);
        Assert.Contains("SELECT * FROM Orders", await ContextAsync(f, "ctx-5"), StringComparison.Ordinal);

        // Another workspace forgets what was sent.
        await f.Shell.CloseSolutionAsync();
        await ShellFixture.PumpUntil(() => f.Shell.SentContexts.Describe("ctx-1").Contains("sent nothing", StringComparison.Ordinal), 20);
    }

    [AvaloniaFact]
    public async Task Send_to_agent_types_the_text_for_a_cli_without_the_tools_and_for_ai_chat()
    {
        await using var f = ShellFixture.Create();
        Assert.False(SendToAgentActions.IsAvailable); // AI is off: no window offers it
        Assert.False(AiUi.Current.CanSendToAgent);
        var setup = await SetUpAsync(f, extraAgents: """, "mine": { "command": "mine-acp", "console": { "command": "mine", "args": ["chat"] }, "env": ENV }""");
        Assert.True(AiUi.Current.CanSendToAgent);
        StandInCli(setup.Bin, "mine");
        await f.Shell.NewAiConsoleAsync("mine");
        var tab = await ShownAsync(f);
        Assert.False(tab.IdeTools);

        var row = new ErrorListRow("warning", "", "Two problems", "Greetings", "", 0, 0, "", new Position(0, 0));
        f.Shell.ErrorList.SelectedRow = row;
        await f.Shell.SendToAgentAsync(ErrorListViewModel.ToolWindowId);
        await TypedAsync(f, "Fix this problem: warning: Two problems: warning: Two problems | Project: Greetings");
        Assert.DoesNotContain("got:", Screen(tab), StringComparison.Ordinal); // one line: a break would have sent it

        // Without an agent that has a CLI, AI Chat's box gets it, and nothing is asked.
        await f.Shell.Workbench.Settings.SetAsync(Codalus.Workbench.Ai.Acp.AcpAgents.AgentsSetting, JsonElement.Parse("{}"), SettingScope.User, CancellationToken.None);
        await ShellFixture.PumpUntil(() => f.Shell.AiConsoleAgents.Count == 0, 20);
        await f.Shell.SendToAgentAsync(ErrorListViewModel.ToolWindowId);
        Assert.Equal("Fix this problem: warning: Two problems\n\nwarning: Two problems\nProject: Greetings\n", f.Shell.AiChat.Input.ReplaceLineEndings("\n"));
        Assert.Empty(f.Shell.AiChat.Turns);

        await f.Shell.Workbench.Settings.SetAsync(AiService.EnabledSetting, false, SettingScope.User, CancellationToken.None);
        await ShellFixture.PumpUntil(() => !SendToAgentActions.IsAvailable && !AiUi.Current.CanSendToAgent, 20);
        Assert.DoesNotContain("Send to Agent", Headers(new ErrorListView { DataContext = f.Shell.ErrorList }.MenuItems(f.Shell.ErrorList, row)));
    }

    [AvaloniaFact]
    public async Task Send_to_agent_hands_over_a_merge_conflict_with_its_versions()
    {
        await using var f = ShellFixture.Create();
        var setup = await SetUpTasksAsync(f);
        var file = Path.Combine(setup.Folder, "README.md");
        await File.WriteAllTextAsync(file, "start\n", TestContext.Current.CancellationToken);
        Git(setup.Folder, "add", ".");
        Git(setup.Folder, "commit", "-q", "-m", "Base");
        Git(setup.Folder, "checkout", "-q", "-b", "other");
        await File.WriteAllTextAsync(file, "theirs\n", TestContext.Current.CancellationToken);
        Git(setup.Folder, "commit", "-q", "-am", "Theirs");
        Git(setup.Folder, "checkout", "-q", "main");
        await File.WriteAllTextAsync(file, "ours\n", TestContext.Current.CancellationToken);
        Git(setup.Folder, "commit", "-q", "-am", "Ours");
        Assert.ThrowsAny<Exception>(() => Git(setup.Folder, "merge", "other"));
        await f.Shell.Git.RefreshAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Git.Status?.Conflicts.Any() == true, 30);

        Assert.Contains(f.Shell.GitChangesMenuItems(file, "conflicts", "file"), i => i.Command == "ai.sendToAgent");
        Assert.DoesNotContain(f.Shell.GitChangesMenuItems(file, "changes", "file"), i => i.Command == "ai.sendToAgent");
        await f.Shell.SendToAgentAsync(GitChangesViewModel.ToolWindowId, file);
        await TypedAsync(f, "Resolve this merge conflict, keeping the intent of both sides: README.md (details");
        var text = await ContextAsync(f, "ctx-1");
        Assert.Contains("ours (the current branch) =====\nours\n", text, StringComparison.Ordinal);
        Assert.Contains("theirs (what comes in) =====\ntheirs", text, StringComparison.Ordinal);

        // From the palette, without a file: the list of them.
        await f.Shell.SendToAgentAsync(GitChangesViewModel.ToolWindowId);
        Assert.Contains("README.md", await ContextAsync(f, "ctx-2"), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Send_to_agent_hands_over_a_failed_test_with_its_output()
    {
        await using var f = ShellFixture.Create(builtInPlugins: ShellFixture.PluginBin("Codalus.Plugins.DotNetTest"));
        await SetUpAsync(f, open: false);
        var folder = f.CopySample("Testing");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "Testing.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Tests.Read(roots => roots.SingleOrDefault(r => r.Label == "XunitV2Tests")?.Leaves().Any(l => l.Label == "Fails") == true), seconds: 180);
        var cls = f.Shell.Tests.Read(roots => roots.Single(r => r.Label == "XunitV2Tests").SelfAndDescendants().Single(n => n.Label == "CalculatorTests"));
        Assert.False(f.Shell.HasFailedTests([cls.Key]));
        await f.Shell.RunTestsAsync(TestRunKind.Run, [cls.Key]);
        await ShellFixture.PumpUntil(() => !f.Shell.Tests.IsRunning && f.Shell.HasFailedTests([.. cls.Leaves().Select(l => l.Key)]), seconds: 240);
        Assert.True(f.Shell.HasFailedTests([cls.Key])); // a class's row: its failed tests

        // Hand to Agent (M95): a task for the class, not another for each of its tests that are selected too. This
        // folder isn't a repository, so the drafts are asked for as the command does.
        var drafts = f.Shell.TestDrafts([cls.Key, .. cls.Leaves().Select(l => l.Key)], folder);
        Assert.Equal("Fix the test CalculatorTests.Fails", Assert.Single(drafts).Summary);
        Assert.Contains("Find out why this fails", drafts[0].Prompt, StringComparison.Ordinal);

        var explorer = f.Shell.TestExplorer;
        explorer.FilterText = "project:XunitV2Tests Fails";
        explorer.ApplyFilter();
        explorer.Selected = explorer.Rows.Single(r => r.Label == "Fails");
        await f.Shell.SendToAgentAsync(TestExplorerViewModel.ToolWindowId);
        await TypedAsync(f, "Find out why this fails, and fix it: the test ");
        var text = await ContextAsync(f, "ctx-1");
        Assert.Contains("FAILED ", text, StringComparison.Ordinal);
        Assert.Contains("Test file: ", text, StringComparison.Ordinal);

        // The class: its failed test, and none that passed.
        explorer.FilterText = "project:XunitV2Tests";
        explorer.ApplyFilter();
        explorer.Selected = explorer.Rows.Single(r => r.Label == "CalculatorTests");
        await f.Shell.SendToAgentAsync(TestExplorerViewModel.ToolWindowId);
        Assert.Equal(text, await ContextAsync(f, "ctx-2"));
    }

    [AvaloniaFact]
    public async Task Send_to_agent_hands_over_the_exception_with_the_stack_and_the_variables()
    {
        Assert.SkipWhen(DebugAdapterLocator.Resolve() is null && Environment.GetEnvironmentVariable("CI") != "true", "netcoredbg is not installed (eng/get-netcoredbg.sh).");
        await using var f = ShellFixture.Create();
        await SetUpAsync(f, open: false);
        var folder = f.CopySample("Debugging");
        var properties = Path.Combine(folder, "Debuggee", "Properties");
        Directory.CreateDirectory(properties);
        await File.WriteAllTextAsync(Path.Combine(properties, "launchSettings.json"), """
            { "profiles": { "Depth": { "commandName": "Project", "commandLineArgs": "--depth" } } }
            """, TestContext.Current.CancellationToken);
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "Debugging.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 1 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 90);
        f.Shell.ExceptionSettingsWindow.Rows.Single(r => r.Type == "System.InvalidOperationException").BreakWhenThrown = true;
        await f.RunAsync("debug.start");
        await ShellFixture.PumpUntil(() => f.Shell.Debugger is { State: DebugState.Stopped, CurrentStop.Reason: "exception" }, seconds: 180);
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Controller?.IsExceptionHelperOpen == true && f.Shell.CallStack.Frames.Count > 0, seconds: 30);

        Assert.Equal(["Go to Frame", "Copy Call Stack", "Send to Agent"], Headers(new CallStackView { DataContext = f.Shell.CallStack }.MenuItems(f.Shell.CallStack.Frames[0])));
        var services = (Editor.IEditorServices)f.Shell;
        Assert.True(services.CanSendToAgent);
        services.SendExceptionToAgent();
        await TypedAsync(f, "Find out why this exception is thrown, and fix it: System.InvalidOperationException: ");
        await f.Shell.SendToAgentAsync(CallStackViewModel.ToolWindowId);

        // The program goes on: what was sent is kept as it was.
        await f.RunAsync("debug.stop");
        await ShellFixture.PumpUntil(() => !f.Shell.Debugger.IsActive, 60);
        var text = await ContextAsync(f, "ctx-1");
        Assert.Contains("Call stack:\n  #0 ", text, StringComparison.Ordinal);
        Assert.Contains("Depth.cs:", text, StringComparison.Ordinal);
        Assert.Contains("Variables of #0 ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("(not readable", text, StringComparison.Ordinal);
        Assert.StartsWith("stopped in ", await ContextAsync(f, "ctx-2"), StringComparison.Ordinal);
    }
}
