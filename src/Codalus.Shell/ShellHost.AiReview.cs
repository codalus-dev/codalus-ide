using System.Globalization;
using System.IO;
using System.Text;
using Codalus.LanguageServices.Protocol;
using Codalus.Projects.Protocol;
using Codalus.Shell.Editor;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Ai.Rules;
using Codalus.Workbench.Git;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Projects;
using Codalus.Workbench.Testing;

namespace Codalus.Shell;

/// <summary>
/// The AI review of a change before it's committed (M94, ADR 0157): Git Changes' and a branch comparison's, on demand or
/// at every commit, its comments in a document and in the diffs.
/// </summary>
public sealed partial class ShellHost
{
    private const string ChangesReview = "changes";

    /// <summary>Review Changes with AI: the staged changes when there are some, else all of them, as Commit takes them.</summary>
    public async Task ReviewChangesWithAiAsync()
    {
        if (await EnsureAiAsync().ConfigureAwait(true) && Git.Root is not null)
        {
            await OpenReview(ChangesScope()).ReviewAsync().ConfigureAwait(true);
        }
    }

    /// <summary>A comparison's Review with AI: what the other side changes.</summary>
    private async Task ReviewComparisonWithAiAsync(GitService git, string from, string fromName, string to, string toName)
    {
        if (!await EnsureAiAsync().ConfigureAwait(true) || git.Root is not { } root)
        {
            return;
        }

        var scope = new AiReviewScope($"{from}→{to}@{root}", Localizer.Format("msg.gitCompare.title", "{0} → {1}", fromName, toName), async ct =>
        {
            var diff = (await git.RunAsync(root, ["diff", "--no-ext-diff", "-M", "--src-prefix=a/", "--dst-prefix=b/", from, to], ct, readOnly: true).ConfigureAwait(true)).Output;
            return new AiReviewChange(diff.Trim().Length == 0 ? [] : [new AiReviewRequest(root, diff)], Staged: null);
        });
        _comparisonReviews[scope.Id] = new ComparisonReview(git, from, fromName, to, toName);
        var review = OpenReview(scope);
        await review.ReviewAsync().ConfigureAwait(true);
    }

    /// <summary>What a comparison's review compares, to open its files' diffs.</summary>
    private sealed record ComparisonReview(GitService Git, string From, string FromName, string To, string ToName);

    private readonly Dictionary<string, ComparisonReview> _comparisonReviews = new(StringComparer.Ordinal);

    private AiReviewScope ChangesScope() => new(ChangesReview, Localizer.Get("msg.aiReview.changes", "Changes"), async ct =>
    {
        var staged = GitChanges.HasStaged;
        var requests = new List<AiReviewRequest>();
        foreach (var git in GitChanges.Services.Where(s => s.Root is not null))
        {
            var diff = await AiActions.CommitDiffAsync(git, git.Root!, staged, ct).ConfigureAwait(true);
            if (diff.Trim().Length > 0)
            {
                requests.Add(new AiReviewRequest(git.Root!, diff));
            }
        }

        return new AiReviewChange(requests, staged);
    });

    /// <summary>The document of a review, opened or made.</summary>
    private AiReviewViewModel OpenReview(AiReviewScope scope)
    {
        if (Layout.FindDocument<AiReviewDocument>(AiReviewDocument.IdOf(scope.Id)) is { } open)
        {
            Layout.OpenDocument(open, focus: true);
            return open.ViewModel;
        }

        var viewModel = new AiReviewViewModel(scope, new AiReviewContext(Ai, (request, ct) => WithEvidenceAsync(request, scope.Id == ChangesReview, ct), OpenReviewCommentAsync, FixReviewCommentAsync, FixReviewCommentsAsync, ShowAiRequest));
        Layout.OpenDocument(new AiReviewDocument(viewModel), focus: true);

        // The diffs that are open already show its comments too.
        foreach (var diff in Layout.Documents.OfType<DiffDocument>())
        {
            diff.ViewModel.Review = ReviewOf(diff.ViewModel) ?? diff.ViewModel.Review;
        }

        return viewModel;
    }

