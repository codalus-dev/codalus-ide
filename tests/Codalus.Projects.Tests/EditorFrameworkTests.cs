using Codalus.Projects.Host;
using Codalus.Projects.Protocol;

namespace Codalus.Projects.Tests;

/// <summary>Which target framework a project with several is open for in the editor (#943): the names' rules and the choice.</summary>
public sealed class EditorFrameworkTests
{
    [Theory]
    [InlineData("net10.0", "net10.0", true)]
    [InlineData("net10.0", "NET10.0", true)]
    [InlineData("net10.0", "net11.0", false)]
    [InlineData("net11.0", "net10.0", true)]
    [InlineData("net8.0", "netcoreapp3.1", true)]
    [InlineData("netcoreapp3.1", "net5.0", false)]
    [InlineData("net10.0", "netstandard2.1", true)]
    [InlineData("netcoreapp3.0", "netstandard2.1", true)]
    [InlineData("netcoreapp2.1", "netstandard2.0", true)]
    [InlineData("netcoreapp2.1", "netstandard2.1", false)]
    [InlineData("net48", "netstandard2.0", true)]
    [InlineData("net48", "netstandard2.1", false)]
    [InlineData("net45", "netstandard2.0", false)]
    [InlineData("net472", "net48", false)]
    [InlineData("net481", "net472", true)]
    [InlineData("net48", "net4.7.2", true)]
    [InlineData("net48", "net10.0", false)]
    [InlineData("net10.0", "net48", false)]
    [InlineData("netstandard2.0", "netstandard1.6", true)]
    [InlineData("netstandard2.0", "netstandard2.1", false)]
    [InlineData("netstandard2.0", "net10.0", false)]
    [InlineData("net10.0-windows", "net10.0", true)]
    [InlineData("net10.0", "net10.0-windows", false)]
    [InlineData("net10.0-windows10.0.22621.0", "net10.0-windows10.0.19041.0", true)]
    [InlineData("net10.0-windows10.0.19041.0", "net10.0-windows10.0.22621.0", false)]
    [InlineData("net10.0-android", "net10.0-ios", false)]
    [InlineData("contoso1", "contoso1", true)]
    [InlineData("net10.0", "contoso1", false)]
    [InlineData("net10.0", "net", false)]
    public void A_framework_uses_the_ones_NuGet_says_it_can(string framework, string candidate, bool compatible) =>
        Assert.Equal(compatible, TargetFrameworkMatch.IsCompatible(framework, candidate));

    [Theory]
    [InlineData("net10.0", "net11.0;net10.0;net8.0;netstandard2.0", "net10.0")]
    [InlineData("net9.0", "net11.0;net10.0;net8.0;netstandard2.0", "net8.0")]
    [InlineData("net6.0", "net8.0;netstandard2.0;netstandard2.1", "netstandard2.1")]
    [InlineData("net48", "net10.0;netstandard2.0;net462", "net462")]
    [InlineData("net10.0-windows", "net10.0;net10.0-windows", "net10.0-windows")]
    [InlineData("net10.0-windows10.0.22621.0", "net10.0-windows;net10.0-windows10.0.19041.0", "net10.0-windows10.0.19041.0")]
    [InlineData("net8.0", "net11.0;net10.0", null)]
    public void A_project_gets_the_nearest_framework(string framework, string candidates, string? nearest) =>
        Assert.Equal(nearest, TargetFrameworkMatch.Nearest(framework, candidates.Split(';')));

    [Fact]
    public void A_library_opens_for_the_framework_the_project_that_uses_it_is_open_for()
    {
        ProjectInfo[] projects = [Project("Lib", "net11.0;net10.0;net8.0"), Project("Tests", "net10.0;net11.0", "Lib")];
        Assert.Equal("net10.0", Open(projects)["Lib"]);
        Assert.Equal("net11.0", Open(projects, ("Tests", "net11.0"))["Lib"]);

        // The one picked by hand stays, unless the project doesn't target it anymore.
        Assert.Equal("net8.0", Open(projects, ("Tests", "net11.0"), ("Lib", "net8.0"))["Lib"]);
        Assert.Equal("net10.0", Open(projects, ("Lib", "net6.0"))["Lib"]);
    }

    [Fact]
    public void A_project_no_other_uses_opens_for_its_first_framework() =>
        Assert.Equal("net11.0", Open([Project("Lib", "net11.0;net10.0"), Project("App", "net10.0")])["Lib"]);

    [Fact]
    public void A_library_below_a_library_follows_it()
    {
        // In the order the solution lists them, which has nothing to do with who uses whom.
        var open = Open([Project("Core", "net11.0;net10.0;netstandard2.0"), Project("Lib", "net11.0;net10.0", "Core"), Project("Tests", "net10.0", "Lib")]);
        Assert.Equal(("net10.0", "net10.0"), (open["Lib"], open["Core"]));
    }

    [Fact]
    public void A_library_projects_of_several_frameworks_use_opens_for_the_one_most_of_them_can_use()
    {
        // net11.0's users can use net10.0's library, not the other way around.
        Assert.Equal("net10.0", Open([Project("Lib", "net11.0;net10.0"), Project("App", "net11.0", "Lib"), Project("Web", "net11.0", "Lib"), Project("Tests", "net10.0", "Lib")])["Lib"]);

        // All can use both: the one more of them get.
        Assert.Equal("net11.0", Open([Project("Lib", "net10.0;net11.0;netstandard2.0"), Project("App", "net11.0", "Lib")])["Lib"]);

        // None can use any (the build says so): the first.
        Assert.Equal("net11.0", Open([Project("Lib", "net11.0;net10.0"), Project("Old", "net8.0", "Lib")])["Lib"]);
    }

    [Fact]
    public void A_reference_of_a_framework_that_is_not_open_does_not_count()
    {
        // App references Lib for net48 only, and is open for net10.0.
        var app = Project("App", "net10.0;net48") with { References = [Reference("Lib", "net48")] };
        Assert.Equal("net10.0", Open([Project("Lib", "net10.0;net48"), app])["Lib"]);
        Assert.Equal("net48", Open([Project("Lib", "net10.0;net48"), app], ("App", "net48"))["Lib"]);
    }

    [Fact]
    public void Projects_that_reference_each_other_or_themselves_still_get_a_framework()
    {
        var open = Open([Project("A", "net11.0;net10.0", "B"), Project("B", "net11.0;net10.0", "A"), Project("C", "net11.0;net10.0", "C")]);
        Assert.Equal(3, open.Count);
        Assert.Equal("net11.0", open["C"]);
    }

    private static string At(string name) => Path.Combine(Path.GetTempPath(), name, name + ".csproj");

    private static ReferenceInfo Reference(string name, string framework) => new(ReferenceKinds.Project, name, null, At(name), framework, true);

    private static ProjectInfo Project(string name, string frameworks, params string[] references) =>
        new(At(name), name, ProjectStates.Loaded, null, frameworks.Split(';'), "Library", [],
            [.. frameworks.Split(';').SelectMany(f => references.Select(r => Reference(r, f)))], [], Restored: true);

    private static Dictionary<string, string> Open(ProjectInfo[] projects, params (string Name, string Framework)[] picked) =>
        EditorFrameworks.Of(projects.ToDictionary(p => p.Path), picked.ToDictionary(p => At(p.Name), p => p.Framework), StringComparer.Ordinal)
            .ToDictionary(p => Path.GetFileNameWithoutExtension(p.Key), p => p.Value);
}
