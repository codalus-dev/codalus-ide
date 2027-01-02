using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using Codalus.Shell.Docking;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Git;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Projects;

namespace Codalus.Shell.ViewModels;

/// <summary>The AI review of a change (M94, ADR 0157), in a document tab: one per repository's changes, and one per comparison.</summary>
public sealed class AiReviewDocument : ShellDocument
{
    public AiReviewDocument(AiReviewViewModel viewModel)
    {
        Id = IdOf(viewModel.Scope.Id);
        Title = Localizer.Format("msg.aiReview.title", "AI Review: {0}", viewModel.Scope.Title);
        ViewModel = viewModel;
    }

    public static string IdOf(string scope) => "ai-review:" + scope;

    public override string Kind => "aiReview";

    public override string? TabIcon => "sparkle";

    public AiReviewViewModel ViewModel { get; }

    public override bool OnClose()
    {
        var closing = base.OnClose();
        if (closing)
        {
            ViewModel.Close();
        }

        return closing;
    }
}

/// <summary>What a review is of.</summary>
/// <param name="Id">Tells it from other reviews.</param>
/// <param name="Title">"Changes", "main → feature/sign-in".</param>
/// <param name="ReadAsync">The change as it is now, a request per repository; a repository without one is left out.</param>
public sealed record AiReviewScope(string Id, string Title, Func<CancellationToken, Task<AiReviewChange>> ReadAsync);

/// <summary>A change to review: what the next commit takes.</summary>
/// <param name="Staged">Whether it's the staged changes; null for a comparison.</param>
public sealed record AiReviewChange(IReadOnlyList<AiReviewRequest> Requests, bool? Staged)
{
    /// <summary>The change itself, to know whether another review is of the same one.</summary>
    public string Text => string.Join('\n', Requests.Select(r => r.Root + "\n" + r.Diff));
}

/// <summary>What the review needs from the shell.</summary>
/// <param name="AddEvidence">What the IDE knows about a request's files, and the rules that hold for them.</param>
/// <param name="Open">Opens a comment's diff at its line.</param>
/// <param name="Fix">Asks AI for a fix and shows it to apply; true when it was applied.</param>
/// <param name="FixMany">
/// Asks AI for the fixes of several comments and shows them together to apply; the ones applied. The action hears of each
/// comment as its turn comes (false) and ends (true), on the UI thread; the source stops it.
/// </param>
/// <param name="ShowRequest">Shows a failed request in AI Requests: what was asked, and what came back.</param>
public sealed record AiReviewContext(
    AiService Ai,
    Func<AiReviewRequest, CancellationToken, Task<AiReviewRequest>> AddEvidence,
    Func<AiReviewCommentViewModel, Task> Open,
    Func<AiReviewCommentViewModel, Task<bool>> Fix,
    Func<IReadOnlyList<AiReviewCommentViewModel>, Action<AiReviewCommentViewModel, bool>, CancellationTokenSource, Task<IReadOnlyList<AiReviewCommentViewModel>>> FixMany,
    Action<AiRequest> ShowRequest);

/// <summary>A comment in the review's list and in the diffs.</summary>
public sealed class AiReviewCommentViewModel(AiReviewComment comment, string relativePath, bool? staged) : ObservableObject
{
    public AiReviewComment Comment { get; private set; } = comment;

    /// <summary>Whether the reviewed text is the index's; null for a comparison's.</summary>
    public bool? Staged { get; } = staged;

    public string Text => Comment.Text;

    /// <summary>AI is writing its fix, or its fix shows to apply.</summary>
    public bool IsFixing
    {
        get => _isFixing;
        internal set => SetField(ref _isFixing, value);
    }

    private bool _isFixing;

    public string FileName { get; } = Path.GetFileName(comment.Path);

    public string Folder { get; } = Path.GetDirectoryName(relativePath.Replace('/', Path.DirectorySeparatorChar)) ?? string.Empty;

    public string Location => string.Create(CultureInfo.InvariantCulture, $"{relativePath}:{Comment.Line}");

    public string Line => Localizer.Format("msg.aiReview.line", "Line {0}", Comment.Line);