    /// <summary>The review whose comments a diff shows: Git Changes', for a file's staged or unstaged changes, or its comparison's.</summary>
    private AiReviewViewModel? ReviewOf(DiffViewModel diff) => (diff.IsGitDiff ? ChangesReview
            : _comparisonReviews.FirstOrDefault(r => diff.Key == CompareKey(r.Value.From, r.Value.To, diff.Path)).Key) is { } scope
        ? Layout?.FindDocument<AiReviewDocument>(AiReviewDocument.IdOf(scope))?.ViewModel
        : null;

    private static string CompareKey(string from, string to, string path) => $"{from}→{to}:{path}";

    // ------------------------------------------------------------------ every commit

    /// <summary>
    /// The review of each commit (<see cref="AiSettings.ReviewBeforeCommitSetting"/>): true to commit. A change reviewed
    /// already isn't sent again; with comments left, or when the review fails, the user says whether to commit.
    /// </summary>
    private async Task<bool> ReviewBeforeCommitAsync()
    {
        if (!Workbench.Settings.GetBoolean(AiSettings.ReviewBeforeCommitSetting, false) || !Ai.CanAnswer)
        {
            return true;
        }

        var scope = ChangesScope();
        var change = await scope.ReadAsync(CancellationToken.None).ConfigureAwait(true);
        if (change.Requests.Count == 0)
        {
            return true; // an amended message alone
        }

        var review = Layout.FindDocument<AiReviewDocument>(AiReviewDocument.IdOf(scope.Id))?.ViewModel;
        if (review is null || !review.IsOf(change))
        {
            ShowMessage(Localizer.Get("msg.aiReview.beforeCommit", "Reviewing the changes with AI before the commit…"));
            review = OpenReview(scope);
            if (review.IsFixingMany)
            {
                ShowMessage(Localizer.Get("msg.aiReview.stillFixing", "AI is fixing the review's comments: commit when it's done."));
                return false;
            }

            if (review.IsRunning)
            {
                ShowMessage(Localizer.Get("msg.aiReview.stillRunning", "The changes are being reviewed: commit when the review is done."));
                return false;
            }

            if (!await review.ReviewAsync(change).ConfigureAwait(true))
            {
                return await CommitAnywayAsync(Localizer.Get("msg.aiReview.commitUnreviewed", "Commit without a review?"), review.Error ?? string.Empty).ConfigureAwait(true);
            }

            // What was edited while the review ran isn't what it saw.
            if (!review.IsOf(await scope.ReadAsync(CancellationToken.None).ConfigureAwait(true)))
            {
                return await CommitAnywayAsync(Localizer.Get("msg.aiReview.commitChanged", "Commit the changes?"), Localizer.Get("msg.aiReview.changedMeanwhile", "The changes were edited while they were being reviewed, so the review isn't of what you're about to commit.")).ConfigureAwait(true);
            }
        }

        return review.Comments.Count == 0 || await CommitAnywayAsync(
            Localizer.Get("msg.aiReview.commitWithComments", "Commit with comments left?"),
            review.Comments.Count == 1
                ? Localizer.Get("msg.aiReview.oneCommentLeft", "The AI review has 1 comment that isn't fixed or dismissed.")
                : Localizer.Format("msg.aiReview.commentsLeft", "The AI review has {0} comments that aren't fixed or dismissed.", review.Comments.Count)).ConfigureAwait(true);
    }

    private async Task<bool> CommitAnywayAsync(string title, string message)
    {
        var commit = Localizer.Get("msg.aiReview.commitAnyway", "Commit Anyway");
        var cancel = Localizer.Get("msg.git.cancel", "Cancel");
        return (await Dialogs.ShowAsync(new DialogRequest(title, message, [commit, cancel]) { DefaultButton = cancel }).ConfigureAwait(true)).Button == commit;
    }

