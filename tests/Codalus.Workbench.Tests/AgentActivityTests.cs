using System.Text.Json;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Ai.Acp;
using Codalus.Workbench.Ai.Activity;
using Codalus.Workbench.Ai.Cli;

namespace Codalus.Workbench.Tests;

/// <summary>M91: what running agents do, and what Claude's hooks say of it.</summary>
public sealed class AgentActivityTests
{
    private static readonly string s_folder = Path.Combine(Path.GetTempPath(), "contoso");
    private static readonly string s_file = Path.Combine(s_folder, "src", "Order.cs");

    private static string Json(string text) => JsonSerializer.Serialize(text);

    private static AgentReport? Hook(string json) => ClaudeToolHook.Trim(new StringReader(json)) is { } trimmed ? ClaudeToolHook.Read(trimmed) : null;

    private static string Tool(string hook, string tool, string input) =>
        $$"""{ "session_id": "s", "cwd": {{Json(s_folder)}}, "hook_event_name": "{{hook}}", "tool_name": "{{tool}}", "tool_input": {{input}} }""";

    [Fact]
    public void A_turn_marks_what_the_agent_reads_and_changes_until_it_ends()
    {
        var activity = new AgentActivity();
        var touched = new List<AgentFileEvent>();
        activity.FileTouched += (_, e) => touched.Add(e);

        // A hook that comes when no turn runs (late, or of another conversation) marks nothing.
        Assert.False(activity.Report("c1", new AgentReport(AgentDoing.Reading, s_file) { Files = [(s_file, AgentFileMark.Read, null)] }));
        Assert.Empty(touched);

        activity.Begin("c1", "Claude");
        Assert.Equal(AgentDoing.Thinking, Assert.Single(activity.Running).Doing);
        activity.Report("c1", new AgentReport(AgentDoing.Reading, s_file) { Files = [(s_file, AgentFileMark.Read, 12)] });
        Assert.Equal(AgentFileMark.Read, activity.MarkOf(s_file));
        activity.Report("c1", new AgentReport(AgentDoing.Thinking) { Files = [(s_file, AgentFileMark.Changed, null)] });
        activity.Report("c1", new AgentReport(null) { Files = [(s_file, AgentFileMark.Read, null)] });
        Assert.Equal(AgentFileMark.Changed, activity.MarkOf(s_file)); // reading it again doesn't take the change back
        Assert.Equal([12, null, null], touched.Select(t => t.Line));

        // Two agents: a file's mark is the stronger one, and each one's marks go with its turn.
        activity.Begin("c2", "Codex");
        activity.Report("c2", new AgentReport(null) { Files = [(s_file, AgentFileMark.Read, null)] });
        Assert.Equal(AgentFileMark.Changed, activity.Marks[s_file]);
        activity.End("c1");
        Assert.Equal(AgentFileMark.Read, activity.MarkOf(s_file));
        activity.End("c2");
        Assert.Null(activity.MarkOf(s_file));
        Assert.Empty(activity.Running);
    }

