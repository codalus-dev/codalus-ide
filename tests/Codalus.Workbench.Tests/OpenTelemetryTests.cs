using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Codalus.Diagnostics.Host.Telemetry;
using Codalus.Diagnostics.Protocol;
using Codalus.Platform;
using Codalus.Rpc;
using Codalus.Workbench.Diagnostics;

namespace Codalus.Workbench.Tests;

/// <summary>Writes protobuf messages field by field, for the OTLP requests the tests send.</summary>
internal sealed class ProtobufWriter
{
    private readonly List<byte> _data = [];

    public byte[] ToArray() => [.. _data];

    public ProtobufWriter Int(int field, ulong value)
    {
        Varint((ulong)field << 3);
        Varint(value);
        return this;
    }

    public ProtobufWriter Fixed(int field, ulong value)
    {
        Varint(((ulong)field << 3) | 1);
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        _data.AddRange(bytes);
        return this;
    }

    public ProtobufWriter Double(int field, double value) => Fixed(field, BitConverter.DoubleToUInt64Bits(value));

    public ProtobufWriter Bytes(int field, byte[] value)
    {
        Varint(((ulong)field << 3) | 2);
        Varint((ulong)value.Length);
        _data.AddRange(value);
        return this;
    }

    public ProtobufWriter Text(int field, string value) => Bytes(field, Encoding.UTF8.GetBytes(value));

    public ProtobufWriter Message(int field, Action<ProtobufWriter> write)
    {
        var message = new ProtobufWriter();
        write(message);
        return Bytes(field, message.ToArray());
    }

    public ProtobufWriter Attribute(int field, string name, string value) => Message(field, a => a.Text(1, name).Message(2, v => v.Text(1, value)));

    private void Varint(ulong value)
    {
        for (; value >= 0x80; value >>= 7)
        {
            _data.Add((byte)(value | 0x80));
        }

        _data.Add((byte)value);
    }
}

/// <summary>The OpenTelemetry receiver (M80): OTLP's messages, what is kept, and both protocols.</summary>
public class OpenTelemetryTests
{
    private const ulong Start = 1_800_000_000_000_000_000;
    private const ulong Second = 1_000_000_000;
    private static readonly double[] s_bounds = [10.0, 100.0];

    private static byte[] Traces(string service, params Action<ProtobufWriter>[] spans) => new ProtobufWriter().Message(1, r =>
    {
        r.Message(1, resource => resource.Attribute(1, "service.name", service));
        r.Message(2, scope =>
        {
            scope.Message(1, s => s.Text(1, "Contoso.Shop"));
            foreach (var span in spans)
            {
                scope.Message(2, span);
            }
        });
    }).ToArray();

    private static Action<ProtobufWriter> Span(byte trace, byte id, byte? parent, string name, ulong start, ulong length, bool failed = false, string? tag = null) => s =>
    {
        s.Bytes(1, Id(trace, 16)).Bytes(2, Id(id, 8));
        if (parent is { } p)
        {
            s.Bytes(4, Id(p, 8));
        }

        s.Text(5, name).Int(6, 2).Fixed(7, start).Fixed(8, start + length).Attribute(9, "tag", tag ?? "value");
        if (failed)
        {
            s.Message(11, e => e.Fixed(1, start + 1_000_000).Text(2, "exception").Attribute(3, "exception.type", "System.InvalidOperationException"));
            s.Message(15, status => status.Text(2, "broken").Int(3, 2));
        }
    };

    private static byte[] Id(byte last, int length)
    {
        var id = new byte[length];
        id[^1] = last;
        return id;
    }

    private static TelemetryStore StoreWith(byte[] traces, int maxItems = 1000, long maxBytes = 100_000_000)
    {
        var store = new TelemetryStore(maxItems, maxBytes);
        store.Add(OtlpMessages.ReadTraces(traces));
        return store;
    }

