using Avalonia.VisualTree;
using Codalus.Shell.Editor;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Ai.Activity;
using Codalus.Workbench.Debugging;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// The 1.6 features' steps in the app as it ships: an agent's activity (M91, ADR 0150), agent rules (M93, ADR 0151), CSS
/// colors (ADR 0152) and F# tests before a build (M96, ADR 0153). Each leaves the picture the website shows of it. No
/// agent and no model: the agent's CLI is a stand-in, and what it does is played by the step.
/// </summary>
internal sealed partial class SmokeTest
{
    private async Task AgentActivityStepAsync()
    {
        var settings = shell.Workbench.Settings;
        var calculator = Path.Combine(_testing, "src", "Calculator", "Calculator.cs");
        var tests = Path.Combine(_testing, "tests", "XunitV3Tests", "CalculatorTests.cs");
        var before = await File.ReadAllTextAsync(calculator).ConfigureAwait(true);
        var bin = Path.Combine(Work, "activity-stand-ins");
        Directory.CreateDirectory(bin);
        string[] says = ["> Add Multiply to Arithmetic and test it", "", "  Read    src/Calculator/Calculator.cs", "  Read    tests/XunitV3Tests/CalculatorTests.cs", "  Edit    src/Calculator/Calculator.cs"];
        var cli = Path.Combine(bin, OperatingSystem.IsWindows() ? "claude.cmd" : "claude");
        await File.WriteAllTextAsync(cli, OperatingSystem.IsWindows()
            ? "@echo off\r\n" + string.Concat(says.Select(s => s.Length == 0 ? "echo.\r\n" : "echo " + s.Replace(">", "^>", StringComparison.Ordinal) + "\r\n")) + "set /p line=\r\n"
            : "#!/bin/sh\n" + string.Concat(says.Select(s => $"echo '{s}'\n")) + "read -r line\n").ConfigureAwait(true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var console = shell.AiConsole;
        var activity = shell.AgentActivity;
        string[] away = [.. new[] { TestExplorerViewModel.ToolWindowId, CoverageResultsViewModel.ToolWindowId, AiChatViewModel.ToolWindowId }.Where(shell.Layout.IsVisible)];
        await shell.SaveAllAsync().ConfigureAwait(true);
        try
        {
            shell.AgentSearchPath = bin;
            await settings.SetAsync(AiService.EnabledSetting, true, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            using (var agents = System.Text.Json.JsonDocument.Parse("""{ "claude": { "command": "npx", "args": ["-y", "@agentclientprotocol/claude-agent-acp@0.94.0"], "template": "claude@0.94.0" } }"""))
            {
                await settings.SetAsync(Workbench.Ai.Acp.AcpAgents.AgentsSetting, agents.RootElement.Clone(), SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            }

            await WaitAsync(() => shell.AiConsoleAgents.Count == 1, "AI Console has an agent to start").ConfigureAwait(true);
            foreach (var id in away)
            {
                shell.Layout.CloseToolWindow(id);
            }

            await OpenAsync(tests).ConfigureAwait(true);
            var editor = await OpenAsync(calculator).ConfigureAwait(true);
            shell.Explorer.Reveal("f:" + tests);
            shell.Explorer.Reveal("f:" + calculator);
            await shell.Workbench.Commands.ExecuteAsync("ai.console.show", [], CancellationToken.None).ConfigureAwait(true);
            await WaitAsync(() => console.Selected?.Session?.Terminal.ScreenText().Contains("Edit    src", StringComparison.Ordinal) == true, $"the agent's CLI runs ({console.Notice})", 60).ConfigureAwait(true);
            var tab = console.Selected!;

            activity.Begin(tab.TurnSource, tab.Title);
            activity.Report(tab.TurnSource, new AgentReport(AgentDoing.Reading, tests)
            {
                Files = [(calculator, AgentFileMark.Read, null), (tests, AgentFileMark.Read, null)],
                Plan = [new AiPlanEntry("Read Arithmetic and its tests", "completed"), new AiPlanEntry("Add Multiply", "in_progress"), new AiPlanEntry("Test it", "pending"), new AiPlanEntry("Run the tests", "pending")],
            });
            await WaitAsync(() => shell.Editors.Count(e => e.AgentMark == AgentFileMark.Read) == 2, "both files it read have an eye on their tabs").ConfigureAwait(true);
            await WaitAsync(() => window.GetVisualDescendants().OfType<Avalonia.Controls.Border>().Any(b => b.Name == "PlanPane" && b.IsEffectivelyVisible), "its plan shows beside the console").ConfigureAwait(true);

            await CompilesAsync().ConfigureAwait(true);

            // Laid out first, for the lines light up for a moment only: the picture is taken while they do.
            await WebsiteScreenshotAsync("smoke-test-agent-activity.png", AiConsoleViewModel.ToolWindowId, 0.4).ConfigureAwait(true);
            const string Add = "public static int Add(int a, int b) => a + b;\n";
            await File.WriteAllTextAsync(calculator, before.ReplaceLineEndings("\n").Replace(Add, Add + "\n    /// <summary>Multiplies two numbers.</summary>\n    public static int Multiply(int a, int b) => a * b;\n", StringComparison.Ordinal)).ConfigureAwait(true);
            activity.Report(tab.TurnSource, new AgentReport(AgentDoing.Editing, calculator) { Files = [(calculator, AgentFileMark.Changed, 8)] });
            // The light itself isn't waited for: it's gone after two seconds, which a busy runner can take (AiConsoleTests checks it).
            await WaitAsync(() => shell.Editors.Any(e => e.Model == editor.Model && e.AgentMark == AgentFileMark.Changed) && editor.Model.Text.Text.Contains("Multiply", StringComparison.Ordinal), "the file it changed has a pencil, and the editor shows what it wrote").ConfigureAwait(true);
            Check(shell.StatusBar.Right.Any(i => i.Item.Id == "codalus.agent." + tab.TurnSource), "the status bar says what it does");
            Screenshot("smoke-test-agent-activity.png");

            activity.End(tab.TurnSource);
            await WaitAsync(() => shell.Editors.All(e => e.AgentMark is null), "the turn's end takes the marks away").ConfigureAwait(true);
        }
        finally
        {
            foreach (var open in console.Tabs.ToList())
            {
                activity.End(open.TurnSource);
                shell.KillAiConsole(open);
            }

            await File.WriteAllTextAsync(calculator, before).ConfigureAwait(true);
            shell.AgentSearchPath = null;
            await settings.SetAsync(Workbench.Ai.Acp.AcpAgents.AgentsSetting, (System.Text.Json.JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(Workbench.Ai.Cli.AgentClis.ConsoleAgentSetting, (System.Text.Json.JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(AiService.EnabledSetting, (System.Text.Json.JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            shell.Layout.CloseToolWindow(AiConsoleViewModel.ToolWindowId);
            foreach (var id in away)
            {
                shell.Layout.ShowToolWindow(id, focus: false);
            }
        }
    }

    /// <summary>The solution is restored and its C# has no errors, as before the restore, when no reference resolves.</summary>
    private Task CompilesAsync() =>
        WaitAsync(() => shell.Languages.Status(ShellHost.CSharpLanguageId) is { State: LanguageServices.Protocol.WorkspaceStates.Ready } && shell.Solutions.RestoreState is not "running" && shell.ErrorList.Rows.All(r => !r.Code.StartsWith("CS", StringComparison.Ordinal)),
            () => $"the solution compiles ({shell.Solutions.RestoreState}; {string.Join(", ", shell.ErrorList.Rows.Select(r => r.Code).Distinct())})", 300);

    private async Task AgentRulesStepAsync()
    {
        CodeEditorDocument? rules = null;
        string? path = null;
        try
        {
            await shell.GenerateAgentRulesAsync().ConfigureAwait(true);
            path = shell.ActiveEditor?.Model.Path;
            Check(path is not null && Path.GetFileName(path) == "AGENTS.md", $"Generate Agent Rules opens a new AGENTS.md ({path})");
            rules = shell.ActiveEditor!;
            await WaitAsync(() => rules.Controller is not null, "AGENTS.md is in an editor").ConfigureAwait(true);
            Check(rules.Model.Text.Text.Contains("dotnet test", StringComparison.Ordinal) && rules.Model.Text.Text.Contains("Calculator", StringComparison.Ordinal), "it has the solution's test command and projects");

            // A line of the user's own, about a file that isn't there.
            rules.Model.Text.Insert(rules.Model.Text.TextLength, "\n## Before you finish\n\n- Follow [the coding rules](docs/coding-rules.md).\n- Add a test for each fix, in `tests/XunitV3Tests/`.\n");
            await shell.SaveAllAsync().ConfigureAwait(true);
            shell.Layout.ShowToolWindow(ErrorListViewModel.ToolWindowId, focus: false);
            await WaitAsync(() => shell.ErrorList.Rows.Any(r => r.Code == "AGR001"), () => $"the broken link is in the Error List ({string.Join(", ", shell.ErrorList.Rows.Select(r => r.Code))})").ConfigureAwait(true);
            await WaitAsync(() => shell.Explorer.Rows.Any(r => r.Name == "Agent Rules"), "Solution Explorer has the Agent Rules node").ConfigureAwait(true);
            var node = shell.Explorer.Rows.First(r => r.Name == "Agent Rules");
            if (!node.IsExpanded)
            {
                shell.Explorer.SetExpanded(node, true);
            }

            await SettleAsync().ConfigureAwait(true);
            await WebsiteScreenshotAsync("smoke-test-agent-rules.png", ErrorListViewModel.ToolWindowId, wide: true).ConfigureAwait(true);
        }
        finally
        {
            if (rules is not null)
            {
                shell.Layout.CloseDocument(rules);
            }

            if (path is not null)
            {
                File.Delete(path);
            }
        }
    }

    private async Task CssColorsStepAsync()
    {
        var path = Path.Combine(Work, "Blazor", "BlazorApp", "wwwroot", "theme.css");
        await File.WriteAllTextAsync(path, """
            :root {
                --brand: #2f7ef7;
                --brand-soft: rgb(47 126 247 / 18%);
                --accent: oklch(0.72 0.17 55);
                --success: hsl(152 60% 40%);
                --danger: crimson;
                --surface: #f6f8fb;
                --ink: #1c2433;
            }

            body {
                color: var(--ink);
                background: linear-gradient(180deg, white, #e8effc);
            }

            .button {
                color: white;
                background: #2f7ef7;
                border: 1px solid rgba(20, 60, 140, 0.4);
            }

            .button:hover {
                background: #1f66d1;
            }

            .badge.warning {
                color: #5b3a00;
                background: #ffd88a;
            }
            """).ConfigureAwait(true);
        var editor = await OpenAsync(path).ConfigureAwait(true);
        try
        {
            await WaitAsync(() => editor.ColorSwatches?.Colors.Count() >= 12, () => $"each color has its square ({editor.ColorSwatches?.Colors.Count()})").ConfigureAwait(true);
            await WebsiteScreenshotAsync("smoke-test-css-colors.png", ErrorListViewModel.ToolWindowId, wide: true).ConfigureAwait(true); // laid out, before the picker opens over it
            var at = editor.Model.Text.Text.IndexOf("oklch", StringComparison.Ordinal);
            editor.Editor.CaretOffset = at;
            shell.Run("editor.action.editColor");
            var view = window.GetVisualDescendants().OfType<CodeEditorView>().First(v => v.ColorPicker is { IsOpen: true });
            Check(view.ColorPicker!.Current.Syntax.Format == Workbench.Languages.CssColorFormat.Oklch, "the picker opens on the caret's color, in its format");
            await RenderedAsync().ConfigureAwait(true);
            Screenshot("smoke-test-css-colors.png", [view.ColorPicker.Popup]);
            view.ColorPicker.Popup.IsOpen = false;
        }
        finally
        {
            shell.Layout.CloseDocument(shell.Editors.First(e => e.Model == editor.Model));
            File.Delete(path);
        }
    }

    private async Task FSharpTestsStepAsync()
    {
        var folder = Path.Combine(Work, "FSharp");
        Copy(Path.Combine(samples, "FSharp"), folder);
        await shell.OpenSolutionAsync(Path.Combine(folder, "FSharp.slnx")).ConfigureAwait(true);
        await WaitAsync(() => shell.Solutions.Projects.Count == 5 && shell.Solutions.Progress is { Completed: true }, "the F# solution is open", 300).ConfigureAwait(true);
        shell.Layout.ShowToolWindow(TestExplorerViewModel.ToolWindowId);
        const string Test = "a rectangle's area is width times height";
        Workbench.Testing.TestNode? Node() => shell.Tests.Read(roots => roots.SelectMany(r => r.SelfAndDescendants()).FirstOrDefault(n => n.Label == Test));
        await WaitAsync(() => Node() is not null, "the F# tests are listed from their source", 120).ConfigureAwait(true);
        Check(!Directory.EnumerateFiles(folder, "FsTests.dll", SearchOption.AllDirectories).Any(), "nothing is built");

        var file = Path.Combine(folder, "FsTests", "ShapesTests.fs");
        var editor = await OpenAsync(file).ConfigureAwait(true);
        await WaitAsync(() => editor.TestMargin.Glyphs.Values.Any(n => n.Label == Test), "the editor has a run icon at each").ConfigureAwait(true);
        shell.TestExplorer.Reveal(Node()!.Key);
        shell.Explorer.Reveal("f:" + file);
        await CompilesAsync().ConfigureAwait(true);
        await SettleAsync().ConfigureAwait(true);
        await WebsiteScreenshotAsync("smoke-test-fsharp-tests.png", ErrorListViewModel.ToolWindowId).ConfigureAwait(true);
    }

    /// <summary>M97: samples/FSharp's console stops in Geometry.fs on an F# condition, a pipeline is compiled and run there, and Locals shows the list as F# writes it.</summary>
    private async Task FSharpDebugStepAsync()
    {
        if (!shell.Debugger.UsesCodalusAdapter)
        {
            Console.Out.WriteLine("  skipped: netcoredbg reads expressions as C#");
            return;
        }

        var folder = Path.Combine(Work, "FSharp");
        var geometry = Path.Combine(folder, "FsLibrary", "Geometry.fs");
        var line = Array.FindIndex(File.ReadAllLines(geometry), l => l.Contains("let totalArea", StringComparison.Ordinal)) + 1;
        shell.SetStartupProject(Path.Combine(folder, "FsConsole", "FsConsole.fsproj"));
        shell.Debugger.Breakpoints.Clear();
        shell.Debugger.Breakpoints.Set(new BreakpointSpec(geometry, line, Condition: "shapes.Length = 2 && not shapes.IsEmpty"));
        try
        {
            await RunWhenEnabledAsync("debug.start").ConfigureAwait(true);
            await WaitAsync(() => shell.Debugger.State == DebugState.Stopped && shell.ActiveEditor?.Controller?.CurrentDebugLine() == line,
                () => "the F# condition stops the program; Debug Console:\n" + Tail(shell.DebugLog.GetText(), 1500), 300).ConfigureAwait(true);
            shell.Layout.ShowToolWindow(VariablesViewModel.LocalsWindowId, focus: false);
            await WaitAsync(() => shell.Locals.Roots.Any(r => r is { Name: "shapes", Value: "[Circle 1; Rectangle (2, 3)]" }), "Locals shows the F# list as F# writes it").ConfigureAwait(true);
            shell.DebugConsole.Input = "shapes |> List.filter (fun s -> area s > 4.0)";
            await shell.DebugConsole.SubmitAsync().ConfigureAwait(true);
            Check(shell.DebugLog.GetText().Contains("\n[Rectangle (2, 3)]", StringComparison.Ordinal), "a pipeline is compiled and run in the program:\n" + Tail(shell.DebugLog.GetText(), 1500));
        }
        finally
        {
            shell.Debugger.Breakpoints.Clear();
            await shell.Debugger.StopAsync().ConfigureAwait(true);
            await WaitAsync(() => !shell.Debugger.IsActive, "the F# program has stopped", 60).ConfigureAwait(true);
        }
    }
}