    [Fact]
    public void Changed_is_raised_only_when_something_did()
    {
        var activity = new AgentActivity();
        activity.Begin("c", "Claude");
        var changes = 0;
        activity.Changed += (_, _) => changes++;
        var report = new AgentReport(AgentDoing.Reading, s_file) { Files = [(s_file, AgentFileMark.Read, null)], Plan = [new AiPlanEntry("Look", "pending")] };
        Assert.True(activity.Report("c", report));
        Assert.False(activity.Report("c", report));
        activity.End("other");
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Claudes_tools_say_what_it_reads_changes_and_runs()
    {
        var read = Hook(Tool("PreToolUse", "Read", $$"""{ "file_path": {{Json(s_file)}}, "offset": 40, "limit": 10 }"""))!;
        Assert.Equal((AgentDoing.Reading, s_file), (read.Doing, read.Target));
        Assert.Equal((s_file, AgentFileMark.Read, (int?)40), Assert.Single(read.Files));

        // An edit is a change only once it's made: the user may refuse it.
        var before = Hook(Tool("PreToolUse", "Edit", $$"""{ "file_path": {{Json(s_file)}}, "old_string": "a", "new_string": "b" }"""))!;
        Assert.Equal(AgentDoing.Editing, before.Doing);
        Assert.Empty(before.Files);
        var after = Hook(Tool("PostToolUse", "Edit", $$"""{ "file_path": {{Json(s_file)}} }"""))!;
        Assert.Equal((s_file, AgentFileMark.Changed, (int?)null), Assert.Single(after.Files));
        Assert.Empty(Hook(Tool("PostToolUseFailure", "Edit", $$"""{ "file_path": {{Json(s_file)}} }"""))!.Files);

        var run = Hook(Tool("PreToolUse", "Bash", """{ "command": "dotnet test\necho done" }"""))!;
        Assert.Equal((AgentDoing.Running, "dotnet test…"), (run.Doing, run.Target));
        Assert.Equal((AgentDoing.UsingTool, "mcp__codalus__build"), (Hook(Tool("PreToolUse", "mcp__codalus__build", "{}")) is var mcp ? (mcp!.Doing, mcp.Target) : default));
        Assert.Equal((AgentDoing.Running, "dotnet test…"), Hook(Tool("PostToolUse", "Bash", """{ "command": "dotnet test\necho done" }"""))!.Finished);
    }

    [Fact]
    public void A_finished_tool_ends_only_what_it_began()
    {
        var activity = new AgentActivity();
        activity.Begin("c", "Claude");
        void Report(string hook, string tool, string input) => activity.Report("c", Hook(Tool(hook, tool, input))!);
        (AgentDoing, string?) Now() => (activity.Running[0].Doing, activity.Running[0].Target);
        const string Waits = """{ "hook_event_name": "Notification", "notification_type": "permission_prompt", "message": "Allow it?" }""";

        // Two tools side by side, and a to-do list whose hook comes late: the later tool is what it does.
        Report("PreToolUse", "Read", $$"""{ "file_path": {{Json(s_file)}} }""");
        Report("PreToolUse", "Bash", """{ "command": "dotnet test" }""");
        Report("PostToolUse", "Read", $$"""{ "file_path": {{Json(s_file)}} }""");
        Report("PostToolUse", "TodoWrite", """{ "todos": [] }""");
        Assert.Equal((AgentDoing.Running, "dotnet test"), Now());

        // It asks about the command: another tool's end doesn't hide that; the user's answer, or the command's end, does.
        activity.Report("c", Hook(Waits)!);
        Report("PostToolUse", "Read", $$"""{ "file_path": {{Json(s_file)}} }""");
        Assert.Equal((AgentDoing.Waiting, "Allow it?"), Now());
        activity.Answered("c");
        Assert.Equal((AgentDoing.Running, "dotnet test"), Now());
        activity.Report("c", Hook(Waits)!);
        Report("PostToolUse", "Bash", """{ "command": "dotnet test" }""");
        Assert.Equal((AgentDoing.Thinking, null), Now());
        activity.Answered("c");
        Assert.Equal((AgentDoing.Thinking, null), Now());
    }

    [Fact]
    public void A_hook_sends_neither_a_files_text_nor_a_commands_secrets()
    {
        var write = ClaudeToolHook.Trim(new StringReader(Tool("PostToolUse", "Write", $$"""{ "file_path": {{Json(s_file)}}, "content": "class Private {}" }""")))!;
        Assert.DoesNotContain("Private", write, StringComparison.Ordinal);
        var token = "ghp_" + new string('a', 36);
        var run = ClaudeToolHook.Trim(new StringReader(Tool("PreToolUse", "Bash", $$"""{ "command": "GH_TOKEN={{token}} gh api user" }""")))!;
        Assert.DoesNotContain(token, run, StringComparison.Ordinal);
        Assert.Null(ClaudeToolHook.Trim(new StringReader("not json")));
        Assert.Null(ClaudeToolHook.Trim(new StringReader("[]")));
        Assert.Null(ClaudeToolHook.Read("not json"));
    }

    [Fact]
    public void Claudes_to_do_list_is_the_plan()
    {
        var activity = new AgentActivity();
        activity.Begin("c", "Claude");
        void Report(string json) => activity.Report("c", Hook(json)!);
        IReadOnlyList<AiPlanEntry> Plan() => activity.Running[0].Plan;

        Report(Tool("PostToolUse", "TodoWrite", """{ "todos": [{ "content": "Add the test", "status": "in_progress", "activeForm": "Adding" }, { "content": "Fix it", "status": "pending" }] }"""));
        Assert.Equal([new AiPlanEntry("Add the test", "in_progress"), new AiPlanEntry("Fix it", "pending")], Plan());

        // Its task tools: one task at a time, by id.
        activity.Begin("c", "Claude");
        Assert.Empty(Plan());
        Report("""{ "hook_event_name": "TaskCreated", "task_id": "1", "task_subject": "Add the test" }""");
        Report("""{ "hook_event_name": "TaskCreated", "task_id": "2", "task_subject": "Fix it" }""");
        Report(Tool("PostToolUse", "TaskUpdate", """{ "taskId": "1", "status": "in_progress" }"""));
        Assert.Equal([new AiPlanEntry("Add the test", "in_progress"), new AiPlanEntry("Fix it", "pending")], Plan());
        Report("""{ "hook_event_name": "TaskCompleted", "task_id": "1", "task_subject": "Add the test" }""");
        Report(Tool("PostToolUse", "TaskUpdate", """{ "taskId": "2", "status": "deleted" }"""));
        Report(Tool("PostToolUse", "TaskUpdate", """{ "taskId": "9", "status": "in_progress" }""")); // an earlier turn's, without its text
        Assert.Equal([new AiPlanEntry("Add the test", "completed")], Plan());
    }

    [Fact]
    public void Claude_waits_for_the_user_until_its_next_tool()
    {
        var activity = new AgentActivity();
        activity.Begin("c", "Claude");
        activity.Report("c", Hook(Tool("PreToolUse", "Bash", "{}"))!);
        activity.Report("c", Hook("""{ "hook_event_name": "Notification", "message": "Claude needs your permission", "notification_type": "permission_prompt" }""")!);
        Assert.Equal((AgentDoing.Waiting, "Claude needs your permission"), (activity.Running[0].Doing, activity.Running[0].Target));
        activity.Report("c", Hook(Tool("PostToolUse", "Bash", "{}"))!);
        Assert.Equal(AgentDoing.Thinking, activity.Running[0].Doing);
        Assert.Null(Hook("""{ "hook_event_name": "Notification", "message": "Claude is waiting for your input", "notification_type": "idle_prompt" }"""));
    }

    [Fact]
    public void Claude_never_waits_for_the_activity_hooks()
    {
        var hook = new AcpMcpServerStdio("codalus", "/opt/codalus/codalus", ["agent-turn", "--agent-session", "abc123"], []);
        var hooks = JsonElement.Parse(AgentConsoleLauncher.ClaudeHooksJson(AgentConsoleLauncher.ShellCommand(hook)!)).GetProperty("hooks");
        foreach (var entry in hooks.EnumerateObject())
        {
            var command = entry.Value[0].GetProperty("hooks")[0];
            var waits = entry.Name is "UserPromptSubmit" or "Stop"; // the checkpoints are taken before Claude goes on
            Assert.Equal(!waits, command.TryGetProperty("async", out var async) && async.GetBoolean());
            Assert.Equal(!waits, command.GetProperty("command").GetString()!.EndsWith(" tool", StringComparison.Ordinal));
        }

        Assert.Equal(8, hooks.EnumerateObject().Count());
    }

    [Fact]
    public void A_chat_agents_tool_calls_say_the_same_each_once()
    {
        var chat = new ChatActivity();
        var turn = new AiChatTurn("Fix it", AiPreparedContext.None, null);
        var other = Path.Combine(s_folder, "Other.cs");
        turn.AddStep(new AiAgentStep("read", "Read Order.cs", null) { Id = "1", Kind = "read", Status = "in_progress", Locations = [new AiAgentLocation(s_file, 7)] });
        turn.AddStep(new AiAgentStep("edit", "Edit Other.cs", null) { Id = "2", Kind = "edit", Status = "pending", Locations = [new AiAgentLocation(other, null)] });
        turn.SetPlan([new AiPlanEntry("Look", "in_progress")]);
        var first = chat.Read(turn, s_folder);
        Assert.Equal((s_file, AgentFileMark.Read, (int?)7), Assert.Single(first.Files)); // the edit isn't made yet
        Assert.Equal((AgentDoing.Editing, other), (first.Doing, first.Target));
        Assert.Equal("Look", Assert.Single(first.Plan!).Content);

        turn.UpdateStep("1", s => s with { Status = "completed", Outcome = "done", Output = "text" });
        turn.UpdateStep("2", s => s with { Status = "completed", Outcome = "done", Diffs = [new AiStepDiff(other, "a", "b", false)] });
        var second = chat.Read(turn, s_folder);
        Assert.Equal((other, AgentFileMark.Changed, (int?)null), Assert.Single(second.Files));
        Assert.Equal(AgentDoing.Thinking, second.Doing);
        Assert.Empty(chat.Read(turn, s_folder).Files);

        // Agent mode's own tools, with paths of the workspace; a refused change is none.
        turn.AddStep(new AiAgentStep("read_file", "src/Order.cs", null));
        turn.AddStep(new AiAgentStep("edit_file", "Other.cs", "rejected", IsError: true));
        Assert.Equal((s_file, AgentFileMark.Read, (int?)null), Assert.Single(chat.Read(turn, s_folder).Files));
    }
}
