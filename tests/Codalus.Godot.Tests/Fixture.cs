namespace Codalus.Godot.Tests;

/// <summary>Godot's demo "Dodge the Creeps with C#" (MIT, Fixtures/DodgeTheCreeps/LICENSE.txt), and temp games written by tests.</summary>
internal static class Fixture
{
    public static string Folder => System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "DodgeTheCreeps");

    public static string Path(string name) => System.IO.Path.Combine(Folder, name);

    /// <summary>The demo's files in a temp folder, with empty stand-ins for its art, fonts and sounds (not in the repository).</summary>
    public static TempGame DodgeTheCreeps()
    {
        var game = new TempGame();
        foreach (var file in Directory.EnumerateFiles(Folder))
        {
            File.Copy(file, System.IO.Path.Combine(game.Root, System.IO.Path.GetFileName(file)));
        }

        foreach (var asset in new[]
                 {
                     "art/House In a Forest Loop.ogg", "art/gameover.wav", "art/playerGrey_walk1.png", "art/playerGrey_walk2.png", "art/playerGrey_up1.png",
                     "art/playerGrey_up2.png", "art/enemySwimming_1.png", "art/enemySwimming_2.png", "art/enemyWalking_1.png", "art/enemyWalking_2.png",
                     "art/enemyFlyingAlt_1.png", "art/enemyFlyingAlt_2.png", "fonts/Xolonium-Regular.ttf", "icon.webp",
                 })
        {
            game.Write(asset, string.Empty);
        }

        // The uids the scenes name, where Godot keeps them: .uid files of scripts, .import files of assets.
        game.Write("Main.cs.uid", "uid://chhp7avgvb6ci\n");
        game.Write("Player.cs.uid", "uid://chcaj3nsql56w\n");
        game.Write("Mob.cs.uid", "uid://5w3j3ktix1b7\n");
        game.Write("HUD.cs.uid", "uid://r23b1y7blil1\n");
        game.Write("art/gameover.wav.import", "[remap]\n\nimporter=\"wav\"\ntype=\"AudioStreamWAV\"\nuid=\"uid://bfcm743iwwnn0\"\npath=\"res://.godot/imported/gameover.wav-98c95c744b35280048c2bd093cf8a356.sample\"\n");
        return game;
    }
}

/// <summary>A Godot game in a temp folder, removed when disposed.</summary>
internal sealed class TempGame : IDisposable
{
    public TempGame()
    {
        Root = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "codalus-godot-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string Path(string relative) => System.IO.Path.Combine(Root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));

    public string Write(string relative, string text)
    {
        var path = Path(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
