using Codalus.Workbench.Ai.Turns;
using Codalus.Workbench.Git;

namespace Codalus.Workbench.Tests;

/// <summary>Where a turn's changes still to review are in the editor's text (M88b, ADR 0144).</summary>
public sealed class AgentEditsTests
{
    private static string Lines(params string[] lines) => string.Join('\n', lines) + "\n";

    [Fact]
    public void Unchanged_since_the_turn_its_changes_are_where_the_review_has_them()
    {
        var left = Lines("a", "b", "c", "d");
        var right = Lines("a", "B", "c", "new", "d");
        var edits = AgentEdits.InCurrent(left, right, right);
        Assert.Equal(
            [new AgentEdit(new LineChange(LineChangeKind.Modified, 2, 1), 2), new AgentEdit(new LineChange(LineChangeKind.Added, 4, 1), 4)],
            edits);
    }

    [Fact]
    public void Lines_the_user_added_above_move_the_changes_down_and_their_own_lines_arent_marked()
    {
        var left = Lines("a", "b", "c");
        var right = Lines("a", "B", "c");
        var current = Lines("mine 1", "mine 2", "a", "B", "c", "mine 3");
        Assert.Equal([new AgentEdit(new LineChange(LineChangeKind.Modified, 4, 1), 2)], AgentEdits.InCurrent(left, right, current));
    }

    [Fact]
    public void A_change_line_the_user_rewrote_is_theirs_and_the_rest_of_the_run_stays_marked()
    {
        var left = Lines("a", "z");
        var right = Lines("a", "x", "y", "w", "z");
        var current = Lines("a", "x", "MINE", "w", "z");
        Assert.Equal(
            [new AgentEdit(new LineChange(LineChangeKind.Added, 2, 1), 2), new AgentEdit(new LineChange(LineChangeKind.Added, 4, 1), 2)],
            AgentEdits.InCurrent(left, right, current));
    }

    [Fact]
    public void Removed_lines_are_marked_above_the_line_under_them_even_at_the_end()
    {
        var left = Lines("a", "b", "c", "d");
        var right = Lines("a", "c");
        var current = Lines("top", "a", "c");
        Assert.Equal(
            [new AgentEdit(new LineChange(LineChangeKind.Deleted, 3, 0), 2), new AgentEdit(new LineChange(LineChangeKind.Deleted, 4, 0), 3)],
            AgentEdits.InCurrent(left, right, current));
    }

    [Fact]
    public void A_reviewed_file_has_nothing_to_mark()
    {
        var text = Lines("a", "b");
        Assert.Empty(AgentEdits.InCurrent(text, text, Lines("a", "b", "mine")));
    }
}
