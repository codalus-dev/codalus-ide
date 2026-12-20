using Codalus.Projects.Host;

namespace Codalus.Projects.Tests;

/// <summary>How a shared project's <c>.projitems</c> file names its items (<see cref="SharedProject"/>).</summary>
public sealed class SharedProjectPathTests
{
    private static readonly string s_items = Path.Combine(Path.GetTempPath(), "codalus-items", "Shared");

    [Fact]
    public void An_item_is_written_after_MSBuildThisFileDirectory_with_backslashes()
    {
        Assert.Equal(@"$(MSBuildThisFileDirectory)Models\Person.cs", SharedProject.ItemValue(s_items, Path.Combine(s_items, "Models", "Person.cs")));
        Assert.Equal(@"$(MSBuildThisFileDirectory)..\Other\Util.cs", SharedProject.ItemValue(s_items, Path.Combine(s_items, "..", "Other", "Util.cs")));
    }

    [Fact]
    public void A_file_on_another_drive_is_written_by_its_full_path_alone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has drives: elsewhere a relative path reaches every file.");
        Assert.Equal(@"D:\lib\Util.cs", SharedProject.ItemValue(@"C:\src\Shared", @"D:\lib\Util.cs"));
        Assert.Equal(@"D:\lib\Util.cs", SharedProject.FullPath(@"C:\src\Shared", @"D:\lib\Util.cs"));
    }

    [Fact]
    public void Only_a_path_after_MSBuildThisFileDirectory_or_a_full_path_names_the_same_file_for_every_importer()
    {
        Assert.Equal(Path.Combine(s_items, "Models", "Person.cs"), SharedProject.FullPath(s_items, @"$(MSBuildThisFileDirectory)Models\Person.cs"));
        Assert.Equal(Path.Combine(s_items, "Models"), SharedProject.FullPath(s_items, @" $(msbuildthisfiledirectory)Models\ "));
        var full = Path.Combine(Path.GetTempPath(), "lib", "Util.cs");
        Assert.Equal(full, SharedProject.FullPath(s_items, full));

        // Relative to each project that imports the file, so to none of them here.
        Assert.False(SharedProject.IsAnchored("Util.cs"));
        Assert.Null(SharedProject.FullPath(s_items, "Util.cs"));
        Assert.Null(SharedProject.FullPath(s_items, @"Models\Person.cs"));

        // A wildcard, or another property: not known without an evaluation.
        Assert.Null(SharedProject.FullPath(s_items, @"$(MSBuildThisFileDirectory)**\*.cs"));
        Assert.Null(SharedProject.FullPath(s_items, @"$(MSBuildThisFileDirectory)$(Folder)\Person.cs"));
    }
}
