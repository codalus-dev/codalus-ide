using System.Text;

namespace Codalus.Workbench.Aspire;

/// <summary>
/// Where an AppHost's dashboard is (#759): its login URL, read from the resource service's own resource for it, which
/// lists it hidden with its endpoints once it runs, or else from the line the AppHost prints. The browser token is the
/// IDE's when the user sets none (<see cref="TokenVariables"/>), so the login URL is known whether the resource's URL
/// carries it (Aspire 17) or not (Aspire 13), and whatever becomes of the AppHost's output on its way to the IDE.
/// </summary>
public static class AspireDashboard
{
    /// <summary>What the AppHost logs before the login URL.</summary>
    public const string LoginMarker = "Login to the dashboard at ";

    /// <summary>The dashboard's resource (<c>KnownResourceNames.AspireDashboard</c>), its display name; its name has a suffix.</summary>
    public const string ResourceName = "aspire-dashboard";

    /// <summary>The variables the AppHost reads the dashboard's browser token from (Aspire 9 to 17), the first one first.</summary>
    public static IReadOnlyList<string> TokenVariables { get; } = ["ASPIRE_DASHBOARD_FRONTEND_BROWSERTOKEN", "DOTNET_DASHBOARD_FRONTEND_BROWSERTOKEN"];

    /// <summary>The variables that open the dashboard to anyone, without a token.</summary>
    public static IReadOnlyList<string> UnsecuredVariables { get; } = ["ASPIRE_DASHBOARD_UNSECURED_ALLOW_ANONYMOUS", "DOTNET_DASHBOARD_UNSECURED_ALLOW_ANONYMOUS"];

    /// <summary>
    /// The browser token the AppHost's dashboard will use: the one the user sets in <paramref name="environment"/> (the
    /// launch profile's, over the IDE's own environment) or <paramref name="inherited"/>, else a new one, set for the
    /// AppHost; null when the dashboard is unsecured, which takes none.
    /// </summary>
    public static string? PrepareToken(IDictionary<string, string> environment, Func<string, string?> inherited)
    {
        string? Read(string variable) => environment.TryGetValue(variable, out var value) && value.Length > 0 ? value : inherited(variable) is { Length: > 0 } outer ? outer : null;

        if (UnsecuredVariables.Select(Read).FirstOrDefault(v => v is not null) is { } unsecured && bool.TryParse(unsecured, out var anonymous) && anonymous)
        {
            return null;
        }

        var token = TokenVariables.Select(Read).FirstOrDefault(v => v is not null)
            ?? Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        environment[TokenVariables[0]] = token;
        return token;
    }

    /// <summary>
    /// The dashboard's login URL from its resource, once it runs: its <c>https</c> endpoint, else its <c>http</c> one,
    /// with <paramref name="token"/> when the URL doesn't carry one; null for any other resource.
    /// </summary>
    public static string? LoginUrl(AspireResource resource, string? token)
    {
        if (!IsDashboard(resource) || resource.State != "Running")
        {
            return null;
        }

        var url = resource.Urls.FirstOrDefault(u => u.Name == "https") ?? resource.Urls.FirstOrDefault(u => u.Name == "http");
        if (url is null || !Uri.TryCreate(url.Url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        return token is null || uri.AbsolutePath.Equals("/login", StringComparison.OrdinalIgnoreCase)
            ? url.Url
            : uri.GetLeftPart(UriPartial.Authority) + "/login?t=" + Uri.EscapeDataString(token);
    }

    /// <summary>Whether a resource is the AppHost's dashboard.</summary>
    public static bool IsDashboard(AspireResource resource) =>
        resource.DisplayName.Equals(ResourceName, StringComparison.Ordinal)
        || resource.Name.Equals(ResourceName, StringComparison.Ordinal)
        || resource.Name.StartsWith(ResourceName + "-", StringComparison.Ordinal);

    /// <summary>The login URL in a line the AppHost printed (<see cref="LoginMarker"/>), up to the first blank; null without one.</summary>
    public static string? FromLine(string line)
    {
        var at = line.IndexOf(LoginMarker, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var url = line.AsSpan(at + LoginMarker.Length).Trim();
        var end = url.IndexOfAny(' ', '\t');
        url = end < 0 ? url : url[..end];
        return Uri.TryCreate(url.ToString(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? url.ToString() : null;
    }
}

/// <summary>
/// Whole lines from output that comes in pieces (a debugger's output events, cut wherever its reads end): the last,
/// unfinished line is kept for the next piece, up to <see cref="MaxPending"/> characters.
/// </summary>
public sealed class OutputLines
{
    public const int MaxPending = 16 * 1024;

    private readonly StringBuilder _pending = new();

    public IReadOnlyList<string> Append(string text)
    {
        List<string>? lines = null;
        var start = 0;
        for (var i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', start))
        {
            _pending.Append(text, start, i - start);
            (lines ??= []).Add(_pending.ToString().TrimEnd('\r'));
            _pending.Clear();
            start = i + 1;
        }

        _pending.Append(text, start, text.Length - start);
        if (_pending.Length > MaxPending)
        {
            _pending.Remove(0, _pending.Length - MaxPending);
        }

        return lines ?? (IReadOnlyList<string>)[];
    }
}
