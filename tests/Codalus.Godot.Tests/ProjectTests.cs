namespace Codalus.Godot.Tests;

/// <summary>A game's index: its files by res:// path, uids, scenes and the scripts attached in them, and incremental refresh.</summary>
public sealed class ProjectTests
{
    [Fact]
    public void Paths_map_between_res_and_disk_and_simplify_as_godots()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "game"));
        Assert.Equal("res://scenes/main.tscn", GodotPaths.FromDisk(root, Path.Combine(root, "scenes", "main.tscn")));
        Assert.Equal("res://", GodotPaths.FromDisk(root, root));
        Assert.Null(GodotPaths.FromDisk(root, Path.Combine(Path.GetTempPath(), "other", "a.tscn")));
        Assert.Equal(Path.Combine(root, "scenes", "main.tscn"), GodotPaths.ToDisk(root, "res://scenes/./main.tscn::Sub_1"));
        Assert.Null(GodotPaths.ToDisk(root, "res://../outside.txt"));
        Assert.Null(GodotPaths.ToDisk(root, "user://save.dat"));

        Assert.Equal("res://art/icon.png", GodotPaths.Join("res://scenes", "../art/icon.png"));
        Assert.Equal("res://scenes/enemy.tscn", GodotPaths.Join("res://scenes", "./enemy.tscn"));
        Assert.Equal("res://a.tscn", GodotPaths.Join("res://", "a.tscn"));
        Assert.Equal("res://levels", GodotPaths.Simplify("res://levels/"));
        Assert.Equal("res://scenes", GodotPaths.BaseDirectory("res://scenes/main.tscn"));
        Assert.Equal("res://", GodotPaths.BaseDirectory("res://main.tscn"));
        Assert.Equal("res://a.tres", GodotPaths.WithoutSubresource("res://a.tres::Resource_x1"));
    }

    [Fact]
    public void Uids_come_from_uid_and_import_files()
    {
        Assert.Equal("uid://abc", GodotUids.FromUidFile("uid://abc\r\n"));
        Assert.Null(GodotUids.FromUidFile("res://abc"));
        Assert.Equal("uid://img", GodotUids.FromImportFile("[remap]\n\nimporter=\"texture\"\nuid=\"uid://img\"\n"));
        Assert.Null(GodotUids.FromImportFile("[deps]\nsource_file=\"res://a.png\"\n"));
    }

    /// <summary>
    /// A scene is read while another program holds it open to write, as Godot's editor does while it saves: the game's
    /// files were read letting others only read, so on Windows the read failed and the scene dropped out of the index
    /// (and a save in that moment failed; GodotChecksServiceTests, PR #808's run 50252229755). Windows enforces the
    /// sharing; elsewhere this passes either way.
    /// </summary>
    [Fact]
    public void A_scene_open_for_writing_elsewhere_is_still_read()
    {
        var root = Directory.CreateTempSubdirectory("codalus-godot-shared-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, GodotProject.ProjectFileName), "config_version=5\n\n[application]\n\nconfig/name=\"Shared\"\n");
            var scene = Path.Combine(root, "main.tscn");
            File.WriteAllText(scene, "[gd_scene format=3 uid=\"uid://bshared\"]\n\n[node name=\"Main\" type=\"Node2D\"]\n");
            using (new FileStream(scene, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                var project = GodotProject.Load(root);
                Assert.Equal("Shared", project.Settings.Name);
                Assert.Contains("res://main.tscn", project.Scenes);
                Assert.Equal("uid://bshared", project.UidOf("res://main.tscn"));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_real_game_is_indexed()
    {
        using var game = Fixture.DodgeTheCreeps();
        var project = GodotProject.Load(game.Root);
        Assert.Equal("Dodge the Creeps with C#", project.Settings.Name);
        Assert.Equal(["res://HUD.tscn", "res://Main.tscn", "res://Mob.tscn", "res://Player.tscn"], project.Scenes);
        Assert.True(project.Exists("res://art/gameover.wav"));
        Assert.True(project.Exists("res://art"));
        Assert.False(project.Exists("res://art/missing.png"));

        // Uids of scenes (their headers), scripts (.uid) and assets (.import).
        Assert.Equal("res://Mob.tscn", project.PathOfUid("uid://km3p7l56sgtx"));
        Assert.Equal("res://Player.cs", project.PathOfUid("uid://chcaj3nsql56w"));
        Assert.Equal("res://art/gameover.wav", project.PathOfUid("uid://bfcm743iwwnn0"));
        Assert.Equal("uid://jdug5q02vuny", project.UidOf("res://Main.tscn"));

        // Player.cs is on Player.tscn's root and on the instance of it in Main.tscn.
        var player = project.Attachments("res://Player.cs");
        Assert.Equal([("res://Main.tscn", "Player"), ("res://Player.tscn", ".")], player.Select(a => (a.ScenePath, a.Node.Path)).Order());
        Assert.Equal(["res://HUD.cs", "res://Main.cs", "res://Mob.cs", "res://Player.cs"], project.AttachedScripts);

        // Main's HUD node is the instanced scene's root: its type and script.
        var hud = project.SceneTree("res://Main.tscn").Root!.Child("HUD")!;
        Assert.Equal(("CanvasLayer", "res://HUD.cs"), (hud.Type, hud.Script));
        Assert.True(project.HasInputAction("start_game"));
        Assert.True(project.HasInputAction("ui_accept"));
        Assert.False(project.HasInputAction("jump"));
        Assert.Empty(project.CaseMismatches());
    }

    [Fact]
    public void A_uid_wins_over_a_stale_path_as_in_godot()
    {
        using var game = new TempGame();
        game.Write("project.godot", "config_version=5\n");
        game.Write("scripts/Hero.cs", "class Hero {}");
        game.Write("scripts/Hero.cs.uid", "uid://hero\n");
        game.Write("hero.tscn", """
            [gd_scene format=3]

            [ext_resource type="Script" uid="uid://hero" path="res://Hero.cs" id="1"]

            [node name="Hero" type="Node2D"]
            script = ExtResource("1")
            """);
        var project = GodotProject.Load(game.Root);
        Assert.Equal("res://scripts/Hero.cs", project.SceneTree("res://hero.tscn").Root!.Script);
        Assert.Single(project.Attachments("res://scripts/Hero.cs"));
        Assert.Empty(project.CaseMismatches());
    }

    [Fact]
    public void Case_differences_are_found_whatever_the_system()
    {
        using var game = new TempGame();
        game.Write("project.godot", "config_version=5\n\n[application]\n\nrun/main_scene=\"res://Main.tscn\"\n\n[autoload]\n\nState=\"*res://state.gd\"\n");
        game.Write("main.tscn", "[gd_scene format=3]\n\n[ext_resource type=\"Texture2D\" path=\"res://Art/Icon.png\" id=\"1\"]\n\n[node name=\"Main\" type=\"Node\"]\n");
        game.Write("art/icon.png", string.Empty);
        game.Write("State.gd", "extends Node\n");
        var project = GodotProject.Load(game.Root);

        Assert.False(project.Exists("res://Art/Icon.png"));
        Assert.Equal("res://art/icon.png", project.InOtherCase("res://Art/Icon.png"));
        Assert.Null(project.InOtherCase("res://art/icon.png"));
        Assert.Equal(["res://art/icon.png"], project.FilesNamed("ICON.png"));
        Assert.Equal(
            [
                new GodotCaseMismatch("res://main.tscn", 3, "res://Art/Icon.png", "res://art/icon.png"),
                new GodotCaseMismatch("res://project.godot", 5, "res://Main.tscn", "res://main.tscn"),
                new GodotCaseMismatch("res://project.godot", 9, "res://state.gd", "res://State.gd"),
            ],
            project.CaseMismatches());
    }

    [Fact]
    public void Hidden_folders_and_the_editors_cache_are_not_the_games()
    {
        using var game = new TempGame();
        game.Write("project.godot", "config_version=5\n");
        game.Write(".godot/imported/a.ctex", string.Empty);
        game.Write(".git/HEAD", string.Empty);
        game.Write("a.png", string.Empty);
        var project = GodotProject.Load(game.Root);
        Assert.Equal(["res://a.png", "res://project.godot"], project.Files.Order(StringComparer.Ordinal));
        Assert.Same(project, project.Update([game.Path(".godot/imported/b.ctex")]));
    }

    [Fact]
    public void An_update_reads_again_only_what_changed()
    {
        using var game = Fixture.DodgeTheCreeps();
        var before = GodotProject.Load(game.Root);

        // A node renamed in a scene, a file added, a file deleted, a folder deleted, an action added.
        File.WriteAllText(game.Path("HUD.tscn"), File.ReadAllText(game.Path("HUD.tscn")).Replace("name=\"ScoreLabel\"", "name=\"Score\"", StringComparison.Ordinal));
        game.Write("levels/one.tscn", "[gd_scene format=3 uid=\"uid://one\"]\n\n[node name=\"One\" type=\"Node\"]\n");
        File.Delete(game.Path("icon.webp"));
        Directory.Delete(game.Path("fonts"), recursive: true);
        File.AppendAllText(game.Path("project.godot"), "\n[input]\n\njump={\n\"deadzone\": 0.5,\n\"events\": []\n}\n");

        var after = before.Update([game.Path("HUD.tscn"), game.Path("levels"), game.Path("icon.webp"), game.Path("fonts"), game.Path("project.godot")]);
        Assert.Equal(before.Version + 1, after.Version);
        Assert.Equal(GodotNodeLookupResult.Found, after.SceneTree("res://HUD.tscn").Root!.Resolve(GodotNodePath.Parse("Score")).Result);
        Assert.Equal(GodotNodeLookupResult.NotFound, after.SceneTree("res://HUD.tscn").Root!.Resolve(GodotNodePath.Parse("ScoreLabel")).Result);
        Assert.Equal(GodotNodeLookupResult.Found, before.SceneTree("res://HUD.tscn").Root!.Resolve(GodotNodePath.Parse("ScoreLabel")).Result); // the old snapshot stays
        Assert.Contains("res://levels/one.tscn", after.Scenes);
        Assert.True(after.Exists("res://levels"));
        Assert.Equal("res://levels/one.tscn", after.PathOfUid("uid://one"));
        Assert.False(after.Exists("res://icon.webp"));
        Assert.False(after.Exists("res://fonts/Xolonium-Regular.ttf"));
        Assert.False(after.Exists("res://fonts"));
        Assert.True(after.HasInputAction("jump"));
        Assert.False(before.HasInputAction("jump"));

        // A script's .uid file deleted: its uid goes; the script stays.
        File.Delete(game.Path("Mob.cs.uid"));
        var third = after.Update([game.Path("Mob.cs.uid")]);
        Assert.Null(third.PathOfUid("uid://5w3j3ktix1b7"));
        Assert.True(third.Exists("res://Mob.cs"));

        // A script or a texture saved again changes nothing the index has.
        File.AppendAllText(game.Path("Mob.cs"), "\n");
        Assert.Same(third, third.Update([game.Path("Mob.cs"), game.Path("art")]));
    }
}
