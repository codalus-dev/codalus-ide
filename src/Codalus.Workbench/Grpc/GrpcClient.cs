using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using Codalus.Protobuf;
using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Grpc;

/// <summary>How a call ended: gRPC's status code and message, with the headers the server sent before and after its messages.</summary>
public sealed record GrpcResult(int Code, string Message, IReadOnlyList<KeyValuePair<string, string>> Headers, IReadOnlyList<KeyValuePair<string, string>> Trailers)
{
    private static readonly string[] s_names =
    [
        "OK", "CANCELLED", "UNKNOWN", "INVALID_ARGUMENT", "DEADLINE_EXCEEDED", "NOT_FOUND", "ALREADY_EXISTS", "PERMISSION_DENIED", "RESOURCE_EXHAUSTED",
        "FAILED_PRECONDITION", "ABORTED", "OUT_OF_RANGE", "UNIMPLEMENTED", "INTERNAL", "UNAVAILABLE", "DATA_LOSS", "UNAUTHENTICATED",
    ];

    public bool IsSuccess => Code == 0;

    /// <summary>The code's name in gRPC's own words (<c>NOT_FOUND</c>).</summary>
    public string CodeName => Code >= 0 && Code < s_names.Length ? s_names[Code] : Code.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Calls gRPC methods with messages as bytes (M83, ADR 0167): gRPC's framing over <see cref="HttpClient"/>'s HTTP/2, for
/// all four kinds of call, with no generated code. Messages are sent and received at the same time.
/// </summary>
public static class GrpcClient
{
    /// <summary>The largest message taken, so that a wrong address can't fill the memory.</summary>
    private const int MaxMessage = 64 * 1024 * 1024;

