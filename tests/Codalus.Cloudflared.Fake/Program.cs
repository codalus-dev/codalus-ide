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

if (args[0] == "http")
{
    return Ngrok();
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

// ngrok's agent, whose URL stays the same: its JSON log on stdout, with its logger's level names, and the reason it ends
// on stderr. Modes: empty, "refuse" (the domain is in use), "old" (no --traffic-policy-file), "signedout".
int Ngrok()
{
    var file = Path.Combine(folder, "mode");
    var what = File.Exists(file) ? File.ReadAllText(file).Trim() : string.Empty;
    var policy = Array.IndexOf(args, "--traffic-policy-file");
    if (policy >= 0)
    {
        if (what == "old")
        {
            Console.Error.WriteLine("ERROR:  unknown flag: --traffic-policy-file");
            return 1;
        }

        File.Copy(args[policy + 1], Path.Combine(folder, "policy.json"), overwrite: true);
    }

    static void Line(string level, string message, params (string Name, string Value)[] more)
    {
        var line = new JsonObject { ["lvl"] = level, ["msg"] = message, ["t"] = "2026-12-23T00:00:00.000000000Z" };
        foreach (var (name, value) in more)
        {
            line[name] = value;
        }

        Console.Out.WriteLine(line.ToJsonString());
    }

    if (what is "refuse" or "signedout")
    {
        var error = what == "refuse"
            ? "failed to start tunnel: The endpoint 'https://quiet-river-sample.ngrok-free.app' is already online.\r\n\r\nERR_NGROK_334\r\n"
            : "authentication failed: Usage of ngrok requires a verified account and authtoken.\r\n\r\nERR_NGROK_4018\r\n";
        Line("eror", "session closing", ("err", error), ("obj", "tunnels.session"));
        Console.Error.WriteLine("ERROR:  " + error);
        return 1;
    }

    Line("info", "client session established", ("obj", "tunnels.session"));
    Line("info", "started tunnel", ("addr", args[1]), ("name", "command_line"), ("obj", "tunnels"), ("url", "https://quiet-river-sample.ngrok-free.app"));
    for (var i = 0; i < 6000 && !File.Exists(Path.Combine(folder, "end")); i++)
    {
        Thread.Sleep(50);
    }

    Line("eror", "session closing", ("err", "remote gone away"), ("obj", "tunnels.session"));
    return 1;
}
