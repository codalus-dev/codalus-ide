using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Codalus.Workbench.Ai;

/// <summary>A fix for a diagnostic: the lines it replaces (1-based, inclusive) and their new text.</summary>
public sealed record AiFix(int StartLine, int EndLine, string NewText);

/// <summary>
/// AI actions on existing surfaces (M28b, ADR 0062): commit messages, pull request descriptions and fixes for
/// diagnostics, answered whole; and the questions that open in AI Chat (an exception, a failing test, tests to write, a
/// profile). Each runs only when the user asks, through <see cref="AiService"/>.
/// </summary>
public static partial class AiActions
{
    public const string CommitMessagePrompt =
        """
        You write git commit messages. Reply with only the message: a subject line of at most 72 characters in the imperative mood ("Add", "Fix"), then, only when it adds something, a blank line and a short body that says why.
        Follow the style of the repository's recent subjects when they are given. No code fences, no quotes around the message.
        """;

    public const string PullRequestPrompt =
        """
        You write pull request descriptions. Reply with a title on the first line (at most 72 characters, no prefix), a blank line, then a Markdown description: what changes and why, in a few bullets, and anything a reviewer should look at.
        No code fences around the whole reply.
        """;

    public const string FixPrompt =
        """
        You fix a compiler or analyzer diagnostic in the user's code. The context shows the lines around it, each starting with its line number and a bar.
        Reply with one fenced code block holding the corrected lines from the first shown line to the last, without line numbers, and nothing else. Change only what the fix needs.
        """;

    /// <summary>Asked in AI Chat about the debugger's exception, with the exception and the frame's code.</summary>
    public const string ExplainExceptionQuestion = "Why was this exception thrown, and how do I fix it?";

    /// <summary>Asked in AI Chat about a value at a debugger stop (Locals, Autos, Watch, data tips), with the value, the frame's code and the stack.</summary>
    public const string ExplainValueQuestion = "Is this value what the code expects at this point? If it isn't, why, and how do I fix it?";

    /// <summary>Asked in AI Chat about a diagnostic (Quick Info's Add to Chat), with the diagnostic and the code around it.</summary>
    public const string ExplainDiagnosticQuestion = "What does this error mean, and how do I fix it?";

    /// <summary>Asked in AI Chat about a commit (its details tab's Explain), with its message and diff.</summary>
    public const string ExplainCommitQuestion = "Explain what this commit changes and why, file by file, and point out anything risky.";

    /// <summary>Asked in AI Chat about a failing test.</summary>
    public const string ExplainTestQuestion = "Why does this test fail, and what should change: the test or the code?";

    /// <summary>Asked in AI Chat to write tests for the selection.</summary>
    public const string GenerateTestsQuestion = "Write unit tests for this code with {0}. Cover the main cases and the edge cases, and name the test file in the code block (path=…).";

    /// <summary>Asked in AI Chat about a CPU profile.</summary>
    public const string SummarizeProfileQuestion = "Summarize this CPU profile: where does the time go, and what are the best opportunities to make it faster?";

    /// <summary>
    /// The diff without the files the boundary excludes (by the path in each <c>diff --git</c> header, relative to
    /// <paramref name="repositoryRoot"/>), and the paths it left out.
    /// </summary>
    public static async Task<(string Diff, IReadOnlyList<string> Excluded)> FilterDiffAsync(AiService ai, string diff, string repositoryRoot, CancellationToken cancellationToken)
    {
        var kept = new StringBuilder();
        var excluded = new List<string>();
        foreach (var section in SplitDiff(diff))
        {
            if (section.Path is { } path && await ai.Exclusions.IsExcludedAsync(Path.Combine(repositoryRoot, path.Replace('/', Path.DirectorySeparatorChar)), ai.WorkspaceRoot ?? repositoryRoot, cancellationToken).ConfigureAwait(false))
            {
                excluded.Add(path);
                continue;
            }

            kept.Append(section.Text);
        }

        return (kept.ToString(), excluded);
    }

