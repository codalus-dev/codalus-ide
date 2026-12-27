using System.Diagnostics;
using Codalus.Workbench.Ai.History;
using Codalus.Workbench.Ai.Turns;
using Codalus.Workbench.Git;

namespace Codalus.Workbench.Tests;

/// <summary>
/// Agent sessions as history (M92, ADR 0160): what a session keeps, the commits that have its changes (after an amend and
/// a rebase too), the turn that wrote a line, and what goes when it's old, with real temporary repositories and git.
/// </summary>
public sealed class AgentHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-history-" + Guid.NewGuid().ToString("N"));
    private readonly GitService _git = new(watch: false);
    private readonly AgentTurns _turns;
    private AgentHistory _history;

    public AgentHistoryTests()
    {
        Directory.CreateDirectory(Workspace);
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Test");
        Git("config", "user.email", "test@example.invalid");
        Git("config", "commit.gpgsign", "false");
        Write("Order.cs", "class Order\n{\n}\n");
        Commit("First");
        _turns = new AgentTurns(_git, State, Workspace, []);
        _history = new AgentHistory(_git, State, Workspace);
    }

    private string Workspace => Path.Combine(_root, "workspace");

    private string State => Path.Combine(_root, "state");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void Write(string name, string text) => File.WriteAllText(Path.Combine(Workspace, name), text);

    private string Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git", arguments) { WorkingDirectory = Workspace, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)}: {error}");
        return output.Trim();
    }

    private string Commit(string message)
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", message);
        return Git("rev-parse", "HEAD");
    }

    private async Task<AgentSession> TurnAsync(string prompt, Action change, string source = "console:1", string? conversation = null)
    {
        _history.Begin(source, "Claude (AI Console)", "claude", conversation, prompt);
        await _turns.BeginAsync(source, "Claude (AI Console)", "claude", prompt, Ct);
        change();
        await _history.EndAsync(source, await _turns.EndAsync(source, Ct), _turns.Checkpoints, Ct);
        return _history.Sessions.Single(s => s.Turns.Exists(t => t.Prompt == prompt));
    }

    private const string WithTotal = "class Order\n{\n    decimal _total;\n\n    decimal Total() => _total * Rate;\n\n    const decimal Rate = 1.24m;\n}\n";

    [Fact]
    public async Task A_session_keeps_its_prompts_steps_and_changes_and_reads_them_after_a_restart()
    {
        _history.Begin("console:1", "Claude (AI Console)", "claude", "conv-1", "Add a total\nwith tax. password=hunter2secret");
        _history.Step("console:1", AgentStepKind.Read, Path.Combine(Workspace, "Order.cs"));
        _history.Step("console:1", AgentStepKind.Read, Path.Combine(Workspace, "Order.cs"));
        _history.Step("console:1", AgentStepKind.Run, "dotnet test --password=hunter2secret");
        await _turns.BeginAsync("console:1", "Claude (AI Console)", "claude", "Add a total", Ct);
        Write("Order.cs", WithTotal);
        await _history.EndAsync("console:1", await _turns.EndAsync("console:1", Ct), _turns.Checkpoints, Ct);

        _history.Dispose();
        _history = new AgentHistory(_git, State, Workspace);
        await _history.LoadAsync(Ct);
        var session = Assert.Single(_history.Sessions);
        var turn = Assert.Single(session.Turns);
        Assert.StartsWith("Add a total\nwith tax.", turn.Prompt);
        Assert.DoesNotContain("hunter2secret", turn.Prompt);
        Assert.Equal([AgentStepKind.Read, AgentStepKind.Run], turn.Steps.Select(s => s.Kind));
        Assert.Equal("Order.cs", turn.Steps[0].Target);
        Assert.DoesNotContain("hunter2secret", turn.Steps[1].Target);
        var file = Assert.Single(turn.Files);
        Assert.Equal(('M', "Order.cs"), (file.Status, file.Path));
        Assert.Equal(("class Order\n{\n}\n", WithTotal), await _history.TextsAsync(file, Ct));

        // The same conversation, resumed: the same session goes on. A closed one's next turn is another session.
        await TurnAsync("Resumed", () => Write("a.txt", "one two\n"), "console:9", "conv-1");
        Assert.Equal(2, Assert.Single(_history.Sessions).Turns.Count);
        _history.Close("console:9");
        await TurnAsync("Fresh", () => Write("b.txt", "one two\n"), "console:9");
        Assert.Equal(["Fresh", "Resumed"], _history.Sessions.Select(s => s.Turns[^1].Prompt));
    }

    [Fact]
    public async Task A_turn_that_did_nothing_isnt_kept()
    {
        _history.Begin("chat", "AI Chat", null, null, " ");
        await _history.EndAsync("chat", null, null, Ct);
        await _history.EndAsync("chat", null, null, Ct); // ended already
        Assert.Empty(_history.Sessions);
    }

    [Fact]
    public async Task A_commit_links_to_the_turns_whose_lines_it_has_and_again_after_an_amend_and_a_rebase()
    {
        await _history.LinkAsync(Workspace, Ct);
        var session = await TurnAsync("Add a total", () => Write("Order.cs", WithTotal));
        await TurnAsync("Not committed", () => Write("Other.cs", "class Other { int _notCommitted; }\n"), "chat");
        Git("add", "Order.cs");
        Git("commit", "-q", "-m", "Total");
        var commit = Git("rev-parse", "HEAD");
        await _history.LinkAsync(Workspace, Ct);
        Assert.Equal("Add a total", Assert.Single(_history.OfCommit(commit)).Turn.Prompt);

        Git("commit", "-q", "--amend", "-m", "Total with tax");
        var amended = Git("rev-parse", "HEAD");
        await _history.LinkAsync(Workspace, Ct);
        Assert.NotEqual(commit, amended);
        Assert.Single(_history.OfCommit(amended));

        Git("switch", "-q", "-c", "side", "HEAD~1");
        Write("Side.cs", "class Side { int _bySomebodyElse; }\n");
        Git("add", "Side.cs");
        Git("commit", "-q", "-m", "Side");
        Git("switch", "-q", "main");
        Git("rebase", "-q", "side");
        await _history.LinkAsync(Workspace, Ct);
        var rebased = Git("rev-parse", "HEAD");
        Assert.NotEqual(amended, rebased);
        Assert.Same(session, Assert.Single(_history.OfCommit(rebased)).Session);
        Assert.Empty(_history.OfCommit(Git("rev-parse", "side")));
        
        // The commits it was before are in no branch any more.
        var link = Assert.Single(_history.CommitsOf(session));
        Assert.Equal((rebased, "Total with tax"), (link.Commit, link.Link.Subject));
    }

    [Fact]
    public async Task A_commit_the_agent_makes_in_its_own_turn_is_linked_when_the_turn_ends()
    {
        await TurnAsync("Before", () => Write("a.txt", "the first line\n"));
        var commit = string.Empty;
        _history.Begin("chat", "AI Chat", null, null, "Change it and commit");
        await _turns.BeginAsync("chat", "AI Chat", null, "Change it and commit", Ct);
        Write("Order.cs", WithTotal);
        commit = Commit("By the agent");
        await _history.LinkAsync(Workspace, Ct); // git's watcher, while the turn runs
        await _history.EndAsync("chat", await _turns.EndAsync("chat", Ct), _turns.Checkpoints, Ct);
        await _history.LinkAsync(Workspace, Ct);
        Assert.Equal(["Before", "Change it and commit"], _history.OfCommit(commit).Select(t => t.Turn.Prompt));
    }

    [Fact]
    public async Task The_turn_that_wrote_a_line_is_the_one_blame_opens()
    {
        await TurnAsync("Add a total", () => Write("Order.cs", WithTotal));
        await TurnAsync("Add a discount", () => Write("Order.cs", WithTotal.Replace("}\n", "\n    decimal Discount() => Total() * 0.9m;\n}\n", StringComparison.Ordinal)), "chat");
        Write("Order.cs", File.ReadAllText(Path.Combine(Workspace, "Order.cs")).Replace("decimal _total;", "decimal _total; // mine", StringComparison.Ordinal));
        var commit = Commit("Both");
        await _history.LinkAsync(Workspace, Ct);
        var file = Path.Combine(Workspace, "Order.cs");
        Assert.Equal(["Add a total"], Wrote(commit, "\tdecimal Total() => _total  * Rate;")); // a formatter's whitespace
        Assert.Equal(["Add a total", null, "Add a discount", "Add a discount"], Wrote(commit, "    decimal Total() => _total * Rate;", "    decimal _total; // mine", "    decimal Discount() => Total() * 0.9m;", "}"));
        Assert.Equal(["Add a total", "Add a total"], Wrote(commit, "", "    decimal Total() => _total * Rate;"));
        Assert.Equal([null], Wrote(commit, "}"));
        Assert.Equal([null], Wrote("0000", "    decimal Total() => _total * Rate;"));

        IEnumerable<string?> Wrote(string of, params string[] lines) => _history.Wrote(of, file, lines).Select(t => t?.Turn.Prompt);
    }

    [Fact]
    public async Task What_a_turn_wrote_is_known_before_its_commit()
    {
        await TurnAsync("Add a total", () => Write("Order.cs", WithTotal));
        Assert.Equal("Add a total", _history.Wrote(null, Path.Combine(Workspace, "Order.cs"), ["    const decimal Rate = 1.24m;"])[0]?.Turn.Prompt);
        Assert.Null(_history.Wrote(null, Path.Combine(Workspace, "Order.cs"), ["    int by_hand;"])[0]);
    }

    [Fact]
    public async Task A_task_whose_files_are_read_against_its_start_keeps_what_each_turn_changed()
    {
        async Task KeepAsync(string prompt, params (string Path, char Status, string? Text)[] files)
        {
            _history.Begin("task:1", "Claude", "Claude", "task-1", prompt);
            await _history.KeepAsync(_history.Take("task:1")!, [.. files.Select(f => new AgentChangedFile(f.Path, f.Status, _ => Task.FromResult<(byte[]?, byte[]?)>(
                (f.Status == 'A' ? null : "base text\n"u8.ToArray(), f.Text is null ? null : System.Text.Encoding.UTF8.GetBytes(f.Text)))))], sinceStart: true, Ct);
        }

        await KeepAsync("One", ("a.cs", 'M', "first text\n"), ("b.cs", 'A', "another one\n"));
        await KeepAsync("Two", ("a.cs", 'M', "second text\n"), ("b.cs", 'A', "another one\n"), ("c.cs", 'D', null));
        var turns = Assert.Single(_history.Sessions).Turns;
        Assert.Equal(["a.cs M", "b.cs A"], turns[0].Files.Select(f => $"{f.Path} {f.Status}"));
        Assert.Equal(["a.cs M", "c.cs D"], turns[1].Files.Select(f => $"{f.Path} {f.Status}"));
        Assert.Equal(("first text\n", "second text\n"), await _history.TextsAsync(turns[1].Files[0], Ct));
    }

    [Fact]
    public async Task A_search_finds_sessions_by_prompt_file_agent_and_commit()
    {
        var total = await TurnAsync("Add a total", () => Write("Order.cs", WithTotal));
        var commit = Commit("Total");
        await _history.LinkAsync(Workspace, Ct);
        await TurnAsync("Write notes", () => Write("notes.txt", "the first line\n"), "chat");
        Assert.Equal([total], _history.Find("TOTAL order.cs"));
        Assert.Equal([total], _history.Find(commit[..8]));
        Assert.Equal(2, _history.Find("claude").Count);
        Assert.Equal(2, _history.Find(" ").Count);
        Assert.Empty(_history.Find("total notes.txt"));
        Assert.False(_history.NeedsLink(Workspace, commit));
        Assert.True(_history.NeedsLink(Workspace, "another"));
    }

    [Fact]
    public async Task One_common_line_in_the_same_file_doesnt_link_somebody_elses_commit()
    {
        await TurnAsync("Add a total", () => Write("Order.cs", WithTotal));
        Git("checkout", "-q", "--", "Order.cs");
        Write("Order.cs", "class Order\n{\n    const decimal Rate = 1.24m;\n    void SomethingElse() { }\n    void AndMore() { }\n}\n");
        var commit = Commit("By hand");
        await _history.LinkAsync(Workspace, Ct);
        Assert.Empty(_history.OfCommit(commit));
    }

    [Fact]
    public async Task Old_sessions_go_unless_a_commit_that_still_exists_has_their_changes()
    {
        _history.Now = _turns.Now = () => DateTimeOffset.Now;
        await TurnAsync("Committed", () => Write("Order.cs", WithTotal));
        Commit("Total");
        await _history.LinkAsync(Workspace, Ct);
        await TurnAsync("Left behind", () => Write("a.txt", "the first line\n"), "chat");
        foreach (var source in new[] { "console:1", "chat" })
        {
            _history.Close(source);
        }

        await _history.PruneAsync(Ct);
        Assert.Equal(2, _history.Sessions.Count);

        _history.Now = () => DateTimeOffset.Now.AddDays(91);
        await _history.PruneAsync(Ct);
        var kept = Assert.Single(_history.Sessions);
        Assert.Equal("Committed", kept.Turns[0].Prompt);
        Assert.NotNull(await _history.TextsAsync(kept.Turns[0].Files[0], Ct));

        // Its commit gone from the repository: nothing links to it any more.
        Git("reset", "-q", "--hard", "HEAD~1");
        Git("reflog", "expire", "--expire=now", "--all");
        Git("gc", "-q", "--prune=now");
        await _history.PruneAsync(Ct);
        Assert.Empty(_history.Sessions);
        Assert.Empty(Directory.GetFiles(Path.Combine(_history.Folder, "sessions")));
    }

    [Fact]
    public async Task The_commit_line_names_the_sessions_of_what_is_staged()
    {
        var session = await TurnAsync("Add a total", () => Write("Order.cs", WithTotal));
        await TurnAsync("Not staged", () => Write("Other.cs", "class Other { int _notCommitted; }\n"), "chat");
        Git("add", "Order.cs");
        var staged = await _history.OfChangesAsync(Workspace, all: false, Ct);
        Assert.Same(session, Assert.Single(staged));

        var line = $"Agent-Session: {session.Id} (claude)";
        Assert.Equal($"Total\n\n{line}\n", AgentHistory.WithCommitLine("Total", staged));
        Assert.Equal($"Total\n\nFixes: 12\n{line}\n", AgentHistory.WithCommitLine("Total\n\nFixes: 12\n", staged));
        Assert.Equal($"fix: total\n\n{line}\n", AgentHistory.WithCommitLine("fix: total", staged));
        Assert.Equal($"Total\n\n{line}\n", AgentHistory.WithCommitLine($"Total\n\n{line}\n", staged));
        Assert.Equal("Total", AgentHistory.WithCommitLine("Total", []));
    }

    [Fact]
    public void A_patch_is_read_by_its_hunks_not_by_lines_that_look_like_headers()
    {
        var commits = CommitLines.Parse("\0abc 100 Some words\n\ndiff --git a/x.md b/x.md\n--- a/x.md\n+++ b/x.md\n@@ -1 +1,2 @@\n--- a/old text\n+++ b/new text\n+diff --git text\ndiff --git a/gone.cs b/gone.cs\ndeleted file mode 100644\n--- a/gone.cs\n+++ /dev/null\n@@ -1 +0,0 @@\n-class Gone;\n\\ No newline at end of file\n");
        var commit = Assert.Single(commits);
        Assert.Equal(("abc", 100L, "Some words"), (commit.Hash, commit.At.ToUnixTimeSeconds(), commit.Subject));
        Assert.Equal(["x.md", "gone.cs"], commit.Files.Select(f => f.Path));
        Assert.Equal((2, 1), (commit.Files[0].Added.Count, commit.Files[0].Removed.Count));
        Assert.Equal((0, 1), (commit.Files[1].Added.Count, commit.Files[1].Removed.Count));
    }

    public void Dispose()
    {
        _history.Dispose();
        _turns.Dispose();
        try
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left in the temp folder.
        }
    }
}
