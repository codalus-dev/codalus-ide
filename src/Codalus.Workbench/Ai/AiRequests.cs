using System.Globalization;
using System.Text;
using Codalus.Plugins.Protocol;

namespace Codalus.Workbench.Ai;

/// <summary>Where an AI action's request is.</summary>
public enum AiRequestState
{
    Running,
    Done,
    Failed,

    /// <summary>The user cancelled it.</summary>
    Stopped,
}

/// <summary>What a piece of an answer is.</summary>
public enum AiReplyPartKind
{
    /// <summary>The answer itself.</summary>
    Text,

    /// <summary>What an external agent thought on its way to it.</summary>
    Thought,

    /// <summary>Something an external agent asked the IDE for, which was refused (ADR 0097).</summary>
    Refused,
}

/// <summary>A piece of an answer, in the order it came; text and thoughts that follow each other are one piece.</summary>
public sealed record AiReplyPart(AiReplyPartKind Kind, string Text);

/// <summary>
/// One request of an AI action (Fix with AI, a review, a commit message…, ADR 0162): exactly what was sent, after the
/// exclusions and the redaction of <see cref="AiService"/>'s boundary, and everything that came back, as it comes. Safe
/// to read and write on any thread.
/// </summary>
public sealed class AiRequest
{
    private readonly Lock _gate = new();
    private readonly List<(AiReplyPartKind Kind, StringBuilder Text)> _reply = [];
    private readonly Action _changed;
    private string? _model;
    private AiRequestState _state;
    private string? _error;
    private DateTimeOffset? _endedAt;
    private int? _inputTokens;
    private int? _outputTokens;
    private long _replyCharacters;

    internal AiRequest(int id, string feature, string answerer, string? model, IReadOnlyList<ChatMessageDto> messages, AiPreparedContext context, Action changed)
    {
        Id = id;
        Feature = feature;
        Answerer = answerer;
        _model = model;
        Messages = messages;
        Context = context;
        _changed = changed;
    }

    public int Id { get; }

    /// <summary>The action that asked, as the request log names it: <c>fix</c>, <c>review</c>, <c>commit message</c>….</summary>
    public string Feature { get; }

    /// <summary>The provider's id, or the external agent's name.</summary>
    public string Answerer { get; }

    /// <summary>What was sent, message by message: the instructions (<c>system</c>), then the question with its context.</summary>
    public IReadOnlyList<ChatMessageDto> Messages { get; }

    /// <summary>What went with the question, and what was left out.</summary>
    public AiPreparedContext Context { get; }

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    /// <summary>The model that answers; null while it isn't known, or when an agent doesn't say.</summary>
    public string? Model
    {
        get => Read(() => _model);
        internal set => Write(() => _model = value);
    }

    public AiRequestState State => Read(() => _state);

    /// <summary>Why it failed.</summary>
    public string? Error => Read(() => _error);

    public DateTimeOffset? EndedAt => Read(() => _endedAt);

    /// <summary>The tokens the provider counted, when it says.</summary>
    public (int? Input, int? Output) Tokens => Read(() => (_inputTokens, _outputTokens));

    public long PromptCharacters => Messages.Sum(m => (long)m.Content.Length);

    public long ReplyCharacters => Read(() => _replyCharacters);

    /// <summary>The answer so far, piece by piece.</summary>
    public IReadOnlyList<AiReplyPart> Reply => Read<IReadOnlyList<AiReplyPart>>(() => [.. _reply.Select(p => new AiReplyPart(p.Kind, p.Text.ToString()))]);

    internal void Append(AiReplyPartKind kind, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        Write(() =>
        {
            if (_reply is [.., var last] && last.Kind == kind && kind != AiReplyPartKind.Refused)
            {
                last.Text.Append(text);
            }
            else
            {
                _reply.Add((kind, new StringBuilder(text)));
            }

            _replyCharacters += text.Length;
        });
    }

    internal void End(AiRequestState state, string? error = null, int? inputTokens = null, int? outputTokens = null) => Write(() =>
    {
        _state = state;
        _error = error;
        _inputTokens = inputTokens;
        _outputTokens = outputTokens;
        _endedAt = DateTimeOffset.Now;
    });

    /// <summary>Ends a request whose failure nobody named: it never stays running.</summary>
    internal void EndIfRunning()
    {
        if (State == AiRequestState.Running)
        {
            End(AiRequestState.Failed);
        }
    }

    private T Read<T>(Func<T> read)
    {
        lock (_gate)
        {
            return read();
        }
    }

    private void Write(Action write)
    {
        lock (_gate)
        {
            write();
        }

        _changed();
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Feature} ({Answerer}): {State}");
}

/// <summary>
/// The AI actions' requests of this session, oldest first, for the AI Requests window (ADR 0162). In memory only: they
/// hold the workspace's text, so nothing of them is written to disk or to the request log, and closing the IDE forgets
/// them. The oldest go first past <see cref="MaxRequests"/> or <see cref="MaxCharacters"/>.
/// </summary>
public sealed class AiRequests
{
    public const int MaxRequests = 100;

    /// <summary>The most text kept (prompts and answers together).</summary>
    public const long MaxCharacters = 10_000_000;

    private readonly Lock _gate = new();
    private readonly List<AiRequest> _items = [];
    private int _lastId;

    /// <summary>A request started, went on or ended, or the list was cleared (any thread).</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<AiRequest> Items
    {
        get
        {
            lock (_gate)
            {
                return [.. _items];
            }
        }
    }

    internal AiRequest Start(string feature, string answerer, string? model, IReadOnlyList<ChatMessageDto> messages, AiPreparedContext context)
    {
        AiRequest request;
        lock (_gate)
        {
            request = new AiRequest(++_lastId, feature, answerer, model, messages, context, () => Changed?.Invoke(this, EventArgs.Empty));
            _items.Add(request);
            var characters = _items.Sum(r => r.PromptCharacters + r.ReplyCharacters);
            while (_items.Count > 1 && (_items.Count > MaxRequests || characters > MaxCharacters))
            {
                characters -= _items[0].PromptCharacters + _items[0].ReplyCharacters;
                _items.RemoveAt(0);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return request;
    }

    /// <summary>Forgets every request but those still running.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _items.RemoveAll(r => r.State != AiRequestState.Running);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
