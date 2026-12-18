using System.Net.Sockets;
using System.Text;

namespace Codalus.Windows.LiveAgent;

/// <summary>
/// The agent protocol of the live tools (ADR 0052), the IDE's side being <c>LiveSession</c>: connect back to the IDE's
/// loopback port, say <c>hello token</c>, then answer tab-separated request lines <c>id command args…</c> with
/// <c>id ok payload</c> or <c>id error message</c>. Lines of the agent's own (<c>event …</c>) go out through the send
/// function.
/// </summary>
internal static class AgentLink
{
    private static readonly TimeSpan s_uiTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Serves requests until the IDE closes the connection (on the calling thread; never throws).</summary>
    public static void Serve(int port, string token, Func<Action<string>, Func<string[], string>> handler)
    {
        try
        {
            using var client = new TcpClient();
            client.Connect("127.0.0.1", port);
            client.NoDelay = true;
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, new UTF8Encoding(false));
            using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
            var gate = new object();
            void Send(string text)
            {
                lock (gate)
                {
                    writer.WriteLine(text);
                }
            }

            Send("hello\t" + token);
            var handle = handler(Send);
            while (reader.ReadLine() is { } line)
            {
                var parts = line.Split('\t');
                if (parts.Length < 2)
                {
                    continue;
                }

                string reply;
                try
                {
                    reply = "ok\t" + handle(parts);
                }
                catch (Exception ex)
                {
                    reply = "error\t" + LiveRecords.Clean((ex.InnerException ?? ex).Message);
                }

                Send(parts[0] + "\t" + reply);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            // The IDE went away or never listened: the app goes on without the agent.
            Console.Error.WriteLine("Codalus live agent: " + ex.Message);
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the app's UI thread through <paramref name="post"/> (which says whether the work was
    /// taken) and waits for it, at most 10 s (a UI thread paused in the debugger doesn't answer). On the UI thread
    /// already (<paramref name="onUiThread"/>), it runs at once. The work's exception comes back here, never to the app.
    /// </summary>
    public static string OnUiThread(bool onUiThread, Func<Action, bool> post, Func<string> work)
    {
        if (onUiThread)
        {
            return work();
        }

        string? result = null;
        Exception? error = null;
        // Not disposed: work that times out still sets it later, on the app's UI thread.
        var done = new ManualResetEventSlim();
        if (!post(() =>
            {
                try
                {
                    result = work();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    done.Set();
                }
            }))
        {
            throw new InvalidOperationException("The app's UI thread isn't taking work (is it closing?).");
        }

        if (!done.Wait(s_uiTimeout))
        {
            throw new TimeoutException("The UI thread didn't answer within 10 s (is it paused in the debugger?).");
        }

        return error is null ? result ?? string.Empty : throw new InvalidOperationException(error.Message, error);
    }
}
