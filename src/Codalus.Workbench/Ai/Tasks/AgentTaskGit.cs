using System.Globalization;
using Codalus.Workbench.Git;
using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Ai.Tasks;

/// <summary>A file a task changed, by its path from the worktree's root (git's letter: <c>A</c>, <c>M</c>, <c>D</c>, <c>T</c>).</summary>
public sealed record AgentTaskChange(string Path, char Status);

/// <summary>A task's changes, and the commit they are against.</summary>
public sealed record AgentTaskChanges(string Base, IReadOnlyList<AgentTaskChange> Files);

/// <summary>What merging a task would do: the commit of its work, and the files that conflict with the current branch.</summary>
public sealed record AgentTaskMerge(string Commit, IReadOnlyList<string> Conflicts, bool HasChanges);

/// <summary>
/// The git side of agents' tasks (ADR 0158): a branch and a worktree beside the repository, the work in it against the
/// commit it began at, and its end as one commit on the current branch, or thrown away. Each step is the user's git, one
/// process per operation; the worktree's own index is never touched by reading.
/// </summary>
/// <param name="git">Runs the user's git.</param>
/// <param name="repository">The root of the worktree the window has open, where a task is merged.</param>
public sealed class AgentTaskGit(GitService git, string repository)
{
    public const string BranchPrefix = "agent/";

