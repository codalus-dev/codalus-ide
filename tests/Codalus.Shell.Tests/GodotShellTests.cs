using Avalonia.Headless.XUnit;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Tests;

/// <summary>
/// A Godot game without C# (ADR 0121) in the headless shell, with a stand-in Godot that prints its command line: the
/// startup list names the game, Start runs it with Godot from its folder, Run Current Scene runs the open scene, Debug runs it
/// under GDScript's debugger, and an untrusted folder runs nothing.
/// </summary>
public sealed class GodotShellTests
{
    private const string Scene = """
        [gd_scene format=3]

        [ext_resource type="Script" path="res://player.gd" id="1_player"]

        [node name="Player" type="Sprite2D"]
        script = ExtResource("1_player")
        """;

    private static async Task<string> GameAsync(ShellFixture f)
    {
        var game = Path.Combine(f.UserData, "work", "Contoso Game");
        Directory.CreateDirectory(Path.Combine(game, "levels"));
        await File.WriteAllTextAsync(Path.Combine(game, "project.godot"), "config_version=5\n\n[application]\n\nconfig/name=\"Contoso Game\"\nrun/main_scene=\"res://levels/level.tscn\"\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(game, "player.gd"), "extends Sprite2D\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(game, "levels", "level.tscn"), Scene, TestContext.Current.CancellationToken);

        // The stand-in Godot answers --version as Godot does, imports by writing the game's .godot folder (and a line in
        // imports.txt beside it), and prints any other command line, then runs until it's stopped.
        var godot = Path.Combine(f.UserData, "godot-stand-in", "godot");
        Directory.CreateDirectory(Path.GetDirectoryName(godot)!);
        Codalus.Tests.StandInScript.Write(godot, """
            #!/bin/sh
            if [ "$1" = "--version" ]; then echo 4.7.2.stable.official.test; exit 0; fi
            if [ "$2" = "--import" ]; then mkdir -p "$4/.godot/editor"; echo "$4" >> "$(dirname "$0")/imports.txt"; exit 0; fi
            echo "stand-in godot in $(pwd): $*"
            sleep 600 &
            wait

            """);
        await f.Shell.Workbench.Settings.SetAsync(ShellHost.GodotExecutableSetting, godot, SettingScope.User, CancellationToken.None);
        return game;
    }

