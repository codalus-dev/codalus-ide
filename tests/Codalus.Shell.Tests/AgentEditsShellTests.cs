using System.Text.Json;
using Avalonia.Headless.XUnit;
using Codalus.Shell.Editor;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Ai.Acp;
using Codalus.Workbench.Ai.Turns;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Tests;

/// <summary>
/// An agent turn's changes in the editor (M88b, ADR 0144): purple markers where they are, the change peek with Keep Lines
/// and Undo Lines, and the bar over the editor with the file's Keep All, Undo All and the next and previous change.
/// </summary>
public sealed class AgentEditsShellTests
{
    private const string Before = """
        namespace Greetings;

        public static class Greeter
        {
            public static string Greet(string name) => $"Hello from {name}";
        }

        """;

    /// <summary>Two changes: a comment added at the top (line 1) and the greeting changed (line 6).</summary>
    private const string AfterTurn = """
        // Greets people.
        namespace Greetings;

        public static class Greeter
        {
            public static string Greet(string name) => $"Hi, {name}!";
        }

        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>AI on, an external agent set up, the sample open in a trusted folder: agent turns are recorded.</summary>
    private static async Task<(AgentTurns Turns, string File)> SetUpAsync(ShellFixture f)
    {
        f.Window.Width = 1200;
        f.Window.Height = 800;
        var settings = f.Shell.Workbench.Settings;
        await settings.SetAsync(AiService.EnabledSetting, true, SettingScope.User, CancellationToken.None);
        using var agents = JsonDocument.Parse("""{ "claude": { "command": "npx", "args": ["-y", "@agentclientprotocol/claude-agent-acp@0.94.0"], "template": "claude@0.94.0" } }""");
        await settings.SetAsync(AcpAgents.AgentsSetting, agents.RootElement.Clone(), SettingScope.User, CancellationToken.None);
        var folder = f.CopySample("BuildAndRun");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "BuildAndRun.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.CurrentAgentTurns is not null, describe: () => f.Shell.AgentTurnsWhyNot ?? "no turns");
        var file = Path.Combine(folder, "src", "Greetings", "Greeter.cs");
        await File.WriteAllTextAsync(file, Before, Ct);
        return (f.Shell.CurrentAgentTurns!, file);
    }

    /// <summary>A turn of Claude's that rewrites the file on disk, as an agent does, with the file open in an editor.</summary>
    private static async Task<(AgentTurn Turn, CodeEditorDocument Editor)> TurnAsync(ShellFixture f, AgentTurns turns, string file)
    {
        var editor = await f.Shell.OpenFileAsync(file);
        await ShellFixture.PumpUntil(() => editor is { Controller: not null, View: not null } && editor.Model.Text.Text == Before);
        await turns.BeginAsync("chat", "AI Chat", "Claude", "Tidy up the greeter", Ct);
        await File.WriteAllTextAsync(file, AfterTurn, Ct);
        await ShellFixture.PumpUntil(() => editor!.Model.Text.Text == AfterTurn, describe: () => editor!.Model.Text.Text);
        var turn = await turns.EndAsync("chat", Ct);
        return (turn!, editor!);
    }

    [AvaloniaFact]
    public async Task A_turns_changes_are_marked_in_the_editor_and_the_bar_keeps_or_undoes_them()
    {
        await using var f = ShellFixture.Create();
        var (turns, file) = await SetUpAsync(f);
        var (turn, editor) = await TurnAsync(f, turns, file);
        var controller = editor.Controller!;
        var view = editor.View!;

        // Two changes marked where they are, and the bar says whose.
        await ShellFixture.PumpUntil(() => controller.AgentEdits.Count == 2, describe: () => $"{controller.AgentEdits.Count} agent changes");
        Assert.Equal([1, 6], controller.AgentEdits.Select(e => e.Change.Line));
        Assert.Equal([1, 6], controller.GitMargin.AgentChanges.Select(c => c.Line));
        var bar = view.AgentBar!;
        await ShellFixture.PumpUntil(() => bar.IsVisible);
        Assert.Equal("Claude changed this file: 2 changes to review", bar.Text);
        Assert.Equal(true, f.Shell.Workbench.Context.GetValue("editorAgentChanges"));

        // Lines typed above move the markers with the text; the next change follows them.
        controller.Editor.Document.Insert(0, "// mine\n");
        await ShellFixture.PumpUntil(() => controller.AgentEdits.Select(e => e.Change.Line).SequenceEqual([2, 7]), describe: () => string.Join(",", controller.AgentEdits.Select(e => e.Change.Line)));
        controller.Editor.TextArea.Caret.Line = 1;
        await f.RunAsync("ai.turns.nextEditorChange");
        Assert.Equal(2, controller.Editor.TextArea.Caret.Line);
        await f.RunAsync("ai.turns.nextEditorChange");
        Assert.Equal(7, controller.Editor.TextArea.Caret.Line);
        await f.RunAsync("ai.turns.previousEditorChange");
        Assert.Equal(2, controller.Editor.TextArea.Caret.Line);

        // The greeting's marker opens the turn's review in the peek: Undo Lines puts the line back, in the buffer, merged
        // with the line typed above it.
        // Peek Agent Change, from the keyboard, opens it at the caret too; again closes it.
        var peek = view.ChangePeek;
        controller.Editor.TextArea.Caret.Line = 7;
        await f.RunAsync("ai.turns.peekEditorChange");
        await ShellFixture.PumpUntil(() => peek.IsOpen);
        await f.RunAsync("ai.turns.peekEditorChange");
        Assert.False(peek.IsOpen);
        Assert.True(controller.GitMargin.Click(7));
        await ShellFixture.PumpUntil(() => peek.View is { ViewModel.IsLoaded: true } diff && diff.PeekRows().Count > 0 && peek.Frame is { IsVisible: true },
            describe: () => $"open {peek.IsOpen}, loaded {peek.View?.ViewModel.IsLoaded}");
        var diffView = peek.View!;
        Assert.True(diffView.ViewModel.IsTurnReview);
        Assert.Contains("Keep Lines 6", diffView.ToolbarNames);
        Assert.Contains("Undo Lines 6", diffView.ToolbarNames);
        Assert.True(await diffView.ApplyToChangeAsync(DiffAction.UndoTurn));
        Assert.False(peek.IsOpen);
        await ShellFixture.PumpUntil(() => controller.AgentEdits.Count == 1, describe: () => $"{controller.AgentEdits.Count} agent changes");
        Assert.Contains("Hello from {name}", controller.Model.Text.Text, StringComparison.Ordinal);
        Assert.StartsWith("// mine\n// Greets people.\n", controller.Model.Text.Text, StringComparison.Ordinal);
        Assert.Equal("Claude changed this file: 1 change to review", bar.Text);

        // Keep All: nothing is left to review, the markers and the bar go, and the turn is reviewed.
        await f.RunAsync("ai.turns.keepEditorFile");
        await ShellFixture.PumpUntil(() => controller.AgentEdits.Count == 0 && !bar.IsVisible && turn.IsReviewed);
        Assert.Empty(controller.GitMargin.AgentChanges);
        Assert.Equal(false, f.Shell.Workbench.Context.GetValue("editorAgentChanges"));
        Assert.StartsWith("// mine\n// Greets people.\n", controller.Model.Text.Text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Undo_all_from_the_bar_puts_the_file_back_and_a_running_turn_isnt_marked()
    {
        await using var f = ShellFixture.Create();
        var (turns, file) = await SetUpAsync(f);
        var (turn, editor) = await TurnAsync(f, turns, file);
        var controller = editor.Controller!;
        await ShellFixture.PumpUntil(() => controller.AgentEdits.Count == 2);

        await f.RunAsync("ai.turns.undoEditorFile");
        await ShellFixture.PumpUntil(() => controller.Model.Text.Text == Before && controller.AgentEdits.Count == 0 && turn.IsReviewed,
            describe: () => controller.Model.Text.Text);
        Assert.False(editor.View!.AgentBar!.IsVisible);

        // While a turn runs, its changes aren't marked yet: they are once it ends.
        await turns.BeginAsync("chat", "AI Chat", "Claude", "Again", Ct);
        await File.WriteAllTextAsync(file, AfterTurn, Ct);
        await ShellFixture.PumpUntil(() => controller.Model.Text.Text == AfterTurn);
        await Task.Delay(500, Ct);
        await ShellFixture.PumpUntil(() => true);
        Assert.Empty(controller.AgentEdits);
        await turns.EndAsync("chat", Ct);
        await ShellFixture.PumpUntil(() => controller.AgentEdits.Count == 2);
    }

    /// <summary>
    /// The shutdown releases the editors (<c>CloseEditors</c>) before closing the solution closes its property pages, which
    /// makes a released editor the active one: whether it has agent changes is then no, not an exception.
    /// </summary>
    [AvaloniaFact]
    public async Task A_released_editor_becoming_active_has_no_agent_changes()
    {
        await using var f = ShellFixture.Create();
        var (_, file) = await SetUpAsync(f);
        var editor = await f.Shell.OpenFileAsync(file);
        await ShellFixture.PumpUntil(() => editor!.View is not null);
        var view = editor!.View!;
        // The solution's projects load after it opens.
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Keys.Any(p => p.EndsWith("Greetings.csproj", StringComparison.Ordinal)), seconds: 60);
        var project = f.Shell.Solutions.Projects.Keys.First(p => p.EndsWith("Greetings.csproj", StringComparison.Ordinal));
        Assert.NotNull(f.Shell.OpenProjectProperties(project));
        var properties = f.Shell.Layout.Documents.OfType<ProjectPropertiesDocument>().Single();
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor is null);

        view.Close();
        f.Shell.Layout.CloseDocument(properties);
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor == editor);
        Assert.Same(view, editor.View);
        ((IEditorAgentChanges)f.Shell).EditsUpdated();
        Assert.NotEqual(true, f.Shell.Workbench.Context.GetValue("editorAgentChanges"));
        f.Shell.PeekActiveEditorAgentChange();
        f.Shell.GoToActiveEditorAgentChange(1);
    }
}
