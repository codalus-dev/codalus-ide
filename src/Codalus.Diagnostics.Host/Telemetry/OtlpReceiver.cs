using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using Codalus.Diagnostics.Protocol;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Codalus.Diagnostics.Host.Telemetry;

/// <summary>
/// Receives OpenTelemetry from the apps the IDE runs (M80, ADR 0166): OTLP over gRPC and over HTTP with protobuf, on one
/// address of this machine only, so that an app's own choice of protocol works. Kestrel can't serve HTTP/2 and HTTP/1.1
/// on one port without TLS, so it serves each on a port of its own, and the address given out passes a connection on to
/// the one its first bytes ask for.
/// </summary>
internal sealed class OtlpReceiver : IAsyncDisposable
{
    /// <summary>The largest request read, unpacked too: .NET's exporter sends 512 items at a time.</summary>
    public const int MaxRequestBytes = 64 * 1024 * 1024;

    private static readonly TimeSpan s_notifyInterval = TimeSpan.FromMilliseconds(300);

    private readonly string _session;
    private readonly Func<TelemetryChanged, Task> _changed;
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly WebApplication _app;
    private Task _accept = Task.CompletedTask;
    private Task _notify = Task.CompletedTask;
    private int _httpPort;
    private int _grpcPort;

    public OtlpReceiver(TelemetryStartParams parameters, Func<TelemetryChanged, Task> changed)
    {
        _session = parameters.Session;
        _changed = changed;
        Store = new TelemetryStore(Math.Max(1, parameters.MaxItems), Math.Max(1024 * 1024, parameters.MaxBytes));
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore();
        builder.Services.AddRoutingCore();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Limits.MaxRequestBodySize = MaxRequestBytes;
            o.Listen(IPAddress.Loopback, 0, l => l.Protocols = HttpProtocols.Http1);
            o.Listen(IPAddress.Loopback, 0, l => l.Protocols = HttpProtocols.Http2);
        });
        _app = builder.Build();
        _app.Run(HandleAsync);
    }

    public TelemetryStore Store { get; }

    public string Endpoint { get; private set; } = string.Empty;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _app.StartAsync(cancellationToken).ConfigureAwait(false);
        var ports = _app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.Select(a => new Uri(a).Port).ToList();
        (_httpPort, _grpcPort) = (ports[0], ports[1]);
        _listener.Start();
        Endpoint = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
        _accept = Task.Run(AcceptAsync, CancellationToken.None);
        _notify = Task.Run(NotifyAsync, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Dispose();
        await Task.WhenAll(_accept, _notify).ConfigureAwait(false);
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        {
            // Past the limit Kestrel aborts the connections an exporter keeps open.
            await _app.StopAsync(limit.Token).ConfigureAwait(false);
        }

        await _app.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                _ = PassOnAsync(client);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // The client left before it was accepted.
            }
        }
    }

    /// <summary>HTTP/2 without TLS starts with "PRI * HTTP/2.0"; no HTTP/1.1 method starts with "PR" and an I.</summary>
    private async Task PassOnAsync(TcpClient client)
    {
        using var from = client;
        try
        {
            var first = new byte[3];
            var stream = from.GetStream();
            await stream.ReadExactlyAsync(first, _stop.Token).ConfigureAwait(false);
            using var to = new TcpClient();
            await to.ConnectAsync(IPAddress.Loopback, first.AsSpan().SequenceEqual("PRI"u8) ? _grpcPort : _httpPort, _stop.Token).ConfigureAwait(false);
            from.NoDelay = to.NoDelay = true;
            var target = to.GetStream();
            await target.WriteAsync(first, _stop.Token).ConfigureAwait(false);
            await Task.WhenAll(CopyAsync(from, to), CopyAsync(to, from)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // Either side closed the connection, or the receiver stopped.
        }
    }

    private async Task CopyAsync(TcpClient from, TcpClient to)
    {
        await from.GetStream().CopyToAsync(to.GetStream(), _stop.Token).ConfigureAwait(false);
        to.Client.Shutdown(SocketShutdown.Send);
    }

    private async Task NotifyAsync()
    {
        long told = 0;
        try
        {
            using var timer = new PeriodicTimer(s_notifyInterval);
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
            {
                if (Store.Revision != told)
                {
                    var summary = Store.Summary(_session);
                    told = summary.Revision;
                    await _changed(summary).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException or InvalidOperationException)
        {
            // The receiver stopped, or the shell is gone.
        }
    }

    private async Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        var isGrpc = request.ContentType?.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) == true;
        Action<ReadOnlySpan<byte>>? add = request.Path.Value switch
        {
            "/v1/traces" or "/opentelemetry.proto.collector.trace.v1.TraceService/Export" => data => Store.Add(OtlpMessages.ReadTraces(data)),
            "/v1/logs" or "/opentelemetry.proto.collector.logs.v1.LogsService/Export" => data => Store.Add(OtlpMessages.ReadLogs(data)),
            "/v1/metrics" or "/opentelemetry.proto.collector.metrics.v1.MetricsService/Export" => data => Store.Add(OtlpMessages.ReadMetrics(data)),
            _ => null,
        };
        if (isGrpc)
        {
            await HandleGrpcAsync(context, add).ConfigureAwait(false);
            return;
        }

        if (add is null || !HttpMethods.IsPost(request.Method))
        {
            context.Response.StatusCode = add is null ? StatusCodes.Status404NotFound : StatusCodes.Status405MethodNotAllowed;
            return;
        }

        if (request.ContentType?.StartsWith("application/x-protobuf", StringComparison.OrdinalIgnoreCase) != true)
        {
            // OTLP over HTTP with JSON: no .NET exporter sends it.
            context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            return;
        }

        try
        {
            var body = await ReadAsync(request.Body, context.RequestAborted).ConfigureAwait(false);
            var isPacked = string.Equals(request.Headers.ContentEncoding, "gzip", StringComparison.OrdinalIgnoreCase);
            add(isPacked ? await UnpackAsync(body, context.RequestAborted).ConfigureAwait(false) : body);
            context.Response.ContentType = "application/x-protobuf";
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
        }
    }

    /// <summary>A unary gRPC call: one message after five bytes (packed or not, its length), and the status in the trailers.</summary>
    private static async Task HandleGrpcAsync(HttpContext context, Action<ReadOnlySpan<byte>>? add)
    {
        const int Ok = 0;
        const int InvalidArgument = 3;
        const int Unimplemented = 12;
        var status = Ok;
        context.Response.ContentType = "application/grpc";
        if (add is null)
        {
            status = Unimplemented;
        }
        else
        {
            try
            {
                var body = await ReadAsync(context.Request.Body, context.RequestAborted).ConfigureAwait(false);
                if (body.Length < 5 || BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(1)) != body.Length - 5)
                {
                    throw new FormatException("The gRPC message isn't complete.");
                }

                var message = body[5..];
                add(body[0] == 1 ? await UnpackAsync(message, context.RequestAborted).ConfigureAwait(false) : message);
                // An empty Export…ServiceResponse: everything was taken.
                await context.Response.Body.WriteAsync(new byte[5], context.RequestAborted).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FormatException or InvalidDataException)
            {
                status = InvalidArgument;
            }
        }

        context.Response.AppendTrailer("grpc-status", status.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static async Task<byte[]> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var all = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (all.Length + read > MaxRequestBytes)
                {
                    throw new InvalidDataException("The request is too large.");
                }

                all.Write(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return all.ToArray();
    }

    private static async Task<byte[]> UnpackAsync(byte[] packed, CancellationToken cancellationToken)
    {
        using var source = new MemoryStream(packed);
        var stream = new GZipStream(source, CompressionMode.Decompress);
        await using (stream.ConfigureAwait(false))
        {
            return await ReadAsync(stream, cancellationToken).ConfigureAwait(false);
        }
    }
}
