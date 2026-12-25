using Codalus.Shell.Infrastructure;
using Xunit;

namespace Codalus.Shell.Tests;

/// <summary>The release notes the shell carries: the Start page's What's new and Help → What's New before an update.</summary>
public class ReleaseNotesTests
{
    private const string Changelog = """
        # Changelog

        Hand-written notes.

        ## 2.1.0

        **New since 2.0.0:**
        - **Faster builds** ([user guide](docs/user-guide/building.md#cache), [#12](https://github.com/example/issues/12)): builds reuse what didn't change. They also start sooner.
        - **A `Contoso` view:** it lists **every** item in [the guide](docs/guide.md) at once
        - **Long** ([user guide](docs/x.md)): one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen twenty twenty-one twenty-two twenty-three twenty-four twenty-five

        **Fixed and changed:**
        - **Not a headline:** a fix.

        ## 2.0.1

        **Fixed:**
        - **A crash:** fixed.

        ## 2.0.0

        **New since 1.9.0:**
        - **Everything:** all of it.
        """;

    [Fact]
    public void The_newest_section_at_or_below_the_running_version_is_read()
    {
        Assert.Equal("2.1.0", ReleaseNotes.Read(Changelog, "2.1.0")!.Version);
        Assert.Equal("2.1.0", ReleaseNotes.Read(Changelog, "2.2.0-dev")!.Version); // a nightly of the next version
        Assert.Equal("2.0.1", ReleaseNotes.Read(Changelog, "2.1.0-preview.3")!.Version); // its section is still being written
        Assert.Equal("2.1.0", ReleaseNotes.Read(Changelog, "2.1.0+abc123")!.Version);
        Assert.Equal("2.0.1", ReleaseNotes.Read(Changelog, "2.0.5")!.Version);
        Assert.Equal("2.0.0", ReleaseNotes.Read(Changelog, "2.0.0")!.Version);
        Assert.Null(ReleaseNotes.Read(Changelog, "1.9.0"));
        Assert.Null(ReleaseNotes.Read(Changelog, "0.0.0-unknown"));
        Assert.Null(ReleaseNotes.Read(Changelog, "not a version"));

        Assert.Equal("2.1", ReleaseNotes.Read(Changelog, "2.1.0")!.ShortVersion);
    }

    /// <summary>1.5.1 was the first patch since the Start page got its What's new: it would have been a title over nothing.</summary>
    [Fact]
    public void A_patch_shows_its_minor_releases_headlines_and_both_sections()
    {
        var patch = ReleaseNotes.Read(Changelog, "2.0.1")!;
        Assert.Equal("2.0.1", patch.Version);
        Assert.Equal(["Everything"], patch.Headlines.Select(h => h.Title));
        Assert.Equal("2.0", patch.ShortVersion); // whose headlines they are
        Assert.StartsWith("**Fixed:**\n- **A crash:** fixed.\n\n## 2.0.0\n\n**New since 1.9.0:**", patch.Markdown, StringComparison.Ordinal);

        // Another minor release's are not its own.
        var alone = ReleaseNotes.Read("## 3.1.1\n\n- **Fixed:** a crash.\n\n## 3.0.0\n\n**New since 2.1.0:**\n- **Much:** more.\n", "3.1.1")!;
        Assert.Empty(alone.Headlines);
        Assert.Equal("3.1.1", alone.ShortVersion);
        Assert.Equal("- **Fixed:** a crash.", alone.Markdown);
    }

    [Fact]
    public void Headlines_are_the_new_list_as_plain_text_with_one_sentence_each()
    {
        var notes = ReleaseNotes.Read(Changelog, "2.1.0")!;

        Assert.Equal(["Faster builds", "A Contoso view", "Long"], notes.Headlines.Select(h => h.Title));
        Assert.Equal("Builds reuse what didn't change.", notes.Headlines[0].Summary);
        Assert.Equal("It lists every item in the guide at once", notes.Headlines[1].Summary);
        Assert.EndsWith("…", notes.Headlines[2].Summary, StringComparison.Ordinal);
        Assert.True(notes.Headlines[2].Summary.Length <= 140);
        Assert.DoesNotContain(notes.Headlines, h => h.Title.Contains("headline", StringComparison.Ordinal));
        Assert.DoesNotContain("## 2.0.1", notes.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void As_a_page_its_links_to_the_repository_are_absolute()
    {
        var page = ReleaseNotes.AsPage(ReleaseNotes.Read(Changelog, "2.1.0")!, "What's new in Codalus IDE 2.1.0");

        Assert.StartsWith("# What's new in Codalus IDE 2.1.0\n\n**New since 2.0.0:**", page, StringComparison.Ordinal);
        Assert.Contains("](https://github.com/codalus-dev/codalus-ide/blob/master/docs/user-guide/building.md#cache)", page, StringComparison.Ordinal);
        Assert.Contains("](https://github.com/example/issues/12)", page, StringComparison.Ordinal);
        Assert.DoesNotContain("](docs/", page, StringComparison.Ordinal);
    }

    [Fact]
    public void The_shell_carries_the_changelog_and_its_last_release_has_headlines()
    {
        var notes = ReleaseNotes.ForVersion(ShellInfo.Version);

        Assert.NotNull(notes);
        Assert.NotEmpty(notes.Headlines);
        Assert.All(notes.Headlines, h =>
        {
            Assert.False(string.IsNullOrWhiteSpace(h.Title));
            Assert.DoesNotContain("**", h.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("](", h.Summary, StringComparison.Ordinal);
            Assert.True(h.Summary.Length <= 140, h.Summary);
        });
    }
}
