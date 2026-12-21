using System.Text.Json;
using Codalus.Workbench.Ai.Acp;
using Codalus.Workbench.Ai.Cli;
using Codalus.Workbench.Ai.Turns;
using Codalus.Workbench.Git;

namespace Codalus.Workbench.Tests;

/// <summary>Where AI Console's turns begin and end (M88, ADR 0144): the CLIs' hooks, else the prompts typed.</summary>
public sealed class AgentTurnDetectionTests
{
    private static readonly AcpMcpServerStdio s_hook = new("codalus", "/opt/codalus/codalus", ["agent-turn", "--agent-session", "abc123"], []);
    private static readonly AcpMcpServerStdio s_mcp = new("codalus", "/opt/codalus/codalus", ["mcp", "--agent-session", "abc123"], []);

    private static AgentConsoleLaunch Build(string id, AcpMcpServerStdio? hook) =>
        AgentConsoleLauncher.Build(AgentClis.Known.Single(c => c.Id == id), "/usr/bin/" + id, new AcpAgentConfig("npx", [], new Dictionary<string, string>()), s_mcp, AgentConsoleStart.Fresh, null, "/state/ai-console/run.json", "/usr/bin", hook);

    [Fact]
    public void A_prompt_is_text_submitted_with_enter_not_a_key_or_a_menu_choice()
    {
        var prompts = new ConsolePrompts();

        // Typed, with a typo taken back, then Enter.
        Assert.False(prompts.Take("fix the tesst", out _));
        Assert.False(prompts.Take("\u007f\u007f\u007fst", out _));
        Assert.True(prompts.Take("\r", out var prompt));
        Assert.Equal("fix the test", prompt);

        // Arrows, Escape and a single key (a menu's choice, "y") aren't prompts.
        Assert.False(prompts.Take("\u001b[A\u001b[B\r", out _));
        Assert.False(prompts.Take("y\r", out _));
        Assert.False(prompts.Take("\u001b\r", out _));

        // Ctrl+U clears what was typed; Ctrl+C too.
        Assert.False(prompts.Take("abc\u0015\r", out _));
        Assert.False(prompts.Take("abc\u0003\r", out _));

        // A paste, line breaks and all, then Enter.
        Assert.True(prompts.Take("\u001b[200~line one\nline two\u001b[201~\r", out var pasted));
        Assert.StartsWith("line one", pasted, StringComparison.Ordinal);
    }

    [Fact]
    public void Claude_gets_its_hooks_in_a_settings_file_and_codex_its_notify_program()
    {
        // Claude: UserPromptSubmit begins a turn and Stop ends it, through the codalus command, for this run only.
        var claude = Build("claude", s_hook);
        Assert.Equal(AgentCliTurns.ClaudeHooks, claude.Turns);
        var settingsAt = claude.Arguments.ToList().IndexOf("--settings");
        Assert.Equal("/state/ai-console/run.settings.json", claude.Arguments[settingsAt + 1]);
        var hooks = JsonElement.Parse(claude.Files.Single(f => f.Path == "/state/ai-console/run.settings.json").Text).GetProperty("hooks");
        Assert.Equal("\"/opt/codalus/codalus\" \"agent-turn\" \"--agent-session\" \"abc123\" begin", hooks.GetProperty("UserPromptSubmit")[0].GetProperty("hooks")[0].GetProperty("command").GetString());
        Assert.EndsWith(" end", hooks.GetProperty("Stop")[0].GetProperty("hooks")[0].GetProperty("command").GetString(), StringComparison.Ordinal);

        // Codex: notify when a turn ends (it adds its JSON after "end"); its begin is the prompt typed.
        var codex = Build("codex", s_hook);
        Assert.Equal(AgentCliTurns.CodexNotify, codex.Turns);
        Assert.Contains("notify=['/opt/codalus/codalus','agent-turn','--agent-session','abc123','end']", codex.Arguments);

        // Without a hook, or for a CLI that has none, the prompts typed.
        Assert.Equal(AgentCliTurns.Prompts, Build("claude", null).Turns);
        Assert.DoesNotContain("--settings", Build("claude", null).Arguments);
        Assert.Equal(AgentCliTurns.Prompts, Build("gemini", s_hook).Turns);

        // A command a shell would read inside its quotes isn't given as a hook.
        Assert.Equal(AgentCliTurns.Prompts, Build("claude", s_hook with { Command = "/opt/$HOME/codalus" }).Turns);
        Assert.Null(AgentConsoleLauncher.ShellCommand(s_hook with { Args = ["a\"b"] }));
    }

    [Fact]
    public void A_hook_reads_the_prompt_from_its_json_input()
    {
        Assert.Equal("add a test", AgentTurnHook.PromptOf(new StringReader("""{ "session_id": "x", "prompt": "add a test" }""")));
        Assert.Null(AgentTurnHook.PromptOf(new StringReader("not json")));
        Assert.Null(AgentTurnHook.PromptOf(new StringReader("""{ "type": "agent-turn-complete" }""")));
    }

    [Fact]
    public void Line_edits_keep_the_texts_line_endings_and_last_line_break()
    {
        var text = "a\r\nb\r\nc\r\n";
        Assert.Equal("a\r\nB\r\nc\r\n", LineEditText.Apply(text, LineDiff.Lines(text), [new LineEdit(1, 1, ["B"])]));
        Assert.Equal("a\nc", LineEditText.Apply("a\nb\nc", LineDiff.Lines("a\nb\nc"), [new LineEdit(1, 1, [])]));
        Assert.Equal("x\na\n", LineEditText.Apply("a\n", ["a"], [new LineEdit(0, 0, ["x"])]));
        Assert.Equal(string.Empty, LineEditText.Apply("a\n", ["a"], [new LineEdit(0, 1, [])]));
    }
}
