using System.Text.Json.Serialization;

namespace Codalus.Workbench.Ai.History;

/// <summary>What a step of an agent's turn did.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AgentStepKind>))]
public enum AgentStepKind
{
    Read,
    Edit,
    Run,
    Tool,
}

/// <summary>One step of a turn: the file (relative to the workspace when it's inside it), the command or the tool.</summary>
public sealed record AgentStep(AgentStepKind Kind, string Target, DateTimeOffset At);

/// <summary>A file a turn changed, with its texts on either side (in the history's own store) and the lines that differ.</summary>
public sealed class AgentHistoryFile
{
    /// <summary>Relative to the workspace, with <c>/</c>.</summary>
    public required string Path { get; init; }

    /// <summary>Git's letter: <c>A</c>, <c>M</c>, <c>D</c>.</summary>
    public char Status { get; init; }

    /// <summary>The file before the turn, by its blob; null when there was none, or its text wasn't kept.</summary>
    public string? Before { get; init; }

    /// <summary>The file after the turn, by its blob; null when it's gone, or its text wasn't kept.</summary>
    public string? After { get; init; }

    /// <summary>Not kept: a binary or a large file, or one of too many.</summary>
    public bool ContentLeftOut { get; init; }

    /// <summary>The lines the turn added, as <see cref="AgentLines"/> packs them.</summary>
    public string? Added { get; init; }

    /// <summary>The lines it removed.</summary>
    public string? Removed { get; init; }
}

/// <summary>A turn of a session: the prompt, what the agent did, and what changed.</summary>
public sealed class AgentHistoryTurn
{
    public required string Id { get; init; }

    /// <summary>The whole prompt, its secrets replaced; null when the agent's CLI doesn't tell it.</summary>
    public string? Prompt { get; init; }

    public DateTimeOffset Started { get; init; }

    public DateTimeOffset? Ended { get; set; }

    public List<AgentStep> Steps { get; init; } = [];

    /// <summary>Steps past <see cref="AgentHistory.MaxSteps"/>, only counted.</summary>
    public int MoreSteps { get; set; }

    public List<AgentHistoryFile> Files { get; set; } = [];
}

/// <summary>An agent's session (M92, ADR 0160): a console's conversation or an AI Chat's, with its turns, oldest first.</summary>
public sealed class AgentSession
{
    public required string Id { get; init; }

    /// <summary>What the window shows: "Claude (AI Console)", "AI Chat".</summary>
    public required string Title { get; init; }

    /// <summary>The agent's name; null for the IDE's own agent mode.</summary>
    public string? Agent { get; init; }

    /// <summary>The agent's name in <c>ai.agents</c> when its CLI can resume the conversation in AI Console.</summary>
    public string? Cli { get; init; }

    /// <summary>The conversation's id in the agent's own CLI, where one can be resumed.</summary>
    public string? Conversation { get; init; }

    public DateTimeOffset Started { get; init; }

    public List<AgentHistoryTurn> Turns { get; init; } = [];

    [JsonIgnore]
    public DateTimeOffset LastUsed => Turns.Count == 0 ? Started : Turns[^1].Ended ?? Turns[^1].Started;
}

/// <summary>A commit that has changes of these turns, and the repository it's in.</summary>
public sealed record AgentCommitLink(string Repository, List<string> Turns, string? Subject = null, DateTimeOffset At = default);

/// <summary>A turn and the session it's of.</summary>
public sealed record AgentSessionTurn(AgentSession Session, AgentHistoryTurn Turn);

internal sealed class AgentHistoryLinks
{
    public Dictionary<string, AgentCommitLink> Commits { get; init; } = [];

    /// <summary>Each repository's HEAD as its commits were last read.</summary>
    public Dictionary<string, string> Heads { get; init; } = [];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentSession))]
[JsonSerializable(typeof(AgentHistoryLinks))]
internal sealed partial class AgentHistoryJson : JsonSerializerContext;

/// <summary>A file an ended turn changed, relative to the workspace, and how to read its bytes on either side.</summary>
public sealed record AgentChangedFile(string Path, char Status, Func<CancellationToken, Task<(byte[]? Before, byte[]? After)>> ReadAsync);
