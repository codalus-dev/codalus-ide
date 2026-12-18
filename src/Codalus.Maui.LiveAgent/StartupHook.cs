using System.Globalization;
using Codalus.Maui.LiveAgent;

/// <summary>
/// The MAUI live agent's entry (M72b, ADR 0135): a .NET startup hook (<c>DOTNET_STARTUP_HOOKS</c>) that the IDE adds to
/// a MAUI app it runs, as it adds Avalonia's and WPF's agents to theirs (ADR 0052, 0072). With
/// <c>CODALUS_LIVE_AGENT_PORT</c> and <c>_TOKEN</c> it connects back on a thread of its own and serves the Live Visual
/// Tree, the Live Property Explorer and XAML Hot Reload (<see cref="LiveAgent"/>); without them it does nothing. Only
/// apps that run as a process on this machine get it: the Windows target, unpackaged, and MAUI on Avalonia's backend.
/// TODO(issue): apps on Android, iOS and Mac Catalyst devices, simulators and paired machines, over the device's debugger
/// connection (ADR 0115-0117), and packaged Windows apps.
/// </summary>
internal static class StartupHook
{
    public const string PortVariable = "CODALUS_LIVE_AGENT_PORT";
    public const string TokenVariable = "CODALUS_LIVE_AGENT_TOKEN";

    /// <summary>MAUI's failed bindings are reported only with its diagnostics on (a feature switch, read once).</summary>
    public const string DiagnosticsSwitch = "Microsoft.Maui.RuntimeFeature.EnableMauiDiagnostics";

    public static void Initialize()
    {
        // The Codalus debugger's launcher runs with the program's environment: the variables are the app's.
        if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "codalus-debughost")
        {
            return;
        }

        // Only in a MAUI app: the variables also reach the .NET processes on the app's way (dotnet watch, the builds it
        // runs), which would take the IDE's one connection. They're left for the app.
        if (!IsMauiApp())
        {
            return;
        }

        if (!int.TryParse(Environment.GetEnvironmentVariable(PortVariable), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) || port <= 0)
        {
            return;
        }

        var token = Environment.GetEnvironmentVariable(TokenVariable) ?? string.Empty;
        Environment.SetEnvironmentVariable(PortVariable, null);
        Environment.SetEnvironmentVariable(TokenVariable, null);
        var self = Path.GetFileName(typeof(StartupHook).Assembly.Location);
        if (self.Length > 0)
        {
            var others = (Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS") ?? string.Empty)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(h => !string.Equals(Path.GetFileName(h.Trim()), self, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(h.Trim(), Path.GetFileNameWithoutExtension(self), StringComparison.OrdinalIgnoreCase))
                .ToArray();
            Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS", others.Length == 0 ? null : string.Join(Path.PathSeparator, others));
        }

        // Before MAUI reads it: its binding failures are what the Error List shows (XAML0100).
        AppContext.SetSwitch(DiagnosticsSwitch, true);
        MauiBindings.Install(null);

        // A background thread that touches MAUI's elements only on the app's dispatcher, once the app has made them.
        var thread = new Thread(() => AgentLink.Serve(port, token, send =>
        {
            MauiBindings.Install(send);
            return new LiveAgent(send).Handle;
        }))
        {
            IsBackground = true,
            Name = "Codalus MAUI live agent",
        };
        thread.Start();
    }

    /// <summary>Whether this process is a MAUI app: it has MAUI's controls (a tool on the app's way doesn't).</summary>
    internal static bool IsMauiApp() =>
        Type.GetType("Microsoft.Maui.Controls.Application, Microsoft.Maui.Controls", throwOnError: false) is not null;
}
