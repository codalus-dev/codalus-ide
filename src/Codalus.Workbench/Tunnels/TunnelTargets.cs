using System.Globalization;
using System.Text.RegularExpressions;
using Codalus.Workbench.Aspire;

namespace Codalus.Workbench.Tunnels;

/// <summary>
/// A service a run starts beside others that a tunnel can lead to (M102b, ADR 0148): a compose service or an Aspire
/// resource, known once it runs and its port with it.
/// </summary>
/// <param name="Key">What the solution's state remembers it by (<see cref="TunnelTargets.Key"/>).</param>
/// <param name="Name">Its name for the user.</param>
/// <param name="Local">The address on this machine it answers at.</param>
public sealed record TunnelTarget(string Key, string Name, Uri Local);

/// <summary>The services of a compose app and of an Aspire AppHost that a tunnel can lead to, from what the engine and the AppHost say.</summary>
public static partial class TunnelTargets
{
    /// <summary>The group of several startup projects, whose keys are the projects' paths.</summary>
    public const string StartupGroup = "startup";

    /// <summary>A service's key: the file that starts it (its group: the compose file, the AppHost's project) and its name.</summary>
    public static string Key(string group, string name) => group + "#" + name;

    /// <summary>Among the keys ticked, that the user has answered for a group: without it, its services are asked about.</summary>
    public static string Answered(string group) => group + "#";

    /// <summary>
    /// A compose service's published ports, from the engine's list (<c>127.0.0.1:32768-&gt;8080/tcp, [::]:5000-&gt;80/tcp</c>):
    /// each once, those this machine reaches at <c>localhost</c>. One port goes by the service's name alone.
    /// </summary>
    public static IReadOnlyList<TunnelTarget> Compose(string file, string service, string ports)
    {
        var published = new List<(int Host, int Container)>();
        foreach (var part in ports.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (PublishedPort().Match(part) is { Success: true } match
                && match.Groups["ip"].Value.Trim('[', ']') is "" or "0.0.0.0" or "::" or "127.0.0.1" or "::1"
                && int.TryParse(match.Groups["host"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var host)
                && int.TryParse(match.Groups["container"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var container)
                && published.All(p => p.Container != container))
            {
                published.Add((host, container));
            }
        }

        return [.. published.Select(p =>
        {
            var name = published.Count == 1 ? service : string.Create(CultureInfo.InvariantCulture, $"{service}:{p.Container}");
            return new TunnelTarget(Key(file, name), name, new Uri(string.Create(CultureInfo.InvariantCulture, $"{(p.Container is 443 or 8443 ? "https" : "http")}://localhost:{p.Host}")));
        })];
    }

    /// <summary>
    /// An Aspire resource's web endpoint, HTTPS first; null for one that doesn't run, has none, or is the dashboard, which
    /// shows every resource's settings and logs.
    /// </summary>
    public static TunnelTarget? Aspire(string appHost, AspireResource resource)
    {
        if (AspireDashboard.IsDashboard(resource) || resource.IsHidden || resource.State != "Running")
        {
            return null;
        }

        var urls = resource.Urls.Where(u => !u.IsInternal)
            .Select(u => Uri.TryCreate(u.Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? OnThisMachine(uri!) : null);
        return TunnelAddresses.Choose(string.Join(';', urls.OfType<Uri>().Select(u => u.GetLeftPart(UriPartial.Authority)))) is { } local
            ? new TunnelTarget(Key(appHost, resource.DisplayName), resource.DisplayName, local)
            : null;
    }

    /// <summary>Aspire's <c>api.dev.localhost</c> names are this machine too, which not every resolver knows.</summary>
    private static Uri OnThisMachine(Uri uri) =>
        uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ? new UriBuilder(uri) { Host = "localhost" }.Uri : uri;

    [GeneratedRegex(@"^(?:(?<ip>\S*):)?(?<host>\d+)->(?<container>\d+)/tcp$")]
    private static partial Regex PublishedPort();
}
