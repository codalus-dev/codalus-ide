using Codalus.LanguageServices.Protocol;

namespace Codalus.Shell.Tests;

public sealed class RefactoringPreviewTests
{
    private static IEnumerable<string> Preview(string text, params TextEdit[] edits) =>
        ShellHost.DiffLines(text, edits).Select(line => line.Text);

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Replacing_a_line_including_its_newline_leaves_the_next_line_out(string newline)
    {
        var text = $"first{newline}old{newline}next";
        Assert.Equal(["@@ line 2", "- old", "+ new"],
            Preview(text, new TextEdit(new(new(1, 0), new(2, 0)), "new" + newline)));
    }

    [Fact]
    public void Unchanged_edges_are_trimmed_and_the_header_points_to_the_first_change()
    {
        Assert.Equal(["@@ line 2", "- old", "+  old"],
            Preview("first\nold\nnext", new TextEdit(new(new(0, 0), new(2, 0)), "first\n old\n")));
    }

    [Fact]
    public void An_unchanged_region_is_skipped_without_hiding_later_edits()
    {
        Assert.Equal(["@@ line 3", "- old", "+ new"], Preview("same\nnext\nold\nlast",
            new TextEdit(new(new(0, 0), new(1, 0)), "same\n"),
            new TextEdit(new(new(2, 0), new(3, 0)), "new\n")));
    }

    [Fact]
    public void Whole_line_insertions_and_deletions_show_only_the_changed_side()
    {
        Assert.Equal(["@@ line 1", "+ added"], Preview("next", new TextEdit(new(new(0, 0), new(0, 0)), "added\n")));
        Assert.Equal(["@@ line 1", "- gone"], Preview("gone\nnext", new TextEdit(new(new(0, 0), new(1, 0)), "")));
    }

    [Fact]
    public void Trimming_does_not_consume_a_duplicate_line_twice()
    {
        Assert.Equal(["@@ line 2", "+ A"], Preview("A", new TextEdit(new(new(0, 1), new(0, 1)), "\nA")));
        Assert.Equal(["@@ line 2", "- A"], Preview("A\nA", new TextEdit(new(new(0, 1), new(1, 1)), "")));
    }

    [Fact]
    public void Joining_lines_still_shows_both_original_lines()
    {
        Assert.Equal(["@@ line 1", "- a", "- b", "+ ab"],
            Preview("a\nb", new TextEdit(new(new(0, 1), new(1, 0)), "")));
    }
}
