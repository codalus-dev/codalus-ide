using Codalus.Workbench.Git;

namespace Codalus.Workbench.Ai;

/// <summary>A file with review comments to fix: its text now, and the comments on it.</summary>
public sealed record AiFileToFix(string Path, string? LanguageId, string Text, IReadOnlyList<AiReviewComment> Comments);

/// <summary>A file's text with its fixes in it, with <c>\n</c> line endings, and the comments they fix.</summary>
public sealed record AiFixedFile(AiFileToFix File, string Text, IReadOnlyList<AiReviewComment> Fixed);

/// <summary>What fixing many comments came to.</summary>
/// <param name="Files">The files that change; one whose comments got no fix isn't here.</param>
/// <param name="Failure">Why AI stopped answering before the end, or null.</param>
public sealed record AiReviewFixesResult(IReadOnlyList<AiFixedFile> Files, AiUnavailableException? Failure);

/// <summary>
/// Fixes many comments of a review (ADR 0157): each is asked for as Fix with AI asks for one, on the file with the fixes
/// before it, so fixes near each other build on one another. Nothing is written: the caller shows the texts to apply.
/// </summary>
public static class AiReviewFixes
{
    /// <summary>The files fixed at the same time; the comments of one file go one after another.</summary>
    public const int FilesAtOnce = 3;

    /// <summary>
    /// Asks for the fixes. <paramref name="onComment"/> hears of each comment as its turn comes (false) and ends (true), on
    /// any thread. When AI can't answer anymore, no further comment is asked about and what was fixed until then is returned.
    /// </summary>
    public static async Task<AiReviewFixesResult> RunAsync(AiService ai, IReadOnlyList<AiFileToFix> files, Action<AiReviewComment, bool>? onComment, CancellationToken cancellationToken)
    {
        AiUnavailableException? failure = null;
        var results = new AiFixedFile?[files.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, files.Count), new ParallelOptions { MaxDegreeOfParallelism = FilesAtOnce, CancellationToken = cancellationToken }, async (index, token) =>
        {
            var file = files[index];
            var lines = Split(file.Text);
            var pending = file.Comments.Select(c => (Comment: c, Line: c.FindIn(lines))).Where(c => c.Line is not null)
                .Select(c => (c.Comment, Line: c.Line!.Value)).OrderBy(c => c.Line).ToList();
            var done = new List<AiReviewComment>();
            while (pending.Count > 0 && Volatile.Read(ref failure) is null)
            {
                var (comment, line) = pending[0];
                pending.RemoveAt(0);
                onComment?.Invoke(comment, false);
                try
                {
                    var fix = await AiActions.FixAsync(ai, file.Path, file.LanguageId, string.Join('\n', lines), line, AiReview.FixCode, comment.Text, token).ConfigureAwait(false);
                    if (fix is not null && Apply(lines, fix) is { } applied)
                    {
                        pending = [.. pending.Select(p => (p.Comment, Moved(p.Line, fix, applied.Moves, applied.Lines.Length - lines.Length)))];
                        lines = applied.Lines;
                        done.Add(comment);
                    }
                }
                catch (AiUnavailableException ex)
                {
                    Interlocked.CompareExchange(ref failure, ex, null);
                }

                onComment?.Invoke(comment, true);
            }

            if (done.Count > 0)
            {
                results[index] = new AiFixedFile(file, string.Join('\n', lines), done);
            }
        }).ConfigureAwait(false);
        return new AiReviewFixesResult([.. results.OfType<AiFixedFile>()], failure);
    }

    /// <summary>
    /// The edits that turn <paramref name="from"/> into <paramref name="to"/>, by whole lines: zero-based first line, how many
    /// lines go, and the lines that come. Both as <see cref="Split"/> has them.
    /// </summary>
    public static IReadOnlyList<(int Line, int Removed, string[] Added)> Edits(string[] from, string[] to)
    {
        var edits = new List<(int Line, int Removed, string[] Added)>();
        int old = 0, start = -1, removed = 0;
        var added = new List<string>();
        void End()
        {
            if (start >= 0)
            {
                edits.Add((start, removed, [.. added]));
            }

            (start, removed) = (-1, 0);
            added.Clear();
        }

        foreach (var op in LineDiff.Diff(from, to))
        {
            if (op.Kind == ' ')
            {
                End();
                old++;
                continue;
            }

            start = start < 0 ? old : start;
            if (op.Kind == '-')
            {
                removed++;
                old++;
            }
            else
            {
                added.Add(to[op.NewIndex]);
            }
        }

        End();
        return edits;
    }

    /// <summary>A text's lines without their endings; the last is empty when the text ends with one.</summary>
    public static string[] Split(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    /// <summary>The lines with the fix in them, and where each line of its region went (-1: it's gone); null when it changes nothing.</summary>
    private static (string[] Lines, int[] Moves)? Apply(string[] lines, AiFix fix)
    {
        var before = lines[(fix.StartLine - 1)..fix.EndLine];
        var after = fix.NewText.Split('\n');
        if (before.SequenceEqual(after))
        {
            return null;
        }

        var moves = new int[before.Length];
        Array.Fill(moves, -1);
        foreach (var op in LineDiff.Diff(before, after).Where(o => o.Kind == ' '))
        {
            moves[op.OldIndex] = op.NewIndex;
        }

        return ([.. lines[..(fix.StartLine - 1)], .. after, .. lines[fix.EndLine..]], moves);
    }

    /// <summary>
    /// Where a one-based line is after a fix. One that the fix itself changed is where the lines that replaced it begin: the
    /// comment on it is still asked about, as the fix may have been for another comment on the same line.
    /// </summary>
    private static int Moved(int line, AiFix fix, int[] moves, int delta)
    {
        if (line < fix.StartLine)
        {
            return line;
        }

        if (line > fix.EndLine)
        {
            return line + delta;
        }

        var at = line - fix.StartLine;
        if (moves[at] >= 0)
        {
            return fix.StartLine + moves[at];
        }

        var kept = at;
        while (kept >= 0 && moves[kept] < 0)
        {
            kept--;
        }

        return Math.Min(Math.Max(fix.StartLine, fix.EndLine + delta), fix.StartLine + (kept < 0 ? at : moves[kept] + at - kept));
    }
}
