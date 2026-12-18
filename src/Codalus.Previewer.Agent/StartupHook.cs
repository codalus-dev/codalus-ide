using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Codalus.Previewer.Agent;

/// <summary>
/// A .NET startup hook (<c>DOTNET_STARTUP_HOOKS</c>, M19a, ADR 0048) that Codalus IDE loads into Avalonia's
/// designer host when it previews XAML. Avalonia's remote protocol carries XAML in and frames out, but nothing about the
/// elements, so this agent answers what the protocol can't: which element is at a point of the preview (click to
/// select in the XAML), where an element is (the selection's adorner) and the theme variant. It connects back to the
/// IDE at <c>127.0.0.1:$CODALUS_PREVIEW_AGENT_PORT</c>, says <c>hello $CODALUS_PREVIEW_AGENT_TOKEN</c>, and answers
/// tab-separated request lines. Without the variables it does nothing. Avalonia is reached by reflection, so one agent
/// serves every Avalonia version the user's app may use.
/// With <c>CODALUS_LIVE_AGENT_PORT</c> and <c>_TOKEN</c> instead, the same agent serves a running app's Live Visual
/// Tree and Live Property Explorer (M19b, ADR 0052): <see cref="LiveAgent"/>, which also sends lines of its own
/// (<c>event …</c>).
/// </summary>
internal static class StartupHook
{
    public const string PortVariable = "CODALUS_PREVIEW_AGENT_PORT";
    public const string TokenVariable = "CODALUS_PREVIEW_AGENT_TOKEN";
    public const string LivePortVariable = "CODALUS_LIVE_AGENT_PORT";
    public const string LiveTokenVariable = "CODALUS_LIVE_AGENT_TOKEN";

    public static void Initialize()
    {
        // The Codalus debugger's launcher (codalus-debughost --launch) runs with the program's environment, startup hooks
        // included: the variables are the app's, left for it. Its agent took the IDE's one connection, and the app's
        // waited unread behind it (M64b: the live tools and XAML breakpoints under F5).
        if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "codalus-debughost")
        {
            return;
        }

        var live = int.TryParse(Environment.GetEnvironmentVariable(LivePortVariable), NumberStyles.Integer, CultureInfo.InvariantCulture, out var livePort) && livePort > 0;
        var portText = Environment.GetEnvironmentVariable(live ? LivePortVariable : PortVariable);
        var token = Environment.GetEnvironmentVariable(live ? LiveTokenVariable : TokenVariable) ?? string.Empty;
        if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) || port <= 0)
        {
            return;
        }

        // The user's app's own child processes don't get an agent, nor load it: a .NET one that has its own copy of this
        // assembly ended at its start (a Codalus IDE run from another one, whose debugger ships the agent too).
        foreach (var variable in new[] { PortVariable, TokenVariable, LivePortVariable, LiveTokenVariable })
        {
            Environment.SetEnvironmentVariable(variable, null);
        }

        RemoveFromStartupHooks();

        // A running app's binding failures (M64): Avalonia's logger is hooked before the app's first binding, the
        // failures kept until the IDE's connection asks for them.
        if (live)
        {
            LiveBindings.Install(null);

            // XAML breakpoints (M64b): the launch's list, armed before the app's first XAML.
            LiveBreak.ConfigureFromEnvironment();
            LiveBreak.Install();
        }

        var thread = new Thread(() => Run(port, token, live)) { IsBackground = true, Name = live ? "Codalus live agent" : "Codalus previewer agent" };
        thread.Start();
    }

    /// <summary>Takes this agent out of <c>DOTNET_STARTUP_HOOKS</c>, keeping the app's other hooks.</summary>
    private static void RemoveFromStartupHooks()
    {
        const string variable = "DOTNET_STARTUP_HOOKS";
        var hooks = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrEmpty(hooks))
        {
            Environment.SetEnvironmentVariable(variable, Without(hooks, Path.GetFileName(typeof(StartupHook).Assembly.Location)));
        }
    }

    /// <summary><paramref name="hooks"/> (the variable's value) without the hooks named <paramref name="file"/>; null when none is left.</summary>
    internal static string? Without(string hooks, string file)
    {
        var others = new System.Collections.Generic.List<string>();
        foreach (var hook in hooks.Split(Path.PathSeparator))
        {
            var trimmed = hook.Trim();
            if (trimmed.Length > 0 && !string.Equals(Path.GetFileName(trimmed), file, StringComparison.OrdinalIgnoreCase))
            {
                others.Add(hook);
            }
        }

        return others.Count == 0 ? null : string.Join(Path.PathSeparator.ToString(), others);
    }

    /// <summary>
    /// A connection to the IDE's loopback port. On macOS a signal can interrupt <c>connect()</c> (EINTR, frequent in a
    /// debugged app); .NET's retry of the call then finds the socket connected (EISCONN) or connecting (EALREADY) and
    /// throws, though the connection was made, so the agent never said hello (macOS CI, run 49778021747: "Socket is
    /// already connected"). A fresh socket connects again; the IDE drops the first, which never says hello.
    /// </summary>
    internal static TcpClient Connect(int port)
    {
        for (var attempt = 1; ; attempt++)
        {
            var client = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                client.Connect(IPAddress.Loopback, port);
                return client;
            }
            catch (SocketException ex) when (attempt < 5 && ex.SocketErrorCode is SocketError.IsConnected or SocketError.AlreadyInProgress or SocketError.Interrupted)
            {
                client.Dispose();
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
    }

    private static void Run(int port, string token, bool live)
    {
        try
        {
            using var client = Connect(port);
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
            Func<string[], string> handle = live ? new LiveAgent(Send).Handle : new PreviewAgent().Handle;
            if (live)
            {
                LiveBindings.Install(Send);
                LiveBreak.Connect(Send);
            }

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
                    reply = "error\t" + (ex.InnerException ?? ex).Message.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
                }

                Send(parts[0] + "\t" + reply);
            }
        }
        catch (Exception ex)
        {
            // The IDE went away or never listened: the preview works without the agent, only without selection.
            Console.Error.WriteLine("Codalus previewer agent: " + ex.Message);
        }
    }
}
