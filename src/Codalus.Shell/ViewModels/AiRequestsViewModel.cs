using System.Globalization;
using System.Text;
using Avalonia.Threading;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

/// <summary>What the AI Requests window asks of the shell (ADR 0162).</summary>
/// <param name="NameOf">A provider's or an agent's name as the user knows it.</param>
/// <param name="CopyAsync">Puts a text on the clipboard.</param>
/// <param name="ShowLog">Opens the request log, which also says what wasn't sent.</param>
public sealed record AiRequestsContext(AiRequests Requests, Func<string, string> NameOf, Func<string, Task> CopyAsync, Action ShowLog, EditorFont Font);

/// <summary>A text of the window with its headings' places (<c>Instructions</c>, <c>Thinking</c>…), which are the IDE's words and drawn apart.</summary>
public sealed record AiRequestText(string Text, IReadOnlyList<(int Start, int Length)> Headings)
{
    public static AiRequestText Empty { get; } = new(string.Empty, []);
}

/// <summary>
/// The AI Requests window (ADR 0162): what each AI action (Fix with AI, a review, a commit message…) sent, word for word,
/// and what came back, newest first, while it comes. In memory only.
/// </summary>
public sealed class AiRequestsViewModel : ObservableObject
{
    public const string ToolWindowId = "aiRequests";

    /// <summary>How long changes gather before the window shows them: an answer comes in many small pieces.</summary>
    private static readonly TimeSpan s_gather = TimeSpan.FromMilliseconds(100);

    private readonly AiRequestsContext _context;
    private AiRequestRow? _selected;
    private int _part;
    private int _scheduled;
    private bool _refreshing;

    public AiRequestsViewModel(AiRequestsContext context)
    {
        _context = context;
        ClearCommand = new RelayCommand(context.Requests.Clear, () => Rows.Any(r => !r.IsRunning));
        ShowLogCommand = new RelayCommand(context.ShowLog);
        CopyCommand = new RelayCommand(() => _ = context.CopyAsync(CopyText(Selected!.Request)), () => HasSelection);
        CopyPromptCommand = new RelayCommand(() => _ = context.CopyAsync(PromptText(Selected!.Request).Text), () => HasSelection);
        CopyReplyCommand = new RelayCommand(() => _ = context.CopyAsync(ReplyText(Selected!.Request).Text), () => Selected is { Request.ReplyCharacters: > 0 });
        context.Requests.Changed += (_, _) => Schedule();
        Refresh();
    }

    /// <summary>The requests, the last one first.</summary>
    public ResettableCollection<AiRequestRow> Rows { get; } = [];

    public EditorFont Font => _context.Font;

    public RelayCommand ClearCommand { get; }

    public RelayCommand ShowLogCommand { get; }

    /// <summary>The prompt and the reply.</summary>
    public RelayCommand CopyCommand { get; }

    public RelayCommand CopyPromptCommand { get; }

    public RelayCommand CopyReplyCommand { get; }

    /// <summary>The shown text changed: another request or part, or more of an answer.</summary>
    public event EventHandler? TextChanged;

    public bool IsEmpty => Rows.Count == 0;

    public bool HasSelection => Selected is not null;

    public AiRequestRow? Selected
    {
        get => _selected;
        set
        {
            // The list clears its selection while its rows change.
            if (!_refreshing && SetField(ref _selected, value))
            {
                OnSelected();
            }
        }
    }

    /// <summary>What the text shows: 0 the prompt, 1 the reply.</summary>
    public int Part
    {
        get => _part;
        set
        {
            if (value >= 0 && SetField(ref _part, value))
            {
                OnTextChanged();
            }
        }
    }

    public bool IsReply => Part == 1;

    /// <summary>The selected request's prompt or reply.</summary>
    public AiRequestText Text => Selected is not { } row ? AiRequestText.Empty : IsReply ? ReplyText(row.Request) : PromptText(row.Request);

    /// <summary>In place of a reply that hasn't begun, or never came.</summary>
    public string? Waiting => !IsReply || Selected is not { Request: { ReplyCharacters: 0 } request } ? null
        : request.State switch
        {
            AiRequestState.Running => Localizer.Get("aiRequests.waiting", "Waiting for the answer…"),
            AiRequestState.Stopped => Localizer.Get("aiRequests.stoppedEarly", "Cancelled before the answer came."),
            _ => null, // the text says why it failed
        };

