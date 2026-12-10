using Codalus.Workbench.Debugging;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// A Godot game in C# in the shipped app (ADR 0121): samples/Godot, copied without its <c>.godot</c> cache as a fresh
/// clone is, opens as a Godot game's project, which lists the game's files; F5 builds it, has Godot import its assets first, starts Godot's .NET build
/// under the Codalus debugger, and stops at a breakpoint in the main scene's <c>_Ready</c>, which Godot loaded from bytes;
/// the Debug Console evaluates a field there, and the game runs on to its end. The game runs headless (a launch profile's
/// <c>--headless --quit-after</c>), so the step needs no GPU. Godot is <c>CODALUS_GODOT</c> (CI's setup, and
/// <c>eng/smoke-test.sh</c> from <c>eng/get-godot.sh</c>'s <c>.work/godot</c>): skipped without one locally, failed in CI.
/// </summary>
internal sealed partial class SmokeTest
{
    private const string GodotRunTitle = "F5 on samples/Godot's C# project (no .godot folder yet): Godot imports the game, runs it under the debugger, which stops in its main scene's _Ready and evaluates a field, and the game runs to its end";

    private async Task GodotStepsAsync()
    {
        var godot = await shell.Godot.FindAsync(CancellationToken.None).ConfigureAwait(true);
        if (godot is not { HasDotnet: true } && Environment.GetEnvironmentVariable("CI") != "true")
        {
            Report("godot.run", "ADR 0121", GodotRunTitle, "skipped", 0, godot is null
                ? "Godot isn't installed (eng/get-godot.sh, then CODALUS_GODOT, or the setting godot.executablePath)."
                : $"The Godot at {godot.Executable} is its standard build, which can't run C# games.");
            return;
        }

        await StepAsync("godot.run", "ADR 0121", GodotRunTitle, GodotRunStepAsync, "build.solution").ConfigureAwait(true);
    }

    private async Task GodotRunStepAsync()
    {
        await WaitAsync(() => shell.Runs.Running.Count == 0 && !shell.Debugger.IsActive, "the previous programs have stopped", 60).ConfigureAwait(true);
        Check(File.Exists(Path.Combine(samples, "Godot", "project.godot")), $"the samples folder {samples} has Godot");

        // The game with the samples' build settings above it, as the tests copy it; without .godot, as a fresh clone.
        var parent = Path.Combine(Work, "GodotGame");
        var game = Path.Combine(parent, "Godot");
        Copy(Path.Combine(samples, "Godot"), game);
        if (Directory.Exists(Path.Combine(game, ".godot")))
        {
            Directory.Delete(Path.Combine(game, ".godot"), recursive: true);
        }

        File.Copy(Path.Combine(samples, "Directory.Build.props"), Path.Combine(parent, "Directory.Build.props"), overwrite: true);
        File.Copy(Path.Combine(samples, "Directory.Packages.props"), Path.Combine(parent, "Directory.Packages.props"), overwrite: true);
        if (File.Exists(Path.Combine(samples, "global.json")))
        {
            File.Copy(Path.Combine(samples, "global.json"), Path.Combine(parent, "global.json"), overwrite: true);
        }

        // Headless, and ending by itself: a launch profile's arguments go to the game after Godot's own.
        Directory.CreateDirectory(Path.Combine(game, "Properties"));
        File.WriteAllText(Path.Combine(game, "Properties", "launchSettings.json"), """
            {
              "profiles": {
                "Godot Sample (headless)": { "commandName": "Project", "commandLineArgs": "--headless --quit-after 300" }
              }
            }
            """);

        shell.Trust.Trust(parent);
        var project = Path.Combine(game, "GodotSample.csproj");
        await shell.OpenFolderAsync(game).ConfigureAwait(true);
        await WaitAsync(() => shell.Solutions.Projects.TryGetValue(project, out var info) && info.IsGodot && shell.Solutions.Progress is { Completed: true },
            "GodotSample.csproj opens as a Godot game's project", 300).ConfigureAwait(true);
        Check(shell.Runs.IsExecutable(project), "a Godot game's C# project can be started (it's a library)");

        // The game's files are in its project, though Godot's SDK turns the default None items off: the scene, the
        // GDScript with its .uid nested under it.
        var files = Workbench.Projects.SolutionTree.Contents(project, shell.Solutions.Projects[project]);
        Check(files.Any(n => n.Name == "main.tscn") && files.Any(n => n.Name == "project.godot"), "the game's project lists its scene and project.godot: " + string.Join(", ", files.Select(n => n.Name)));
        Check(files.FirstOrDefault(n => n.Name == "player.gd") is { } player && player.Children.Any(n => n.Name == "player.gd.uid"), "player.gd.uid is nested under player.gd");
        shell.SetStartupProject(project);

        var script = Path.Combine(game, "Main.cs");
        var ready = MarkerLine(script, "main-ready");
        shell.Debugger.Breakpoints.Clear();
        shell.Debugger.Breakpoints.Toggle(script, ready);
        shell.Run("debug.start");
        await WaitAsync(() => shell.Debugger.State == DebugState.Stopped && shell.Debugger.SelectedFrame?.Source?.Path == script,
            () => "the game stops at its breakpoint in Main._Ready; the Debug Console:\n" + Tail(shell.DebugLog.GetText(), 2000) + "\nThe build's:\n" + Tail(shell.Builds.Channel.GetText(), 1500), 600).ConfigureAwait(true);
        await WaitAsync(() => shell.ActiveEditor is { Controller: { } c } && c.CurrentDebugLine() == ready, $"the editor shows the current line {ready}").ConfigureAwait(true);
        Check(Directory.Exists(Path.Combine(game, ".godot", "imported")), "Godot imported the game before its first run");

        shell.DebugConsole.Input = "_ticks";
        await shell.DebugConsole.SubmitAsync().ConfigureAwait(true);
        await WaitAsync(() => shell.DebugLog.GetText().Contains("> _ticks\n0", StringComparison.Ordinal), () => "the Debug Console evaluates _ticks to 0:\n" + Tail(shell.DebugLog.GetText(), 1000)).ConfigureAwait(true);
        await RenderedAsync().ConfigureAwait(true);
        Screenshot("smoke-test-godot-debug.png");

        shell.Debugger.Breakpoints.Clear();
        await RunWhenEnabledAsync("debug.continue").ConfigureAwait(true);
        await WaitAsync(() => shell.Debugger.State == DebugState.Idle, () => "the game runs to its end (--quit-after); the Debug Console:\n" + Tail(shell.DebugLog.GetText(), 2000), 180).ConfigureAwait(true);
        Check(shell.DebugLog.GetText().Contains("Godot sample ready: Main with 4 children", StringComparison.Ordinal), "the game's output reaches the Debug Console:\n" + Tail(shell.DebugLog.GetText(), 2000));
    }
}
