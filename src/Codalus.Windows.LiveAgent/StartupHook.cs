using System.Globalization;
using Codalus.Windows.LiveAgent;

/// <summary>
/// The Windows live agent's entry (M72c, ADR 0136): a .NET startup hook (<c>DOTNET_STARTUP_HOOKS</c>) that the IDE adds
/// to a Windows Forms or unpackaged WinUI 3 app it runs on Windows, as it adds Avalonia's, WPF's and MAUI's agents to
/// theirs (ADR 0052, 0072, 0135). With <c>CODALUS_LIVE_AGENT_PORT</c> and <c>_TOKEN</c> it connects back on a thread of
/// its own and serves the Live Visual Tree and the Live Property Explorer; without them, or in a process that is neither
/// kind of app, it does nothing.
/// </summary>
internal static class StartupHook
{
    public const string PortVariable = "CODALUS_LIVE_AGENT_PORT";
    public const string TokenVariable = "CODALUS_LIVE_AGENT_TOKEN";

    public static void Initialize()
    {
        // The Codalus debugger's launcher runs with the program's environment: the variables are the app's.
        if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "codalus-debughost")
        {
            return;
        }

        // Only in an app of either kind: the variables also reach the .NET processes on the app's way (dotnet watch, the
        // builds it runs), which would take the IDE's one connection. They're left for the app.
        var kind = AppKind();
        if (kind is null)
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

        // A background thread that touches the app's elements only on its UI thread, once the app has made them.
        var thread = new Thread(() => AgentLink.Serve(port, token, send => kind == "winui"
            ? new WinUIAgent(send).Handle
            : WinFormsStart(send)))
        {
            IsBackground = true,
            Name = "Codalus live agent",
        };
        thread.Start();
    }

    // Its own method: Windows Forms' types are touched only in a Windows Forms app (a WinUI app has no Windows Forms).
    private static Func<string[], string> WinFormsStart(Action<string> send) => new WinFormsAgent(send).Handle;

    /// <summary>
    /// "winui" when the process has WinUI 3's XAML (the app's Windows App SDK), "winforms" when it has Windows Forms,
    /// else null (a tool on the app's way has neither). WinUI first: a WinUI app may reference Windows Forms too.
    /// </summary>
    internal static string? AppKind()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            if (Type.GetType("Microsoft.UI.Xaml.Application, Microsoft.WinUI", throwOnError: false) is not null)
            {
                return "winui";
            }

            return Type.GetType("System.Windows.Forms.Application, System.Windows.Forms", throwOnError: false) is not null ? "winforms" : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException or TypeLoadException)
        {
            return null;
        }
    }
}