    /// <summary>What the game <paramref name="start"/> starts prints; the stand-in runs until it's stopped, here.</summary>
    private static async Task<string> OutputOfNextRunAsync(ShellFixture f, Func<Task> start)
    {
        Assert.Empty(f.Shell.Runs.Running);
        await start();
        await ShellFixture.PumpUntil(
            () => f.Shell.Runs.Running.Any(p => p.Channel?.GetText().Contains("stand-in godot", StringComparison.Ordinal) == true),
            seconds: 60,
            () => $"running [{string.Join(" | ", f.Shell.Runs.Running.Select(p => p.Channel?.GetText()))}], status '{f.Shell.StatusBar.DisplayMessage}', "
                + $"notifications [{string.Join(" | ", f.Shell.Workbench.Notifications.Items.Select(n => n.Message))}]");
        var output = f.Shell.Runs.Running.Single().Channel!.GetText();
        await f.Shell.StopRunningAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Runs.Running.Count == 0, seconds: 30);
        return output;
    }

    [AvaloniaFact]
    public async Task A_GDScript_game_runs_with_godot_from_its_folder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in Godot is a shell script.");
        await using var f = ShellFixture.Create();
        var game = await GameAsync(f);
        f.Shell.Trust.Trust(Path.GetDirectoryName(game)!);
        await f.Shell.OpenFolderAsync(game);
        await ShellFixture.PumpUntil(() => f.Shell.Toolbar.StartupProject?.Name == "Contoso Game", seconds: 60);

        // Start (Ctrl+F5): the game's main scene, from its folder.
        var output = await OutputOfNextRunAsync(f, () => f.Shell.StartWithoutDebuggingAsync());
        Assert.Contains($"stand-in godot in {game}: --path {game}", output, StringComparison.Ordinal);
        Assert.DoesNotContain("res://", output, StringComparison.Ordinal);

        // Its first run imported it (its editor had never opened it), once.
        var imports = Path.Combine(f.UserData, "godot-stand-in", "imports.txt");
        Assert.Equal([game], File.ReadAllLines(imports));
        Assert.Contains("Godot imported the game's assets", output, StringComparison.Ordinal);

        // Run Current Scene, from the scene and from the script attached to it.
        var scene = Path.Combine(game, "levels", "level.tscn");
        await f.Shell.OpenFileAsync(scene, preview: false, null);
        await ShellFixture.PumpUntil(() => f.Shell.Workbench.Context.GetValue("godotRunnable") is true, seconds: 30);
        output = await OutputOfNextRunAsync(f, () => f.Shell.RunCurrentSceneAsync(null, debug: false));
        Assert.Contains($"--path {game} res://levels/level.tscn", output, StringComparison.Ordinal);
        output = await OutputOfNextRunAsync(f, () => f.Shell.RunCurrentSceneAsync(Path.Combine(game, "player.gd"), debug: false));
        Assert.Contains($"--path {game} res://levels/level.tscn", output, StringComparison.Ordinal);

        // Debug (M77a): the scene runs under GDScript's debugger, Godot told where to connect, its output the debugger's.
        var debugOutput = new System.Text.StringBuilder();
        f.Shell.Debugger.Output += (_, o) =>
        {
            lock (debugOutput)
            {
                debugOutput.Append(o.Text);
            }
        };
        string DebugOutput()
        {
            lock (debugOutput)
            {
                return debugOutput.ToString();
            }
        }

        await f.Shell.RunCurrentSceneAsync(scene, debug: true);
        await ShellFixture.PumpUntil(() => DebugOutput().Contains("stand-in godot", StringComparison.Ordinal), seconds: 60,
            () => $"debugging {f.Shell.Debugger.IsActive}, status '{f.Shell.StatusBar.DisplayMessage}', output '{DebugOutput()}'");
        Assert.Contains($"--path {game} --remote-debug tcp://127.0.0.1:", DebugOutput(), StringComparison.Ordinal);
        Assert.Contains(" res://levels/level.tscn", DebugOutput(), StringComparison.Ordinal);
        Assert.True(f.Shell.Debugger.IsActive);
        Assert.Empty(f.Shell.Runs.Running);
        await f.Shell.Debugger.StopAsync();
        await ShellFixture.PumpUntil(() => !f.Shell.Debugger.IsActive, seconds: 30);
    }

    [AvaloniaFact]
    public async Task An_untrusted_game_runs_nothing_and_a_missing_godot_is_said()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in Godot is a shell script.");
        await using var f = ShellFixture.Create();
        var game = await GameAsync(f);
        var opening = f.Shell.OpenFolderAsync(game);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        f.Shell.Dialogs.Buttons.Single(b => b.Label == "Open Without Trusting").Command.Execute(null);
        await opening;
        await ShellFixture.PumpUntil(() => f.Shell.StatusBar.Left.Any(i => i.Text == "Restricted mode"));
        var notifications = f.Shell.Workbench.Notifications.Items.Count;

        await f.Shell.RunCurrentSceneAsync(Path.Combine(game, "levels", "level.tscn"), debug: false);
        Assert.Empty(f.Shell.Runs.Running);
        Assert.Contains(f.Shell.Workbench.Notifications.Items.Skip(notifications), n => n.Message.Contains("only in trusted folders", StringComparison.Ordinal));

        // Trusted, with the setting naming a Godot that isn't there: the message says which.
        f.Shell.Trust.Trust(Path.GetDirectoryName(game)!);
        await f.Shell.OpenFolderAsync(game);
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Solution?.Trusted == true, seconds: 60);
        var missing = Path.Combine(f.UserData, "no-godot", "godot");
        await f.Shell.Workbench.Settings.SetAsync(ShellHost.GodotExecutableSetting, missing, SettingScope.User, CancellationToken.None);
        notifications = f.Shell.Workbench.Notifications.Items.Count;
        await f.Shell.RunCurrentSceneAsync(Path.Combine(game, "levels", "level.tscn"), debug: false);
        Assert.Empty(f.Shell.Runs.Running);
        Assert.Contains(f.Shell.Workbench.Notifications.Items.Skip(notifications), n => n.Message.Contains(missing, StringComparison.Ordinal));
    }
}
