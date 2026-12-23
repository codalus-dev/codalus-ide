using System.Text.Json.Nodes;

// A quick tunnel's log lines, worded as in cloudflared's source (cmd/cloudflared/tunnel/quick_tunnel.go and
// connection/observer.go, 2026.12.2). Its folder (CODALUS_FAKE_CLOUDFLARED) has:
//   commands.log   each command line, written here, with the TUNNEL_* variables it was given
//   mode           what to do: empty (a tunnel), "refuse", "old" (no --allowed-mail), "silent" (never connects)
//   end            made by a test while it runs: the tunnel ends by itself
var folder = Environment.GetEnvironmentVariable("CODALUS_FAKE_CLOUDFLARED") ?? throw new InvalidOperationException("CODALUS_FAKE_CLOUDFLARED isn't set.");
var inherited = Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(k => k.StartsWith("TUNNEL_", StringComparison.Ordinal)).Order(StringComparer.Ordinal);
using (var log = new StreamWriter(new FileStream(Path.Combine(folder, "commands.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite)))
{
    log.WriteLine(string.Join(' ', args.Concat(inherited)));
}

static void Log(string level, string message, string? error = null)
{
    var line = new JsonObject { ["level"] = level, ["time"] = "2026-12-23T00:00:00Z", ["message"] = message };
    if (error is not null)
    {
        line["error"] = error;
    }

    Console.Error.WriteLine(line.ToJsonString());
}

var modeFile = Path.Combine(folder, "mode");
var mode = File.Exists(modeFile) ? File.ReadAllText(modeFile).Trim() : string.Empty;
var config = args[Array.IndexOf(args, "--config") + 1];
if (!File.Exists(config) || new FileInfo(config).Length != 0)
{
    Console.Error.WriteLine("the configuration file isn't an empty one");
    return 1;
}

if (mode == "old" && args.Contains("--allowed-mail"))
{
    Console.Error.WriteLine("Incorrect Usage: flag provided but not defined: -allowed-mail");
    return 1;
}

Log("info", "Requesting new quick Tunnel on trycloudflare.com...");
if (mode == "refuse")
{
    Log("error", "failed to request quick Tunnel", "Post \"https://api.trycloudflare.com/tunnel\": dial tcp: connection refused");
    return 1;
}

var number = File.ReadAllLines(Path.Combine(folder, "commands.log")).Length;
Log("info", "+--------------------------------------------------------------+");
Log("info", "|  Your quick Tunnel has been created! Visit it at (it may take some time to be reachable):  |");
Log("info", $"|  https://quiet-river-sample-{number}.trycloudflare.com  |");
Log("info", "+--------------------------------------------------------------+");
if (mode != "silent")
{
    Log("info", "Registered tunnel connection");
}

var end = Path.Combine(folder, "end");
for (var i = 0; i < 6000 && !File.Exists(end); i++)
{
    Thread.Sleep(50);
}

Log("error", "Serve tunnel error", "connection with edge closed");
return 1;
