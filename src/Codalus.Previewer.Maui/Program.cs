namespace Codalus.Previewer.Maui;

/// <summary>
/// The .NET MAUI previewer's designer host (M72a, ADR 0134). The IDE starts it on its own runtime files, not the app's
/// (a MAUI app's own output is for Android, iOS, Mac Catalyst or Windows):
/// <c>dotnet exec codalus-mauipreviewer.dll --transport tcp-bson://127.0.0.1:port/ --session-id id --method avalonia-remote [Views.dll]</c>.
/// It connects back, speaks Avalonia's remote protocol (XAML in, frames out) and serves the previewer agent's commands
/// on the agent port it finds in <c>CODALUS_PREVIEW_AGENT_PORT</c>. The assembly is optional: without one, the XAML
/// may use MAUI's own types only.
/// </summary>
internal static class Program
{
    public static int Main(string[] args)
    {
        string? transport = null;
        string? sessionId = null;
        string? app = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--transport" when i + 1 < args.Length:
                    transport = args[++i];
                    break;
                case "--session-id" when i + 1 < args.Length:
                    sessionId = args[++i];
                    break;
                case "--method" when i + 1 < args.Length:
                    i++;
                    break;
                default:
                    if (!args[i].StartsWith("--", StringComparison.Ordinal) && args[i].Length > 0)
                    {
                        app = args[i];
                    }

                    break;
            }
        }

        if (transport is null || !Uri.TryCreate(transport, UriKind.Absolute, out var uri) || uri.Port <= 0)
        {
            Console.Error.WriteLine("usage: codalus-mauipreviewer --transport tcp-bson://127.0.0.1:<port>/ --session-id <id> [<views.dll>]");
            return 2;
        }

        return new MauiDesigner(app is null ? null : Path.GetFullPath(app)).Run(uri.Host, uri.Port, sessionId);
    }
}
