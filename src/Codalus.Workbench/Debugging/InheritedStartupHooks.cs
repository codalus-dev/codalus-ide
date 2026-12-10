namespace Codalus.Workbench.Debugging;

/// <summary>
/// Codalus IDE's own startup hooks that the IDE inherited from the process that started it: a Codalus IDE that runs or
/// debugs another one (an Avalonia app) gives it its live agent and its debugger's hook through <c>DOTNET_STARTUP_HOOKS</c>.
/// They did their work in the IDE's own process as it started; left in its environment, every .NET process it starts
/// (its hosts, its debugger, the programs it runs) loaded them too, and the debugger, which ships its own copy of the
/// agent, ended at its start: "A different copy of assembly 'Codalus.Previewer.Agent' is already loaded" (F5 in a
/// Codalus IDE built from source and run from an installed one). Hooks of the user's own stay.
/// </summary>
public static class InheritedStartupHooks
{
    public const string Variable = "DOTNET_STARTUP_HOOKS";

    /// <summary>The file names of Codalus IDE's startup hooks: Avalonia's agent, the WPF previewer's agent, the debugger's hook.</summary>
    public static readonly IReadOnlySet<string> FileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Previewer.PreviewService.AgentFileName,
        Previewer.PreviewService.WpfPreviewerFileName,
        "Codalus.Debugging.StartupHook.dll",
    };

    /// <summary><paramref name="hooks"/> (the variable's value) without Codalus IDE's own; null when none is left.</summary>
    public static string? Without(string? hooks)
    {
        if (string.IsNullOrEmpty(hooks))
        {
            return null;
        }

        var others = hooks.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(h => !FileNames.Contains(Path.GetFileName(h.Trim())))
            .ToArray();
        return others.Length == 0 ? null : string.Join(Path.PathSeparator, others);
    }

    /// <summary>Takes Codalus IDE's own hooks out of this process's environment, so the processes it starts don't inherit them.</summary>
    public static void Remove()
    {
        var hooks = Environment.GetEnvironmentVariable(Variable);
        var without = Without(hooks);
        if (!string.Equals(hooks, without, StringComparison.Ordinal))
        {
            Environment.SetEnvironmentVariable(Variable, without);
        }
    }
}