    /// <summary>
    /// A diff's sections, one per file (text before the first header is a section without a path), each with the file's
    /// path: the new one, or the old one of a deleted file. No line of a file's text starts with the header's words, as
    /// each has its sign before it.
    /// </summary>
    public static IEnumerable<(string? Path, string Text)> SplitDiff(string diff)
    {
        const string Header = "diff --git ";
        var starts = new List<int>();
        for (var at = 0; at < diff.Length;)
        {
            if (diff.AsSpan(at).StartsWith(Header, StringComparison.Ordinal))
            {
                starts.Add(at);
            }

            var newline = diff.IndexOf('\n', at);
            at = newline < 0 ? diff.Length : newline + 1;
        }

        var first = starts.Count > 0 ? starts[0] : diff.Length;
        if (first > 0)
        {
            yield return (null, diff[..first]);
        }

        for (var i = 0; i < starts.Count; i++)
        {
            var text = diff[starts[i]..(i + 1 < starts.Count ? starts[i + 1] : diff.Length)];
            yield return (PathOf(text), text);
        }
    }

    /// <summary>
    /// The path of a file's section. The header's two paths have nothing between them but a space, which names have too,
    /// so the lines that hold one path each say it: <c>+++</c>, <c>---</c>, <c>rename to</c>; a section without them (a
    /// binary file, a mode, an empty file) has the same path twice.
    /// </summary>
    private static string? PathOf(string section)
    {
        var lines = section.Split('\n');
        string? old = null;
        foreach (var raw in lines.Skip(1).TakeWhile(l => !l.StartsWith("@@", StringComparison.Ordinal)))
        {
            var line = raw.TrimEnd('\r');
            if (Named(line, "+++ ") is { } now && now != "/dev/null")
            {
                return Strip(now);
            }

            if (Named(line, "rename to ") is { } renamed)
            {
                return renamed;
            }

            if (Named(line, "--- ") is { } before && before != "/dev/null")
            {
                old = Strip(before);
            }
        }

        if (old is not null)
        {
            return old;
        }

        var both = lines[0].TrimEnd('\r')["diff --git ".Length..];
        return both.Length > 2 ? Strip(Unquote(both[((both.Length + 1) / 2)..])) : null;

        // Git ends a name that has a space with a tab.
        static string? Named(string line, string prefix) => line.StartsWith(prefix, StringComparison.Ordinal) ? Unquote(line[prefix.Length..].TrimEnd('\t')) : null;

        static string Strip(string path) => path.Length > 2 && path[1] == '/' ? path[2..] : path;
    }

