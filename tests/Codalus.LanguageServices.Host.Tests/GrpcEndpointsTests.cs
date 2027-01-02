using Codalus.LanguageServices.Protocol;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>samples/Grpc in the real build and language hosts.</summary>
public sealed class GrpcFixture : LanguageFixture
{
    protected override (string Sample, string Solution, int Projects) Sample => ("Grpc", "Grpc.slnx", 1);

    protected override async Task ReadyAsync()
    {
        // The project loads before its restore ends, and again with the packages and what Grpc.Tools generated from the
        // .proto file, without which no gRPC method is known: a test on a busy machine asked in between (Windows others,
        // run 53200548174).
        bool Generated() => Solutions.CompilerInputs.Any(i => i.Value.Arguments.Any(a => a.EndsWith("CatalogGrpc.cs", StringComparison.OrdinalIgnoreCase)))
            && Languages.Status("csharp") is { State: WorkspaceStates.Ready, Projects: 1 };
        try
        {
            await WaitUntilAsync(Generated);
        }
        catch (Xunit.Sdk.XunitException)
        {
            Assert.Fail($"The project's design-time build has no code from its .proto file (restore {RestoreState}): "
                + string.Join("; ", Solutions.CompilerInputs.Select(i => $"{Path.GetFileName(i.Key)} {i.Value.State} {i.Value.Error}")) + "\n" + string.Join('\n', Log.TakeLast(40)));
        }
    }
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
