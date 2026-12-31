using System.Text.Json;
using System.Text.RegularExpressions;

namespace Codalus.Workbench.Tunnels;

/// <summary>
/// Cloudflare's quick tunnels (ADR 0148) through the user's own <c>cloudflared</c>, which needs no account: one process
/// per tunnel, whose JSON log says the public address and when it's connected.
/// </summary>
public static partial class Cloudflared
{
    public const string ProviderId = "cloudflare";

    public const string ToolSetting = "tunnels.cloudflared";

    /// <summary>
    /// The command line of a quick tunnel to <paramref name="local"/>. <paramref name="emptyConfig"/> is an empty file: with
    /// the user's own configuration a quick tunnel follows its ingress rules instead of the address asked for.
    /// </summary>
    public static IReadOnlyList<string> Arguments(Uri local, IReadOnlyList<string> emails, string emptyConfig)
    {
        List<string> arguments = ["tunnel", "--no-autoupdate", "--config", emptyConfig, "--output", "json", "--url", local.GetLeftPart(UriPartial.Authority)];
        if (local is { Scheme: "https", IsLoopback: true })
        {
            // The development certificate is this user's, not one cloudflared trusts; the connection stays on this machine.
            arguments.Add("--no-tls-verify");
        }

        foreach (var email in emails)
        {
            arguments.Add("--allowed-mail");
            arguments.Add(email);
        }

        return arguments;
    }

    /// <summary>The message and level of a line of its JSON log; a line that isn't JSON (a usage error) is a message as it is.</summary>
    public static (string Message, bool IsError) Read(string line)
    {
        if (line.StartsWith('{'))
        {
            try
            {
                using var json = JsonDocument.Parse(line);
                string? Text(string name) => json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                var message = Text("message") ?? string.Empty;
                var isError = Text("level") is "error" or "fatal" or "panic";
                return (isError && Text("error") is { Length: > 0 } error ? (message.Length > 0 ? message + ": " + error : error) : message, isError);
            }
            catch (JsonException)
            {
            }
        }

        return (line, !line.StartsWith("20", StringComparison.Ordinal));
    }

    /// <summary>The public address in a message, or null. The service's own API is on a sibling host, which errors name.</summary>
    public static Uri? PublicUrl(string message) =>
        QuickTunnelUrl().Match(message) is { Success: true } match ? new Uri(match.Value + "/") : null;

    /// <summary>Whether a message says the tunnel is connected. Its name can reach DNS minutes later (<see cref="PublicDns"/>).</summary>
    public static bool IsConnected(string message) => message.StartsWith("Registered tunnel connection", StringComparison.Ordinal);

    [GeneratedRegex(@"https://(?!api\.)[a-z0-9-]+\.trycloudflare\.com(?![\w.-])", RegexOptions.CultureInvariant)]
    private static partial Regex QuickTunnelUrl();
}
