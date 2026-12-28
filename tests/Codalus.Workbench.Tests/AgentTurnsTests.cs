using System.Diagnostics;
using Codalus.Workbench.Ai.Turns;
using Codalus.Workbench.Git;

namespace Codalus.Workbench.Tests;

/// <summary>
/// Agent turns (M88, ADR 0144): checkpoints in a Git folder of their own, the files a turn changed, Keep and Undo with
/// three-way merges that keep the user's later edits, Rewind, and pruning, against real temporary folders and git.
/// </summary>
public sealed class AgentTurnsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-turns-" + Guid.NewGuid().ToString("N"));
    private readonly GitService _git = new(watch: false);
    private readonly DiskFiles _files;

    public AgentTurnsTests()
    {
        Directory.CreateDirectory(Workspace);
        _files = new DiskFiles(Workspace);
    }

    private string Workspace => Path.Combine(_root, "workspace");

    private string State => Path.Combine(_root, "state");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AgentTurns NewTurns() => new(_git, State, Workspace, [".env", "*.pem"]);

    private string Read(string name) => File.ReadAllText(Path.Combine(Workspace, name));

    private void Write(string name, string text)
    {
        var path = Path.Combine(Workspace, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string Lines(params string[] lines) => string.Join('\n', lines) + "\n";

    [Fact]
    public async Task Build_output_isnt_a_turns_change_in_a_folder_without_an_ignore_file()
    {
        Write("App/Program.cs", "class P {}\n");
        using var turns = NewTurns();
        await turns.BeginAsync("chat", "AI Chat", null, "Change it", Ct);
        Write("App/Program.cs", "class Program {}\n");
        Write("App/obj/Debug/App.AssemblyInfo.cs", "// generated\n");
        Write("App/bin/Debug/App.dll", "binary\n");
        var turn = await turns.EndAsync("chat", Ct);
        Assert.Equal("App/Program.cs", Assert.Single(turn!.Files).Path);
    }

    [Fact]
    public async Task The_newest_turn_with_a_files_changes_still_to_review_is_the_one_the_editor_marks()
    {
        Write("a.txt", "a\n");
        Write("b.txt", "b\n");
        using var turns = NewTurns();
        await turns.BeginAsync("chat", "AI Chat", null, "First", Ct);
        Write("a.txt", "A\n");
        var first = await turns.EndAsync("chat", Ct);
        await turns.BeginAsync("chat", "AI Chat", null, "Second", Ct);
        Write("a.txt", "AA\n");
        Write("b.txt", "B\n");
        await turns.EndAsync("chat", Ct);
        var running = await turns.BeginAsync("console:1", "Claude (AI Console)", "claude", "Third", Ct);
        Write("a.txt", "AAA\n");
        var second = turns.Turns.Single(t => t.Prompt == "Second");

        // The running turn isn't marked yet; the newest ended one with the file is.
        var pending = turns.PendingFor(Path.Combine(Workspace, "a.txt"));
        Assert.Same(second, pending?.Turn);
        Assert.Equal("a.txt", pending?.File.Path);

        // Once it's reviewed, the turn before it.
        var file = second.Files.Single(f => f.Path == "a.txt");
        await turns.KeepAsync(second, file, (await turns.ReviewAsync(second, file, Ct)).Right, Ct);
        Assert.Same(first, turns.PendingFor(Path.Combine(Workspace, "a.txt"))?.Turn);
        Assert.Same(second, turns.PendingFor(Path.Combine(Workspace, "b.txt"))?.Turn);
        Assert.Null(turns.PendingFor(Path.Combine(_root, "outside.txt")));
        Assert.True(running.IsRunning);
    }

    [Fact]
    public async Task Git_settings_in_the_ides_environment_dont_reach_the_store()
    {
        // A count of command-line settings without their keys stops every git command that reads it.
        _git.AskpassEnvironment = new Dictionary<string, string> { ["GIT_CONFIG_COUNT"] = "99" };
        Write("a.txt", "a\n");
        using var turns = NewTurns();
        await turns.BeginAsync("chat", "AI Chat", null, "Change a", Ct);
        Write("a.txt", "A\n");
        var turn = await turns.EndAsync("chat", Ct);
        Assert.Equal("a.txt", Assert.Single(turn!.Files).Path);
    }

    [Fact]
    public async Task A_turn_lists_the_files_it_added_changed_and_deleted_and_leaves_ignored_and_secret_files_out()
    {
        Write(".gitignore", "bin/\n");
        Write("a.txt", "a\n");
        Write("gone.txt", "gone\n");
        using var turns = NewTurns();
        var turn = await turns.BeginAsync("console:1", "Claude (AI Console)", "claude", "Fix the bug\nwith details", Ct);
        Assert.True(turns.IsRunning("console:1"));
        Assert.Equal("Fix the bug", turn.Prompt);

        Write("a.txt", "A\n");
        Write("new/b.txt", "b\n");
        File.Delete(Path.Combine(Workspace, "gone.txt"));
        Write("bin/out.dll", "binary\n");
        Write(".env", "SECRET=1\n");
        Write("key.pem", "-----\n");
        Assert.Equal(["a.txt", "gone.txt", "new/b.txt"], [.. (await turns.ChangesSoFarAsync(turn, Ct)).Select(c => c.Path)]);

        var ended = await turns.EndAsync("console:1", Ct);
        Assert.NotNull(ended);
        Assert.False(turns.IsRunning("console:1"));
        Assert.Equal([("a.txt", 'M'), ("gone.txt", 'D'), ("new/b.txt", 'A')], [.. ended.Files.Select(f => (f.Path, f.Status))]);
        Assert.All(ended.Files, f => Assert.False(f.Reviewed));
    }

    [Fact]
    public async Task A_files_text_before_a_running_turn_is_its_checkpoints()
    {
        Write(".gitignore", "bin/\n");
        Write("src/a.txt", "a\n");
        Write("bin/kept.txt", "old\n");
        using var turns = NewTurns();
        var turn = await turns.BeginAsync("chat", "AI Chat", null, null, Ct);
        Write("src/a.txt", "A\n");
        Write("src/new.txt", "new\n");
        Write("bin/kept.txt", "written\n");

        Assert.Equal("a\n", await turns.TextBeforeAsync(turn, Path.Combine(Workspace, "src", "a.txt"), Ct));
        Assert.Equal("", await turns.TextBeforeAsync(turn, Path.Combine(Workspace, "src", "new.txt"), Ct));

        // Left out of the checkpoints, or outside the workspace: not known, rather than new.
        Assert.Null(await turns.TextBeforeAsync(turn, Path.Combine(Workspace, "bin", "kept.txt"), Ct));
        Assert.Null(await turns.TextBeforeAsync(turn, Path.Combine(Path.GetDirectoryName(Workspace)!, "outside.txt"), Ct));

        // Windows and macOS find a file whatever the case an agent names it in.
        if (!OperatingSystem.IsLinux())
        {
            Assert.Equal("a\n", await turns.TextBeforeAsync(turn, Path.Combine(Workspace, "SRC", "A.txt"), Ct));
        }
    }

    [Fact]
    public async Task A_repositorys_own_git_folder_is_never_touched()
    {
        Directory.CreateDirectory(Workspace);
        await Git("init", "-q", "-b", "main");
        await Git("config", "user.email", "test@example.com");
        await Git("config", "user.name", "Test");

        // Git 2.56 runs its maintenance after a commit in a process of its own, which can write to .git while the test
        // reads it (CI, run 50910807927): the repository's own writers stay out of what the test compares.
        await Git("config", "maintenance.auto", "false");
        await Git("config", "gc.auto", "0");
        Write("a.txt", "a\n");
        await Git("add", ".");
        await Git("commit", "-q", "-m", "initial");
        var before = Snapshot(Path.Combine(Workspace, ".git"));

        using var turns = NewTurns();
        await turns.BeginAsync("chat", "AI Chat", null, null, Ct);
        Write("a.txt", "b\n");
        var turn = await turns.EndAsync("chat", Ct);
        await turns.UndoAsync(turn!, turn!.Files[0], (await turns.ReviewAsync(turn, turn.Files[0], Ct)).Left, _files, Ct);

        Assert.Equal("a\n", Read("a.txt"));
        var after = Snapshot(Path.Combine(Workspace, ".git"));
        Assert.True(
            before.Count == after.Count && before.All(e => after.TryGetValue(e.Key, out var hash) && hash == e.Value),
            "Changed in .git: " + string.Join(", ", before.Keys.Union(after.Keys).Where(k => before.GetValueOrDefault(k) != after.GetValueOrDefault(k))));
        Assert.Equal(["a.txt"], [.. turn.Files.Select(f => f.Path)]);
        Assert.DoesNotContain(".git", (await turns.Checkpoints.ChangesAsync(turn.Before, turn.After!, Ct)).Select(c => c.Path.Split('/')[0]));
    }

    [Fact]
    public async Task A_turn_that_changed_nothing_isnt_listed_and_a_new_begin_ends_the_running_one()
    {
        Write("a.txt", "a\n");
        using var turns = NewTurns();
        await turns.BeginAsync("console:1", "Codex (AI Console)", "codex", null, Ct);
        Assert.Null((await turns.EndAsync("console:1", Ct))?.Files.FirstOrDefault());
        Assert.Empty(turns.Turns);

        await turns.BeginAsync("console:1", "Codex (AI Console)", "codex", null, Ct);
        Write("a.txt", "b\n");
        await turns.BeginAsync("console:1", "Codex (AI Console)", "codex", null, Ct);
        Assert.Equal(2, turns.Turns.Count);
        Assert.False(turns.Turns[0].IsRunning);
        Assert.Equal(["a.txt"], [.. turns.Turns[0].Files.Select(f => f.Path)]);
        Assert.True(turns.Turns[1].IsRunning);
    }

    [Fact]
    public async Task Undo_keeps_the_users_later_edits_elsewhere_in_the_file()
    {
        Write("a.txt", Lines("one", "two", "three", "four", "five", "six"));
        using var turns = NewTurns();
        await turns.BeginAsync("chat", "AI Chat", null, null, Ct);
        Write("a.txt", Lines("one", "TWO", "three", "four", "five", "six"));
        var turn = (await turns.EndAsync("chat", Ct))!;

        // The user edits another line after the turn.
        Write("a.txt", Lines("one", "TWO", "three", "four", "five", "SIX"));
        var file = turn.Files[0];
        var (left, _) = await turns.ReviewAsync(turn, file, Ct);
        Assert.True(await turns.UndoAsync(turn, file, left, _files, Ct));

        Assert.Equal(Lines("one", "two", "three", "four", "five", "SIX"), Read("a.txt"));
        Assert.True(file.Reviewed);
        Assert.Empty(_files.Conflicts);
    }

    [Fact]
    public async Task Undo_over_the_users_own_edit_of_the_same_lines_asks_and_giving_up_changes_nothing()
    {
        Write("a.txt", Lines("one", "two", "three"));
        using var turns = NewTurns();
        await turns.BeginAsync("chat", "AI Chat", null, null, Ct);
        Write("a.txt", Lines("one", "TWO", "three"));
        var turn = (await turns.EndAsync("chat", Ct))!;
        Write("a.txt", Lines("one", "Two, mine", "three"));
        var file = turn.Files[0];
        var (left, _) = await turns.ReviewAsync(turn, file, Ct);

        _files.Answer = null;
        Assert.False(await turns.UndoAsync(turn, file, left, _files, Ct));
        var conflict = Assert.Single(_files.Conflicts);
        Assert.Equal(Lines("one", "TWO", "three"), conflict.Base);
        Assert.Equal(Lines("one", "Two, mine", "three"), conflict.Current);
        Assert.Equal(Lines("one", "two", "three"), conflict.Target);
        Assert.Contains("<<<<<<< current", conflict.Merged, StringComparison.Ordinal);
        Assert.Equal(Lines("one", "Two, mine", "three"), Read("a.txt"));
        Assert.False(file.Reviewed);

        _files.Answer = Lines("one", "two, merged", "three");
        Assert.True(await turns.UndoAsync(turn, file, left, _files, Ct));
        Assert.Equal(Lines("one", "two, merged", "three"), Read("a.txt"));
        Assert.True(file.Reviewed);
    }

    [Fact]
    public async Task Keep_and_undo_of_single_changes_review_the_file_change_by_change()
    {
        Write("a.txt", Lines("one", "two", "three", "four", "five", "six", "seven"));
        using var turns = NewTurns();
        await turns.BeginAsync("chat", "AI Chat", null, null, Ct);
        Write("a.txt", Lines("ONE", "two", "three", "four", "five", "six", "SEVEN"));
        var turn = (await turns.EndAsync("chat", Ct))!;
        var file = turn.Files[0];

        // Keep the first change: the left side takes it, the file stays.
        await turns.KeepAsync(turn, file, AgentTurns.AsBytes(Lines("ONE", "two", "three", "four", "five", "six", "seven")), Ct);
        Assert.False(file.Reviewed);
        Assert.Equal(Lines("ONE", "two", "three", "four", "five", "six", "SEVEN"), Read("a.txt"));

        // Undo the second: the right side and the file lose it.
        Assert.True(await turns.UndoAsync(turn, file, AgentTurns.AsBytes(Lines("ONE", "two", "three", "four", "five", "six", "seven")), _files, Ct));
        Assert.Equal(Lines("ONE", "two", "three", "four", "five", "six", "seven"), Read("a.txt"));
        Assert.True(file.Reviewed);
        Assert.True(turn.IsReviewed);

        // Both sides are kept with the turn and read back by a new instance.
        using var again = NewTurns();
        var kept = Assert.Single(again.Turns);
        var (left, right) = await again.ReviewAsync(kept, kept.Files[0], Ct);
        Assert.Equal(Lines("ONE", "two", "three", "four", "five", "six", "seven"), AgentTurns.AsText(left));
        Assert.Equal(AgentTurns.AsText(left), AgentTurns.AsText(right));
        Assert.True(kept.IsReviewed);
    }

    [Fact]
    public async Task Undo_of_a_created_file_deletes_it_and_of_a_deleted_one_brings_it_back()
    {
        Write("old.txt", "old\n");
        using var turns = NewTurns();
        await turns.BeginAsync("chat", "AI Chat", null, null, Ct);
        Write("new.txt", "new\n");
        File.Delete(Path.Combine(Workspace, "old.txt"));
        var turn = (await turns.EndAsync("chat", Ct))!;

        foreach (var file in turn.Files)
        {
            Assert.True(await turns.UndoAsync(turn, file, (await turns.ReviewAsync(turn, file, Ct)).Left, _files, Ct));
        }

        Assert.False(File.Exists(Path.Combine(Workspace, "new.txt")));
        Assert.Equal("old\n", Read("old.txt"));
    }

    [Fact]
    public async Task Rewind_puts_back_what_the_turns_since_changed_keeps_the_users_edits_and_can_be_undone()
    {
        Write("a.txt", Lines("a1", "a2", "a3", "a4", "a5"));
        Write("b.txt", "b\n");
        Write("mine.txt", "mine\n");
        using var turns = NewTurns();
        var first = await turns.BeginAsync("console:1", "Claude (AI Console)", "claude", "first", Ct);
        Write("a.txt", Lines("A1", "a2", "a3", "a4", "a5"));
        await turns.EndAsync("console:1", Ct);
        await turns.BeginAsync("chat", "AI Chat", null, "second", Ct);
        Write("b.txt", "B\n");
        await turns.EndAsync("chat", Ct);

        // The user's own edits since: another line of a.txt, and a file no turn changed.
        Write("a.txt", Lines("A1", "a2", "a3", "a4", "A5, mine"));
        Write("mine.txt", "mine, edited\n");

        Assert.True(await turns.RewindAsync(first, "Rewind", _files, Ct));
        Assert.Equal(Lines("a1", "a2", "a3", "a4", "A5, mine"), Read("a.txt"));
        Assert.Equal("b\n", Read("b.txt"));
        Assert.Equal("mine, edited\n", Read("mine.txt"));

        var rewind = turns.Turns[^1];
        Assert.Equal(AgentTurns.RewindSource, rewind.Source);
        Assert.Equal("first", rewind.Prompt);
        Assert.True(rewind.IsReviewed);
        Assert.Equal(["a.txt", "b.txt"], [.. rewind.Files.Select(f => f.Path)]);

        // Going forward again: the rewind's own turn undone.
        foreach (var file in rewind.Files)
        {
            var (left, _) = await turns.ReviewAsync(rewind, file, Ct);
            Assert.True(await turns.UndoAsync(rewind, file, left, _files, Ct));
        }

        Assert.Equal(Lines("A1", "a2", "a3", "a4", "A5, mine"), Read("a.txt"));
        Assert.Equal("B\n", Read("b.txt"));
    }

    [Fact]
    public async Task Old_turns_are_pruned_and_the_oldest_go_when_the_store_is_over_its_size()
    {
        Write("a.txt", "a\n");
        using var turns = NewTurns();
        var now = DateTimeOffset.Now;
        turns.Now = () => now - TimeSpan.FromDays(40);
        await turns.BeginAsync("chat", "AI Chat", null, "old", Ct);
        Write("a.txt", "b\n");
        await turns.EndAsync("chat", Ct);
        turns.Now = () => now;
        await turns.BeginAsync("chat", "AI Chat", null, "recent", Ct);
        Write("a.txt", "c\n");
        await turns.EndAsync("chat", Ct);

        await turns.PruneAsync(Ct);
        Assert.Equal("recent", Assert.Single(turns.Turns).Prompt);

        turns.MaxBytes = 1;
        await turns.PruneAsync(Ct);
        Assert.Empty(turns.Turns);
    }

    [Fact]
    public void Text_is_strict_utf8_and_round_trips_a_byte_order_mark()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF, (byte)'x', (byte)'\r', (byte)'\n'];
        Assert.Equal(bom, AgentTurns.AsBytes(AgentTurns.AsText(bom)!));
        Assert.Null(AgentTurns.AsText([0xFF, 0xFE, 0x00]));
        Assert.Null(AgentTurns.AsText([0xC3]));
        Assert.Equal(string.Empty, AgentTurns.AsText(null));
    }

    private static Dictionary<string, string> Snapshot(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(folder, f), f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))), StringComparer.Ordinal);

    private async Task Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = Workspace, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        await process.WaitForExitAsync(Ct);
        Assert.Equal(0, process.ExitCode);
    }

    public void Dispose()
    {
        _git.Dispose();
        if (Directory.Exists(_root))
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal); // git objects are read-only
            }

            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class DiskFiles(string root) : IAgentTurnFiles
    {
        public List<AgentTurnConflict> Conflicts { get; } = [];

        public string? Answer { get; set; }

        public Task<byte[]?> ReadAsync(string path, CancellationToken cancellationToken)
        {
            var file = Path.Combine(root, path);
            return Task.FromResult(File.Exists(file) ? File.ReadAllBytes(file) : null);
        }

        public Task WriteAsync(string path, byte[]? content, CancellationToken cancellationToken)
        {
            var file = Path.Combine(root, path);
            if (content is null)
            {
                File.Delete(file);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, content);
            }

            return Task.CompletedTask;
        }

        public Task<string?> ResolveAsync(AgentTurnConflict conflict, CancellationToken cancellationToken)
        {
            Conflicts.Add(conflict);
            return Task.FromResult(Answer);
        }
    }
}