    [Fact]
    public void A_trace_is_a_tree_of_its_services_spans_with_their_errors()
    {
        var store = StoreWith(Traces("stock", Span(1, 3, 2, "GET /stock", Start + (Second / 10), Second / 5, failed: true)));
        store.Add(OtlpMessages.ReadTraces(Traces("shop", Span(1, 2, 1, "GET", Start + (Second / 20), Second / 2), Span(1, 1, null, "GET /checkout", Start, Second))));

        var trace = Assert.Single(store.Traces(new TelemetryTracesParams("s", null, null, false, 0, 10)).Traces);
        Assert.Equal("GET /checkout", trace.Name);
        Assert.Equal("shop", trace.Service);
        Assert.Equal(["shop", "stock"], trace.Services);
        Assert.Equal((3, 1, true, 1000.0), (trace.Spans, trace.Errors, trace.HasRoot, trace.DurationMilliseconds));

        var spans = store.TraceOf(trace.Id).Spans;
        Assert.Equal([("GET /checkout", 0), ("GET", 1), ("GET /stock", 2)], spans.Select(s => (s.Name, s.Depth)));
        Assert.Equal(("broken", 100.0, 200.0, "server", "Contoso.Shop"), (spans[2].Error, spans[2].OffsetMilliseconds, spans[2].DurationMilliseconds, spans[2].Kind, spans[2].Source));
        var failure = Assert.Single(spans[2].Events);
        Assert.Equal(("exception", 101.0), (failure.Name, failure.OffsetMilliseconds));

        Assert.Equal(1, store.Traces(new TelemetryTracesParams("s", "stock", "stock", true, 0, 10)).Total);
        Assert.Equal(0, store.Traces(new TelemetryTracesParams("s", null, "nowhere", false, 0, 10)).Total);
    }

    [Fact]
    public void A_batch_sent_again_is_kept_once_and_a_span_that_is_its_own_parent_ends()
    {
        var batch = Traces("shop", Span(1, 1, 1, "loop", Start, Second), Span(1, 2, 9, "orphan", Start + 1, Second));
        var store = StoreWith(batch);
        store.Add(OtlpMessages.ReadTraces(batch));
        Assert.Equal(["loop", "orphan"], store.TraceOf(Convert.ToHexStringLower(Id(1, 16))).Spans.Select(s => s.Name));
        Assert.Equal(2, store.Summary("s").Spans);
    }

    [Fact]
    public void Past_the_limits_the_oldest_traces_go_whole()
    {
        var store = StoreWith(Traces("shop", Span(1, 1, null, "first", Start, Second), Span(1, 2, 1, "first's", Start, Second)), maxItems: 3);
        store.Add(OtlpMessages.ReadTraces(Traces("shop", Span(2, 1, null, "second", Start + Second, Second), Span(2, 2, 1, "second's", Start + Second, Second))));
        Assert.Equal(["second"], store.Traces(new TelemetryTracesParams("s", null, null, false, 0, 10)).Traces.Select(t => t.Name));
        Assert.Equal((2, 2L), (store.Summary("s").Spans, store.Summary("s").Dropped));

        // One trace that passes the limit alone keeps its latest spans.
        store.Add(OtlpMessages.ReadTraces(Traces("shop", [.. Enumerable.Range(1, 5).Select(i => Span(3, (byte)i, null, "job " + i, Start + ((ulong)(i + 5) * Second), Second))])));
        Assert.Equal(["job 3", "job 4", "job 5"], store.TraceOf(Convert.ToHexStringLower(Id(3, 16))).Spans.Select(s => s.Name));

        var large = new TelemetryStore(1000, 1_000_000);
        for (var i = 1; i <= 100; i++)
        {
            large.Add(OtlpMessages.ReadTraces(Traces("shop", Span((byte)i, 1, null, "large", Start + (ulong)i, Second, tag: new string('x', 20_000)))));
        }

        Assert.InRange(large.Summary("s").Spans, 10, 25);
    }

