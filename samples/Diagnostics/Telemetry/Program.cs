// Telemetry: an ASP.NET Core app that exports OpenTelemetry's traces, logs and metrics with OTLP, for the OpenTelemetry
// window (M80). GET /checkout runs a span of its own (Contoso.Shop's "price the cart"), writes a log, counts an order and
// calls the service at --stock <url> (another instance of this app, with OTEL_SERVICE_NAME=stock) for GET /stock; GET /fail
// throws. Nothing here names an address: the exporter reads OTEL_EXPORTER_OTLP_ENDPOINT. Once it listens it writes
// "Telemetry <pid> started <url>", for the tests, which start it with --urls http://127.0.0.1:0.
using System.Diagnostics;
using System.Diagnostics.Metrics;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

using var source = new ActivitySource("Contoso.Shop");
using var meter = new Meter("Contoso.Shop");
var orders = meter.CreateCounter<long>("shop.orders", "{order}", "Orders placed.");

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddOpenTelemetry();
builder.Services.AddHttpClient();
builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource("Contoso.Shop").AddAspNetCoreInstrumentation().AddHttpClientInstrumentation())
    .WithMetrics(m => m.AddMeter("Contoso.Shop").AddAspNetCoreInstrumentation())
    .UseOtlpExporter();

var app = builder.Build();
var stock = app.Configuration["stock"];

app.MapGet("/checkout", async (HttpClient http, ILogger<Program> log) =>
{
    using (var span = source.StartActivity("price the cart"))
    {
        span?.SetTag("cart.items", 3);
        await Task.Delay(20);
    }

    var left = stock is null ? "unknown" : await http.GetStringAsync(stock + "/stock");
    log.LogInformation("Order placed for {Items} items, {Left} left", 3, left);
    orders.Add(1, new KeyValuePair<string, object?>("shop.country", "GR"));
    return "ok";
});

app.MapGet("/stock", (ILogger<Program> log) =>
{
    log.LogWarning("Stock is low: {Left}", 7);
    return "7";
});

app.MapGet("/fail", string () => throw new InvalidOperationException("The cart is empty."));

app.Lifetime.ApplicationStarted.Register(() => Console.WriteLine($"Telemetry {Environment.ProcessId} started {app.Urls.First()}"));
app.Run();
