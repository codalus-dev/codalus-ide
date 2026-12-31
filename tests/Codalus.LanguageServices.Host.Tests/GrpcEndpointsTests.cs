using Codalus.LanguageServices.Protocol;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>samples/Grpc in the real build and language hosts.</summary>
public sealed class GrpcFixture : LanguageFixture
{
    protected override (string Sample, string Solution, int Projects) Sample => ("Grpc", "Grpc.slnx", 1);
}

/// <summary>The gRPC methods of <c>codalus/aspnet/endpoints</c> (M83): each service's, with the method that answers it.</summary>
public sealed class GrpcEndpointsTests(GrpcFixture grpc) : IClassFixture<GrpcFixture>
{
    [Fact]
    public async Task The_methods_of_a_mapped_grpc_service_are_endpoints()
    {
        var endpoints = (await grpc.Client.AspNetEndpointsAsync(null, TestContext.Current.CancellationToken))!.Endpoints;
        Assert.Equal(
            ["AddProducts", "GetProduct", "ListProducts", "PriceProducts", "Wait"],
            endpoints.Where(e => e is { HttpMethod: "GRPC", Kind: "grpc" } && e.Route.StartsWith("/contoso.catalog.Catalog/", StringComparison.Ordinal)).Select(e => e.Route.Split('/')[^1]));
        var get = endpoints.Single(e => e.Route == "/contoso.catalog.Catalog/GetProduct");
        Assert.Equal("CatalogService.GetProduct", get.Handler);
        var program = grpc.File("Catalog", "Program.cs");
        Assert.Equal(Array.FindIndex(File.ReadAllLines(program), l => l.Contains("override async Task<Product> GetProduct", StringComparison.Ordinal)), get.Location.Range.Start.Line);
        Assert.Contains(endpoints, e => e.Route == "/contoso.catalog.Samples/ToJson");
    }
}
