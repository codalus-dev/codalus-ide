// Catalog: a gRPC service with each kind of call, for gRPC requests from .http files (M83). It has reflection unless
// --reflection false, and the Samples service answers with Google's own JSON mapping, for the tests to compare with.
// Once it listens it writes "Catalog <pid> started <url>", for the tests, which start it with --urls http://127.0.0.1:0.
using Contoso.Catalog;
using Contoso.Shared;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);
// gRPC without TLS needs HTTP/2 from the first byte.
builder.WebHost.ConfigureKestrel(k => k.ConfigureEndpointDefaults(e => e.Protocols = HttpProtocols.Http2));
builder.Services.AddGrpc(o => o.ResponseCompressionAlgorithm = "gzip");
builder.Services.AddGrpcReflection();

var app = builder.Build();
app.MapGrpcService<CatalogService>();
app.MapGrpcService<SamplesService>();
if (app.Configuration["reflection"] != "false")
{
    app.MapGrpcReflectionService();
}

app.Lifetime.ApplicationStarted.Register(() => Console.WriteLine($"Catalog {Environment.ProcessId} started {app.Urls.First()}"));
app.Run();

internal sealed class CatalogService : Catalog.CatalogBase
{
    private static readonly Product[] s_products =
    [
        New(1, "Chess", Category.Game, 25, "wood", "two players"),
        New(2, "Dune", Category.Book, 12),
        New(3, "Go", Category.Game, 40, "stones"),
    ];

    private static Product New(int id, string name, Category category, long price, params string[] tags) => new()
    {
        Id = id, Name = name, Category = category, Price = new Money { Currency = "EUR", Units = price }, Tags = { tags },
        AddedAt = Timestamp.FromDateTimeOffset(new DateTimeOffset(2026, 12, id, 10, 30, 0, TimeSpan.Zero)),
    };

    public override async Task<Product> GetProduct(GetProductRequest request, ServerCallContext context)
    {
        await context.WriteResponseHeadersAsync([new Metadata.Entry("x-shop", context.RequestHeaders.GetValue("x-shop") ?? "none")]);
        context.ResponseTrailers.Add("x-cost", "1");
        return Find(request.Id);
    }

    private static Product Find(int id) => s_products.FirstOrDefault(p => p.Id == id) ?? throw new RpcException(new Status(StatusCode.NotFound, $"There is no product {id} – sorry"));

    public override async Task ListProducts(ListProductsRequest request, IServerStreamWriter<Product> responseStream, ServerCallContext context)
    {
        foreach (var product in s_products.Where(p => request.Category == Category.Unspecified || p.Category == request.Category))
        {
            await responseStream.WriteAsync(product);
            await Task.Delay(50, context.CancellationToken);
        }
    }

    public override async Task<AddProductsReply> AddProducts(IAsyncStreamReader<Product> requestStream, ServerCallContext context)
    {
        var added = 0;
        await foreach (var _ in requestStream.ReadAllAsync())
        {
            added++;
        }

        return new AddProductsReply { Added = added };
    }

    public override async Task PriceProducts(IAsyncStreamReader<GetProductRequest> requestStream, IServerStreamWriter<Money> responseStream, ServerCallContext context)
    {
        await foreach (var request in requestStream.ReadAllAsync())
        {
            await responseStream.WriteAsync(Find(request.Id).Price);
        }
    }

    public override async Task<Empty> Wait(Empty request, ServerCallContext context)
    {
        await Task.Delay(Timeout.Infinite, context.CancellationToken);
        return request;
    }
}

internal sealed class SamplesService : Samples.SamplesBase
{
    private static readonly TypeRegistry s_types = TypeRegistry.FromFiles(CatalogReflection.Descriptor);

    public override Task<Text> ToJson(Everything request, ServerCallContext context) =>
        Task.FromResult(new Text { Value = new JsonFormatter(JsonFormatter.Settings.Default.WithFormatDefaultValues(true).WithTypeRegistry(s_types)).Format(request) });

    public override Task<Everything> FromJson(Text request, ServerCallContext context) =>
        Task.FromResult(new JsonParser(JsonParser.Settings.Default.WithTypeRegistry(s_types)).Parse<Everything>(request.Value));
}
