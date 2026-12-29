using System.Runtime.CompilerServices;

namespace Codalus.Workbench.Ai.Activity;

/// <summary>
/// What an AI Chat turn's tool calls say of its agent (M91): an external agent's by their ACP kind and locations, agent
/// mode's by their tool. Each file is reported once per call and mark, so a call that updates its output isn't a read
/// again. One per conversation; not thread-safe (the caller reports in order).
/// </summary>
public sealed class ChatActivity
{
    private readonly ConditionalWeakTable<AiChatTurn, HashSet<(int Step, string Path, AgentFileMark Mark)>> _reported = [];

    /// <summary>The report of <paramref name="turn"/> as it is now; a relative path is <paramref name="root"/>'s.</summary>
    public AgentReport Read(AiChatTurn turn, string root)
    {
        var reported = _reported.GetOrCreateValue(turn);
        var steps = turn.Steps;
        var files = new List<(string, AgentFileMark, int?)>();
        for (var i = 0; i < steps.Count; i++)
        {
            foreach (var (path, mark, line) in Files(steps[i], root))
            {
                if (reported.Add((i, path, mark)))
                {
                    files.Add((path, mark, line));
                }
            }
        }

        var running = steps.LastOrDefault(s => s.Outcome is null);
        return new AgentReport(running is null ? AgentDoing.Thinking : Doing(running), running is null ? null : Target(running, root)) { Files = files, Plan = turn.Plan };
    }

    private static IEnumerable<(string Path, AgentFileMark Mark, int? Line)> Files(AiAgentStep step, string root)
    {
        if (step.IsError || step.Outcome == "cancelled")
        {
            yield break; // refused or failed: it read or changed nothing for sure
        }

        if (step.Kind is null)
        {
            if (step.Tool == "read_file" && Full(step.Target, root) is { } read)
            {
                yield return (read, AgentFileMark.Read, null);
            }
        }
        else
        {
            // An edit's locations are changed files only once it's done; a read's are read as it starts.
            AgentFileMark? mark = step.Kind switch
            {
                "read" => AgentFileMark.Read,
                "edit" or "delete" or "move" when step.Outcome is not null => AgentFileMark.Changed,
                _ => null,
            };
            foreach (var location in mark is null ? [] : step.Locations)
            {
                if (Full(location.Path, root) is { } path)
                {
                    yield return (path, mark!.Value, location.Line);
                }
            }
        }

        foreach (var diff in step.Outcome is null ? [] : step.Diffs)
        {
            if (Full(diff.Path, root) is { } path)
            {
                yield return (path, AgentFileMark.Changed, null);
            }
        }
    }

    /// <summary>What a step did, as a console's hook says it; null while it runs, and for one that was refused or failed.</summary>
    public static AgentReport? Step(AiAgentStep step, string root) =>
        step.Outcome is null || step.IsError || step.Outcome == "cancelled" ? null : new AgentReport(Doing(step), Target(step, root));

    private static AgentDoing Doing(AiAgentStep step) => (step.Kind ?? step.Tool) switch
    {
        "read" or "read_file" => AgentDoing.Reading,
        "edit" or "delete" or "move" or "edit_file" or "create_file" => AgentDoing.Editing,
        "execute" or "run_command" => AgentDoing.Running,
        "think" => AgentDoing.Thinking,
        _ => AgentDoing.UsingTool,
    };

    private static string? Target(AiAgentStep step, string root) => Doing(step) is AgentDoing.Reading or AgentDoing.Editing
        ? (step.Kind is null ? Full(step.Target, root) : step.Locations is [var first, ..] ? Full(first.Path, root) : null) ?? step.Target
        : Doing(step) == AgentDoing.UsingTool && step.Kind is null ? step.Tool : step.Target;

    private static string? Full(string path, string root)
    {
        try
        {
            return path.Length == 0 ? null : Path.GetFullPath(path, Path.GetFullPath(root));
        }
        catch (ArgumentException)
        {
            return null; // a character no path has
        }
    }
}
