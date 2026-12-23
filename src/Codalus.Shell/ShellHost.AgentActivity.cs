using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Ai.Activity;

namespace Codalus.Shell;

/// <summary>
/// What the running agents are doing (M91): AI Console's CLIs through their hooks, AI Chat's agents and agent mode
/// through their tool calls. It follows their turns whether or not Agent Changes records them.
/// </summary>
public sealed partial class ShellHost
{
    private readonly ChatActivity _chatActivity = new();

    /// <summary>The running agents, the files they touch and their plans.</summary>
    public AgentActivity AgentActivity { get; } = new();

    private void InitializeAgentActivity()
    {
        AiChat.Chat.TurnChanged += (_, turn) => Ui.Post(() => ReportChatActivity(turn));
    }

    private void ReportChatActivity(AiChatTurn turn)
    {
        if (Ai.WorkspaceRoot is { } root && AgentActivity.Running.Any(r => r.Source == ChatTurnSource) && AiChat.Chat.Turns is [.., var last] && last == turn)
        {
            AgentActivity.Report(ChatTurnSource, _chatActivity.Read(turn, root));
        }
    }

    /// <summary>What a console's CLI said through its tool hook (<c>$turn/tool</c>).</summary>
    private void ReportConsoleActivity(string source, string hook)
    {
        if (ClaudeToolHook.Read(hook) is { } report)
        {
            AgentActivity.Report(source, report);
        }
    }
}