    // ------------------------------------------------------------------ what goes with the change

    /// <summary>
    /// What the IDE knows already about the changed files: their errors and warnings, the tests that failed in the last run,
    /// and the breaking changes of their projects' API (M84); and the repository's rules for them (M93). Nothing is built or
    /// run for it. A comparison's sides aren't the files that are open, so only the rules go with it.
    /// </summary>
    private async Task<AiReviewRequest> WithEvidenceAsync(AiReviewRequest request, bool isWorkingTree, CancellationToken cancellationToken)
    {
        const int MaxProblems = 40, MaxTests = 10, MaxMessage = 1_000;
        var evidence = new List<AiContextItem>();
        var files = AiActions.SplitDiff(request.Diff).Select(f => f.Path).OfType<string>()
            .Select(p => Path.GetFullPath(Path.Combine(request.Root, p.Replace('/', Path.DirectorySeparatorChar)))).Distinct(SolutionService.PathComparer).ToList();
        var rules = await AgentRulesReview.ForAsync(request.Root, files, cancellationToken).ConfigureAwait(true);
        if (!isWorkingTree)
        {
            return request with { Rules = rules };
        }

        foreach (var file in files)
        {
            var problems = Languages.Diagnostics.For(file).Where(d => d.Severity is 1 or 2).OrderBy(d => d.Severity).ThenBy(d => d.Range.Start.Line).Take(MaxProblems).ToList();
            if (problems.Count > 0)
            {
                evidence.Add(new AiContextItem(AiContextKind.Diagnostics, Path.GetRelativePath(request.Root, file).Replace('\\', '/'), string.Join('\n', problems.Select(ProblemLine))) { Path = file });
            }
        }

        foreach (var project in files.Select(f => ErrorListViewModel.ProjectOf(Solutions.Projects.Values, f)).OfType<ProjectInfo>().DistinctBy(p => p.Path))
        {
            var breaks = Languages.Diagnostics.For(project.Path).Where(d => d.Code?.StartsWith("CP", StringComparison.Ordinal) == true).Take(MaxProblems).ToList();
            if (breaks.Count > 0)
            {
                evidence.Add(new AiContextItem(AiContextKind.Diagnostics, $"{project.Name}: breaking changes of its public API since the last release", string.Join('\n', breaks.Select(d => $"{d.Code}: {d.Message}"))));
            }
        }

        foreach (var test in Tests.Read(roots => roots.SelectMany(r => r.Leaves()).Where(t => t.Result?.Outcome.IsFailure() == true).Take(MaxTests).ToList()))
        {
            var text = new StringBuilder();
            foreach (var message in test.Result!.Messages)
            {
                text.AppendLine(message.Message.Length > MaxMessage ? message.Message[..MaxMessage] : message.Message);
            }

            evidence.Add(new AiContextItem(AiContextKind.TestResult, test.FullLabel + " failed", text.ToString()));
        }

        return request with { Evidence = evidence, Rules = rules };

        static string ProblemLine(Diagnostic problem) =>
            string.Create(CultureInfo.InvariantCulture, $"line {problem.Range.Start.Line + 1}: {(problem.Severity == 1 ? "error" : "warning")} {problem.Code}: {problem.Message}");
    }

    // ------------------------------------------------------------------ a comment

    /// <summary>Opens the diff a comment is on, at its line.</summary>
    private async Task OpenReviewCommentAsync(AiReviewCommentViewModel comment)
    {
        var path = comment.Comment.Path;
        if (comment.Staged is not { } staged)
        {
            await OpenComparisonCommentAsync(comment).ConfigureAwait(true);
            return;
        }

        if (!File.Exists(path) && !staged)
        {
            ShowMessage(Localizer.Format("msg.aiReview.fileGone", "{0} isn't there anymore.", comment.FileName));
            return;
        }

        if (await OpenDiffAsync(path, staged).ConfigureAwait(true) is { } document)
        {
            Reveal(document, comment);
        }
    }