    [Fact]
    public void Logs_say_what_the_logger_wrote_and_belong_to_their_trace()
    {
        var request = new ProtobufWriter().Message(1, r =>
        {
            r.Message(1, resource => resource.Attribute(1, "service.name", "shop"));
            r.Message(2, scope =>
            {
                scope.Message(1, s => s.Text(1, "Contoso.Shop.Cart"));
                scope.Message(2, l => l.Fixed(1, Start).Int(2, 9).Message(5, b => b.Text(1, "Order for {Items} items"))
                    .Message(6, a => a.Text(1, "Items").Message(2, v => v.Int(3, 3))).Bytes(9, Id(1, 16)).Bytes(10, Id(2, 8)));
                scope.Message(2, l => l.Fixed(11, Start + Second).Int(2, 17).Message(5, b => b.Text(1, "It failed")).Bytes(9, new byte[16]));
            });
        }).ToArray();
        var store = new TelemetryStore(1000, 100_000_000);
        store.Add(OtlpMessages.ReadLogs(request));

        var logs = store.Logs(new TelemetryLogsParams("s", null, null, 0, null, 0, 10)).Logs;
        Assert.Equal(["It failed", "Order for 3 items"], logs.Select(l => l.Message));
        Assert.Equal((17, "Contoso.Shop.Cart", null), (logs[0].Severity, logs[0].Category, logs[0].Trace));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_800_000_001), logs[0].Time);
        Assert.Equal(1, store.Logs(new TelemetryLogsParams("s", null, null, 13, null, 0, 10)).Total);
        Assert.Equal("Order for 3 items", Assert.Single(store.Logs(new TelemetryLogsParams("s", null, Convert.ToHexStringLower(Id(1, 16)), 0, null, 0, 10)).Logs).Message);
    }

    // An exporter's batch holds its logs by category, so the list went back and forth in time.
    [Fact]
    public void Logs_are_listed_by_time_whatever_their_category_and_batch()
    {
        static byte[] Batch(params (string Category, string Message, ulong At)[] logs) => new ProtobufWriter().Message(1, r =>
        {
            foreach (var (category, message, at) in logs)
            {
                r.Message(2, scope => scope.Message(1, s => s.Text(1, category)).Message(2, l => l.Fixed(1, Start + at).Message(5, b => b.Text(1, message))));
            }
        }).ToArray();

        var store = new TelemetryStore(4, 100_000_000);
        store.Add(OtlpMessages.ReadLogs(Batch(("Cart", "second", 2), ("Cart", "fourth", 4), ("Stock", "third", 3))));
        store.Add(OtlpMessages.ReadLogs(Batch(("Cart", "first", 1))));
        List<string> Listed() => [.. store.Logs(new TelemetryLogsParams("s", null, null, 0, null, 0, 10)).Logs.Select(l => l.Message)];
        Assert.Equal(["fourth", "third", "second", "first"], Listed());

        // Past the limit the oldest goes, not the one that came first.
        store.Add(OtlpMessages.ReadLogs(Batch(("Stock", "fifth", 5))));
        Assert.Equal(["fifth", "fourth", "third", "second"], Listed());
    }

    private static byte[] Metric(int type, Action<ProtobufWriter> data) => new ProtobufWriter().Message(1, r => r.Message(2, scope =>
    {
        scope.Message(1, s => s.Text(1, "Contoso.Shop"));
        scope.Message(2, m => m.Text(1, "shop.metric").Text(3, "ms").Message(type, data));
    })).ToArray();

    [Theory]
    [InlineData(2)] // cumulative: 10 then 30 in all
    [InlineData(1)] // delta: 10, then 20 more
    public void A_counter_has_its_total_and_its_rate(int temporality)
    {
        var store = new TelemetryStore(1000, 100_000_000);
        byte[] Counter(ulong start, ulong time, ulong value) => Metric(7, d => d.Message(1, p => p.Fixed(2, start).Fixed(3, time).Fixed(6, value)).Int(2, (ulong)temporality).Int(3, 1));
        store.Add(OtlpMessages.ReadMetrics(Counter(Start, Start + (10 * Second), 10)));
        store.Add(OtlpMessages.ReadMetrics(temporality == 2 ? Counter(Start, Start + (20 * Second), 30) : Counter(Start + (10 * Second), Start + (20 * Second), 20)));

        var metric = Assert.Single(store.Metrics(new TelemetryMetricsParams("s", null, null)).Metrics);
        Assert.Equal(("counter", 30.0, 2.0, "ms"), (metric.Kind, metric.Value, metric.Rate, metric.Unit));
        Assert.Equal([1.0, 2.0], store.Metric(metric.Id).Points.Select(p => p.Value));
    }

    [Fact]
    public void A_histogram_has_the_average_and_the_percentiles_of_its_last_interval()
    {
        var store = new TelemetryStore(1000, 100_000_000);
        byte[] Histogram(ulong time, ulong count, double sum, params ulong[] buckets) => Metric(9, d => d.Message(1, p =>
        {
            p.Fixed(2, Start).Fixed(3, time).Fixed(4, count).Double(5, sum);
            p.Bytes(6, [.. buckets.SelectMany(BitConverter.GetBytes)]);
            p.Bytes(7, [.. s_bounds.SelectMany(BitConverter.GetBytes)]);
        }).Int(2, 2));
        store.Add(OtlpMessages.ReadMetrics(Histogram(Start + Second, 10, 50, 10, 0, 0)));
        store.Add(OtlpMessages.ReadMetrics(Histogram(Start + (2 * Second), 20, 550, 10, 10, 0)));

        var metric = Assert.Single(store.Metrics(new TelemetryMetricsParams("s", null, null)).Metrics);
        Assert.Equal(("histogram", 50.0, 55.0, 95.5, 20L), (metric.Kind, metric.Value, metric.P50, metric.P95, metric.Measured));
    }

    [Fact]
    public async Task Both_protocols_are_taken_on_one_address_and_packed_too()
    {
        var token = TestContext.Current.CancellationToken;
        var changed = new TaskCompletionSource<TelemetryChanged>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var receiver = new OtlpReceiver(new TelemetryStartParams("s"), c =>
        {
            if (c.Traces == 4)
            {
                changed.TrySetResult(c);
            }

            return Task.CompletedTask;
        });
        await receiver.StartAsync(token);
        using var client = new HttpClient();

        async Task<HttpResponseMessage> HttpAsync(byte[] body, bool packed, string type = "application/x-protobuf")
        {
            var content = new ByteArrayContent(packed ? Pack(body) : body);
            content.Headers.ContentType = new MediaTypeHeaderValue(type);
            if (packed)
            {
                content.Headers.ContentEncoding.Add("gzip");
            }

            return await client.PostAsync(receiver.Endpoint + "/v1/traces", content, token);
        }

        async Task<string> GrpcAsync(string method, byte[] body, bool packed)
        {
            var message = packed ? Pack(body) : body;
            var framed = new byte[message.Length + 5];
            framed[0] = packed ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteUInt32BigEndian(framed.AsSpan(1), (uint)message.Length);
            message.CopyTo(framed, 5);
            using var request = new HttpRequestMessage(HttpMethod.Post, receiver.Endpoint + method) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact, Content = new ByteArrayContent(framed) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
            using var response = await client.SendAsync(request, token);
            await response.Content.ReadAsByteArrayAsync(token);
            return response.TrailingHeaders.TryGetValues("grpc-status", out var status) ? status.Single() : response.Headers.GetValues("grpc-status").Single();
        }

        const string Export = "/opentelemetry.proto.collector.trace.v1.TraceService/Export";
        Assert.Equal(HttpStatusCode.OK, (await HttpAsync(Traces("shop", Span(1, 1, null, "a", Start, Second)), packed: false)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await HttpAsync(Traces("shop", Span(2, 1, null, "b", Start, Second)), packed: true)).StatusCode);
        Assert.Equal("0", await GrpcAsync(Export, Traces("shop", Span(3, 1, null, "c", Start, Second)), packed: false));
        Assert.Equal("0", await GrpcAsync(Export, Traces("shop", Span(4, 1, null, "d", Start, Second)), packed: true));

        Assert.Equal(HttpStatusCode.BadRequest, (await HttpAsync([0x0A, 0xFF], packed: false)).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await HttpAsync("{}"u8.ToArray(), packed: false, "application/json")).StatusCode);
        Assert.Equal("3", await GrpcAsync(Export, [0x0A, 0xFF], packed: false));
        Assert.Equal("12", await GrpcAsync("/other.Service/Export", [], packed: false));

        var summary = await changed.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
        Assert.Equal(["shop"], summary.Services);
    }

    private static byte[] Pack(byte[] data)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest))
        {
            gzip.Write(data);
        }

        return packed.ToArray();
    }
}