    /// <summary>A path as Git quotes one with a quote, a backslash or a control character in it: C's escapes, bytes in octal.</summary>
    private static string Unquote(string path)
    {
        if (path is not ['"', .., '"'])
        {
            return path;
        }

        var bytes = new List<byte>();
        for (var i = 1; i < path.Length - 1; i++)
        {
            if (path[i] != '\\' || i + 1 >= path.Length - 1)
            {
                var length = char.IsHighSurrogate(path[i]) && i + 1 < path.Length - 1 ? 2 : 1;
                bytes.AddRange(Encoding.UTF8.GetBytes(path, i, length));
                i += length - 1;
                continue;
            }

            var c = path[++i];
            if (c is >= '0' and <= '3' && i + 2 < path.Length - 1)
            {
                bytes.Add((byte)(((c - '0') << 6) | ((path[i + 1] - '0') << 3) | (path[i + 2] - '0')));
                i += 2;
                continue;
            }

            bytes.Add((byte)(c switch { 'a' => '\a', 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', 'v' => '\v', _ => c }));
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }

    /// <summary>The most new, untracked files whose text a commit message's diff carries (the rest are named).</summary>
    public const int MaxNewFiles = 40;

    /// <summary>
    /// What the next commit in <paramref name="git"/>'s repository takes, as a diff: its staged changes when
    /// <paramref name="staged"/>, else everything Git Changes' Commit All commits there (it stages new files, then commits
    /// with <c>--all</c>): the tracked changes against HEAD (or the index and the work tree in a repository without one)
    /// and each new file not ignored, as added from nothing. The message describes what Commit will commit.
    /// </summary>
    public static async Task<string> CommitDiffAsync(Git.GitService git, string root, bool staged, CancellationToken cancellationToken)
    {
        if (staged)
        {
            return (await git.RunAsync(root, ["diff", "--cached", "--no-ext-diff", "-M"], cancellationToken, readOnly: true).ConfigureAwait(false)).Output;
        }

        var text = new StringBuilder();
        var head = await git.RunAsync(root, ["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken, check: false, readOnly: true).ConfigureAwait(false);
        if (head.ExitCode == 0)
        {
            text.Append((await git.RunAsync(root, ["diff", "HEAD", "--no-ext-diff", "-M"], cancellationToken, readOnly: true).ConfigureAwait(false)).Output);
        }
        else
        {
            // No commit yet: the index against nothing, then the work tree against the index.
            text.Append((await git.RunAsync(root, ["diff", "--cached", "--no-ext-diff"], cancellationToken, readOnly: true).ConfigureAwait(false)).Output);
            text.Append((await git.RunAsync(root, ["diff", "--no-ext-diff"], cancellationToken, readOnly: true).ConfigureAwait(false)).Output);
        }

        var untracked = (await git.RunAsync(root, ["ls-files", "--others", "--exclude-standard", "-z"], cancellationToken, readOnly: true).ConfigureAwait(false)).Output
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        foreach (var path in untracked.Take(MaxNewFiles))
        {
            // A new file's diff from nothing: git's own /dev/null, on Windows too; exit code 1 means the files differ.
            var added = await git.RunAsync(root, ["diff", "--no-index", "--no-ext-diff", "--", "/dev/null", path], cancellationToken, check: false, readOnly: true).ConfigureAwait(false);
            if (added.ExitCode is 0 or 1)
            {
                text.Append(added.Output);
            }
        }

        foreach (var path in untracked.Skip(MaxNewFiles))
        {
            text.Append("diff --git a/").Append(path).Append(" b/").Append(path).Append("\nnew file (not shown)\n");
        }

        return text.ToString();
    }

    /// <summary>A commit message for the staged <paramref name="diff"/>.</summary>
    public static Task<string> CommitMessageAsync(AiService ai, string diff, string repositoryRoot, IReadOnlyList<string> recentSubjects, CancellationToken cancellationToken) =>
        CommitMessageAsync(ai, [(diff, repositoryRoot)], recentSubjects, cancellationToken);

    /// <summary>
    /// The commit message for several repositories' staged changes (Commit All Repos, ADR 0085): each diff is filtered
    /// against its own repository's exclusions, and headed by the repository's name when there are several.
    /// </summary>
    public static async Task<string> CommitMessageAsync(AiService ai, IReadOnlyList<(string Diff, string RepositoryRoot)> diffs, IReadOnlyList<string> recentSubjects, CancellationToken cancellationToken, bool staged = true)
    {
        var parts = new List<string>();
        var excluded = new List<string>();
        foreach (var (diff, root) in diffs)
        {
            var (part, left) = await FilterDiffAsync(ai, diff, root, cancellationToken).ConfigureAwait(false);
            parts.Add(diffs.Count > 1 ? $"# Repository {Path.GetFileName(Path.TrimEndingDirectorySeparator(root))}\n{part}" : part);
            excluded.AddRange(left);
        }

        var filtered = string.Join('\n', parts);
        var items = new List<AiContextItem> { new(AiContextKind.Changes, staged ? "staged changes" : "changes", filtered) { Language = "diff" } };
        var question = new StringBuilder(staged ? "Write the commit message for these staged changes." : "Write the commit message for these changes: nothing is staged, so the commit takes all of them, new files included.");
        if (recentSubjects.Count > 0)
        {
            question.Append("\n\nRecent subjects in this repository:\n").AppendJoin('\n', recentSubjects.Take(10).Select(s => "- " + s));
        }

        if (excluded.Count > 0)
        {
            question.Append("\n\nAlso changed (not shown): ").AppendJoin(", ", excluded);
        }

        var (reply, _) = await ai.AskAsync("commit message", CommitMessagePrompt, question.ToString(), items, cancellationToken, maxOutputTokens: 400).ConfigureAwait(false);
        return Unfence(reply.Text).Trim().Trim('"');
    }

    /// <summary>A pull request's title and description from its commits and diff.</summary>
    public static async Task<(string Title, string Description)> PullRequestAsync(AiService ai, IReadOnlyList<string> commits, string diff, string repositoryRoot, CancellationToken cancellationToken)
    {
        var (filtered, excluded) = await FilterDiffAsync(ai, diff, repositoryRoot, cancellationToken).ConfigureAwait(false);
        var items = new List<AiContextItem>
        {
            new(AiContextKind.Changes, "commits", string.Join('\n', commits)),
            new(AiContextKind.Changes, "diff", filtered) { Language = "diff" },
        };
        var question = excluded.Count > 0
            ? "Write the pull request's title and description. Also changed (not shown): " + string.Join(", ", excluded)
            : "Write the pull request's title and description.";
        var (reply, _) = await ai.AskAsync("pull request description", PullRequestPrompt, question, items, cancellationToken, maxOutputTokens: 1200).ConfigureAwait(false);
        var text = Unfence(reply.Text).Trim();
        var newline = text.IndexOf('\n', StringComparison.Ordinal);
        var title = (newline < 0 ? text : text[..newline]).Trim().TrimStart('#', ' ').Trim('"');
        var description = newline < 0 ? string.Empty : text[(newline + 1)..].Trim();
        return (title, description);
    }

    /// <summary>
    /// The lines shown around a diagnostic's line (1-based): <paramref name="radius"/> above and below, within the file.
    /// </summary>
    public static (int StartLine, int EndLine) FixRegion(string[] lines, int line, int radius = 12) =>
        (Math.Max(1, line - radius), Math.Min(lines.Length, line + radius));

    /// <summary>A fix for the diagnostic at <paramref name="line"/> of <paramref name="text"/>, or null when the reply has none.</summary>
    public static async Task<AiFix?> FixAsync(AiService ai, string path, string? languageId, string text, int line, string code, string message, CancellationToken cancellationToken)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var (start, end) = FixRegion(lines, line);
        var numbered = new StringBuilder();
        for (var i = start; i <= end; i++)
        {
            numbered.Append(i.ToString(CultureInfo.InvariantCulture)).Append(" | ").Append(lines[i - 1]).Append('\n');
        }

        var items = new List<AiContextItem>
        {
            new(AiContextKind.Selection, Path.GetFileName(path), numbered.ToString()) { Path = path, StartLine = start, Language = languageId },
        };
        var question = string.Create(CultureInfo.InvariantCulture, $"Fix {code} at line {line}: {message}");
        var (reply, context) = await ai.AskAsync("fix", FixPrompt, question, items, cancellationToken, maxOutputTokens: 2000).ConfigureAwait(false);
        if (context.Included.Count == 0)
        {
            return null;
        }

        if (AiCodeBlocks.Parse(reply.Text) is not [var block, ..])
        {
            return null;
        }

        // Models sometimes keep the line numbers: take them off when every line has one.
        var newLines = block.Code.TrimEnd('\n').Split('\n');
        if (newLines.All(l => LineNumber().IsMatch(l)))
        {
            newLines = [.. newLines.Select(l => LineNumber().Replace(l, "", 1))];
        }

        // Blank lines that end the region (the file's last line break is one) aren't the fix's to take away: a reply's code
        // comes without them.
        var blank = 0;
        while (blank < end - start && lines[end - 1 - blank].Trim().Length == 0)
        {
            blank++;
        }

        return new AiFix(start, end, string.Join('\n', newLines.AsEnumerable().Reverse().SkipWhile(l => l.Trim().Length == 0).Reverse().Concat(lines[(end - blank)..end])));
    }

    /// <summary>The text of a reply that is one fenced block, or the reply itself.</summary>
    public static string Unfence(string reply)
    {
        var trimmed = reply.Trim();
        return trimmed.StartsWith("```", StringComparison.Ordinal) && AiCodeBlocks.Parse(trimmed) is [var only] ? only.Code : reply;
    }

    [GeneratedRegex(@"^\s*\d+ \| ?")]
    private static partial Regex LineNumber();
}