    private async Task OpenComparisonCommentAsync(AiReviewCommentViewModel comment)
    {
        var path = comment.Comment.Path;
        if (_comparisonReviews.Values.FirstOrDefault(r => ReviewOfComparison(r)?.Comments.Contains(comment) == true) is not { } compared)
        {
            return;
        }

        var files = await compared.Git.CompareBranchesAsync(compared.From, compared.To).ConfigureAwait(true);
        if (files.FirstOrDefault(f => SolutionService.PathComparer.Equals(f.Path, path)) is not { } file)
        {
            ShowMessage(Localizer.Format("msg.aiReview.fileGone", "{0} isn't there anymore.", comment.FileName));
            return;
        }

        await InRepositoryAsync(compared.Git, () => OpenCompareFileAsync(compared.From, compared.FromName, compared.To, compared.ToName, file)).ConfigureAwait(true);
        if (Layout.ActiveDocument is DiffDocument document)
        {
            Reveal(document, comment);
        }
    }

    private AiReviewViewModel? ReviewOfComparison(ComparisonReview review) =>
        _comparisonReviews.FirstOrDefault(r => r.Value == review).Key is { } id ? Layout.FindDocument<AiReviewDocument>(AiReviewDocument.IdOf(id))?.ViewModel : null;

    private static void Reveal(DiffDocument document, AiReviewCommentViewModel comment)
    {
        var diff = document.ViewModel;
        if (comment.Comment.FindIn(diff.NewLines) is not { } line)
        {
            return; // the line changed since: the diff opens at its first change
        }

        diff.RevealLine = line;
        if (document.View is { } view && diff.RowOfNewLine(line) is { } row)
        {
            view.ShowRow(row);
        }
    }

    /// <summary>Fix with AI on a comment: the file opens, and the fix shows as changes to apply (never to the index).</summary>
    private async Task<bool> FixReviewCommentAsync(AiReviewCommentViewModel comment)
    {
        if (!await EnsureAiAsync().ConfigureAwait(true))
        {
            return false;
        }

        // The file opens, so that the fix is there to see, save and undo.
        var path = comment.Comment.Path;
        if (!File.Exists(path) || await OpenFileAsync(path, preview: false, new Position(comment.Comment.Line - 1, 0)).ConfigureAwait(true) is not { } document)
        {
            ShowMessage(Localizer.Format("msg.aiReview.fileGone", "{0} isn't there anymore.", comment.FileName));
            return false;
        }

        // Its view first: it takes the keyboard as it shows, which would be the fix's dialog's by then.
        await document.ControllerAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(true);
        if (comment.Comment.FindIn(document.Model.Text.Text.ReplaceLineEndings("\n").Split('\n')) is not { } line)
        {
            Workbench.Notifications.Info(Localizer.Get("msg.aiReview.lineChanged", "The line this comment is on changed since the review, so there's nothing to fix in place. Review the changes again."));
            return false;
        }

        var before = document.Model.Text.Text;
        if (!await FixWithAiAsync(document.Model, line, AiReview.FixCode, comment.Text,
                Localizer.Get("msg.aiReview.fixing", "Asking AI for a fix…"), Localizer.Get("msg.aiReview.fixTitle", "Fix this comment with AI?")).ConfigureAwait(true))
        {
            return false;
        }

        FollowReviewComments(path, before, document.Model.Text.Text);
        ShowMessage(comment.Staged == true
            ? Localizer.Format("msg.aiReview.stageTheFix", "The fix is in {0}: save and stage the file to commit it.", comment.FileName)
            : Localizer.Format("msg.aiReview.saveTheFix", "The fix is in {0}: save the file to commit it.", comment.FileName));
        return true;
    }

    /// <summary>
    /// A fix changed a file: the comments on its working copy go along with their lines. Those on the staged text stay, as
    /// the index has them where they were.
    /// </summary>
    private void FollowReviewComments(string path, string before, string after)
    {
        foreach (var comment in Layout.Documents.OfType<AiReviewDocument>().SelectMany(d => d.ViewModel.Comments)
            .Where(c => c.Staged == false && SolutionService.PathComparer.Equals(c.Comment.Path, path)).ToList())
        {
            comment.Follow(before, after);
        }
    }