/// <summary>samples/Diagnostics/Telemetry copied to a temp folder and built once: a real app with OpenTelemetry's own exporter.</summary>
public sealed class TelemetryAppFixture : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-otel-" + Guid.NewGuid().ToString("N"));

    private string Folder => Path.Combine(_root, "Telemetry");

    public async ValueTask InitializeAsync()
    {
        var repo = DiagnosticsFixture.Metadata("CodalusRepoRoot");
        Directory.CreateDirectory(Folder);
        foreach (var name in new[] { "Telemetry.csproj", "Program.cs" })
        {
            File.Copy(Path.Combine(repo, "samples", "Diagnostics", "Telemetry", name), Path.Combine(Folder, name));
        }

        File.Copy(Path.Combine(repo, "samples", "Directory.Build.props"), Path.Combine(_root, "Directory.Build.props"));
        File.Copy(Path.Combine(repo, "samples", "Directory.Packages.props"), Path.Combine(_root, "Directory.Packages.props"));
        Codalus.Tests.FixtureSdk.Pin(_root);
        using var process = Process.Start(new ProcessStartInfo("dotnet", ["build", Path.Combine(Folder, "Telemetry.csproj"), "-nologo", "-v", "quiet"]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        var output = process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(10));
        Assert.True(process.ExitCode == 0, "Telemetry: " + await output);
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An app that was just ended may still hold its files.
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Starts the app as <paramref name="service"/>, exporting to <paramref name="endpoint"/>; returns it with its address.</summary>
    public async Task<(Process Process, string Address)> StartAsync(string service, string endpoint, string? protocol, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(Folder, "bin", "Debug", "net10.0", "Telemetry.dll"), "--urls", "http://127.0.0.1:0", .. arguments]) { RedirectStandardOutput = true, UseShellExecute = false };
        start.Environment[TelemetryReceiver.EndpointVariable] = endpoint;
        start.Environment[TelemetryReceiver.ServiceNameVariable] = service;
        // The exporter's own intervals are five seconds for spans and logs and a minute for metrics.
        start.Environment["OTEL_BSP_SCHEDULE_DELAY"] = "200";
        start.Environment["OTEL_BLRP_SCHEDULE_DELAY"] = "200";
        start.Environment["OTEL_METRIC_EXPORT_INTERVAL"] = "500";
        if (protocol is not null)
        {
            start.Environment["OTEL_EXPORTER_OTLP_PROTOCOL"] = protocol;
        }

        var process = Process.Start(start)!;
        while (await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) is { } line)
        {
            if (line.StartsWith("Telemetry ", StringComparison.Ordinal))
            {
                return (process, line.Split(' ')[^1]);
            }
        }

        throw new InvalidOperationException("The app ended before it listened.");
    }
}

