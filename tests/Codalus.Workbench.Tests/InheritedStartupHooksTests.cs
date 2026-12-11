using Codalus.Workbench.Debugging;

namespace Codalus.Workbench.Tests;

/// <summary>
/// Codalus IDE's own startup hooks don't reach the processes of a Codalus IDE that another one started: the debugger,
/// which ships its own copy of Avalonia's agent, ended at its start ("A different copy of assembly
/// 'Codalus.Previewer.Agent' is already loaded", exit code 134) when it inherited the other IDE's.
/// </summary>
public sealed class InheritedStartupHooksTests
{
    private static string Hooks(params string[] paths) => string.Join(Path.PathSeparator, paths);

    [Fact]
    public void Codalus_hooks_go_and_the_users_stay()
    {
        var agent = Path.Combine(Path.GetTempPath(), "Codalus IDE", "previewer", "Codalus.Previewer.Agent.dll");
        var wpf = Path.Combine(Path.GetTempPath(), "codalus", "wpfpreviewer", "codalus-wpfpreviewer.dll");
        var debug = Path.Combine(Path.GetTempPath(), "codalus", "debughost", "Codalus.Debugging.StartupHook.dll");
        var users = Path.Combine(Path.GetTempPath(), "tools", "MyHook.dll");

        Assert.Equal(users, InheritedStartupHooks.Without(Hooks(debug, agent, users, wpf)));
        Assert.Equal(Hooks(users, "Another"), InheritedStartupHooks.Without(Hooks(users, agent, "Another")));
        Assert.Null(InheritedStartupHooks.Without(Hooks(agent, debug)));
        Assert.Null(InheritedStartupHooks.Without(string.Empty));
        Assert.Null(InheritedStartupHooks.Without(null));
    }

    /// <summary>The agent takes itself out once it has the IDE's connection, so the app's own .NET processes don't load it.</summary>
    [Fact]
    public void The_agent_takes_itself_out_of_the_apps_hooks()
    {
        var agent = Path.Combine(Path.GetTempPath(), "codalus", "Codalus.Previewer.Agent.dll");
        var users = Path.Combine(Path.GetTempPath(), "tools", "MyHook.dll");

        Assert.Equal(users, global::StartupHook.Without(Hooks(agent, users), "Codalus.Previewer.Agent.dll"));
        Assert.Null(global::StartupHook.Without(agent, "Codalus.Previewer.Agent.dll"));
    }
}