    /// <summary>
    /// Fix All or Fix Selected: AI fixes the comments file by file without opening them, and one window shows every change to
    /// apply. An open file changes in its editor (unsaved, as with one fix), another on disk, as the window says. The comments
    /// whose fixes were applied come back; the others stay in the review, and the window says how many.
    /// </summary>
    private async Task<IReadOnlyList<AiReviewCommentViewModel>> FixReviewCommentsAsync(IReadOnlyList<AiReviewCommentViewModel> comments, Action<AiReviewCommentViewModel, bool> onComment, CancellationTokenSource cancel)
    {
        if (!await EnsureAiAsync().ConfigureAwait(true))
        {
            return [];
        }

        var task = Workbench.Progress.Begin(Localizer.Get("msg.aiReview.fixingTask", "Asking AI for fixes"), "AI", cancel.Cancel);
        AiReviewFixesResult result;
        try
        {
            var files = new List<AiFileToFix>();
            foreach (var file in comments.GroupBy(c => c.Comment.Path, SolutionService.PathComparer))
            {
                if (await TextNowAsync(file.Key, cancel.Token).ConfigureAwait(true) is { } text)
                {
                    files.Add(new AiFileToFix(file.Key, Languages.LanguageIdOf(file.Key), text, [.. file.Select(c => c.Comment)]));
                }
            }

            var rows = comments.ToDictionary<AiReviewCommentViewModel, AiReviewComment>(c => c.Comment, ReferenceEqualityComparer.Instance);
            var ended = 0;
            void OnComment(AiReviewComment comment, bool isDone) => Ui.Post(() =>
            {
                if (cancel.IsCancellationRequested)
                {
                    return;
                }

                ended += isDone ? 1 : 0;
                task.Report(null, 100.0 * ended / comments.Count);
                onComment(rows[comment], isDone);
            });
            result = await Task.Run(() => AiReviewFixes.RunAsync(Ai, files, OnComment, cancel.Token), cancel.Token).ConfigureAwait(true);
            cancel.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            ShowMessage(Localizer.Get("msg.aiReview.fixesCancelled", "The fixes were stopped: nothing was changed."));
            return [];
        }
        finally
        {
            task.End();
        }

        // What the files say now, as they can be edited while AI works: the fixes go in beside the edits.
        var changes = new List<TextDocumentEdit>();
        var applied = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var texts = new List<(string Path, string Before)>();
        foreach (var file in result.Files)
        {
            if (await TextNowAsync(file.File.Path, CancellationToken.None).ConfigureAwait(true) is { } now && ReviewFixEdits(file, now) is { Length: > 0 } edits)
            {
                int? version = _models.TryGetValue(file.File.Path, out var model) ? model.Version : null;
                changes.Add(new TextDocumentEdit(new OptionalVersionedTextDocumentIdentifier(DocumentUris.FromPath(file.File.Path), version), edits));
                applied.UnionWith(file.Fixed);
                texts.Add((file.File.Path, now));
            }
        }

        if (changes.Count == 0)
        {
            if (result.Failure is { } failure)
            {
                ReportAiFailure(failure);
            }
            else
            {
                Workbench.Notifications.Info(Localizer.Get("msg.aiReview.noFixes", "No fixes came back: the code changed since the review, its files are excluded from AI, or AI had nothing to change."));
            }

            return [];
        }

        var notes = new List<string>();
        if (result.Failure is { } stopped)
        {
            notes.Add(Localizer.Format("msg.aiReview.fixesFailed", "AI stopped answering before the end: {0}", stopped.Message));
        }

        if (comments.Count - applied.Count is > 0 and var left)
        {
            notes.Add(left == 1 ? Localizer.Get("msg.aiReview.oneNotFixed", "1 comment has no fix here: it stays in the review.")
                : Localizer.Format("msg.aiReview.notFixed", "{0} comments have no fix here: they stay in the review.", left));
        }

        var title = applied.Count == 1
            ? comments.Count == 1 ? Localizer.Get("msg.aiReview.fixTitle", "Fix this comment with AI?") : Localizer.Get("msg.aiReview.fixOneTitle", "Fix 1 comment with AI?")
            : Localizer.Format("msg.aiReview.fixManyTitle", "Fix {0} comments with AI?", applied.Count);
        var edit = new WorkspaceEdit([.. changes]);
        var preview = await FixAllPreviewAsync(edit).ConfigureAwait(true);
        var apply = Localizer.Get("msg.refactoring.apply", "Apply");
        var choice = await Dialogs.ShowAsync(new DialogRequest(title, preview.Message, [apply, Localizer.Get("msg.refactoring.cancel", "Cancel")])
        {
            Details = [.. notes.Select(n => new DetailLine(n, "note")), .. preview.Details],
        }).ConfigureAwait(true);
        if (choice.Button != apply || !await ApplyWorkspaceEditAsync(edit).ConfigureAwait(true))
        {
            return [];
        }

        ShowMessage(comments[0].Staged == true
            ? Localizer.Get("msg.aiReview.stageTheFixes", "The fixes are in the files: save and stage them to commit them.")
            : Localizer.Get("msg.aiReview.saveTheFixes", "The fixes are in the files: save the open ones to commit them."));
        IReadOnlyList<AiReviewCommentViewModel> done = [.. comments.Where(c => applied.Contains(c.Comment))]; // first: a comment that follows its line is another
        foreach (var (path, before) in texts)
        {
            if (await TextNowAsync(path, CancellationToken.None).ConfigureAwait(true) is { } after)
            {
                FollowReviewComments(path, before, after);
            }
        }

        return done;
    }