    public bool IsWaiting => Waiting is not null;

    /// <summary>The selected request's numbers: characters and tokens.</summary>
    public string Summary => Selected?.Numbers ?? string.Empty;

    private void Schedule()
    {
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
        {
            Dispatcher.UIThread.Post(() => DispatcherTimer.RunOnce(Refresh, s_gather));
        }
    }

    /// <summary>Shows the requests as they are now. The selection follows the newest one unless an older one is selected.</summary>
    internal void Refresh()
    {
        Volatile.Write(ref _scheduled, 0);
        var followed = _selected is null || _selected == Rows.FirstOrDefault();
        _refreshing = true;
        try
        {
            Rows.Patch(
                [.. _context.Requests.Items.Reverse()],
                (row, request) => row.Request == request,
                request => new AiRequestRow(request, _context.NameOf(request.Answerer)),
                (row, _) => row.Update());
        }
        finally
        {
            _refreshing = false;
        }

        OnPropertyChanged(nameof(IsEmpty));
        var selected = !followed && Rows.Contains(_selected!) ? _selected : Rows.FirstOrDefault();
        if (selected != _selected)
        {
            _selected = selected;
            OnPropertyChanged(nameof(Selected));
            OnSelected();
            return;
        }

        OnPropertyChanged(nameof(Selected)); // the list let go of it while its rows changed
        OnTextChanged();
        UpdateCommands();
    }

    /// <summary>Selects a request's reply: the action it was for says it failed.</summary>
    public void Show(AiRequest request)
    {
        Refresh();
        Selected = Rows.FirstOrDefault(r => r.Request == request) ?? Selected;
        Part = 1;
    }

