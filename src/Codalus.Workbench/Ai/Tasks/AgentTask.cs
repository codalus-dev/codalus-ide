using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Codalus.Workbench.Ai.Tasks;

/// <summary>Where an agent's task is (ADR 0158).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AgentTaskState>))]
public enum AgentTaskState
{
    /// <summary>Waits until fewer tasks run than <c>ai.tasks.maxRunning</c>.</summary>
    Queued,
    Working,

    /// <summary>The agent asks something: a permission, a question.</summary>
    Waiting,

    /// <summary>The agent answered: its changes can be reviewed.</summary>
    Ready,

    /// <summary>The agent's CLI ended with an error, or couldn't start.</summary>
    Failed,

    /// <summary>Its CLI doesn't run: stopped by the user, or the IDE closed.</summary>
    Stopped,
}

/// <summary>
/// A prompt an agent works on in a worktree of its own (ADR 0158). <paramref name="BaseCommit"/> is where its branch
/// began, which its changes are shown against; <paramref name="Session"/> is its conversation's id, where the CLI takes one.
/// </summary>
public sealed record AgentTask(string Id, string Agent, string Title, string Prompt, string Worktree, string Branch, string BaseBranch, string BaseCommit, DateTimeOffset Created)
{
    public AgentTaskState State { get; init; }

    public string? Session { get; init; }

    /// <summary>The agent took the prompt, so there is a conversation to continue; false: starting it gives the prompt again.</summary>
    public bool Begun { get; init; }

    /// <summary>What the next start asks in the conversation; null: it waits for the user to type.</summary>
    public string? Next { get; init; }

    /// <summary>What its merge suggests as the message, for a task handed over from a window (M95); null: its prompt.</summary>
    public string? Summary { get; init; }

    /// <summary>Why it failed, or what it waits for, in words.</summary>
    public string? Note { get; init; }

    [JsonIgnore]
    public bool IsRunning => State is AgentTaskState.Working or AgentTaskState.Waiting;

    /// <summary>The first line of a prompt, cut at a word: what a task is called in lists and in its merge's message.</summary>
    public static string TitleOf(string prompt)
    {
        var line = prompt.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "Task";
        if (line.Length <= 72)
        {
            return line;
        }

        var cut = line.LastIndexOf(' ', 71);
        cut = cut < 40 ? 71 : cut;
        return line[..(char.IsHighSurrogate(line[cut - 1]) ? cut - 1 : cut)].TrimEnd() + "…";
    }

    /// <summary>
    /// A prompt's first words as a folder's and a branch's name: lower-case ASCII letters, digits and single dashes, 40 at
    /// most ("task" when none is left). Nothing else can be in it, so it is valid on every OS and in git.
    /// </summary>
    public static string NameOf(string prompt)
    {
        var name = new StringBuilder();
        foreach (var c in TitleOf(prompt).Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                name.Append(char.ToLowerInvariant(c));
            }
            else if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark && name.Length > 0 && name[^1] != '-')
            {
                name.Append('-');
            }
        }

        var text = name.ToString().Trim('-');
        if (text.Length > 40)
        {
            var dash = text.LastIndexOf('-', 40);
            text = text[..(dash < 15 ? 40 : dash)].Trim('-');
        }

        // Names Windows keeps for devices can't be a folder's.
        return text is "" or "con" or "prn" or "aux" or "nul" || (text.Length == 4 && (text.StartsWith("com", StringComparison.Ordinal) || text.StartsWith("lpt", StringComparison.Ordinal)) && char.IsAsciiDigit(text[3]))
            ? ("task-" + text).TrimEnd('-')
            : text;
    }

    /// <summary>The message suggested for the task's one commit: its title, then the prompt when the title isn't all of it.</summary>
    public string SuggestedMessage()
    {
        if (Summary is { Length: > 0 } summary)
        {
            return summary;
        }

        var prompt = Prompt.ReplaceLineEndings("\n").Trim();
        return prompt == Title ? Title : Title + "\n\n" + prompt;
    }
}

/// <summary>The tasks of each repository, in the user's state: never in the repository, which someone else may have written.</summary>
public sealed class AgentTaskStore(string file)
{
    private readonly Lock _gate = new();

    /// <summary>
    /// The tasks of <paramref name="repository"/> whose worktree is still there. None of them runs yet, so one that was
    /// running or queued when the IDE closed is stopped.
    /// </summary>
    public IReadOnlyList<AgentTask> Load(string repository)
    {
        lock (_gate)
        {
            return Read().TryGetValue(Key(repository), out var tasks)
                ? [.. tasks.Where(IsWhole).Where(t => Directory.Exists(t.Worktree)).Select(t => t with
                {
                    State = t.IsRunning || t.State == AgentTaskState.Queued ? AgentTaskState.Stopped : t.State,
                    Next = null,
                    Session = Guid.TryParse(t.Session, out var id) ? id.ToString("D") : null, // it becomes an argument of the CLI
                })]
                : [];
        }
    }

    /// <summary>Keeps one task as it is now. The others stay as the file has them: another window may have written it.</summary>
    public void Put(string repository, AgentTask task) => Change(repository, tasks =>
    {
        var index = tasks.FindIndex(t => t.Id == task.Id);
        if (index < 0)
        {
            tasks.Add(task);
        }
        else
        {
            tasks[index] = task;
        }
    });

    public void Remove(string repository, string id) => Change(repository, tasks => tasks.RemoveAll(t => t.Id == id));

    private void Change(string repository, Action<List<AgentTask>> change)
    {
        lock (_gate)
        {
            var all = Read();
            var tasks = all.TryGetValue(Key(repository), out var kept) ? [.. kept.Where(IsWhole)] : new List<AgentTask>();
            change(tasks);
            if (tasks.Count > 0)
            {
                all[Key(repository)] = tasks;
            }
            else if (!all.Remove(Key(repository)))
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new AgentTaskFile(all), AgentTaskJson.Default.AgentTaskFile));
            File.Move(temporary, file, overwrite: true);
        }
    }

    private static bool IsWhole(AgentTask task) =>
        task is { Id.Length: > 0, Agent.Length: > 0, Title: not null, Prompt: not null, Worktree.Length: > 0, Branch.Length: > 0, BaseBranch: not null, BaseCommit.Length: > 0 };

    private Dictionary<string, List<AgentTask>> Read()
    {
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize(File.ReadAllText(file), AgentTaskJson.Default.AgentTaskFile) is { Repositories: { } repositories })
            {
                return new Dictionary<string, List<AgentTask>>(repositories.Where(r => r.Value is not null), StringComparer.Ordinal);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable: as if there were none. The worktrees and branches are still in Git's own lists.
        }

        return new Dictionary<string, List<AgentTask>>(StringComparer.Ordinal);
    }

    private static string Key(string repository) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(repository));
}

internal sealed record AgentTaskFile(Dictionary<string, List<AgentTask>> Repositories);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentTaskFile))]
internal sealed partial class AgentTaskJson : JsonSerializerContext;