    /// <summary>A file's text: the editor's when it's open, else the disk's; null when it can't be read.</summary>
    private async Task<string?> TextNowAsync(string path, CancellationToken cancellationToken)
    {
        if (OpenTextOf(path) is { } open)
        {
            return open;
        }

        try
        {
            return (await TextFiles.ReadAsync(path, cancellationToken).ConfigureAwait(true)).Text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // deleted since the review: its comments stay
        }
    }

    /// <summary>
    /// A fixed file's edits on its text now, line by line; null when it was edited, while AI worked, where the fixes are.
    /// </summary>
    internal static TextEdit[]? ReviewFixEdits(AiFixedFile file, string now)
    {
        var lines = AiReviewFixes.Split(now);
        var text = file.Text;
        if (now != file.File.Text)
        {
            text = ThreeWayMerge.Merge(string.Join('\n', AiReviewFixes.Split(file.File.Text)), string.Join('\n', lines), file.Text);
            if (ThreeWayMerge.ConflictLabels(text) is not null)
            {
                return null;
            }
        }

        var newLine = now.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return [.. AiReviewFixes.Edits(lines, AiReviewFixes.Split(text)).Select(e =>
        {
            var added = string.Concat(e.Added.Select(l => l + newLine));
            if (e.Line + e.Removed < lines.Length)
            {
                return new TextEdit(new Codalus.LanguageServices.Protocol.Range(new Position(e.Line, 0), new Position(e.Line + e.Removed, 0)), added);
            }

            // The last line, which has no line break of its own: the one before it goes along.
            var end = new Position(lines.Length - 1, lines[^1].Length);
            added = added.Length == 0 ? added : added[..^newLine.Length];
            return e.Line == 0
                ? new TextEdit(new Codalus.LanguageServices.Protocol.Range(new Position(0, 0), end), added)
                : new TextEdit(new Codalus.LanguageServices.Protocol.Range(new Position(e.Line - 1, lines[e.Line - 1].Length), end), e.Added.Length == 0 ? added : newLine + added);
        })];
    }
}