    private readonly string _repository = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repository));

    /// <summary>Makes a task's branch at <paramref name="baseBranch"/>'s commit and its worktree. Nothing is left when it fails.</summary>
    public async Task<AgentTask> CreateAsync(string agent, string prompt, string baseBranch, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var commit = (await RunAsync(_repository, ["rev-parse", "--verify", "--end-of-options", baseBranch + "^{commit}"], cancellationToken, readOnly: true).ConfigureAwait(false)).Trim();
        var folder = await FolderAsync(cancellationToken).ConfigureAwait(false);
        var (_, listed, _) = await git.RunAsync(_repository, ["for-each-ref", "--format=%(refname)", "refs/heads/" + BranchPrefix], cancellationToken, readOnly: true).ConfigureAwait(false);
        var branches = listed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = AgentTask.NameOf(prompt);
        var unique = name;
        for (var i = 2; branches.Contains("refs/heads/" + BranchPrefix + unique) || Path.Exists(Path.Combine(folder, unique)); i++)
        {
            unique = $"{name}-{i}";
        }

        var (branch, worktree) = (BranchPrefix + unique, Path.Combine(folder, unique));
        try
        {
            await RunAsync(_repository, ["worktree", "add", "--no-track", "-b", branch, worktree, commit], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is GitException or OperationCanceledException)
        {
            // What a cancelled or failed checkout made: the name was free, so both are this call's.
            await git.RunAsync(_repository, ["worktree", "remove", "--force", worktree], CancellationToken.None, check: false).ConfigureAwait(false);
            await git.RunAsync(_repository, ["branch", "-D", branch], CancellationToken.None, check: false).ConfigureAwait(false);
            throw;
        }

        return new AgentTask(Guid.NewGuid().ToString("N"), agent, AgentTask.TitleOf(prompt), prompt, worktree, branch, baseBranch, commit, now);
    }

    /// <summary>
    /// <c>&lt;repository&gt;-worktrees</c>, beside the main worktree also when the window has another one open: a task
    /// started from a task's own window isn't nested in it.
    /// </summary>
    private async Task<string> FolderAsync(CancellationToken cancellationToken)
    {
        var output = await RunAsync(_repository, ["worktree", "list", "--porcelain"], cancellationToken, readOnly: true).ConfigureAwait(false);
        var main = GitParsers.ParseWorktrees(output) is [{ IsBare: false } first, ..] ? Path.TrimEndingDirectorySeparator(first.Path) : _repository;
        return main + "-worktrees";
    }

    /// <summary>What the worktree has against the commit it began at: committed, uncommitted and untracked files.</summary>
    public async Task<AgentTaskChanges> ChangesAsync(AgentTask task, CancellationToken cancellationToken)
    {
        var from = await BaseAsync(task, cancellationToken).ConfigureAwait(false);
        var tree = await TreeAsync(task, cancellationToken).ConfigureAwait(false);
        var output = await RunAsync(task.Worktree, ["diff-tree", "-r", "-z", "--no-renames", "--name-status", from, tree], cancellationToken, readOnly: true).ConfigureAwait(false);
        var fields = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return new AgentTaskChanges(from, [.. Enumerable.Range(0, fields.Length / 2).Select(i => new AgentTaskChange(fields[(i * 2) + 1], fields[i * 2][0]))]);
    }

    /// <summary>A file as it was at <paramref name="commit"/>; null when it wasn't there.</summary>
    public async Task<string?> ShowAsync(AgentTask task, string commit, string path, CancellationToken cancellationToken)
    {
        var (code, output, _) = await git.RunAsync(task.Worktree, ["show", "--no-textconv", $"{commit}:{path}"], cancellationToken, check: false, readOnly: true).ConfigureAwait(false);
        return code == 0 ? output : null;
    }

    /// <summary>
    /// The commit the task's changes are against: where it began, or the last commit of the current branch merged into it
    /// since (the agent was asked to bring the branch in), whose files aren't the task's.
    /// </summary>
    private async Task<string> BaseAsync(AgentTask task, CancellationToken cancellationToken)
    {
        var head = (await RunAsync(_repository, ["rev-parse", "HEAD"], cancellationToken, readOnly: true).ConfigureAwait(false)).Trim();
        var (found, output, _) = await git.RunAsync(task.Worktree, ["merge-base", "HEAD", head], cancellationToken, check: false, readOnly: true).ConfigureAwait(false);
        var common = output.Trim();
        if (found != 0 || common.Length == 0 || common == task.BaseCommit)
        {
            return task.BaseCommit;
        }

        var (later, _, _) = await git.RunAsync(task.Worktree, ["merge-base", "--is-ancestor", task.BaseCommit, common], cancellationToken, check: false, readOnly: true).ConfigureAwait(false);
        return later == 0 ? common : task.BaseCommit;
    }

    /// <summary>The worktree's files as a tree, through a copy of its index: the agent may be using its own.</summary>
    private async Task<string> TreeAsync(AgentTask task, CancellationToken cancellationToken)
    {
        var index = (await RunAsync(task.Worktree, ["rev-parse", "--path-format=absolute", "--git-path", "index"], cancellationToken, readOnly: true).ConfigureAwait(false)).Trim();
        var copy = Path.Combine(Path.GetTempPath(), "codalus-task-index-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (File.Exists(index))
            {
                File.Copy(index, copy); // with its stat data, so only the changed files are read
            }

            var environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["GIT_INDEX_FILE"] = copy };
            await git.RunAsync(task.Worktree, ["add", "-A", "--", "."], cancellationToken, environment: environment).ConfigureAwait(false);
            var (_, tree, _) = await git.RunAsync(task.Worktree, ["write-tree"], cancellationToken, environment: environment).ConfigureAwait(false);
            return tree.Trim();
        }
        finally
        {
            File.Delete(copy);
            File.Delete(copy + ".lock");
        }
    }

    /// <summary>
    /// Commits what the agent left uncommitted on the task's branch. <paramref name="asUser"/>: a commit that stays (a pull
    /// request's), with the repository's hooks and signing; false: one kept only until the squash, whose commit runs them.
    /// </summary>
    public async Task CommitAsync(AgentTask task, string message, bool asUser, CancellationToken cancellationToken)
    {
        await RequireOnBranchAsync(task, cancellationToken).ConfigureAwait(false);
        await RunAsync(task.Worktree, ["add", "-A", "--", "."], cancellationToken).ConfigureAwait(false);
        var (staged, _, _) = await git.RunAsync(task.Worktree, ["diff", "--cached", "--quiet"], cancellationToken, check: false, readOnly: true).ConfigureAwait(false);
        if (staged == 1)
        {
            await git.RunAsync(task.Worktree, asUser ? ["commit", "--cleanup=whitespace", "-F", "-"] : ["-c", "commit.gpgSign=false", "commit", "--no-verify", "--cleanup=whitespace", "-F", "-"], cancellationToken, input: message).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Commits what the agent left uncommitted on the task's branch, then tries the merge into the current branch without
    /// changing it. Its agent must have been stopped.
    /// </summary>
    public async Task<AgentTaskMerge> PrepareMergeAsync(AgentTask task, CancellationToken cancellationToken)
    {
        await CommitAsync(task, task.Title, asUser: false, cancellationToken).ConfigureAwait(false);
        var commit = (await RunAsync(task.Worktree, ["rev-parse", "HEAD"], cancellationToken, readOnly: true).ConfigureAwait(false)).Trim();
        var (code, output, error) = await git.RunAsync(_repository, ["merge-tree", "--write-tree", "--name-only", "--no-messages", "-z", "HEAD", commit], cancellationToken, check: false, readOnly: true).ConfigureAwait(false);
        if (code is not (0 or 1))
        {
            throw new GitException(error.Trim(), code);
        }

        // The merged tree, then the conflicted files.
        var fields = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var current = (await RunAsync(_repository, ["rev-parse", "HEAD^{tree}"], cancellationToken, readOnly: true).ConfigureAwait(false)).Trim();
        return new AgentTaskMerge(commit, code == 1 ? [.. fields.Skip(1).Distinct(StringComparer.Ordinal)] : [], fields[0] != current);
    }

    /// <summary>
    /// Merges <paramref name="merge"/> into the current branch as one commit with <paramref name="message"/>. False: it
    /// conflicts, and the files are left to resolve in the working folder, with nothing committed.
    /// </summary>
    public async Task<bool> MergeAsync(AgentTaskMerge merge, string message, CancellationToken cancellationToken)
    {
        var (staged, _, _) = await git.RunAsync(_repository, ["diff", "--cached", "--quiet"], cancellationToken, check: false, readOnly: true).ConfigureAwait(false);
        if (staged != 0)
        {
            throw new GitException("There are staged changes, which the merge's commit would take in. Commit or unstage them first.", 1);
        }

        var directory = (await RunAsync(_repository, ["rev-parse", "--absolute-git-dir"], cancellationToken, readOnly: true).ConfigureAwait(false)).Trim();
        if (GitService.OperationIn(directory) is { } operation)
        {
            throw new GitException($"A {operation} is in progress. Finish or abort it first.", 1);
        }

        // --ff: a merge.ff setting of false or only can't be combined with a squash.
        var (code, output, error) = await git.RunAsync(_repository, ["merge", "--squash", "--ff", merge.Commit], cancellationToken, check: false).ConfigureAwait(false);
        if (code != 0)
        {
            var unmerged = await RunAsync(_repository, ["ls-files", "--unmerged"], CancellationToken.None, readOnly: true).ConfigureAwait(false);
            if (unmerged.Length > 0)
            {
                return false;
            }

            throw await ChangedFilesAsync(merge, CancellationToken.None).ConfigureAwait(false) is { Count: > 0 } changed
                ? new GitException(UncommittedMessage(changed), code)
                : new GitException((error.Trim().Length > 0 ? error : output).Trim(), code);
        }

        try
        {
            await git.RunAsync(_repository, ["commit", "--cleanup=whitespace", "-F", "-"], cancellationToken, input: message).ConfigureAwait(false);
        }
        catch (GitException ex)
        {
            // A hook that refuses the commit: the merged files stay staged, as after a commit of the user's it refuses.
            throw new GitException($"The merge is staged but wasn't committed: {ex.Message}", ex.ExitCode);
        }

        return true;
    }

    /// <summary>The files the merge changes that have uncommitted changes here, or are here untracked: git then refuses it.</summary>
    private async Task<IReadOnlyList<string>> ChangedFilesAsync(AgentTaskMerge merge, CancellationToken cancellationToken)
    {
        var (code, output, _) = await git.RunAsync(_repository, ["merge-tree", "--write-tree", "--name-only", "--no-messages", "-z", "HEAD", merge.Commit], cancellationToken, check: false, readOnly: true).ConfigureAwait(false);
        if (code is not (0 or 1))
        {
            return [];
        }

        var tree = output.Split('\0')[0];
        var merged = Paths(await RunAsync(_repository, ["diff-tree", "-r", "-z", "--no-renames", "--name-only", "HEAD", tree], cancellationToken, readOnly: true).ConfigureAwait(false));
        var here = Paths(await RunAsync(_repository, ["diff", "-z", "--no-renames", "--name-only", "HEAD"], cancellationToken, readOnly: true).ConfigureAwait(false))
            .Concat(Paths(await RunAsync(_repository, ["ls-files", "-z", "--others", "--exclude-standard"], cancellationToken, readOnly: true).ConfigureAwait(false)))
            .ToHashSet(StringComparer.Ordinal);
        return [.. merged.Where(here.Contains)];

        static string[] Paths(string text) => text.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>The first files by name, and how many more: a folder's worth doesn't fill the window.</summary>
    private static string UncommittedMessage(IReadOnlyList<string> files)
    {
        const int Shown = 3;
        var names = string.Join(", ", files.Take(Shown));
        return files.Count switch
        {
            1 => Localizer.Format("agentTasks.uncommittedOneFile", "{0} has uncommitted changes here, and the merge changes it too. Commit or stash them in Git Changes, then merge again.", names),
            <= Shown => Localizer.Format("agentTasks.uncommittedFiles", "These files have uncommitted changes here, and the merge changes them too: {0}. Commit or stash them in Git Changes, then merge again.", names),
            _ => Localizer.Format("agentTasks.uncommittedMoreFiles", "These files have uncommitted changes here, and the merge changes them too: {0} and {1} more. Commit or stash them in Git Changes, then merge again.", names, (files.Count - Shown).ToString(CultureInfo.CurrentCulture)),
        };
    }

    /// <summary>
    /// Removes a task's worktree and branch. <paramref name="merged"/>: only while the branch is still at that commit and
    /// nothing was changed after it, so work that wasn't merged stays (false then); null discards everything.
    /// </summary>
    public async Task<bool> RemoveAsync(AgentTask task, string? merged, CancellationToken cancellationToken)
    {
        if (Directory.Exists(task.Worktree))
        {
            if (merged is not null)
            {
                var head = (await RunAsync(task.Worktree, ["rev-parse", "HEAD"], cancellationToken, readOnly: true).ConfigureAwait(false)).Trim();
                var status = await RunAsync(task.Worktree, ["status", "--porcelain"], cancellationToken, readOnly: true).ConfigureAwait(false);
                if (head != merged || status.Length > 0)
                {
                    return false;
                }
            }

            await RunAsync(_repository, ["worktree", "remove", "--force", task.Worktree], cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await RunAsync(_repository, ["worktree", "prune"], cancellationToken).ConfigureAwait(false);
        }

        // With the commit it must be at: a branch the user moved meanwhile stays when only merged work may go.
        var reference = "refs/heads/" + task.Branch;
        var (code, _, error) = await git.RunAsync(_repository, merged is null ? ["update-ref", "-d", reference] : ["update-ref", "-d", reference, merged], cancellationToken, check: false).ConfigureAwait(false);
        return code == 0 || (merged is null ? throw new GitException(error.Trim(), code) : false);
    }

    /// <summary>The agent may have switched branches: its work would then be on another one than the task's.</summary>
    private async Task RequireOnBranchAsync(AgentTask task, CancellationToken cancellationToken)
    {
        var (_, head, _) = await git.RunAsync(task.Worktree, ["symbolic-ref", "--quiet", "HEAD"], cancellationToken, check: false, readOnly: true).ConfigureAwait(false);
        if (head.Trim() != "refs/heads/" + task.Branch)
        {
            throw new GitException($"The task's folder isn't on its branch {task.Branch} any more. Check it out in {task.Worktree} first.", 1);
        }
    }

    private async Task<string> RunAsync(string folder, IReadOnlyList<string> arguments, CancellationToken cancellationToken, bool readOnly = false) =>
        (await git.RunAsync(folder, arguments, cancellationToken, readOnly: readOnly).ConfigureAwait(false)).Output;
}
