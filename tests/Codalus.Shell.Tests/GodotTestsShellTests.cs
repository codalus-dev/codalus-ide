using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Godot;
using Codalus.Workbench.Settings;
using Codalus.Workbench.Testing;

namespace Codalus.Shell.Tests;

/// <summary>
/// A GDScript game's GUT tests in the headless shell's Test Explorer (M77c): the GDScript host finds the suite when the folder
/// opens, and Run Tests starts a stand-in Godot with GUT's runner, which writes the JUnit XML a real GUT 9.6.1 wrote.
/// </summary>
public sealed class GodotTestsShellTests
{
    private const string Suite = """
        extends "res://addons/gut/test.gd"

        func test_adds_an_item():
        	assert_eq(1, 1)

        func test_fails():
        	assert_eq(2, 3, "two isn't three")

        func test_pending():
        	pending("not yet")

        func test_adds_an_item_twice():
        	assert_eq(2, 2)

        """;

    private static TestNode? Node(ShellFixture f, string game, string test) =>
        f.Shell.Tests.Find(TestNode.KeyOf(GodotTestController.ControllerId, Codalus.LanguageServices.Protocol.DocumentUris.FromPath(Path.Combine(game, "test", "test_inventory.gd")) + "::" + test));

    [AvaloniaFact]
    public async Task A_games_gut_tests_show_and_run_with_godot_headless()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in Godot is a shell script.");
        await using var f = ShellFixture.Create();
        var game = Path.Combine(f.UserData, "work", "Contoso Game");
        Directory.CreateDirectory(Path.Combine(game, "test"));
        Directory.CreateDirectory(Path.Combine(game, "addons", "gut"));
        Directory.CreateDirectory(Path.Combine(game, ".godot", "editor")); // imported: the run doesn't import first
        await File.WriteAllTextAsync(Path.Combine(game, "project.godot"), "config_version=5\n\n[application]\n\nconfig/name=\"Contoso Adventure\"\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(game, "addons", "gut", "plugin.cfg"), "[plugin]\n\nname=\"Gut\"\nversion=\"9.6.1\"\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(game, "addons", "gut", "test.gd"), "class_name GutTest\nextends Node\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(game, "test", "test_inventory.gd"), Suite.Replace("        ", string.Empty, StringComparison.Ordinal), TestContext.Current.CancellationToken);

        // The stand-in Godot answers --version, prints its command line, and writes the recorded results where
        // -gjunit_xml_file says, failing as GUT does when a test failed.
        var stand = Path.Combine(f.UserData, "godot-stand-in");
        Directory.CreateDirectory(stand);
        File.Copy(Path.Combine(ShellFixture.RepoRoot, "tests", "Codalus.Workbench.Tests", "TestData", "Godot", "gut-results.xml"), Path.Combine(stand, "results.xml"));
        var godot = Path.Combine(stand, "godot");
        Codalus.Tests.StandInScript.Write(godot, """
            #!/bin/sh
            if [ "$1" = "--version" ]; then echo 4.8.stable.official.test; exit 0; fi
            echo "stand-in godot in $(pwd): $*"
            for a in "$@"; do case "$a" in -gjunit_xml_file=*) cp "$(dirname "$0")/results.xml" "${a#-gjunit_xml_file=}";; esac; done
            exit 1

            """);
        await f.Shell.Workbench.Settings.SetAsync(ShellHost.GodotExecutableSetting, godot, SettingScope.User, CancellationToken.None);

        f.Shell.Trust.Trust(Path.GetDirectoryName(game)!);
        await f.Shell.OpenFolderAsync(game);
        await ShellFixture.PumpUntil(() => Node(f, game, "test_adds_an_item_twice") is not null, seconds: 90,
            () => $"controllers [{string.Join(", ", f.Shell.Tests.Controllers.Select(c => c.Id))}]");
        var suite = Node(f, game, "test_fails")!.Parent!;
        Assert.Equal(("test_inventory", "res://test/test_inventory.gd"), (suite.Label, suite.Description));
        Assert.Equal("Contoso Adventure", suite.Parent!.Label); // the game's name, as the startup list says

        Assert.True(await f.Shell.Tests.RunAsync(TestRunKind.Run, null, TestContext.Current.CancellationToken));
        await ShellFixture.PumpUntil(() => Node(f, game, "test_fails")!.Outcome == TestOutcome.Failed, seconds: 60,
            () => $"outcome {Node(f, game, "test_fails")!.Outcome}: {string.Join(" | ", Node(f, game, "test_fails")!.Result?.Messages.Select(m => m.Message) ?? [])}");
        Assert.Equal(TestOutcome.Passed, Node(f, game, "test_adds_an_item")!.Outcome);
        Assert.Equal(TestOutcome.Skipped, Node(f, game, "test_pending")!.Outcome);
        var message = Assert.Single(Node(f, game, "test_fails")!.Result!.Messages);
        Assert.Equal(6, message.Range!.StartLine);
        Assert.Contains($"stand-in godot in {game}: --path {game} --headless -s res://addons/gut/gut_cmdln.gd -gexit", f.Shell.Workbench.Output.GetOrCreate("codalus.tests").GetText(), StringComparison.Ordinal);

        // The failure's place in the details: the file's name whole, its underscore not taken for an access key.
        f.Shell.Layout.ShowToolWindow(TestExplorerViewModel.ToolWindowId);
        await ShellFixture.PumpUntil(() => f.Shell.TestExplorer.Rows.Any(r => r.Group.Node?.Key == Node(f, game, "test_fails")!.Key), seconds: 30);
        f.Shell.TestExplorer.Selected = f.Shell.TestExplorer.Rows.First(r => r.Group.Node?.Key == Node(f, game, "test_fails")!.Key);
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "test_inventory.gd:6" && t.IsEffectivelyVisible), seconds: 30);
        Assert.DoesNotContain(f.Window.GetVisualDescendants().OfType<AccessText>(), t => t.Text == "test_inventory.gd:6");

        // A save that adds a test shows it.
        var file = Path.Combine(game, "test", "test_inventory.gd");
        await f.Shell.OpenFileAsync(file, preview: false, null);
        var editor = f.Shell.ActiveEditor!;
        editor.Model.Text.Replace(editor.Model.Text.Text.Length, 0, "func test_removes_an_item():\n\tassert_true(true)\n");
        await f.Shell.SaveActiveDocumentAsync();
        await ShellFixture.PumpUntil(() => Node(f, game, "test_removes_an_item") is not null, seconds: 60);
    }
}
