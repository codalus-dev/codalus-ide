using System.Text.Json;

namespace Codalus.Workbench.Tunnels;

/// <summary>
/// Whether a new public name is in DNS yet, asked of Cloudflare's resolver over HTTPS (its JSON API): a quick tunnel is
/// connected minutes before its name is published at times (cloudflare/cloudflared#1835). The system's own resolver isn't
/// asked, as it would remember that the name doesn't exist, and the browser would then fail for longer.
/// </summary>
public static class PublicDns
{
    private static readonly Lazy<HttpClient> s_client = new(() => new HttpClient { Timeout = TimeSpan.FromSeconds(10) });

    /// <summary>True: it resolves; false: not yet; null: the resolver couldn't be asked (offline, blocked).</summary>
    public static async Task<bool?> ResolvesAsync(string host, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://cloudflare-dns.com/dns-query?type=A&name=" + Uri.EscapeDataString(host));
            request.Headers.Accept.ParseAdd("application/dns-json");
            using var response = await s_client.Value.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? Read(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>Reads an answer: status 0 with a record is a name that resolves, 3 (NXDOMAIN) or no record one that doesn't.</summary>
    public static bool? Read(string json)
    {
        try
        {
            using var answer = JsonDocument.Parse(json);
            return answer.RootElement.ValueKind == JsonValueKind.Object && answer.RootElement.TryGetProperty("Status", out var status) && status.TryGetInt32(out var code)
                ? code switch
                {
                    0 => answer.RootElement.TryGetProperty("Answer", out var records) && records.ValueKind == JsonValueKind.Array && records.GetArrayLength() > 0,
                    3 => false,
                    _ => null, // the resolver's own failure says nothing of the name
                }
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
