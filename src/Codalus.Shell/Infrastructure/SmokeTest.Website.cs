using Avalonia.VisualTree;
using Codalus.Shell.Theming;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Debugging.Remote;
using Codalus.Workbench.Remote;
using Codalus.Workbench.Settings;
using System.Runtime.Versioning;
using System.Text.Json;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// The website's own scenes: a remote window (the home page's remote development section, <c>website-remote.png</c>) and
/// AI Console (its AI spotlight, <c>website-ai-console.png</c>). The other steps' pictures show what those steps left
/// behind (their branches, the stand-ins' names, the panels they opened), so each scene starts from a copy of
/// samples/BuildAndRun of its own, a repository on <c>main</c>, with only the windows it is about open, and puts the
/// window back as it found it. Linux only: the site's pictures come from the Linux runner (website/screenshots.txt).
/// They run after dotnet.older, which leaves no solution open, and nothing after them depends on them.
/// </summary>
internal sealed partial class SmokeTest
{
    private async Task WebsiteScenesAsync()
    {
        const string RemoteTitle = "The website's remote window, in the Dark theme: a solution over SSH (a local stand-in for ssh) built on the other machine and a port there forwarded, with only the Solution Explorer open and the remote menu shown";
        const string ConsoleTitle = "The website's AI Console, in the Dark theme: Claude's CLI (a stand-in) beside the editor with a reference typed into its prompt, Claude picked in AI Chat, and only the Solution Explorer and AI Console open";
        if (!OperatingSystem.IsLinux())
        {
            Report("website.remote", "Website", RemoteTitle, "skipped", 0, "The website's pictures come from the Linux runner.");
            Report("website.aiConsole", "Website", ConsoleTitle, "skipped", 0, "The website's pictures come from the Linux runner.");
            return;
        }

        // In the Dark theme, as the site's other pictures of the window are.
        var theme = shell.Theme.Setting;
        await shell.Workbench.Settings.SetAsync(ThemeService.SettingKey, "dark", SettingScope.User, CancellationToken.None).ConfigureAwait(true);
        try
        {
            await StepAsync("website.remote", "Website", RemoteTitle, WebsiteRemoteStepAsync).ConfigureAwait(true);
            await StepAsync("website.aiConsole", "Website", ConsoleTitle, WebsiteAiConsoleStepAsync).ConfigureAwait(true);
        }
        finally
        {
            await shell.Workbench.Settings.SetAsync(ThemeService.SettingKey, theme, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// A remote window as the home page describes it: <c>ssh:me@build-box</c> (the host name the page's command uses),
    /// through the stand-in for ssh that runs the command here. The solution loads in the build host there and builds, and
    /// a port that starts listening there is forwarded; the picture shows the remote menu. (The program isn't run: the
    /// fixture prints its working directory, the smoke test's temporary folder.)
    /// </summary>
    [SupportedOSPlatform("linux")]
    private async Task WebsiteRemoteStepAsync()
    {
        await LeaveForWebsiteSceneAsync().ConfigureAwait(true);
        var folder = PrepareWebsiteFixture("Remote");
        var target = new SshTarget("build-box", "me", null, StandInSsh()) { Options = ["BatchMode=yes"] };
        var spec = new RemoteTargetSpec(RemoteTargetSpec.Ssh, "me@build-box", target);
        string RemoteLog() => Tail(shell.Workbench.Output.Channels.FirstOrDefault(c => c.Name == "Remote")?.GetText() ?? string.Empty, 3000);
        var connect = shell.ConnectRemoteAsync(spec, null, shell.DefaultRemoteOptions(spec));
        await WaitAsync(() => connect.IsCompleted, "the window connects over the stand-in ssh", 180).ConfigureAwait(true);
        Check(await connect.ConfigureAwait(true) && shell.Remote is not null, "the window connected to me@build-box:\n" + RemoteLog());
        var remote = shell.Remote!;
        List<string> closed = [];
        try
        {
            var local = remote.Map.ToLocal(folder);
            shell.Trust.Trust(Path.GetDirectoryName(local)!);
            await shell.OpenRemoteAsync(local).ConfigureAwait(true);
            await WaitAsync(() => shell.Solutions.Projects.Count == 2 && shell.Solutions.Progress is { Completed: true }, "both projects are evaluated on the other machine", 300).ConfigureAwait(true);
            Check(shell.Workbench.StatusBar.GetItems(Workbench.StatusBar.StatusBarAlignment.Left).Any(i => i.Id == ShellHost.RemoteStatusItem && i.Text.Contains("SSH: me@build-box", StringComparison.Ordinal)), "the status bar names the connection: SSH: me@build-box");

            var program = Path.Combine(local, "src", "Hello", "Program.cs");
            _ = await shell.OpenFileAsync(program).ConfigureAwait(true) ?? throw new SmokeFailure("Program.cs didn't open through the server.");
            await WaitAsync(() => shell.Languages.Status(ShellHost.CSharpLanguageId) is { State: "ready", Projects: 2 }, "the C# host on the other machine is ready with 2 projects", 360).ConfigureAwait(true);

            var before = shell.Builds.LastBuild;
            shell.Run("build.buildSolution");
            await WaitAsync(() => BuildDone(before), "the build on the other machine finishes", 420).ConfigureAwait(true);
            Check(shell.Builds.LastBuild!.Result.Succeeded, "the build on the other machine succeeded:\n" + Tail(shell.Builds.Channel.GetText(), 3000));

            // A program there starts listening (this process stands in for it: the stand-in for ssh runs here), and the
            // window forwards its port to this machine, as it does a web app's.
            using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            await WaitAsync(() => remote.Ports.Forwarded.Any(p => p.RemotePort == port), $"port {port} is detected and forwarded", 60).ConfigureAwait(true);

            // The remote menu (the status bar's connection item), over the editor: the Ports window isn't pictured, as
            // it lists every port listening on the "other machine", which here is the runner itself.
            closed = ShowOnlyForWebsite(SolutionExplorerViewModel.ToolWindowId);
            shell.Run("remote.menu");
            await WaitAsync(() => shell.Palette.IsOpen && shell.Palette.Rows.Any(r => Equals(r.Item.Tag, "remote.close")), "the remote menu opens").ConfigureAwait(true);
            Check(shell.Palette.Rows.Any(r => Equals(r.Item.Tag, "remote.ports") && r.Item.Detail == "1 forwarded"), "the remote menu counts the forwarded port");
            try
            {
                await RenderedAsync().ConfigureAwait(true);
                Screenshot("website-remote.png");
            }
            finally
            {
                shell.Palette.Cancel();
            }
        }
        finally
        {
            RestoreToolWindows(closed);
            await shell.DisconnectRemoteAsync().ConfigureAwait(true);
        }

        Check(shell.Remote is null && !shell.Solutions.IsOpen, "the window is local again");
    }

    /// <summary>
    /// AI Console as a user who connected Claude sees it: AI on, Claude picked in AI Chat (so the status bar names it),
    /// and Claude's CLI in the console with a reference to Greeter.cs typed into its prompt. The CLI is a stand-in that
    /// prints nothing of its own (it would be someone else's screen), so the console shows its own label and the reference.
    /// Nothing reaches an agent or the network. The settings are put back.
    /// </summary>
    [SupportedOSPlatform("linux")]
    private async Task WebsiteAiConsoleStepAsync()
    {
        await LeaveForWebsiteSceneAsync().ConfigureAwait(true);
        var folder = PrepareWebsiteFixture("AiConsole");
        shell.Trust.Trust(folder);
        await shell.OpenSolutionAsync(Path.Combine(folder, "BuildAndRun.slnx")).ConfigureAwait(true);
        await WaitAsync(() => shell.Solutions.Projects.Count == 2 && shell.Solutions.Progress is { Completed: true }, "both projects are evaluated", 300).ConfigureAwait(true);
        var greeter = Path.Combine(folder, "src", "Greetings", "Greeter.cs");
        _ = await shell.OpenFileAsync(greeter).ConfigureAwait(true) ?? throw new SmokeFailure("Greeter.cs didn't open.");
        await WaitAsync(() => shell.Languages.Status(ShellHost.CSharpLanguageId) is { State: "ready", Projects: 2 }, "the C# host is ready with 2 projects", 360).ConfigureAwait(true);
        var before = shell.Builds.LastBuild;
        shell.Run("build.buildSolution");
        await WaitAsync(() => BuildDone(before), "the build finishes", 420).ConfigureAwait(true);
        Check(shell.Builds.LastBuild!.Result.Succeeded, "the build succeeded:\n" + Tail(shell.Builds.Channel.GetText(), 3000));

        var settings = shell.Workbench.Settings;
        var bin = Path.Combine(Work, "Website", "console-stand-ins");
        Directory.CreateDirectory(bin);
        var cli = Path.Combine(bin, "claude");
        File.WriteAllText(cli, "#!/bin/sh\nwhile IFS= read -r line; do [ \"$line\" = \"exit\" ] && exit 0; done\n");
        File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var console = shell.AiConsole;
        string Screen() => console.Selected?.Session is { } session ? session.Terminal.ScreenText() : string.Empty;
        List<string> closed = [];
        try
        {
            shell.AgentSearchPath = bin;
            await settings.SetAsync(Workbench.Ai.AiService.EnabledSetting, true, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            using (var agents = JsonDocument.Parse("""{ "claude": { "command": "npx", "args": ["-y", "@agentclientprotocol/claude-agent-acp@0.94.0"], "template": "claude@0.94.0" } }"""))
            {
                await settings.SetAsync(Workbench.Ai.Acp.AcpAgents.AgentsSetting, agents.RootElement.Clone(), SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            }

            await settings.SetAsync(Workbench.Ai.Acp.AcpAgents.ChatAgentSetting, "claude", SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await WaitAsync(() => shell.AiConsoleAgents.Count == 1, "Claude is an agent AI Console can start").ConfigureAwait(true);
            await WaitAsync(() => shell.Ai.ExternalAgent is not null, "Claude answers AI Chat and the IDE's AI features").ConfigureAwait(true);

            await shell.Workbench.Commands.ExecuteAsync("ai.console.show", [], CancellationToken.None).ConfigureAwait(true);
            await WaitAsync(() => window.GetVisualDescendants().OfType<AiConsoleView>().Any(v => v.IsEffectivelyVisible), "AI Console opens").ConfigureAwait(true);
            await WaitAsync(() => console.Selected?.Session is not null, $"Claude's CLI starts ({console.Notice})", 60).ConfigureAwait(true);
            Check(console.Selected!.Title == "Claude" && console.Selected.IdeTools, "the console is Claude's, with the IDE's tools");

            await shell.AddFileToAiConsoleAsync(greeter).ConfigureAwait(true);
            await WaitAsync(() => Screen().Contains("@src/Greetings/Greeter.cs", StringComparison.Ordinal), "Add File types a reference into the prompt").ConfigureAwait(true);

            closed = ShowOnlyForWebsite(SolutionExplorerViewModel.ToolWindowId, AiConsoleViewModel.ToolWindowId);
            await RenderedAsync().ConfigureAwait(true);
            Screenshot("website-ai-console.png");
        }
        finally
        {
            foreach (var open in console.Tabs.ToList())
            {
                shell.KillAiConsole(open);
            }

            shell.AgentSearchPath = null;
            await settings.SetAsync(Workbench.Ai.Acp.AcpAgents.ChatAgentSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(Workbench.Ai.Acp.AcpAgents.AgentsSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(Workbench.Ai.Cli.AgentClis.ConsoleAgentSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(Workbench.Ai.AiService.EnabledSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            shell.Layout.CloseToolWindow(AiConsoleViewModel.ToolWindowId);
            RestoreToolWindows(closed);
            await shell.CloseSolutionAsync(askToSave: false).ConfigureAwait(true);
        }
    }

    /// <summary>Nothing running, local and no solution open: where each scene starts.</summary>
    private async Task LeaveForWebsiteSceneAsync()
    {
        await WaitAsync(() => shell.Runs.Running.Count == 0 && !shell.Debugger.IsActive, "the previous run has stopped", 60).ConfigureAwait(true);
        if (shell.Remote is not null)
        {
            await shell.DisconnectRemoteAsync().ConfigureAwait(true);
        }

        if (shell.Solutions.IsOpen)
        {
            await shell.CloseSolutionAsync(askToSave: false).ConfigureAwait(true);
        }
    }

    /// <summary>samples/BuildAndRun copied for a scene, a repository on <c>main</c> with one commit.</summary>
    private string PrepareWebsiteFixture(string scene)
    {
        var folder = Path.Combine(Work, "Website", scene, "BuildAndRun");
        Copy(Path.Combine(samples, "BuildAndRun"), folder);
        File.WriteAllText(Path.Combine(folder, ".gitignore"), "bin/\nobj/\n");
        GitIn(folder, "init", "-q", "-b", Branch);
        GitIn(folder, "config", "user.name", "Contoso Developer");
        GitIn(folder, "config", "user.email", "dev@contoso.example");
        GitIn(folder, "config", "commit.gpgsign", "false");
        GitIn(folder, "add", ".");
        GitIn(folder, "commit", "-q", "-m", "initial");
        return folder;
    }

    /// <summary>
    /// Closes every tool window but <paramref name="keep"/> and shows those, and clears what earlier steps left in the
    /// status bar that the scene isn't about (the last test run's counts); returns what it closed.
    /// </summary>
    private List<string> ShowOnlyForWebsite(params string[] keep)
    {
        var closed = shell.Workbench.ToolWindows.All.Select(d => d.Id).Where(id => !keep.Contains(id, StringComparer.Ordinal) && shell.Layout.IsVisible(id)).ToList();
        foreach (var id in closed)
        {
            shell.Layout.CloseToolWindow(id);
        }

        foreach (var id in keep)
        {
            shell.Layout.ShowToolWindow(id, focus: false);
        }

        shell.Workbench.StatusBar.Remove(ShellHost.TestStatusItem);
        return closed;
    }

    private void RestoreToolWindows(List<string> closed)
    {
        foreach (var id in closed)
        {
            shell.Layout.ShowToolWindow(id, focus: false);
        }
    }
}
