using Codalus.LanguageServices.Protocol;
using static Codalus.GDScript.Host.Tests.HostSession;

namespace Codalus.GDScript.Host.Tests;

/// <summary><c>codalus/godotTests</c> (M77c): GdUnit4's and GUT's suites found in a project's source.</summary>
public sealed class GodotTestsDiscoveryTests
{
    private static readonly Dictionary<string, string> s_files = new()
    {
        ["addons/gdUnit4/plugin.cfg"] = "[plugin]\nname=\"gdUnit4\"\n",
        ["addons/gdUnit4/src/GdUnitTestSuite.gd"] = "class_name GdUnitTestSuite\nextends Node\n\nfunc test_framework_own() -> void:\n\tpass\n",
        ["addons/gut/plugin.cfg"] = "[plugin]\nname=\"Gut\"\n",
        ["addons/gut/test.gd"] = "class_name GutTest\nextends Node\n",
        ["test/player_test.gd"] = "extends GdUnitTestSuite\n\nfunc before_test() -> void:\n\tpass\n\nfunc test_jumps() -> void:\n\tassert_bool(true).is_true()\n\nfunc test_falls() -> void:\n\tpass\n\nfunc helper() -> void:\n\tpass\n\nstatic func test_static() -> void:\n\tpass\n",
        ["test/test_inventory.gd"] = "class_name InventoryTest\nextends GutTest\n\nfunc test_adds_an_item():\n\tassert_true(true)\n",
        ["test/suite_base.gd"] = "class_name SuiteBase\nextends GutTest\n\nfunc test_from_the_base():\n\tpass\n",
        ["test/test_derived.gd"] = "extends SuiteBase\n\nfunc test_derived():\n\tpass\n",
        ["test/test_by_path.gd"] = "extends \"res://addons/gut/test.gd\"\n\nfunc test_by_path():\n\tpass\n",
        ["scripts/not_a_suite.gd"] = "extends Node\n\nfunc test_not_one():\n\tpass\n",
    };

    [Fact]
    public async Task Suites_of_both_frameworks_are_found_through_their_bases_and_the_addons_are_left_out()
    {
        await using var session = await StartAsync(files: s_files);
        var result = await session.Client.GodotTestsAsync(Timeout());

        var project = Assert.Single(result.Projects);
        Assert.Equal(["gdunit4", "gut"], project.Frameworks);
        Assert.Equal(
            ["res://test/player_test.gd", "res://test/suite_base.gd", "res://test/test_by_path.gd", "res://test/test_derived.gd", "res://test/test_inventory.gd"],
            project.Suites.Select(s => s.ResPath));

        var player = project.Suites[0];
        Assert.Equal(("gdunit4", "player_test", session.UriOf("test/player_test.gd")), (player.Framework, player.Name, player.Uri));
        Assert.Equal(["test_jumps", "test_falls"], player.Tests.Select(t => t.Name)); // not hooks, helpers or static functions
        Assert.Equal(new Position(5, 5), player.Tests[0].Range.Start);

        var inventory = project.Suites.Single(s => s.Name == "InventoryTest");
        Assert.Equal("gut", inventory.Framework);
        Assert.Equal(new Position(0, 11), inventory.Range.Start); // its class_name

        Assert.Equal("gut", project.Suites.Single(s => s.ResPath == "res://test/test_derived.gd").Framework);
        Assert.Equal("gut", project.Suites.Single(s => s.ResPath == "res://test/test_by_path.gd").Framework);
    }

    [Fact]
    public async Task A_project_without_suites_or_frameworks_isnt_listed()
    {
        await using var session = await StartAsync();
        Assert.Empty((await session.Client.GodotTestsAsync(Timeout())).Projects);
    }
}
