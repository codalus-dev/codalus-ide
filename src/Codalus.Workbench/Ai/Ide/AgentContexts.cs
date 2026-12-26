using System.Globalization;

namespace Codalus.Workbench.Ai.Ide;

/// <summary>What Send to Agent hands over (M90): each kind has a prompt of its own.</summary>
public enum AgentContextKind
{
    Diagnostic,
    TestFailure,
    Exception,
    CallStack,
    HotPath,
    Request,
    MergeConflict,
    FindResults,
    Output,
}

/// <summary>
/// A problem the user sent to an agent, as the IDE showed it then: the agent may ask minutes later, when the debugger has
/// moved on or the test ran again. <see cref="Text"/> has its secrets replaced.
/// </summary>
public sealed record AgentContext(string Id, AgentContextKind Kind, string Title, string Text);

/// <summary>
/// The problems sent to agents (M90, D83): an agent with the IDE's tools gets a short reference and reads the details
/// with <c>get_context</c>; one without them gets the text itself. Kept in memory, the newest <see cref="Capacity"/>.
/// </summary>
public sealed class AgentContexts
{
    public const int Capacity = 50;

    /// <summary>The most text kept of a problem, and the most typed into a prompt.</summary>
    public const int MaxLength = 60_000, MaxTypedLength = 6_000;

    private readonly Lock _gate = new();
    private readonly List<AgentContext> _items = [];
    private int _last;

    /// <summary>Keeps a problem, with its secrets replaced and its middle left out when it's very long.</summary>
    public AgentContext Add(AgentContextKind kind, string title, string text)
    {
        title = OneLine(SecretRedactor.Redact(title).Text);
        text = Shorten(SecretRedactor.Redact(text).Text.ReplaceLineEndings("\n").Trim('\n'), MaxLength);
        lock (_gate)
        {
            var context = new AgentContext("ctx-" + (++_last).ToString(CultureInfo.InvariantCulture), kind, title, text);
            _items.Add(context);
            if (_items.Count > Capacity)
            {
                _items.RemoveAt(0);
            }

            return context;
        }
    }

    /// <summary>What <c>get_context</c> answers.</summary>
    public string Describe(string? id)
    {
        lock (_gate)
        {
            if (_items.Find(c => string.Equals(c.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } found)
            {
                return found.Title + "\n\n" + found.Text;
            }

            return _items.Count == 0
                ? "The user has sent nothing to an agent in this session of the IDE."
                : $"There is no context '{id}'. The newest: " + string.Join("; ", _items.TakeLast(5).Reverse().Select(c => $"{c.Id} ({c.Title})")) + ".";
        }
    }

    /// <summary>Forgets everything: another folder was opened.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
        }
    }

    /// <summary>
    /// What is typed into the agent's prompt, for the user to edit and send: the kind's question, then the reference, or
    /// the text for an agent without the IDE's tools. Without <paramref name="multiline"/> a line break would send the
    /// prompt half-written, so the text becomes one line.
    /// </summary>
    public static string Prompt(AgentContext context, bool ideTools, bool multiline)
    {
        var question = Question(context.Kind);
        if (ideTools)
        {
            return $"{question} {context.Title} (details: the IDE's tool get_context, id {context.Id}) ";
        }

        var text = Shorten(context.Text, MaxTypedLength);
        return multiline
            ? $"{question} {context.Title}\n\n{text}\n"
            : $"{question} {context.Title}: {string.Join(" | ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))} ";
    }

    /// <summary>The agent's instruction for a kind: English, as the IDE's other prompts, whatever the UI's language.</summary>
    public static string Question(AgentContextKind kind) => kind switch
    {
        AgentContextKind.Diagnostic => "Fix this problem:",
        AgentContextKind.TestFailure => "Find out why this fails, and fix it:",
        AgentContextKind.Exception => "Find out why this exception is thrown, and fix it:",
        AgentContextKind.CallStack => "Explain how the program got here:",
        AgentContextKind.HotPath => "Make this hot path faster:",
        AgentContextKind.Request => "Find out why this request is slow or fails, and fix it:",
        AgentContextKind.MergeConflict => "Resolve this merge conflict, keeping the intent of both sides:",
        AgentContextKind.FindResults => "Look at these search results:",
        _ => "Explain this output, and fix what's wrong:",
    };

    /// <summary>The start and the end of a long text: a stack's top and an output's last lines say the most.</summary>
    internal static string Shorten(string text, int length)
    {
        if (text.Length <= length)
        {
            return text;
        }

        var half = length / 2;
        var (head, tail) = (half, text.Length - half);
        if (char.IsHighSurrogate(text[head - 1]))
        {
            head--;
        }

        if (char.IsLowSurrogate(text[tail]))
        {
            tail++;
        }

        return $"{text[..head]}\n[… {(tail - head).ToString(CultureInfo.InvariantCulture)} characters left out …]\n{text[tail..]}";
    }

    private static string OneLine(string text)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= 200 ? line : line[..(char.IsHighSurrogate(line[198]) ? 198 : 199)] + "…";
    }
}