    /// <summary>
    /// A fix changed the comment's file: its line goes along with the lines added or removed above it. One that the fix
    /// itself changed keeps its number, as the comment is then about text that's gone.
    /// </summary>
    internal void Follow(string before, string after)
    {
        var lines = AiReviewFixes.Split(before);
        if (Comment.FindIn(lines) is not { } line)
        {
            return;
        }

        var moved = line;
        foreach (var edit in AiReviewFixes.Edits(lines, AiReviewFixes.Split(after)).TakeWhile(e => e.Line < line))
        {
            if (edit.Removed > 0 && edit.Line + edit.Removed >= line)
            {
                return;
            }

            moved += edit.Added.Length - edit.Removed;
        }

        if (moved != Comment.Line)
        {
            Comment = Comment with { Line = moved };
            OnPropertyChanged(nameof(Line));
            OnPropertyChanged(nameof(Location));
            OnPropertyChanged(nameof(AccessibleName));
        }
    }

    public bool IsHigh => Comment.Severity == AiReviewSeverity.High;

    public bool IsMedium => Comment.Severity == AiReviewSeverity.Medium;

    public string Severity => Comment.Severity switch
    {
        AiReviewSeverity.High => Localizer.Get("msg.aiReview.high", "High"),
        AiReviewSeverity.Medium => Localizer.Get("msg.aiReview.medium", "Medium"),
        _ => Localizer.Get("msg.aiReview.low", "Low"),
    };

    public string AccessibleName => $"{Severity}, {FileName}, {Line}: {Text}";

    /// <summary>A comment on one line of a diff.</summary>
    public string Summary
    {
        get
        {
            var text = Text.ReplaceLineEndings(" ");
            return $"◆ {Severity}: {(text.Length > 120 ? text[..119] + "…" : text)}";
        }
    }
}

/// <summary>
/// A review and its comments: run on demand, or before a commit (<see cref="ReviewAsync"/> tells the commit how it went).
/// The comments show in this list and in the diffs of their files, and go one by one as they're fixed or dismissed.
/// </summary>
public sealed class AiReviewViewModel : ObservableObject
{
    private readonly AiReviewContext _context;
    private readonly RelayCommand _reviewCommand;
    private readonly RelayCommand _stopCommand;
    private readonly RelayCommand _openCommand;
    private readonly RelayCommand _fixCommand;
    private readonly RelayCommand _fixManyCommand;
    private readonly RelayCommand _dismissCommand;
    private CancellationTokenSource? _running;
    private AiReviewCommentViewModel? _selected;
    private string? _error;
    private AiRequest? _failed;
    private string _progress = string.Empty;
    private string? _skipped;
    private string? _reviewed;
    private int _files;
    private bool _fixing;
    private CancellationTokenSource? _fixingMany;
    private IReadOnlyList<AiReviewCommentViewModel> _selection = [];

    public AiReviewViewModel(AiReviewScope scope, AiReviewContext context)
    {
        Scope = scope;
        _context = context;
        _reviewCommand = new RelayCommand(() => _ = ReviewAsync(), () => !IsBusy);
        _stopCommand = new RelayCommand(() => (_running ?? _fixingMany)?.Cancel(), () => IsBusy);
        _openCommand = new RelayCommand(row => _ = OpenAsync(row), row => Row(row) is not null);
        _fixCommand = new RelayCommand(row => _ = FixAsync(row), row => !_fixing && Row(row) is { Staged: not null });
        _fixManyCommand = new RelayCommand(() => _ = FixManyAsync(), () => !_fixing && !IsBusy && CanFix);
        _dismissCommand = new RelayCommand(row => Dismiss(row is AiReviewCommentViewModel one ? [one] : _selection.Count > 0 ? _selection : _selected is { } selected ? [selected] : []), row => Row(row) is not null);
        ShowRequestCommand = new RelayCommand(() =>
        {
            if (_failed is { } failed)
            {
                context.ShowRequest(failed);
            }
        });
    }

    public AiReviewScope Scope { get; }

    public ObservableCollection<AiReviewCommentViewModel> Comments { get; } = [];

    /// <summary>The comments changed: the diffs draw theirs again.</summary>
    public event EventHandler? CommentsChanged;

    public ICommand ReviewCommand => _reviewCommand;

    public ICommand StopCommand => _stopCommand;

    /// <summary>These take the comment, or act on the selected one.</summary>
    public ICommand OpenCommand => _openCommand;

