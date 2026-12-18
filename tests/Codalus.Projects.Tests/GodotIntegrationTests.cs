using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Workbench.Projects;

namespace Codalus.Projects.Tests;

/// <summary>
/// Godot games (ADR 0121) through the real build host: a project whose SDK sets <c>GodotProjectDir</c> is a Godot game's,
/// and a file's companions (<c>.uid</c>, <c>.import</c>) go with it when it's renamed, moved or deleted, only in a game.
/// </summary>
public sealed class GodotIntegrationTests : IAsyncLifetime
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(120);
    private readonly string _root = Path.Combine(Codalus.Platform.RealPath.Resolve(Path.GetTempPath()), "codalus-godot-" + Guid.NewGuid().ToString("N"));
    private SolutionService _service = null!;

    private string Game => Path.Combine(_root, "Game");

    private string Trash => Path.Combine(_root, ".trash");

    private static CancellationToken Timeout() =>
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken, new CancellationTokenSource(s_timeout).Token).Token;

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(Game, "scripts"));
        Directory.CreateDirectory(Path.Combine(Game, "art"));
        Directory.CreateDirectory(Path.Combine(Game, ".godot", "imported"));
        Directory.CreateDirectory(Path.Combine(Game, ".godot", "mono", "temp", "obj"));
        File.WriteAllText(Path.Combine(_root, "Directory.Build.props"), "<Project />");
        Codalus.Tests.FixtureSdk.Pin(_root);
        File.WriteAllText(Path.Combine(_root, "Directory.Packages.props"), "<Project><PropertyGroup><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(Game, "project.godot"), "config_version=5\n\n[application]\n\nconfig/name=\"Contoso Game\"\n");

        // Godot.NET.Sdk sets GodotProjectDir and turns the default None items off; a plain SDK project that does both
        // stands in for it (nothing restored).
        File.WriteAllText(Path.Combine(Game, "Game.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <GodotProjectDir Condition="'$(GodotProjectDir)' == ''">$(MSBuildProjectDirectory)\</GodotProjectDir>
                <EnableDefaultNoneItems>false</EnableDefaultNoneItems>
              </PropertyGroup>
            </Project>
            """);
        foreach (var (file, text) in new[]
        {
            ("scripts/Player.cs", "public partial class Player { }\n"), ("scripts/Player.cs.uid", "uid://b1\n"),
            ("scripts/enemy.gd", "extends Node\n"), ("scripts/enemy.gd.uid", "uid://b2\n"),
            ("art/icon.svg", "<svg/>\n"), ("art/icon.svg.import", "[remap]\n"), ("main.tscn", "[gd_scene format=3]\n"),
            (".godot/imported/icon.svg-1234.ctex", "cache\n"), (".godot/mono/temp/obj/Game.dll", "build\n"),
        })
        {
            File.WriteAllText(Path.Combine(Game, file), text);
        }

        // The trash goes into the build host's own environment: the test process's variable is shared with the other
        // classes' hosts, which start in parallel.
        _service = new SolutionService(
            () => BuildHostIntegrationTests.HostAssemblyPath,
            new SupervisionPolicy { InitialBackoff = TimeSpan.FromMilliseconds(50) },
            async (directory, ct) => new Dictionary<string, string>(await BuildHostRuntime.EnvironmentAsync(directory, ct) ?? new Dictionary<string, string>()) { ["CODALUS_TRASH_DIR"] = Trash });
        _service.Log += (_, line) => Console.Error.WriteLine("[host] " + line);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(s_timeout);
        while (!condition())
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    [Fact]
    public async Task A_project_that_sets_GodotProjectDir_is_a_Godot_games()
    {
        var project = Path.Combine(Game, "Game.csproj");
        await _service.OpenAsync(project, trusted: true, restore: false, Timeout());
        await WaitUntilAsync(() => _service.Projects.TryGetValue(project, out var p) && p.State == ProjectStates.Loaded);

        var info = _service.Projects[project];
        Assert.True(info.IsGodot);
        Assert.Equal(Game, info.GodotProjectDir);
    }

    /// <summary>
    /// The game's files are in its project, though Godot's SDK turns the default <c>None</c> items off (Solution Explorer
    /// listed a game's C# alone): scenes, GDScript, assets and <c>project.godot</c>, each file's companions nested under
    /// it, and not Godot's <c>.godot</c> cache. A file the game gets later comes in too.
    /// </summary>
    [Fact]
    public async Task A_games_files_are_in_its_project_with_their_companions_under_them()
    {
        var project = Path.Combine(Game, "Game.csproj");
        await _service.OpenAsync(project, trusted: true, restore: false, Timeout());
        await WaitUntilAsync(() => _service.Projects.TryGetValue(project, out var p) && p.State == ProjectStates.Loaded);
        string P(string relative) => Path.Combine(Game, relative.Replace('/', Path.DirectorySeparatorChar));

        var info = _service.Projects[project];
        var files = info.Items.Select(i => i.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var file in new[] { "project.godot", "main.tscn", "scripts/enemy.gd", "scripts/enemy.gd.uid", "scripts/Player.cs.uid", "art/icon.svg", "art/icon.svg.import" })
        {
            Assert.Contains(P(file), files);
        }

        Assert.DoesNotContain(info.Items, i => i.Path.Contains(Path.DirectorySeparatorChar + ".godot" + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        Assert.Equal("Compile", Assert.Single(info.Items, i => i.Path == P("scripts/Player.cs")).Kind);
        Assert.DoesNotContain(info.Items, i => i.Path == project);

        // In Solution Explorer: the scene at the top, the script's .uid under it, the image's .import under it.
        var tree = SolutionTree.Contents(project, info);
        Assert.Contains(tree, n => n.Name == "main.tscn");
        Assert.Contains(tree, n => n.Name == "project.godot");
        Assert.DoesNotContain(tree, n => n.Name == ".godot");
        var scripts = Assert.Single(tree, n => n.Name == "scripts");
        Assert.Equal(["enemy.gd.uid"], Assert.Single(scripts.Children, n => n.Name == "enemy.gd").Children.Select(n => n.Name));
        Assert.Equal(["Player.cs.uid"], Assert.Single(scripts.Children, n => n.Name == "Player.cs").Children.Select(n => n.Name));
        Assert.DoesNotContain(scripts.Children, n => n.Name.EndsWith(".uid", StringComparison.Ordinal));
        var art = Assert.Single(tree, n => n.Name == "art");
        Assert.Equal(["icon.svg.import"], Assert.Single(art.Children, n => n.Name == "icon.svg").Children.Select(n => n.Name));

        // A scene Godot's editor saves later is in the project once the folder's change is seen.
        File.WriteAllText(P("level.tscn"), "[gd_scene format=3]\n");
        await WaitUntilAsync(() => _service.Projects[project].Items.Any(i => i.Path == P("level.tscn")));
    }

    [Fact]
    public async Task A_files_companions_are_renamed_moved_and_deleted_with_it()
    {
        await _service.OpenAsync(Game, trusted: true, restore: false, Timeout());
        string P(string relative) => Path.Combine(Game, relative.Replace('/', Path.DirectorySeparatorChar));

        // Rename: Player.cs.uid becomes Hero.cs.uid.
        await _service.RenameAsync(P("scripts/Player.cs"), P("scripts/Hero.cs"), Timeout());
        Assert.True(File.Exists(P("scripts/Hero.cs.uid")));
        Assert.False(File.Exists(P("scripts/Player.cs.uid")));
        Assert.Equal("uid://b1\n", File.ReadAllText(P("scripts/Hero.cs.uid")));

        // Move: the .gd file's .uid and the image's .import go along; what was moved is what was asked for.
        var moved = await _service.MoveAsync([P("scripts/enemy.gd"), P("art/icon.svg")], Game, copy: false, Timeout());
        Assert.Equal([P("enemy.gd"), P("icon.svg")], moved.CreatedPaths.Order(StringComparer.Ordinal));
        Assert.True(File.Exists(P("enemy.gd.uid")) && File.Exists(P("icon.svg.import")));
        Assert.False(File.Exists(P("scripts/enemy.gd.uid")) || File.Exists(P("art/icon.svg.import")));

        // A copy doesn't take the .uid: Godot gives the copy an id of its own.
        await _service.MoveAsync([P("enemy.gd")], P("art"), copy: true, Timeout());
        Assert.True(File.Exists(P("art/enemy.gd")));
        Assert.False(File.Exists(P("art/enemy.gd.uid")));

        // Delete: both to the trash, in one step.
        await _service.DeleteAsync([P("scripts/Hero.cs")], Timeout());
        Assert.False(File.Exists(P("scripts/Hero.cs")) || File.Exists(P("scripts/Hero.cs.uid")));
        Assert.True(File.Exists(Path.Combine(Trash, "Hero.cs")) && File.Exists(Path.Combine(Trash, "Hero.cs.uid")));
    }

    [Fact]
    public async Task Outside_a_game_a_uid_file_is_nobodys_companion()
    {
        var folder = Path.Combine(_root, "Plain");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "notes\n");
        File.WriteAllText(Path.Combine(folder, "notes.txt.uid"), "unrelated\n");
        await _service.OpenAsync(folder, trusted: true, restore: false, Timeout());

        await _service.RenameAsync(Path.Combine(folder, "notes.txt"), Path.Combine(folder, "readme.txt"), Timeout());

        Assert.True(File.Exists(Path.Combine(folder, "notes.txt.uid")));
        Assert.False(File.Exists(Path.Combine(folder, "readme.txt.uid")));
    }
}