    private void OnSelected()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnTextChanged();
        UpdateCommands();
    }

    private void OnTextChanged()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Waiting));
        OnPropertyChanged(nameof(IsWaiting));
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateCommands()
    {
        foreach (var command in new[] { ClearCommand, CopyCommand, CopyPromptCommand, CopyReplyCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }

    /// <summary>What was sent. A provider gets the instructions and the question apart, an agent one text (ADR 0097).</summary>
    internal static AiRequestText PromptText(AiRequest request)
    {
        var text = new TextWithHeadings();
        foreach (var message in request.Messages)
        {
            if (request.Messages.Count > 1)
            {
                text.Heading(message.Role == "system" ? Localizer.Get("aiRequests.instructions", "Instructions") : Localizer.Get("aiRequests.message", "Message"));
            }

            text.Body(message.Content);
        }

        return text.Build();
    }

    /// <summary>What came back, in its order: thoughts and refused requests under headings of their own, and why it ended early.</summary>
    internal static AiRequestText ReplyText(AiRequest request)
    {
        var text = new TextWithHeadings();
        var parts = request.Reply;
        var plain = parts.All(p => p.Kind == AiReplyPartKind.Text);
        foreach (var part in parts)
        {
            if (!plain)
            {
                text.Heading(part.Kind switch
                {
                    AiReplyPartKind.Thought => Localizer.Get("aiRequests.thinking", "Thinking"),
                    AiReplyPartKind.Refused => Localizer.Get("aiRequests.refused", "Asked for, and refused by the IDE"),
                    _ => Localizer.Get("aiRequests.answer", "Answer"),
                });
            }

            text.Body(part.Text);
        }

        switch (request.State)
        {
            case AiRequestState.Failed:
                text.Heading(Localizer.Get("aiRequests.failed", "Failed"));
                text.Body(request.Error ?? Localizer.Get("aiRequests.failedUnknown", "The request ended without an answer."));
                break;
            case AiRequestState.Stopped when parts.Count > 0:
                text.Heading(Localizer.Get("aiRequests.cancelled", "Cancelled"));
                break;
        }

        return text.Build();
    }

    private static string CopyText(AiRequest request)
    {
        var text = new StringBuilder("# ").Append(Localizer.Get("aiRequests.prompt", "Prompt")).Append("\n\n").Append(PromptText(request).Text);
        return text.Append("\n\n# ").Append(Localizer.Get("aiRequests.reply", "Reply")).Append("\n\n").Append(ReplyText(request).Text).Append('\n').ToString();
    }

    private sealed class TextWithHeadings
    {
        private readonly StringBuilder _text = new();
        private readonly List<(int, int)> _headings = [];

        public void Heading(string heading)
        {
            Separate();
            _headings.Add((_text.Length, heading.Length));
            _text.Append(heading).Append('\n');
        }

        // Its end isn't trimmed: an answer that goes on only grows, so the view appends instead of loading it again.
        public void Body(string text) => _text.Append(text.ReplaceLineEndings("\n"));

        private void Separate()
        {
            if (_text.Length > 0)
            {
                _text.Append(_text[^1] == '\n' ? "\n" : "\n\n");
            }
        }

        public AiRequestText Build() => new(_text.ToString(), _headings);
    }
}

/// <summary>A request in the window's list.</summary>
public sealed class AiRequestRow(AiRequest request, string answerer) : ObservableObject
{
    public AiRequest Request { get; } = request;

    public bool IsRunning => Request.State == AiRequestState.Running;

    public string Icon => Request.State switch
    {
        AiRequestState.Running => "sync",
        AiRequestState.Done => "check",
        AiRequestState.Failed => "error",
        _ => "stop",
    };

    /// <summary>The action, and what it was about: "Fix with AI: Program.cs".</summary>
    public string Title { get; } = Subject(request) is { } subject ? $"{Action(request.Feature)}: {subject}" : Action(request.Feature);

    /// <summary>When, who answers, and how it goes: "14:03:12 · Claude (sonnet) · 4.2 s".</summary>
    public string Detail => string.Join(" · ", new[]
    {
        Request.StartedAt.LocalDateTime.ToString("T", CultureInfo.CurrentCulture),
        Request.Model is { Length: > 0 } model ? $"{answerer} ({model})" : answerer,
        Status,
    });

    private string Status => Request.State switch
    {
        AiRequestState.Running => Localizer.Get("aiRequests.running", "working…"),
        AiRequestState.Failed => Localizer.Get("aiRequests.failedState", "failed"),
        AiRequestState.Stopped => Localizer.Get("aiRequests.cancelledState", "cancelled"),
        _ => Time,
    };

    private string Time => Request.EndedAt is { } end ? TimelineRow.FormatDuration((end - Request.StartedAt).TotalMilliseconds) : string.Empty;

    public string Numbers
    {
        get
        {
            var (input, output) = Request.Tokens;
            var characters = Localizer.Format("aiRequests.characters", "{0} characters sent, {1} received", Number(Request.PromptCharacters), Number(Request.ReplyCharacters));
            var tokens = input is null && output is null ? null : Localizer.Format("aiRequests.tokens", "{0} tokens in, {1} out", input is { } i ? Number(i) : "?", output is { } o ? Number(o) : "?");
            return tokens is null ? characters : characters + " · " + tokens;
        }
    }

    public string Tooltip => Title + "\n" + Detail;

    public string AccessibleName => $"{Title}, {Detail}";

    /// <summary>What can change while it runs did.</summary>
    internal void Update()
    {
        OnPropertyChanged(nameof(Icon));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(Tooltip));
        OnPropertyChanged(nameof(AccessibleName));
    }

    private static string Number(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>The action as its button calls it; the names are <see cref="AiService"/>'s callers'.</summary>
    private static string Action(string feature) => feature switch
    {
        "fix" => Localizer.Get("aiRequests.fix", "Fix with AI"),
        "review" => Localizer.Get("aiRequests.review", "Review with AI"),
        "commit message" => Localizer.Get("aiRequests.commitMessage", "Commit message"),
        "pull request description" => Localizer.Get("aiRequests.pullRequest", "Pull request description"),
        _ => feature,
    };

    /// <summary>The files that went with it: the first one's name, and how many more. A diff of everything names none.</summary>
    private static string? Subject(AiRequest request)
    {
        var files = request.Context.Included.Where(i => i.Path is not null && i.Kind is AiContextKind.Selection or AiContextKind.Changes).Select(i => i.Path).OfType<string>().Distinct().ToList();
        return files.Count switch
        {
            0 => null,
            1 => Path.GetFileName(files[0]),
            _ => Localizer.Format("aiRequests.andMore", "{0} and {1} more", Path.GetFileName(files[0]), Number(files.Count - 1)),
        };
    }
}
