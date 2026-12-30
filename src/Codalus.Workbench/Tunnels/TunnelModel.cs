using System.Globalization;

namespace Codalus.Workbench.Tunnels;

/// <summary>
/// A public tunnel the user created for a solution (M102, ADR 0148): its name, the service it goes through and who may
/// open it. It is kept with the solution's state on this machine; nothing connects until it's the active tunnel of a run
/// or a port is exposed through it.
/// </summary>
/// <param name="Emails">Who may open it, by email address or <c>*@domain</c>; empty: anyone with the URL.</param>
public sealed record TunnelDefinition(string Name, IReadOnlyList<string> Emails)
{
    /// <summary>The service: <see cref="Cloudflared.ProviderId"/> or <see cref="Ngrok.ProviderId"/>.</summary>
    public string Provider { get; init; } = Cloudflared.ProviderId;

    /// <summary>
    /// Of several programs started together, the ones that get a tunnel: project paths, compose services and Aspire
    /// resources (<see cref="TunnelTargets.Key"/>), and the groups the user answered for (<see cref="TunnelTargets.Answered"/>).
    /// </summary>
    public IReadOnlyList<string> Services { get; init; } = [];

    /// <summary>Whether the user has said which services of a group (several startup projects, a compose file, an AppHost) get a tunnel.</summary>
    public bool IsAnswered(string group) => Services.Contains(TunnelTargets.Answered(group), StringComparer.OrdinalIgnoreCase);

    /// <summary>Anyone with the URL reaches the program: no sign-in.</summary>
    public bool IsOpenToAnyone => Emails.Count == 0;

    /// <summary>
    /// The addresses of a list typed by the user, separated by commas, semicolons or spaces; the first part that isn't an
    /// address or a <c>*@domain</c> comes back in <paramref name="invalid"/>.
    /// </summary>
    public static IReadOnlyList<string> ParseEmails(string text, out string? invalid)
    {
        var parts = text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        invalid = parts.FirstOrDefault(p => !IsAddress(p));
        return parts;
    }

    private static bool IsAddress(string text)
    {
        var at = text.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at != text.LastIndexOf('@') || text.StartsWith('-') || (text[0] == '*' && at != 1))
        {
            return false;
        }

        var domain = text[(at + 1)..];
        return domain.Contains('.', StringComparison.Ordinal) && Uri.CheckHostName(domain) == UriHostNameType.Dns;
    }
}

/// <summary>A tunnel that is open: what it exposes and the public address it got.</summary>
/// <param name="Name">What's behind it: the project, or the port typed.</param>
/// <param name="Local">The local address it leads to (scheme, host and port).</param>
public sealed record OpenTunnel(string Id, TunnelDefinition Definition, string Name, Uri Local, Uri Public)
{
    /// <summary>The project, compose service or Aspire resource (its key) it was opened for; null for a port typed in the Tunnels window.</summary>
    public string? Project { get; init; }

    /// <summary><paramref name="page"/> of the local address at the public one; null when it's another address's page.</summary>
    public Uri? Map(Uri page) =>
        page.IsLoopback && page.Port == Local.Port && page.Scheme == Local.Scheme
            ? new Uri(Public, page.PathAndQuery + page.Fragment)
            : null;
}

/// <summary>A tunnel that ended by itself, with the tool's last words.</summary>
public sealed class TunnelEndedEventArgs(OpenTunnel tunnel, string message) : EventArgs
{
    public OpenTunnel Tunnel { get; } = tunnel;

    public string Message { get; } = message;
}

/// <summary>A tunnel that couldn't be opened, in the tool's own words. <see cref="ToolMissing"/>: the tool isn't installed.</summary>
public sealed class TunnelException(string message, Exception? inner = null) : Exception(message, inner)
{
    public bool ToolMissing { get; init; }

    /// <summary>The service refuses the installed version of the tool, which can update itself.</summary>
    public bool ToolOutdated { get; init; }
}

/// <summary>What a run and its programs' variables need of the local addresses.</summary>
public static class TunnelAddresses
{
    /// <summary>The tunnel's URL in the program it leads to.</summary>
    public const string Variable = "CODALUS_TUNNEL_URL";

    /// <summary>The same under the name the classic IDE gives it, which existing projects read.</summary>
    public const string ClassicVariable = "VS_TUNNEL_URL";

    /// <summary>
    /// The address of a program's list (<c>ASPNETCORE_URLS</c>, separated by semicolons) a tunnel leads to: the HTTPS one
    /// when there is one, as HTTP is usually redirected to its port, which a visitor can't reach. Any-address hosts
    /// (<c>*</c>, <c>+</c>, <c>0.0.0.0</c>) are reached at <c>localhost</c>; another machine's address, or a port the
    /// system picks (<c>0</c>), is none.
    /// </summary>
    public static Uri? Choose(string? urls)
    {
        Uri? first = null;
        foreach (var part in (urls ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var text = part.Replace("://*", "://localhost", StringComparison.Ordinal).Replace("://+", "://localhost", StringComparison.Ordinal)
                .Replace("://0.0.0.0", "://localhost", StringComparison.Ordinal).Replace("://[::]", "://localhost", StringComparison.Ordinal);
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !uri.IsLoopback || uri.Port <= 0)
            {
                continue;
            }

            var root = new Uri(uri.GetLeftPart(UriPartial.Authority));
            if (root.Scheme == "https")
            {
                return root;
            }

            first ??= root;
        }

        return first;
    }

    /// <summary>
    /// Whether an address's port is one the system hands out (32768 and up) rather than one the user chose: once what
    /// listened there ends, any other program may get it, so a tunnel to it must not stay open.
    /// </summary>
    public static bool IsHandedOut(Uri local) => local.Port >= 32768;

    /// <summary>A port typed by the user (<c>8080</c>, <c>localhost:8080</c> or <c>https://localhost:8443</c>), or null: only this machine's.</summary>
    public static Uri? Parse(string text)
    {
        text = text.Trim();
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            return port is > 0 and <= 65535 ? new Uri("http://localhost:" + port.ToString(CultureInfo.InvariantCulture)) : null;
        }

        return Choose(text.Contains("://", StringComparison.Ordinal) ? text : "http://" + text);
    }

    /// <summary>
    /// A program's variables: its own tunnel's URL, and those of the programs started before it, by project name (what
    /// isn't a letter or a digit becomes <c>_</c>).
    /// </summary>
    public static IReadOnlyDictionary<string, string> Variables(OpenTunnel? own, IEnumerable<OpenTunnel> before)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var tunnel in before)
        {
            var suffix = "_" + string.Concat(tunnel.Name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_'));
            variables[Variable + suffix] = tunnel.Public.ToString();
            variables[ClassicVariable + suffix] = tunnel.Public.ToString();
        }

        if (own is not null)
        {
            variables[Variable] = own.Public.ToString();
            variables[ClassicVariable] = own.Public.ToString();
        }

        return variables;
    }
}