    public ICommand FixCommand => _fixCommand;

    /// <summary>Fixes the selected comments when there are several, else all of them.</summary>
    public ICommand FixManyCommand => _fixManyCommand;

    /// <summary>Without a comment, it takes every selected one.</summary>
    public ICommand DismissCommand => _dismissCommand;

    /// <summary>Shows the request that failed the review in AI Requests.</summary>
    public ICommand ShowRequestCommand { get; }

    /// <summary>A comparison's comments are on committed text: there's no file here to fix.</summary>
    public bool CanFix => Comments.Any(c => c.Staged is not null);

    /// <summary>Fix All shows: there are comments to fix, and nothing runs.</summary>
    public bool CanFixMany => CanFix && !IsBusy;

    public AiReviewCommentViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
            {
                Requery();
            }
        }
    }

    /// <summary>The selected comments, in the list's order (set by the view); <see cref="Selected"/> is one of them.</summary>
    public IReadOnlyList<AiReviewCommentViewModel> Selection
    {
        get => _selection;
        set
        {
            _selection = [.. Comments.Where(value.Contains)];
            OnPropertyChanged(nameof(FixManyText));
            OnPropertyChanged(nameof(FixManyTip));
        }
    }

    /// <summary>"Fix All", or "Fix Selected (3)" with several selected.</summary>
    public string FixManyText => _selection.Count > 1
        ? Localizer.Format("msg.aiReview.fixSelected", "Fix Selected ({0})", _selection.Count)
        : Localizer.Get("msg.aiReview.fixAll", "Fix All");

    public string FixManyTip => _selection.Count > 1
        ? Localizer.Get("msg.aiReview.fixSelectedTip", "Ask AI to fix the selected comments, shown together as changes to apply")
        : Localizer.Get("msg.aiReview.fixAllTip", "Ask AI to fix every comment, shown together as changes to apply. Select some (Ctrl+click, Shift+click) to fix only those.");

    public bool IsRunning => _running is not null;

    /// <summary>AI is fixing several comments.</summary>
    public bool IsFixingMany => _fixingMany is not null;

    /// <summary>A review runs, or AI fixes several comments: Stop ends it.</summary>
    public bool IsBusy => IsRunning || IsFixingMany;

    public string? Error
    {
        get => _error;
        private set
        {
            if (SetField(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _error is not null;

    /// <summary>The user stopped the review: <see cref="Error"/> says so, and it isn't drawn as a failure.</summary>
    public bool WasStopped { get; private set; }

    /// <summary>The review failed on a request, not before one was sent (no provider, a Git error).</summary>
    public bool HasFailedRequest => _failed is not null;

    /// <summary>Which changed files weren't reviewed, and why.</summary>
    public string? Skipped
    {
        get => _skipped;
        private set
        {
            if (SetField(ref _skipped, value))
            {
                OnPropertyChanged(nameof(HasSkipped));
            }
        }
    }

    public bool HasSkipped => _skipped is not null;

    /// <summary>What the last review was of: null before one ended well.</summary>
    public bool? Staged { get; private set; }

    public string Summary => IsBusy ? _progress
        : _reviewed is null ? string.Empty
        : Comments.Count == 0 ? string.Empty
        : Comments.Count == 1 ? Localizer.Get("msg.aiReview.oneComment", "1 comment. AI can be wrong: check each one.")
        : Localizer.Format("msg.aiReview.comments", "{0} comments. AI can be wrong: check each one.", Comments.Count);

    public bool IsEmpty => !IsRunning && Comments.Count == 0 && _error is null;

    public string EmptyText => _reviewed is null ? Localizer.Get("msg.aiReview.notReviewed", "The changes aren't reviewed yet.")
        : _files == 0 ? Localizer.Get("msg.aiReview.nothingToReview", "There are no changes to review.")
        : _dismissed > 0 ? Localizer.Get("msg.aiReview.allDone", "Every comment is fixed or dismissed.")
        : _files == 1 ? Localizer.Get("msg.aiReview.nothingFoundInOne", "The review found nothing to fix in 1 file.")
        : Localizer.Format("msg.aiReview.nothingFound", "The review found nothing to fix in {0} files.", _files);

    private int _dismissed;

    /// <summary>Whether the last review is of this change.</summary>
    public bool IsOf(AiReviewChange change) => _reviewed == change.Text;

    /// <summary>
    /// Reviews the change as it is now; <paramref name="change"/> when it's read already. True when it ended: false for one
    /// that was stopped or failed, with <see cref="Error"/> saying why. A review that's running is waited for by no one:
    /// it answers false.
    /// </summary>
    public async Task<bool> ReviewAsync(AiReviewChange? change = null)
    {
        if (IsBusy)
        {
            return false;
        }

        using var cancel = new CancellationTokenSource();
        _running = cancel;
        SetFailure(null);
        Skipped = null;
        _reviewed = null;
        _dismissed = 0;
        _progress = Localizer.Get("msg.aiReview.reading", "Reading the changes…");
        var last = _context.Ai.Requests.Items is [.., var newest] ? newest.Id : 0;
        Comments.Clear();
        Notify();
        try
        {
            change ??= await Scope.ReadAsync(cancel.Token).ConfigureAwait(true);
            var files = 0;
            var skipped = new List<AiReviewSkipped>();
            foreach (var request in change.Requests)
            {
                var full = await _context.AddEvidence(request, cancel.Token).ConfigureAwait(true);
                var progress = new Progress<(int Request, int Of)>(p => Ui.Post(() =>
                {
                    if (_running == cancel)
                    {
                        _progress = p.Of == 1 ? Localizer.Get("msg.aiReview.reviewing", "Reviewing the changes…")
                            : Localizer.Format("msg.aiReview.reviewingPart", "Reviewing the changes, part {0} of {1}…", p.Request, p.Of);
                        OnPropertyChanged(nameof(Summary));
                    }
                }));
                var result = await Task.Run(() => AiReview.RunAsync(_context.Ai, full, progress, cancel.Token), cancel.Token).ConfigureAwait(true);
                cancel.Token.ThrowIfCancellationRequested();
                files += result.Reviewed.Count;
                skipped.AddRange(result.Skipped);
                foreach (var comment in result.Comments)
                {
                    Comments.Add(new AiReviewCommentViewModel(comment, Path.GetRelativePath(request.Root, comment.Path).Replace('\\', '/'), change.Staged));
                }
            }

            _files = files;
            Staged = change.Staged;
            _reviewed = change.Text;
            Skipped = SkippedText(skipped);
            return true;
        }
        catch (OperationCanceledException)
        {
            Comments.Clear();
            SetFailure(Localizer.Get("msg.aiReview.stopped", "The review was stopped."), wasStopped: true);
            return false;
        }
        catch (Exception ex) when (ex is AiUnavailableException or GitException or IOException)
        {
            Comments.Clear();
            SetFailure(
                ex is AiUnavailableException { NeedsConfiguration: true }
                    ? Localizer.Format("msg.ai.failedConfigure", "{0} Configure the provider in Tools → AI.", ex.Message)
                    : ex.Message,
                request: _context.Ai.Requests.Items.LastOrDefault(r => r.State == AiRequestState.Failed && r.Id > last));
            return false;
        }
        finally
        {
            _running = null;
            Notify();
        }
    }

    private void SetFailure(string? error, bool wasStopped = false, AiRequest? request = null)
    {
        WasStopped = wasStopped;
        _failed = request;
        Error = error;
        OnPropertyChanged(nameof(WasStopped));
        OnPropertyChanged(nameof(HasFailedRequest));
    }

    /// <summary>
    /// The comments on a file's lines, by one-based line in its text now: a comment whose line changed since isn't there.
    /// </summary>
    public IReadOnlyDictionary<int, List<AiReviewCommentViewModel>> CommentsOn(string path, IReadOnlyList<string> lines)
    {
        var on = new Dictionary<int, List<AiReviewCommentViewModel>>();
        foreach (var comment in Comments.Where(c => SolutionService.PathComparer.Equals(c.Comment.Path, path)))
        {
            if (comment.Comment.FindIn(lines) is { } line)
            {
                (on.TryGetValue(line, out var list) ? list : on[line] = []).Add(comment);
            }
        }

        return on;
    }

    /// <summary>The document closed: its comments leave the diffs, and a running review stops.</summary>
    public void Close()
    {
        _running?.Cancel();
        _fixingMany?.Cancel();
        Comments.Clear();
        _reviewed = null;
        CommentsChanged?.Invoke(this, EventArgs.Empty);
    }

    private AiReviewCommentViewModel? Row(object? parameter) => parameter as AiReviewCommentViewModel ?? _selected;

    private Task OpenAsync(object? row) => Row(row) is { } comment ? _context.Open(comment) : Task.CompletedTask;

    private async Task FixAsync(object? row)
    {
        if (_fixing || Row(row) is not { } comment)
        {
            return;
        }

        _fixing = true;
        comment.IsFixing = true;
        Requery();
        try
        {
            if (await _context.Fix(comment).ConfigureAwait(true))
            {
                Dismiss([comment]);
            }
        }
        finally
        {
            _fixing = false;
            comment.IsFixing = false;
            Requery();
        }
    }

    private async Task FixManyAsync()
    {
        if (_fixing || IsBusy)
        {
            return;
        }

        IReadOnlyList<AiReviewCommentViewModel> comments = [.. (_selection.Count > 1 ? _selection : Comments).Where(c => c.Staged is not null)];
        if (comments.Count == 0)
        {
            return;
        }

        using var cancel = new CancellationTokenSource();
        var ended = 0;
        void Say() => _progress = comments.Count == 1 ? Localizer.Get("msg.aiReview.fixing", "Asking AI for a fix…")
            : Localizer.Format("msg.aiReview.fixingMany", "Asking AI for fixes: {0} of {1} comments done…", ended, comments.Count);
        _fixing = true;
        _fixingMany = cancel;
        Say();
        Notify();
        IReadOnlyList<AiReviewCommentViewModel> applied = [];
        try
        {
            applied = await _context.FixMany(comments, (comment, isDone) =>
            {
                if (_fixingMany != cancel)
                {
                    return; // heard late
                }

                comment.IsFixing = !isDone;
                ended += isDone ? 1 : 0;
                Say();
                OnPropertyChanged(nameof(Summary));
            }, cancel).ConfigureAwait(true);
        }
        finally
        {
            foreach (var comment in comments)
            {
                comment.IsFixing = false;
            }

            _fixing = false;
            _fixingMany = null;
            Notify();
        }

        Dismiss(applied);
    }

    private void Dismiss(IReadOnlyList<AiReviewCommentViewModel> comments)
    {
        var first = -1;
        foreach (var comment in comments.ToList())
        {
            if (Comments.IndexOf(comment) is >= 0 and var index)
            {
                first = first < 0 ? index : Math.Min(first, index);
                Comments.RemoveAt(index);
                _dismissed++;
            }
        }

        if (first < 0)
        {
            return;
        }

        Selected = Comments.Count > 0 ? Comments[Math.Min(first, Comments.Count - 1)] : null;
        Notify();
    }

    private static string? SkippedText(List<AiReviewSkipped> skipped)
    {
        const int Named = 5;
        var parts = new List<string>();
        foreach (var why in skipped.Where(s => s.Why != AiReviewSkip.NoText).GroupBy(s => s.Why).OrderBy(g => g.Key))
        {
            var names = string.Join(", ", why.Take(Named).Select(s => s.Path)) + (why.Count() > Named ? ", …" : string.Empty);
            parts.Add(why.Key == AiReviewSkip.Excluded
                ? Localizer.Format("msg.aiReview.skippedExcluded", "Not reviewed, as they're excluded from AI: {0}", names)
                : Localizer.Format("msg.aiReview.skippedLarge", "Not reviewed, as the change is too large for one review: {0}", names));
        }

        return parts.Count == 0 ? null : string.Join(Environment.NewLine, parts);
    }

    private void Notify()
    {
        Selection = _selection; // without the comments that went
        foreach (var name in new[] { nameof(IsRunning), nameof(IsBusy), nameof(IsFixingMany), nameof(Summary), nameof(IsEmpty), nameof(EmptyText), nameof(CanFix), nameof(CanFixMany) })
        {
            OnPropertyChanged(name);
        }

        Requery();
        CommentsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Requery()
    {
        foreach (var command in new[] { _reviewCommand, _stopCommand, _openCommand, _fixCommand, _fixManyCommand, _dismissCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }
}
