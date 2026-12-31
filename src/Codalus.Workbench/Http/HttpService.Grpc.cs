using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Codalus.Workbench.Grpc;
using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Http;

/// <summary>
/// gRPC requests in <c>.http</c> files (M83, ADR 0167): <c>GRPC https://host/package.Service/Method</c>, metadata as
/// headers, and the messages as JSON, one after the other for a method that takes a stream. The service's description
/// comes from the solution's <c>.proto</c> files, else from the server's reflection.
/// </summary>
public sealed partial class HttpService
{
    /// <summary>How many of a stream's messages are kept: the latest.</summary>
    private const int MessageLimit = 1000;

    private static readonly TimeSpan s_progress = TimeSpan.FromMilliseconds(100);
    private static readonly JsonReaderOptions s_messages = new() { AllowMultipleValues = true, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private static readonly GrpcResult s_running = new(0, string.Empty, [], []);

    private readonly HttpClient _grpcClient;
    private readonly Dictionary<Guid, CancellationTokenSource> _calls = [];

    /// <summary>The solution's gRPC services; null when there is no solution to ask.</summary>
    public GrpcSchemas? Schemas { get; set; }

    /// <summary>Ends a running gRPC call; what it received stays.</summary>
    public void Cancel(Guid exchange)
    {
        lock (_gate)
        {
            _calls.GetValueOrDefault(exchange)?.Cancel();
        }
    }

    private void CancelAll()
    {
        lock (_gate)
        {
            foreach (var call in _calls.Values)
            {
                call.Cancel();
            }
        }
    }

    /// <summary>The services a server says it has, through its reflection; null when it has none.</summary>
    public Task<ProtoSchema?> ReflectAsync(Uri address, string service, CancellationToken cancellationToken) => GrpcClient.ReflectAsync(_grpcClient, address, [], service, cancellationToken);

    private async Task<HttpExchange> SendGrpcAsync(HttpRequestBlock block, string file, HttpSentRequest sent, CancellationToken cancellationToken)
    {
        var exchange = new HttpExchange(block.Name, file, block.RequestLine, sent, new HttpResponseInfo(0, null, "gRPC", [], string.Empty, 0, "application/json") { Grpc = s_running }, null, TimeSpan.Zero, DateTimeOffset.Now) { IsRunning = true };
        var stopwatch = Stopwatch.StartNew();
        Func<GrpcResult, HttpExchange>? end = null;
        HttpExchange Failed(string error) => Record(exchange with { Response = null, Error = error, Elapsed = stopwatch.Elapsed, IsRunning = false });

        if (!Uri.TryCreate(sent.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.AbsolutePath.Trim('/').Split('/') is not [{ Length: > 0 } service, { Length: > 0 } method])
        {
            return Failed(Localizer.Format("msg.grpc.badUrl", "'{0}' isn't a gRPC method's URL. Write it as https://host:port/package.Service/Method.", sent.Url));
        }

        using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_gate)
        {
            _calls[exchange.Id] = ending;
        }

        try
        {
            Record(exchange);
            var address = new Uri(uri.GetLeftPart(UriPartial.Authority));
            var metadata = sent.Headers.Where(h => !IsCallHeader(h.Key)).ToList();
            TimeSpan? deadline = null;
            if (sent.Headers.FirstOrDefault(h => h.Key.Equals("grpc-timeout", StringComparison.OrdinalIgnoreCase)) is { Value: { } timeout })
            {
                deadline = Deadline(timeout);
                if (deadline is null)
                {
                    return Failed(Localizer.Format("msg.grpc.badTimeout", "grpc-timeout is a number and a unit, such as 5S or 500m; '{0}' isn't.", timeout));
                }
            }

            var (description, errors) = Schemas is { } schemas ? await schemas.FindAsync(file, service, ending.Token).ConfigureAwait(false) : (null, []);
            if (description is null && await GrpcClient.ReflectAsync(_grpcClient, address, metadata, service, ending.Token).ConfigureAwait(false) is { } reflected)
            {
                description = new GrpcDescription(reflected, reflected.Services[service]);
            }

            if (description is null)
            {
                return Failed(Localizer.Format("msg.grpc.unknownService", "Nothing describes the service {0}: no .proto file of the solution has it, and the server's reflection doesn't either.", service)
                              + (errors.Count > 0 ? "\n" + string.Join('\n', errors) : string.Empty));
            }

            if (description.Service.Methods.FirstOrDefault(m => m.Name == method) is not { } described)
            {
                return Failed(Localizer.Format("msg.grpc.unknownMethod", "{0} has no method {1}. It has: {2}.", service, method, string.Join(", ", description.Service.Methods.Select(m => m.Name))));
            }

            var json = new ProtoJson(description.Schema);
            var requests = Messages(json, described, sent.Body);
            if (!described.ClientStreaming && requests.Count != 1)
            {
                return Failed(Localizer.Format("msg.grpc.oneMessage", "{0} takes one message, and the request has {1}.", method, requests.Count));
            }

            var received = new Queue<string>();
            var (count, size) = (0, 0L);
            var shown = TimeSpan.Zero;
            HttpExchange Now(GrpcResult result, bool running) => exchange with
            {
                Response = exchange.Response! with
                {
                    StatusCode = result.Code, ReasonPhrase = result.Message, Headers = result.Headers, Grpc = result, Messages = count, Size = size,
                    Body = described.ServerStreaming ? "[" + (received.Count == 0 ? string.Empty : "\n" + string.Join(",\n", received) + "\n") + "]" : received.LastOrDefault() ?? string.Empty,
                },
                Elapsed = stopwatch.Elapsed,
                IsRunning = running,
            };

            end = result => Record(Now(result, running: false));
            var ended = await GrpcClient.CallAsync(_grpcClient, address, $"{service}/{method}", metadata, Requests(requests), message =>
            {
                received.Enqueue(json.Decode(described.Output, message));
                (count, size) = (count + 1, size + message.Length);
                if (received.Count > MessageLimit)
                {
                    received.Dequeue();
                }

                if (count == 1 || stopwatch.Elapsed - shown > s_progress)
                {
                    shown = stopwatch.Elapsed;
                    Record(Now(s_running, running: true));
                }

                return ValueTask.CompletedTask;
            }, deadline, ending.Token).ConfigureAwait(false);
            return end(ended);
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user: what came stays.
            var stopped = Localizer.Get("msg.grpc.stopped", "You stopped the call.");
            return end?.Invoke(new GrpcResult(1, stopped, [], [])) ?? Failed(stopped);
        }
        catch (JsonException ex)
        {
            // The parser's words without the position it adds, which counts from 0.
            var words = ex.Message.IndexOf(" LineNumber:", StringComparison.Ordinal) is > 0 and var position ? ex.Message[..position] : ex.Message;
            return Failed(Localizer.Format("msg.grpc.badJson", "The message isn't valid JSON (its line {0}): {1}", (ex.LineNumber ?? 0) + 1, words));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or FormatException or UriFormatException)
        {
            return Failed(ex is HttpRequestException { HttpRequestError: HttpRequestError.VersionNegotiationError or HttpRequestError.HttpProtocolError or HttpRequestError.ExtendedConnectNotSupported } or HttpRequestException { InnerException: IOException } && uri.Scheme == "http"
                ? Localizer.Format("msg.grpc.noHttp2", "{0} The address is http: without TLS, a gRPC server has to speak HTTP/2 only on its port. Use the https address, or set the endpoint's protocols to Http2.", ex.Message)
                : ex.Message);
        }
        finally
        {
            lock (_gate)
            {
                _calls.Remove(exchange.Id);
            }
        }
    }

    /// <summary>Headers of gRPC's own, which the call sets itself.</summary>
    private static bool IsCallHeader(string name) => name.Equals("grpc-timeout", StringComparison.OrdinalIgnoreCase) || name.Equals("content-type", StringComparison.OrdinalIgnoreCase)
        || name.Equals("te", StringComparison.OrdinalIgnoreCase) || name.Equals("accept", StringComparison.OrdinalIgnoreCase);

    /// <summary>gRPC's own way to write a time: up to eight digits and H, M, S, m (milliseconds), u or n.</summary>
    internal static TimeSpan? Deadline(string text)
    {
        text = text.Trim();
        if (text.Length < 2 || !long.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var amount) || amount is 0 or > 99_999_999)
        {
            return null;
        }

        return text[^1] switch
        {
            'H' => TimeSpan.FromHours(amount),
            'M' => TimeSpan.FromMinutes(amount),
            'S' or 's' => TimeSpan.FromSeconds(amount),
            'm' => TimeSpan.FromMilliseconds(amount),
            'u' => TimeSpan.FromMicroseconds(amount),
            'n' => TimeSpan.FromMicroseconds(amount / 1000.0),
            _ => null,
        };
    }

    /// <summary>The body's JSON values, one after the other, as messages; no body is an empty message, or none for a stream.</summary>
    private static List<byte[]> Messages(ProtoJson json, ProtoMethod method, string? body)
    {
        // Some editors' files put === between the messages of a stream.
        var text = string.Join('\n', (body ?? string.Empty).Split('\n').Select(l => l.TrimStart().StartsWith("===", StringComparison.Ordinal) ? string.Empty : l));
        var messages = new List<byte[]>();
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), s_messages);
        if (text.Trim().Length > 0)
        {
            while (reader.Read())
            {
                messages.Add(json.Encode(method.Input, JsonElement.ParseValue(ref reader)));
            }
        }

        if (messages.Count == 0 && !method.ClientStreaming)
        {
            messages.Add([]);
        }

        return messages;
    }

    private static async IAsyncEnumerable<byte[]> Requests(List<byte[]> messages)
    {
        foreach (var message in messages)
        {
            yield return message;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }
}