/// <summary>Real apps with OpenTelemetry's exporter, through the diagnostics host (M80's exit criterion).</summary>
public class OpenTelemetryAppTests(TelemetryAppFixture fixture) : IClassFixture<TelemetryAppFixture>
{
    [Fact]
    public async Task Two_services_traces_logs_and_metrics_arrive_over_both_protocols()
    {
        var token = TestContext.Current.CancellationToken;
        await using var service = new DiagnosticsService(() => ProcessLaunchInfo.FromPath(DiagnosticsFixture.HostPath));
        var receiver = await service.StartTelemetryAsync(token);
        var (stock, stockAddress) = await fixture.StartAsync("stock", receiver.Endpoint, "http/protobuf");
        var (shop, shopAddress) = await fixture.StartAsync("shop", receiver.Endpoint, null, "--stock", stockAddress);
        try
        {
            using var client = new HttpClient();
            Assert.Equal("ok", await client.GetStringAsync(shopAddress + "/checkout", token));
            Assert.Equal(HttpStatusCode.InternalServerError, (await client.GetAsync(shopAddress + "/fail", token)).StatusCode);

            var checkout = await Until(receiver, async () => (await receiver.TracesAsync(null, null, false, 0, 10, token)).Traces.FirstOrDefault(t => t is { Services.Count: 2, HasRoot: true, Spans: 4, Logs: > 0 }), "the checkout's trace");
            Assert.Equal("GET /checkout", checkout.Name);
            var spans = (await receiver.TraceAsync(checkout.Id, token)).Spans;
            Assert.Equal([("GET /checkout", "shop", 0), ("price the cart", "shop", 1), ("GET", "shop", 1), ("GET /stock", "stock", 2)], spans.Select(s => (s.Name, s.Service, s.Depth)));
            Assert.Contains(spans[1].Attributes, a => a is { Name: "cart.items", Value: "3" });

            // The app's own, beside ASP.NET Core's and HttpClient's.
            var logs = await Until(receiver, async () => (await receiver.LogsAsync(null, checkout.Id, 0, null, 0, 100, token)).Logs.Where(l => l.Category == "Program").ToList() is { Count: 2 } own ? own : null, "the checkout's logs");
            Assert.Equal(["Order placed for 3 items, 7 left", "Stock is low: 7"], logs.Select(l => l.Message).Order());

            var failed = await Until(receiver, async () => (await receiver.TracesAsync("shop", null, true, 0, 10, token)).Traces is [var first, ..] ? first : null, "the failed request's trace");
            Assert.Equal("GET /fail", failed.Name);

            var orders = await Until(receiver, async () => (await receiver.MetricsAsync("shop", "shop.orders", token)).Metrics is [var first, ..] ? first : null, "the orders metric");
            Assert.Equal(("counter", 1.0, "{order}"), (orders.Kind, orders.Value, orders.Unit));
            Assert.Contains(orders.Attributes, a => a is { Name: "shop.country", Value: "GR" });
            Assert.NotEmpty(await receiver.PointsAsync(orders.Id, token));

            await receiver.StopAsync(token);
            Assert.Null(await receiver.Ended);
            await Assert.ThrowsAsync<InvalidOperationException>(() => receiver.TraceAsync(checkout.Id, token));
        }
        finally
        {
            foreach (var process in new[] { shop, stock })
            {
                ProcessTree.Kill(process);
                process.Dispose();
            }
        }
    }

    private static async Task<T> Until<T>(TelemetryReceiver receiver, Func<Task<T?>> find, string what)
        where T : class
    {
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (await find() is { } found)
            {
                return found;
            }

            await Task.Delay(100);
        }

        var traces = (await receiver.TracesAsync(null, null, false, 0, 20, CancellationToken.None)).Traces;
        throw new TimeoutException($"Not received in {waited.Elapsed.TotalSeconds:0} s: {what}. Kept: {receiver.Latest}; {string.Join("; ", traces.Select(t => $"{t.Name} ({string.Join(", ", t.Services)}): {t.Spans} spans, {t.Logs} logs, root {t.HasRoot}"))}");
    }
}
