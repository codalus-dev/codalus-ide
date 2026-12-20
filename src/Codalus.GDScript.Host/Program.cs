using System.Globalization;
using Codalus.GDScript.Host;
using Codalus.GDScript.Host.Debugging;
using Codalus.Rpc;
using Codalus.Workbench.Localization.Internal;

// Usage: codalus-gdscripthost. Speaks LSP on stdio for GDScript (ADR 0121): Godot's own front end, ported, with the
// engine's API from Godot's class reference. Reads the Godot projects of the files it's given; runs none of their code.
// codalus-gdscripthost --dap --port <port>: the GDScript debugger (M77a, ADR 0141), DAP on stdio, the game on the port.
var stdin = Console.OpenStandardInput();
var stdout = Console.OpenStandardOutput();
Console.SetOut(Console.Error);

if (args is ["--dap", "--port", var portText] && int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 0 and < 65536)
{
    return await GodotAdapter.RunAsync(port, stdin, stdout, Console.Error).ConfigureAwait(false);
}

// Messages in English, not the operating system's language, until the shell names one (#688, #620).
HostLocalization.UseEnglish();

await using var connection = new JsonRpcConnection(stdin, stdout);
var server = new GDScriptServer(connection);
server.Register();
connection.Start();
await Task.WhenAny(connection.Completion, server.ExitRequested).ConfigureAwait(false);
return 0;
