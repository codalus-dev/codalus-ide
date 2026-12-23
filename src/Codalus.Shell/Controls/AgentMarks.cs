using Codalus.Workbench.Ai.Activity;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Controls;

/// <summary>How a running agent's marks look and read (M91): an eye on a file it read, a pencil on one it changed.</summary>
public static class AgentMarks
{
    public static string? Icon(AgentFileMark? mark) => mark switch
    {
        AgentFileMark.Read => "agent-read",
        AgentFileMark.Changed => "agent-changed",
        _ => null,
    };

    public static string? Describe(AgentFileMark? mark) => mark switch
    {
        AgentFileMark.Read => Localizer.Get("agentActivity.readMark", "Read by a running agent"),
        AgentFileMark.Changed => Localizer.Get("agentActivity.changedMark", "Changed by a running agent"),
        _ => null,
    };
}
