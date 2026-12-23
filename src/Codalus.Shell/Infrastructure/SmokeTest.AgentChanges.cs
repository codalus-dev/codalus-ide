using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// M88's smoke step (ADR 0144): Agent Changes in the app as it ships, with its checkpoints in a Git folder of Codalus's
/// own. The turn is played by the step, which begins it, changes two files as an agent would and ends it: no agent, no
/// model. (AI Chat's own turn with an external agent is ai.externalChat's.)
/// </summary>
internal sealed partial class SmokeTest
{
    private async Task AgentChangesStepAsync()
    {
        const string source = "smoke";
        var settings = shell.Workbench.Settings;
        var calculator = Path.Combine(_testing, "src", "Calculator", "Calculator.cs");
        var tests = Path.Combine(_testing, "tests", "XunitV3Tests", "PowersTests.cs");
        var before = await File.ReadAllTextAsync(calculator).ConfigureAwait(true);
        const string Unused = "public static int Unused(int a)\n    {\n        return a * 3;\n    }\n";
        Check(before.ReplaceLineEndings("\n").Contains(Unused, StringComparison.Ordinal) && !File.Exists(tests), "Calculator.cs is the sample's");
        await shell.SaveAllAsync().ConfigureAwait(true); // the class diagram step left Calculator.cs as it was, but unsaved
        try
        {
            await settings.SetAsync(Workbench.Ai.AiService.EnabledSetting, true, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await WaitAsync(() => shell.CurrentAgentTurns is not null, () => $"turns are recorded in the workspace ({shell.AgentTurnsWhyNot ?? "no workspace"})").ConfigureAwait(true);
            var turns = shell.CurrentAgentTurns!;

            var begun = await turns.BeginAsync(source, "AI Chat", null, "Replace Unused with Square and Cube", CancellationToken.None).ConfigureAwait(true);
            await File.WriteAllTextAsync(calculator, before.ReplaceLineEndings("\n").Replace(Unused, "public static int Square(int a) => a * a;\n\n    public static int Cube(int a) => a * a * a;\n", StringComparison.Ordinal)).ConfigureAwait(true);
            await File.WriteAllTextAsync(tests, """
                using Calculator;
                using Xunit;

                namespace XunitV3Tests;

                public class PowersTests
                {
                    [Fact]
                    public void Squares_and_cubes()
                    {
                        Assert.Equal(9, Arithmetic.Square(3));
                        Assert.Equal(27, Arithmetic.Cube(3));
                    }
                }

                """).ConfigureAwait(true);
            await turns.EndAsync(source, CancellationToken.None).ConfigureAwait(true);
            var turn = turns.Find(begun.Id) ?? throw new SmokeFailure("The turn isn't kept.");
            Check(turn.Files.Count == 2, $"the turn changed two files ({string.Join(", ", turn.Files.Select(f => f.Path))})");

            shell.ShowAgentChanges();
            await WaitAsync(() => window.GetVisualDescendants().OfType<AgentChangesView>().Any() && shell.AgentChanges.Roots.Any(r => r.Turn.Id == turn.Id && r.Children.Count == 2), "Agent Changes lists the turn and its files").ConfigureAwait(true);
            var file = turn.Files.Single(f => f.Path.EndsWith("Calculator.cs", StringComparison.Ordinal));
            shell.AgentChanges.Selected = shell.AgentChanges.Roots.Single(r => r.Turn.Id == turn.Id).Children.Single(c => c.File?.Path == file.Path);
            await shell.OpenAgentTurnFileAsync(turn, file).ConfigureAwait(true);
            await WaitAsync(() => shell.Layout.ActiveDocument is DiffDocument { ViewModel.IsLoading: false }, "the file opens as a diff").ConfigureAwait(true);
            shell.Layout.ShowToolWindow(ErrorListViewModel.ToolWindowId, focus: false);
            await WaitAsync(() => shell.ErrorList.Rows.All(r => !r.Code.StartsWith("CS", StringComparison.Ordinal)), () => $"the agent's change compiles ({string.Join(", ", shell.ErrorList.Rows.Select(r => r.Code))})", 60).ConfigureAwait(true);
            await SettleAsync().ConfigureAwait(true);
            await WebsiteScreenshotAsync("smoke-test-agent-changes.png", AgentChangesViewModel.ToolWindowId, wide: true).ConfigureAwait(true);

            await shell.UndoAgentTurnAsync(turn, null).ConfigureAwait(true);
            await WaitAsync(() => !File.Exists(tests) && File.ReadAllText(calculator).ReplaceLineEndings("\n") == before.ReplaceLineEndings("\n"), "undoing the turn puts Calculator.cs back and removes the file it added").ConfigureAwait(true);
        }
        finally
        {
            // As it was for the steps after this one, whether it passed or not.
            await File.WriteAllTextAsync(calculator, before).ConfigureAwait(true);
            File.Delete(tests);
            shell.Layout.CloseDocuments([.. shell.Layout.Documents.OfType<DiffDocument>()]);
            shell.Layout.CloseToolWindow(AgentChangesViewModel.ToolWindowId);
            await settings.SetAsync(Workbench.Ai.AiService.EnabledSetting, (System.Text.Json.JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
        }
    }
}
