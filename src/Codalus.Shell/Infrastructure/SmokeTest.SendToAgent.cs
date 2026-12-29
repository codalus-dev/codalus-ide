using System.Text.Json;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// M90's smoke step (ADR 0159): an error of the Error List goes to a stand-in <c>claude</c> in AI Console as a prompt with
/// a reference, and the IDE's tool answers the reference with the error and the code around it.
/// </summary>
internal sealed partial class SmokeTest
{
    private async Task SendToAgentStepAsync()
    {
        var settings = shell.Workbench.Settings;
        var bin = Path.Combine(Work, "send-stand-ins");
        Directory.CreateDirectory(bin);
        var cli = Path.Combine(bin, OperatingSystem.IsWindows() ? "claude.cmd" : "claude");
        string[] says = ["  codalus - get_context (id: ctx-1)", "", "  A string is assigned to an int. I'll make it a number.", "  Edit src/Hello/Program.cs? (y/n)"];
        await File.WriteAllTextAsync(cli, OperatingSystem.IsWindows()
            ? "@echo off\r\necho Claude stand-in ready\r\nset /p line=\r\n" + string.Concat(says.Select(s => s.Length == 0 ? "echo.\r\n" : "echo " + s + "\r\n")) + "set /p line=\r\n"
            : "#!/bin/sh\necho 'Claude stand-in ready'\nread -r line\n" + string.Concat(says.Select(s => $"echo \"{s}\"\n")) + "read -r line\n").ConfigureAwait(true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var console = shell.AiConsole;
        string Screen() => console.Selected?.Session is { } session ? session.Terminal.ScreenText().ReplaceLineEndings("") : string.Empty;
        var program = await OpenAsync(Program).ConfigureAwait(true);
        var original = program.Model.Text.Text;
        try
        {
            shell.AgentSearchPath = bin;
            await settings.SetAsync(Workbench.Ai.AiService.EnabledSetting, true, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            using (var agents = JsonDocument.Parse("""{ "claude": { "command": "npx", "args": ["-y", "@agentclientprotocol/claude-agent-acp@0.94.0"], "template": "claude@0.94.0" } }"""))
            {
                await settings.SetAsync(Workbench.Ai.Acp.AcpAgents.AgentsSetting, agents.RootElement.Clone(), SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            }

            await WaitAsync(() => shell.AiConsoleAgents.Count == 1, "Claude is an agent AI Console can start").ConfigureAwait(true);
            shell.Layout.CloseToolWindow(AiChatViewModel.ToolWindowId);
            MoveCaret(program, "Console.WriteLine($\"args");
            program.Editor.TextArea.PerformTextInput("int retries = \"3\";\n");
            await WaitAsync(() => shell.ErrorList.Rows.Any(r => r.Code == "CS0029"), "CS0029 shows in the Error List", 120).ConfigureAwait(true);

            shell.ErrorList.SelectedRow = shell.ErrorList.Rows.First(r => r.Code == "CS0029");
            await shell.SendToAgentAsync(ErrorListViewModel.ToolWindowId).ConfigureAwait(true);
            await WaitAsync(() => Screen().Contains("Fix this problem: error CS0029 at src/Hello/Program.cs:", StringComparison.Ordinal) && Screen().Contains("id ctx-", StringComparison.Ordinal), () => $"the prompt is typed, with its reference ({Screen()})", 60).ConfigureAwait(true);

            var id = Screen()[(Screen().LastIndexOf("id ctx-", StringComparison.Ordinal) + 3)..].Split(')')[0];
            using var arguments = JsonDocument.Parse($$"""{ "id": "{{id}}" }""");
            var context = await shell.IdeToolAsync("get_context", arguments.RootElement, "Claude", CancellationToken.None).ConfigureAwait(true);
            Check(!context.IsError && context.Text.Contains("CS0029", StringComparison.Ordinal) && context.Text.Contains("int retries = \"3\";", StringComparison.Ordinal), $"get_context answers with the error and its code ({context.Text})");

            // The picture's height before the answer: a terminal that grows doesn't bring back what scrolled off.
            var shares = ShareHeight(AiConsoleViewModel.ToolWindowId, 0.4);
            await SettleAsync().ConfigureAwait(true);
            console.Selected!.Session!.Write("\r");
            await WaitAsync(() => Screen().Contains("(y/n)", StringComparison.Ordinal), "the agent reads the prompt").ConfigureAwait(true);
            await SettleAsync().ConfigureAwait(true);
            await WebsiteScreenshotAsync("smoke-test-send-to-agent.png", AiConsoleViewModel.ToolWindowId, wide: true).ConfigureAwait(true);
            foreach (var (pane, before) in shares)
            {
                pane.Proportion = before;
            }
        }
        finally
        {
            Restore(program, original);
            foreach (var tab in console.Tabs.ToList())
            {
                shell.KillAiConsole(tab);
            }

            shell.AgentSearchPath = null;
            await settings.SetAsync(Workbench.Ai.Acp.AcpAgents.AgentsSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(Workbench.Ai.AiService.EnabledSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(Workbench.Ai.Cli.AgentClis.ConsoleAgentSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            shell.Layout.CloseToolWindow(AiConsoleViewModel.ToolWindowId);
        }
    }
}
