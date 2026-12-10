using Codalus.Workbench.Build;
using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Godot;

/// <summary>
/// How a Godot game starts (ADR 0121): Godot's executable with <c>--path &lt;the game's folder&gt;</c>, from that folder,
/// and the scene to run first when it's given (<c>res://main.tscn</c>, Run Current Scene). A C# game's project is a
/// library that Godot loads: its build comes first, as any project's does. A launch profile of the project
/// (<c>commandName: Executable</c>) wins over this plan; a <c>Project</c> profile's arguments and variables are added to it.
/// </summary>
public static class GodotLaunch
{
    /// <summary>The plan: <c>&lt;godot&gt; --path &lt;gameDirectory&gt; [scene] [the profile's arguments]</c>.</summary>
    /// <param name="scene">A scene file in the game, or its <c>res://</c> path; null runs the game's main scene.</param>
    public static LaunchPlan Plan(string executable, string gameDirectory, string? scene = null, LaunchProfile? profile = null)
    {
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        List<string> arguments = ["--path", directory];
        if (scene is not null)
        {
            arguments.Add(scene.StartsWith("res://", StringComparison.Ordinal) ? scene : GodotProject.ResPath(directory, scene)
                ?? throw new InvalidOperationException(Localizer.Format("msg.godot.sceneNotInGame", "{0} isn't in the Godot game at {1}.", scene, directory)));
        }

        if (profile?.CommandLineArgs is { Length: > 0 } args)
        {
            arguments.AddRange(Debugging.CommandLine.Split(args));
        }

        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in profile?.EnvironmentVariables ?? new Dictionary<string, string>())
        {
            environment[name] = value;
        }

        var workingDirectory = profile?.WorkingDirectory is { Length: > 0 } configured
            ? Path.GetFullPath(configured.Replace("$(ProjectDir)", directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), directory)
            : directory;
        return new LaunchPlan(executable, string.Join(' ', arguments.Select(Quote)), workingDirectory, environment, BrowserUrl: null) { ArgumentList = arguments };
    }

    /// <summary>
    /// Whether a project's run is Godot's (<see cref="Plan"/>): a Godot game's project with no launch profile, or a
    /// <c>Project</c> one (which can't start a library); other profiles (<c>Executable</c>) are the user's own.
    /// </summary>
    public static bool Applies(string? godotProjectDirectory, LaunchProfile? profile) =>
        godotProjectDirectory is not null && profile is null or { CommandName: "Project" };

    private static string Quote(string argument) =>
        argument.Length > 0 && !argument.Any(c => char.IsWhiteSpace(c) || c == '"') ? argument : "\"" + argument.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