    /// <summary>
    /// Calls <paramref name="path"/> (<c>package.Service/Method</c>) at <paramref name="address"/> and hands each message
    /// to <paramref name="received"/> as it comes. Returns when the server ended the call. A server that can't be reached,
    /// or doesn't speak gRPC, throws <see cref="HttpRequestException"/>.
    /// </summary>
    public static async Task<GrpcResult> CallAsync(
        HttpClient client,
        Uri address,
        string path,
        IEnumerable<KeyValuePair<string, string>> metadata,
        IAsyncEnumerable<byte[]> messages,
        Func<byte[], ValueTask> received,
        TimeSpan? deadline,
        CancellationToken cancellationToken)
    {
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(address, "/" + path.TrimStart('/')))
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new Messages(messages, ending.Token),
        };
        request.Headers.TryAddWithoutValidation("te", "trailers");
        request.Headers.TryAddWithoutValidation("grpc-accept-encoding", "identity,gzip");
        if (deadline is { } limit)
        {
            request.Headers.TryAddWithoutValidation("grpc-timeout", string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (long)limit.TotalMilliseconds)}m"));
            ending.CancelAfter(limit);
        }

        foreach (var (name, value) in metadata)
        {
            request.Headers.TryAddWithoutValidation(name.ToLowerInvariant(), value);
        }

        IReadOnlyList<KeyValuePair<string, string>> headers = [];
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ending.Token).ConfigureAwait(false);
            headers = Pairs(response.Headers, response.Content.Headers);
            var status = Header(response.Headers, "grpc-status");
            if (status is null && (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType?.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) != true))
            {
                throw new HttpRequestException(Localizer.Format("msg.grpc.notGrpc", "The server at {0} doesn't answer gRPC (HTTP {1}).", address, (int)response.StatusCode));
            }

            if (status is null)
            {
                var encoding = Header(response.Headers, "grpc-encoding");
                await using var stream = await response.Content.ReadAsStreamAsync(ending.Token).ConfigureAwait(false);
                while (await ReadAsync(stream, encoding, ending.Token).ConfigureAwait(false) is { } message)
                {
                    await received(message).ConfigureAwait(false);
                }
            }

            // A call without messages may end with its headers alone.
            var last = status is null ? response.TrailingHeaders : response.Headers;
            status ??= Header(last, "grpc-status");
            return int.TryParse(status, CultureInfo.InvariantCulture, out var code)
                ? new GrpcResult(code, Uri.UnescapeDataString(Header(last, "grpc-message") ?? string.Empty), headers, Pairs(response.TrailingHeaders))
                : new GrpcResult(2, Localizer.Get("msg.grpc.noStatus", "The server ended the call without a status."), headers, Pairs(response.TrailingHeaders));
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or HttpRequestException && ending.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return new GrpcResult(4, Localizer.Format("msg.grpc.deadline", "The call took longer than its deadline of {0} s.", deadline?.TotalSeconds ?? 0), headers, []);
        }
        finally
        {
            // The server may end a call before it took every message.
            await ending.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The next message, unpacked; null at the end.</summary>
    private static async Task<byte[]?> ReadAsync(Stream stream, string? encoding, CancellationToken cancellationToken)
    {
        var head = new byte[5];
        var read = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            return null;
        }

        var length = read == head.Length ? BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(1)) : uint.MaxValue;
        if (length > MaxMessage)
        {
            throw new HttpRequestException(Localizer.Get("msg.grpc.badFrame", "The server sent a message that is broken or larger than 64 MB."));
        }

        var message = new byte[length];
        await stream.ReadExactlyAsync(message, cancellationToken).ConfigureAwait(false);
        if (head[0] == 0)
        {
            return message;
        }

        if (encoding != "gzip")
        {
            throw new HttpRequestException(Localizer.Format("msg.grpc.encoding", "The server compressed a message in a way that wasn't asked for ({0}).", encoding ?? "?"));
        }

        await using var gzip = new GZipStream(new MemoryStream(message), CompressionMode.Decompress);
        using var unpacked = new MemoryStream();
        var chunk = new byte[81920];
        while (await gzip.ReadAsync(chunk, cancellationToken).ConfigureAwait(false) is > 0 and var count)
        {
            unpacked.Write(chunk, 0, count);
            if (unpacked.Length > MaxMessage)
            {
                throw new HttpRequestException(Localizer.Get("msg.grpc.badFrame", "The server sent a message that is broken or larger than 64 MB."));
            }
        }

        return unpacked.ToArray();
    }

    private static string? Header(HttpResponseHeaders headers, string name) => headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static List<KeyValuePair<string, string>> Pairs(params ReadOnlySpan<HttpHeaders> headers)
    {
        var pairs = new List<KeyValuePair<string, string>>();
        foreach (var part in headers)
        {
            pairs.AddRange(part.SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v))));
        }

        return pairs;
    }

    /// <summary>The request's messages, each sent as soon as it is there.</summary>
    private sealed class Messages : HttpContent
    {
        private readonly IAsyncEnumerable<byte[]> _messages;
        private readonly CancellationToken _ending;

        public Messages(IAsyncEnumerable<byte[]> messages, CancellationToken ending)
        {
            (_messages, _ending) = (messages, ending);
            Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _ending);
            await stream.FlushAsync(both.Token).ConfigureAwait(false); // the headers, so a server that answers first can
            await foreach (var message in _messages.WithCancellation(both.Token).ConfigureAwait(false))
            {
                var frame = new byte[5 + message.Length];
                BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1), (uint)message.Length);
                message.CopyTo(frame, 5);
                await stream.WriteAsync(frame, both.Token).ConfigureAwait(false);
                await stream.FlushAsync(both.Token).ConfigureAwait(false);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    // ------------------------------------------------------------------ the server's reflection

    private static readonly string[] s_reflection = ["grpc.reflection.v1.ServerReflection", "grpc.reflection.v1alpha.ServerReflection"];

    /// <summary>The names of the services a server says it has; null when it has no reflection.</summary>
    public static async Task<IReadOnlyList<string>?> ServicesAsync(HttpClient client, Uri address, IReadOnlyList<KeyValuePair<string, string>> metadata, CancellationToken cancellationToken)
    {
        var answers = await ReflectAsync(client, address, metadata, [(7, "*")], cancellationToken).ConfigureAwait(false);
        return answers is null ? null : [.. answers.SelectMany(ServiceNames).Where(n => !s_reflection.Contains(n)).Order(StringComparer.Ordinal)];
    }

    /// <summary>The descriptors of a service and everything it uses, from the server's reflection; null when the server has none, or not the service.</summary>
    public static async Task<ProtoSchema?> ReflectAsync(HttpClient client, Uri address, IReadOnlyList<KeyValuePair<string, string>> metadata, string service, CancellationToken cancellationToken)
    {
        var schema = new ProtoSchema();
        List<(int Field, string Value)> asked = [(4, service)];
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (asked.Count > 0)
        {
            var answers = await ReflectAsync(client, address, metadata, asked, cancellationToken).ConfigureAwait(false);
            foreach (var file in (answers ?? []).SelectMany(Files))
            {
                schema.AddFile(file);
            }

            // Servers send a file's imports along with it or not; those that never come are asked for once.
            asked = [.. schema.MissingFiles.Where(names.Add).Select(f => (3, f))];
        }

        return schema.Services.ContainsKey(service) ? schema : null;
    }

    private static async Task<List<byte[]>?> ReflectAsync(HttpClient client, Uri address, IReadOnlyList<KeyValuePair<string, string>> metadata, List<(int Field, string Value)> asked, CancellationToken cancellationToken)
    {
        foreach (var service in s_reflection)
        {
            var answers = new List<byte[]>();
            var result = await CallAsync(client, address, service + "/ServerReflectionInfo", metadata, Requests(), message =>
            {
                answers.Add(message);
                return ValueTask.CompletedTask;
            }, TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                return answers;
            }

            if (result.Code != 12)
            {
                throw new HttpRequestException(Localizer.Format("msg.grpc.reflection", "The server's reflection failed: {0} {1}", result.CodeName, result.Message));
            }
        }

        return null;

        async IAsyncEnumerable<byte[]> Requests()
        {
            foreach (var (field, value) in asked)
            {
                var request = new ProtobufWriter();
                request.String(field, value);
                yield return request.ToArray();
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }

    private static List<byte[]> Files(byte[] answer) => Parts(answer, 4);

    private static IEnumerable<string> ServiceNames(byte[] answer) => Parts(answer, 6).Select(service =>
    {
        var reader = new ProtobufReader(service);
        while (reader.Next())
        {
            if (reader.Field == 1)
            {
                return reader.String();
            }

            reader.Skip();
        }

        return string.Empty;
    });

    /// <summary>The first field's values of the message in the answer's <paramref name="field"/>.</summary>
    private static List<byte[]> Parts(byte[] answer, int field)
    {
        var parts = new List<byte[]>();
        var reader = new ProtobufReader(answer);
        while (reader.Next())
        {
            if (reader.Field != field)
            {
                reader.Skip();
                continue;
            }

            var inner = new ProtobufReader(reader.Bytes());
            while (inner.Next())
            {
                if (inner.Field == 1)
                {
                    parts.Add(inner.Bytes().ToArray());
                }
                else
                {
                    inner.Skip();
                }
            }
        }

        return parts;
    }
}
