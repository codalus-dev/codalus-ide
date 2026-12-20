using Codalus.Debugging.Host.Mono;

namespace Codalus.GDScript.Host.Debugging;

/// <summary>
/// <c>codalus-gdscripthost --dap --port &lt;port&gt;</c>: the GDScript debugger's process (M77a, ADR 0141), DAP on stdio,
/// listening for the game on the loopback address from its start, so a game started right after it finds it.
/// </summary>
internal static class GodotAdapter
{
    public static async Task<int> RunAsync(int port, Stream input, Stream output, TextWriter log)
    {
        GodotDebugPeer peer;
        try
        {
            peer = GodotDebugPeer.Listen(port);
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            await log.WriteLineAsync($"The GDScript debugger couldn't listen on port {port}: {ex.Message}").ConfigureAwait(false);
            return 2;
        }

        await using (peer.ConfigureAwait(false))
        {
            using var server = new DapServer(input, output);
            using var session = new GodotDebugSession(server, peer, log);
            server.Handler = session.HandleAsync;
            using var stop = new CancellationTokenSource();
            var reading = server.RunAsync(stop.Token);
            await Task.WhenAny(reading, session.Ended).ConfigureAwait(false);

            // The session ended, its exited and terminated written (or the IDE left): let the last answer go out, then stop.
            await Task.Delay(200).ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
        }

        return 0;
    }
}
