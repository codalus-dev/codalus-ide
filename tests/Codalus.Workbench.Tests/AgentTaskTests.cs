using Codalus.Workbench.Ai.Tasks;
using Codalus.Workbench.Git;

namespace Codalus.Workbench.Tests;

/// <summary>
/// Agents' tasks in worktrees of their own (M89, ADR 0158), against real repositories: the worktree beside the
/// repository, its changes without touching its index, the merge as one commit, conflicts, and what removing keeps.
/// </summary>
public sealed class AgentTaskTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-tasks-" + Guid.NewGuid().ToString("N"));
    private readonly GitService _git = new(watch: false);

    private string Repository => Path.Combine(_root, "Contoso App");

    private AgentTaskGit Tasks => new(_git, Repository);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Repository);
        await GitAsync(Repository, "init", "-b", "main");
        await GitAsync(Repository, "config", "user.name", "Tester");
        await GitAsync(Repository, "config", "user.email", "tester@example.com");
        await GitAsync(Repository, "config", "commit.gpgsign", "false");
        await GitAsync(Repository, "config", "core.autocrlf", "false");
        Write(Repository, "a.txt", "one\ntwo\nthree\n");
        Write(Repository, "gone.txt", "gone\n");
        Write(Repository, ".gitignore", "bin/\n");
        await CommitAsync(Repository, "Start");
    }

    public ValueTask DisposeAsync()
    {
        _git.Dispose();
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal); // git's objects are read-only, which stops the delete on Windows
        }

        Directory.Delete(_root, recursive: true);
        return ValueTask.CompletedTask;
    }

    private async Task<string> GitAsync(string folder, params string[] arguments) => (await _git.RunAsync(folder, arguments, Ct)).Output.Trim();

    private static void Write(string folder, string name, string text)
    {
        var path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private async Task CommitAsync(string folder, string message)
    {
        await GitAsync(folder, "add", "-A");
        await GitAsync(folder, "commit", "-m", message);
    }

    private Task<AgentTask> CreateAsync(string prompt = "Fix the export button") => Tasks.CreateAsync("claude", prompt, "main", DateTimeOffset.UnixEpoch, Ct);

    [Theory]
    [InlineData("Fix the export button", "fix-the-export-button")]
    [InlineData("\n  Προσθήκη: Ünïcode & \"quotes\" ../..\nmore", "unicode-quotes")]
    [InlineData("日本語", "task")]
    [InlineData("CON", "task-con")]
    [InlineData("com1", "task-com1")]
    [InlineData("--force -rf /", "force-rf")]
    public void A_prompt_names_its_folder_and_branch(string prompt, string name) => Assert.Equal(name, AgentTask.NameOf(prompt));

    [Fact]
    public void A_long_prompt_has_a_short_name_and_title_and_its_message_keeps_the_whole_prompt()
    {
        var prompt = string.Join(' ', Enumerable.Repeat("refactoring", 20)) + "\nsecond line";
        Assert.InRange(AgentTask.NameOf(prompt).Length, 15, 40);
        Assert.InRange(AgentTask.TitleOf(prompt).Length, 40, 73);
        var task = new AgentTask("1", "claude", AgentTask.TitleOf(prompt), prompt, "/w", "agent/x", "main", "abc", default);
        Assert.Equal(task.Title + "\n\n" + prompt, task.SuggestedMessage());
        Assert.Equal("Fix it", (task with { Title = "Fix it", Prompt = "Fix it\r\n" }).SuggestedMessage());
    }

    [Fact]
    public async Task Each_task_has_a_branch_and_a_worktree_of_its_own_beside_the_repository()
    {
        var first = await CreateAsync();
        var second = await CreateAsync();

        Assert.Equal(Path.Combine(_root, "Contoso App-worktrees", "fix-the-export-button"), first.Worktree);
        Assert.Equal(("agent/fix-the-export-button", "agent/fix-the-export-button-2"), (first.Branch, second.Branch));
        Assert.Equal(await GitAsync(Repository, "rev-parse", "HEAD"), second.BaseCommit);
        Assert.Equal(second.Branch, await GitAsync(second.Worktree, "branch", "--show-current"));
        Assert.Equal("", await GitAsync(Repository, "status", "--porcelain"));

        // From a task's own window: beside the main worktree, not nested in the task's folder.
        var nested = await new AgentTaskGit(_git, first.Worktree).CreateAsync("claude", "Another", "main", default, Ct);
        Assert.Equal(Path.Combine(_root, "Contoso App-worktrees", "another"), nested.Worktree);
    }

    [Fact]
    public async Task A_base_that_isnt_there_makes_nothing()
    {
        await Assert.ThrowsAsync<GitException>(() => Tasks.CreateAsync("claude", "Fix", "--missing", default, Ct));
        Assert.False(Directory.Exists(Path.Combine(_root, "Contoso App-worktrees")));
        Assert.Equal("main", await GitAsync(Repository, "for-each-ref", "--format=%(refname:short)", "refs/heads"));
    }

    [Fact]
    public async Task Its_changes_are_committed_uncommitted_and_new_files_and_its_index_stays_as_it_was()
    {
        var task = await CreateAsync();
        Write(task.Worktree, "a.txt", "ONE\ntwo\nthree\n");
        await CommitAsync(task.Worktree, "The agent's own commit");
        Write(task.Worktree, "new folder/ünï.txt", "new\n");
        Write(task.Worktree, "bin/App.dll", "ignored");
        File.Delete(Path.Combine(task.Worktree, "gone.txt"));
        var before = await GitAsync(task.Worktree, "status", "--porcelain");

        var changes = await Tasks.ChangesAsync(task, Ct);

        Assert.Equal([new("a.txt", 'M'), new("gone.txt", 'D'), new("new folder/ünï.txt", 'A')], changes.OrderBy(c => c.Path, StringComparer.Ordinal));
        Assert.Equal(before, await GitAsync(task.Worktree, "status", "--porcelain"));
    }

    [Fact]
    public async Task A_merge_is_one_commit_with_the_given_message_beside_the_users_unstaged_edits()
    {
        await GitAsync(Repository, "config", "merge.ff", "false"); // a setting --squash can't be combined with
        var task = await CreateAsync();
        Write(task.Worktree, "a.txt", "ONE\ntwo\nthree\n");
        await CommitAsync(task.Worktree, "First");
        Write(task.Worktree, "b.txt", "left uncommitted\n");
        Write(Repository, "mine.txt", "mine\n");
        await CommitAsync(Repository, "The user went on");
        Write(Repository, "mine.txt", "still editing\n");

        var merge = await Tasks.PrepareMergeAsync(task, Ct);
        Assert.Empty(merge.Conflicts);
        Assert.True(merge.HasChanges);
        Assert.True(await Tasks.MergeAsync(merge, "Fix the export button\n\n# not a comment\n", Ct));

        Assert.Equal("3", await GitAsync(Repository, "rev-list", "--count", "HEAD"));
        Assert.Equal("Fix the export button\n\n# not a comment", await GitAsync(Repository, "log", "-1", "--format=%B"));
        Assert.Equal("a.txt\nb.txt", await GitAsync(Repository, "diff", "--name-only", "HEAD~1", "HEAD"));
        Assert.Equal("still editing\n", File.ReadAllText(Path.Combine(Repository, "mine.txt")));

        Assert.True(await Tasks.RemoveAsync(task, merge.Commit, Ct));
        Assert.False(Directory.Exists(task.Worktree));
        Assert.Equal("main", await GitAsync(Repository, "for-each-ref", "--format=%(refname:short)", "refs/heads"));
    }

    [Fact]
    public async Task A_task_that_changed_nothing_has_nothing_to_merge()
    {
        var task = await CreateAsync();
        Assert.False((await Tasks.PrepareMergeAsync(task, Ct)).HasChanges);
    }

    [Fact]
    public async Task Conflicts_are_named_before_anything_changes_and_left_to_resolve_when_merged_anyway()
    {
        var task = await CreateAsync();
        Write(task.Worktree, "a.txt", "theirs\ntwo\nthree\n");
        Write(Repository, "a.txt", "mine\ntwo\nthree\n");
        await CommitAsync(Repository, "Mine");

        var merge = await Tasks.PrepareMergeAsync(task, Ct);
        Assert.Equal(["a.txt"], merge.Conflicts);
        Assert.Equal("", await GitAsync(Repository, "status", "--porcelain"));

        Assert.False(await Tasks.MergeAsync(merge, "Fix", Ct));
        Assert.Equal("UU a.txt", await GitAsync(Repository, "status", "--porcelain"));
        Assert.Equal("Mine", await GitAsync(Repository, "log", "-1", "--format=%s"));
    }

    [Fact]
    public async Task Staged_changes_and_an_operation_in_progress_refuse_the_merge()
    {
        var task = await CreateAsync();
        Write(task.Worktree, "b.txt", "b\n");
        var merge = await Tasks.PrepareMergeAsync(task, Ct);

        Write(Repository, "mine.txt", "mine\n");
        await GitAsync(Repository, "add", "mine.txt");
        Assert.Contains("staged", (await Assert.ThrowsAsync<GitException>(() => Tasks.MergeAsync(merge, "Fix", Ct))).Message, StringComparison.Ordinal);

        await GitAsync(Repository, "reset", "--hard");
        File.WriteAllText(Path.Combine(Repository, ".git", "MERGE_HEAD"), merge.Commit + "\n");
        Assert.Contains("merge is in progress", (await Assert.ThrowsAsync<GitException>(() => Tasks.MergeAsync(merge, "Fix", Ct))).Message, StringComparison.Ordinal);
        Assert.Equal("Start", await GitAsync(Repository, "log", "-1", "--format=%s"));
    }

    [Fact]
    public async Task Work_done_after_the_merge_keeps_the_worktree_and_discard_removes_it_all()
    {
        var task = await CreateAsync();
        Write(task.Worktree, "b.txt", "b\n");
        var merge = await Tasks.PrepareMergeAsync(task, Ct);
        Write(task.Worktree, "later.txt", "later\n");
        Assert.False(await Tasks.RemoveAsync(task, merge.Commit, Ct));
        Assert.True(File.Exists(Path.Combine(task.Worktree, "later.txt")));

        Assert.True(await Tasks.RemoveAsync(task, null, Ct));
        Assert.False(Directory.Exists(task.Worktree));
        Assert.Equal("main", await GitAsync(Repository, "for-each-ref", "--format=%(refname:short)", "refs/heads"));
        Assert.True(await Tasks.RemoveAsync(task, null, Ct)); // twice, or its folder and branch deleted by hand
    }

    [Fact]
    public async Task An_agent_that_left_its_branch_isnt_merged()
    {
        var task = await CreateAsync();
        await GitAsync(task.Worktree, "switch", "-c", "elsewhere");
        Write(task.Worktree, "b.txt", "b\n");
        Assert.Contains(task.Branch, (await Assert.ThrowsAsync<GitException>(() => Tasks.PrepareMergeAsync(task, Ct))).Message, StringComparison.Ordinal);
        Assert.Equal("?? b.txt", await GitAsync(task.Worktree, "status", "--porcelain"));
    }

    [Fact]
    public void Kept_tasks_come_back_stopped_and_without_what_isnt_safe_or_there()
    {
        var file = Path.Combine(_root, "state", "agent-tasks.json");
        var store = new AgentTaskStore(file);
        var id = Guid.NewGuid().ToString("D");
        var running = new AgentTask("1", "claude", "Fix", "Fix", Repository, "agent/fix", "main", "abc", DateTimeOffset.UnixEpoch) { State = AgentTaskState.Working, Session = id };
        store.Save(Repository, [running, running with { Id = "2", State = AgentTaskState.Ready, Session = "--dangerous" }, running with { Id = "3", Worktree = Path.Combine(_root, "gone") }]);

        Assert.Equal([running with { State = AgentTaskState.Stopped }, running with { Id = "2", State = AgentTaskState.Ready, Session = null }], new AgentTaskStore(file).Load(Repository + Path.DirectorySeparatorChar));
        Assert.Empty(store.Load(_root));

        File.WriteAllText(file, "{ not json");
        Assert.Empty(store.Load(Repository));
    }
}
