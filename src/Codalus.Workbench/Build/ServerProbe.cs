using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Codalus.Workbench.Build;

/// <summary>
/// Waits until a web app accepts connections at its launch profile's address, for programs whose output the IDE can't
/// read (a console window of their own) or that don't log "Now listening on": the browser opens when the server is up.
/// </summary>
public static class ServerProbe
{
    /// <summary>
    /// True once <paramref name="url"/>'s host and port accept a connection; false when <paramref name="timeout"/> passes
    /// or <paramref name="running"/> turns false first.
    /// </summary>
    public static async Task<bool> WaitUntilListeningAsync(Uri url, TimeSpan timeout, Func<bool> running, CancellationToken cancellationToken)
    {
        var host = url.Host is "*" or "+" or "0.0.0.0" or "[::]" or "" ? "localhost" : url.Host;
        var started = Stopwatch.StartNew();
        while (started.Elapsed < timeout && running())
        {
            foreach (var address in await AddressesAsync(host, cancellationToken).ConfigureAwait(false))
            {
                if (await AcceptsAsync(address, url.Port, cancellationToken).ConfigureAwait(false))
                {
                    return true;
                }
            }

            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        return false;
    }

    /// <summary>
    /// Each address of the host, tried in turn (#709): on Windows <c>localhost</c> is <c>::1</c> first, and a refused
    /// connection there takes about two seconds (Windows tries again before it gives up), so one connect to the name, cut
    /// at half a second, never reached <c>127.0.0.1</c>, where a server listening on IPv4 alone answers (Windows CI, run
    /// 48419286153).
    /// </summary>
    private static async Task<IPAddress[]> AddressesAsync(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal))
        {
            return [literal];
        }

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
            return host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && addresses.Length == 0 ? [IPAddress.Loopback, IPAddress.IPv6Loopback] : addresses;
        }
        catch (SocketException)
        {
            return host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? [IPAddress.Loopback, IPAddress.IPv6Loopback] : [];
        }
    }

    private static async Task<bool> AcceptsAsync(IPAddress address, int port, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new TcpClient(address.AddressFamily);
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(TimeSpan.FromMilliseconds(500));
            await client.ConnectAsync(address, port, attempt.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
