using System.Text.Json;

namespace Codalus.Workbench.Ai.Activity;

/// <summary>
/// What Claude's hooks say while a turn runs (M91): <c>PreToolUse</c> and <c>PostToolUse</c> (the file a tool reads or
/// changes, the command it runs, its to-do list), <c>TaskCreated</c> and <c>TaskCompleted</c>, and <c>Notification</c>
/// (it waits for the user). The hook's process sends the IDE only what is read here (<see cref="Trim"/>): a file's path,
/// never its text, and a command with its secrets replaced.
/// </summary>
public static class ClaudeToolHook
{
    /// <summary>The longest command or message sent.</summary>
    private const int MaxText = 200;

    private static readonly string[] s_fields = ["file_path", "notebook_path", "offset", "command", "taskId", "subject", "status"];

    /// <summary>The hook's input cut down to what <see cref="Read"/> reads, as JSON; null when it isn't a hook's.</summary>
    public static string? Trim(TextReader input)
    {
        try
        {
            using var json = JsonDocument.Parse(input.ReadToEnd());
            var root = json.RootElement;
            if (Text(root, "hook_event_name") is not { } name)
            {
                return null;
            }

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("hook_event_name", name);
                foreach (var field in new[] { "tool_name", "task_id", "task_subject", "notification_type", "message", "cwd" })
                {
                    if (Text(root, field) is { } text)
                    {
                        writer.WriteString(field, field == "cwd" ? text : Short(text));
                    }
                }

                if (Property(root, "tool_input") is { ValueKind: JsonValueKind.Object } tool)
                {
                    writer.WriteStartObject("tool_input");
                    foreach (var field in s_fields)
                    {
                        if (Property(tool, field) is not { } value)
                        {
                            continue;
                        }

                        if (value.ValueKind == JsonValueKind.String)
                        {
                            writer.WriteString(field, field.EndsWith("_path", StringComparison.Ordinal) ? value.GetString() : Short(value.GetString()!));
                        }
                        else if (value.ValueKind == JsonValueKind.Number)
                        {
                            writer.WritePropertyName(field);
                            value.WriteTo(writer);
                        }
                    }

                    if (Property(tool, "todos") is { ValueKind: JsonValueKind.Array } todos)
                    {
                        writer.WriteStartArray("todos");
                        foreach (var todo in todos.EnumerateArray().Where(t => Text(t, "content") is not null))
                        {
                            writer.WriteStartObject();
                            writer.WriteString("content", Short(Text(todo, "content")!));
                            writer.WriteString("status", Text(todo, "status") ?? "pending");
                            writer.WriteEndObject();
                        }

                        writer.WriteEndArray();
                    }

                    writer.WriteEndObject();
                }

                // Where the change is: its patch's first line, without the patch.
                if (Property(root, "tool_response") is { } response && Property(response, "structuredPatch") is { ValueKind: JsonValueKind.Array } patch
                    && patch.GetArrayLength() > 0 && Property(patch[0], "newStart") is { ValueKind: JsonValueKind.Number } start && start.TryGetInt32(out var line))
                {
                    writer.WriteNumber("line", line);
                }

                writer.WriteEndObject();
            }

            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>The report of a trimmed hook input; null when it says nothing to show.</summary>
    public static AgentReport? Read(string text)
    {
        JsonElement root;
        try
        {
            root = JsonElement.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }

        switch (Text(root, "hook_event_name"))
        {
            case "Notification":
                // idle_prompt and the rest come after a turn, or need nothing of the user.
                return Text(root, "notification_type") is "permission_prompt" or "elicitation_dialog" or "elicitation_url_dialog" or "agent_needs_input"
                    ? new AgentReport(AgentDoing.Waiting, Text(root, "message"))
                    : null;
            case "TaskCreated" when Text(root, "task_id") is { } id:
                return new AgentReport(null) { PlanEntry = (id, Text(root, "task_subject"), null) };
            case "TaskCompleted" when Text(root, "task_id") is { } id:
                return new AgentReport(null) { PlanEntry = (id, Text(root, "task_subject"), "completed") };
            case "PreToolUse":
                return Before(root);
            case "PostToolUse" or "PostToolUseFailure":
                return After(root, failed: Text(root, "hook_event_name") == "PostToolUseFailure");
            default:
                return null;
        }
    }

    private static AgentReport? Before(JsonElement root)
    {
        var tool = Text(root, "tool_name");
        var input = Property(root, "tool_input") ?? default;
        return tool switch
        {
            null or "TodoWrite" or "TaskCreate" or "TaskUpdate" or "TaskList" or "TaskGet" => null,
            "Read" when File(root, input) is { } path => new AgentReport(AgentDoing.Reading, path) { Files = [(path, AgentFileMark.Read, Line(input, "offset"))] },
            "Edit" or "MultiEdit" or "Write" or "NotebookEdit" when File(root, input) is { } path => new AgentReport(AgentDoing.Editing, path),
            "Bash" or "PowerShell" => new AgentReport(AgentDoing.Running, Text(input, "command")),
            _ => new AgentReport(AgentDoing.UsingTool, tool),
        };
    }

    private static AgentReport? After(JsonElement root, bool failed)
    {
        var tool = Text(root, "tool_name");
        var input = Property(root, "tool_input") ?? default;
        var report = new AgentReport(null) { Finished = Before(root) is { Doing: { } doing } before ? (doing, before.Target) : null };
        return tool switch
        {
            null => null,
            _ when failed => report,
            "Edit" or "MultiEdit" or "Write" or "NotebookEdit" when File(root, input) is { } path => report with { Files = [(path, AgentFileMark.Changed, Line(root, "line"))] },
            "TodoWrite" when Property(input, "todos") is { ValueKind: JsonValueKind.Array } todos =>
                report with { Plan = [.. todos.EnumerateArray().Select(t => new AiPlanEntry(Text(t, "content") ?? "", Text(t, "status") ?? "pending"))] },
            "TaskUpdate" when Text(input, "taskId") is { } id => report with { PlanEntry = (id, Text(input, "subject"), Text(input, "status")) },
            _ => report,
        };
    }

    /// <summary>The tool's file by full path (Claude's are absolute; a relative one is the hook's folder's).</summary>
    private static string? File(JsonElement root, JsonElement input)
    {
        if ((Text(input, "file_path") ?? Text(input, "notebook_path")) is not { Length: > 0 } path)
        {
            return null;
        }

        try
        {
            return Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : Text(root, "cwd") is { } cwd && Path.IsPathFullyQualified(cwd) ? Path.GetFullPath(path, cwd) : null;
        }
        catch (ArgumentException)
        {
            return null; // a character no path has
        }
    }

    private static int? Line(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Number } offset && offset.TryGetInt32(out var line) && line > 0 ? line : null;

    /// <summary>A command or message as it's shown: its first line, its secrets replaced, not too long.</summary>
    private static string Short(string text)
    {
        // Redacted before it's cut: a secret cut in half isn't recognized.
        text = SecretRedactor.Redact(text).Text.Trim();
        var end = text.IndexOfAny(['\r', '\n']);
        text = end >= 0 ? text[..end] + "…" : text;
        return text.Length <= MaxText ? text : text[..(char.IsHighSurrogate(text[MaxText - 1]) ? MaxText - 1 : MaxText)] + "…";
    }

    private static JsonElement? Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : null;

    private static string? Text(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
}
