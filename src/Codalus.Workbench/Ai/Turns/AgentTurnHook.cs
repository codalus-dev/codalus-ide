using System.Text.Json;
using Codalus.Workbench.Ai.Mcp;

namespace Codalus.Workbench.Ai.Turns;

/// <summary>
/// <c>codalus agent-turn begin|end</c> (M88, ADR 0144): what an AI Console CLI's hook runs when a turn begins (Claude's
/// <c>UserPromptSubmit</c>) or ends (Claude's <c>Stop</c>, Codex's <c>notify</c>). It reaches the console's own pipe with
/// a call the pipe answers itself (never an IDE tool), and waits until the checkpoint is taken.
/// </summary>
public static class AgentTurnHook
{
    /// <summary>
    /// The pipe call of a turn's event: <c>$turn/begin</c>, <c>$turn/end</c>, or <c>$turn/tool</c> for what the agent does
    /// in between (M91), whose <c>prompt</c> is the hook's input as <see cref="Activity.ClaudeToolHook.Trim"/> cuts it.
    /// </summary>
    public const string CallPrefix = "$turn/";

    /// <summary>How long a hook waits for the checkpoint before it lets the CLI go on.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(50);

    /// <summary>The prompt in a hook's input (Claude's JSON, <c>prompt</c>); null when there's none or it isn't JSON.</summary>
    public static string? PromptOf(TextReader input)
    {
        try
        {
            using var json = JsonDocument.Parse(input.ReadToEnd());
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("prompt", out var prompt) && prompt.ValueKind == JsonValueKind.String
                ? prompt.GetString()
                : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>Sends the event; any failure (the IDE closed, the console ended) is ignored.</summary>
    public static void Send(string pipe, string turnEvent, string? prompt)
    {
        try
        {
            using var timeout = new CancellationTokenSource(Timeout);
            var arguments = JsonSerializer.SerializeToElement(new Dictionary<string, string?> { ["prompt"] = prompt }, AgentTurnHookJson.Default.DictionaryStringString);
            McpBridge.CallAsync(pipe, CallPrefix + turnEvent, arguments, timeout.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is McpException or OperationCanceledException or IOException or JsonException)
        {
            // The CLI goes on; the turn isn't recorded.
        }
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string?>))]
internal sealed partial class AgentTurnHookJson : System.Text.Json.Serialization.JsonSerializerContext;
