using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Codalus.Platform;
using Codalus.Workbench.Grpc;
using Codalus.Workbench.Http;

namespace Codalus.Workbench.Tests;

/// <summary>samples/Grpc/Catalog copied to a temp folder and built once: a real gRPC server with Google's own protobuf.</summary>
public sealed class GrpcServerFixture : IAsyncLifetime
{
    // By its real path: macOS's temp folder is a link, and Grpc.Tools' build doesn't find a .proto file's import under one.
    private readonly string _root = Path.Combine(Codalus.Platform.RealPath.Resolve(Path.GetTempPath()), "codalus-grpc-" + Guid.NewGuid().ToString("N"));
    private Process? _process;

    public string Folder => Path.Combine(_root, "Catalog");

    public Uri Address { get; private set; } = null!;

    public ProtoSchema Schema { get; private set; } = null!;

    public HttpClient Client { get; } = new();

    public async ValueTask InitializeAsync()
    {
        var samples = Path.Combine(DiagnosticsFixture.Metadata("CodalusRepoRoot"), "samples");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(samples, "Grpc", "Catalog"), "*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f) is ".cs" or ".csproj" or ".proto" && !f.Contains("obj", StringComparison.Ordinal)))
        {
            var target = Path.Combine(Folder, Path.GetRelativePath(Path.Combine(samples, "Grpc", "Catalog"), file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        File.Copy(Path.Combine(samples, "Directory.Build.props"), Path.Combine(_root, "Directory.Build.props"));
        File.Copy(Path.Combine(samples, "Directory.Packages.props"), Path.Combine(_root, "Directory.Packages.props"));
        Codalus.Tests.FixtureSdk.Pin(_root);
        using (var build = Process.Start(new ProcessStartInfo("dotnet", ["build", Path.Combine(Folder, "Catalog.csproj"), "-nologo", "-v", "quiet"]) { RedirectStandardOutput = true, UseShellExecute = false })!)
        {
            var output = build.StandardOutput.ReadToEndAsync();
            await build.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(10));
            Assert.True(build.ExitCode == 0, "Catalog: " + await output);
        }

        (_process, Address) = await StartAsync();
        var compiled = await ProtoCompiler.CompileAsync([Path.Combine(Folder, "Protos", "catalog.proto")], [Folder], null, CancellationToken.None);
        Schema = compiled.Schema ?? throw new InvalidOperationException(compiled.Error);
    }

    public async Task<(Process Process, Uri Address)> StartAsync(params string[] arguments)
    {
        var process = Process.Start(new ProcessStartInfo("dotnet", [Path.Combine(Folder, "bin", "Debug", "net10.0", "Catalog.dll"), "--urls", "http://127.0.0.1:0", .. arguments]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        while (await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) is { } line)
        {
            if (line.StartsWith("Catalog ", StringComparison.Ordinal))
            {
                return (process, new Uri(line.Split(' ')[^1]));
            }
        }

        throw new InvalidOperationException("The server ended before it listened.");
    }

    public ValueTask DisposeAsync()
    {
        Client.Dispose();
        if (_process is not null)
        {
            ProcessTree.Kill(_process);
            _process.Dispose();
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A server that was just ended may still hold its files.
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>gRPC calls by descriptors (M83, ADR 0167), against a real server and Google's own JSON mapping.</summary>
public class GrpcTests(GrpcServerFixture server) : IClassFixture<GrpcServerFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Calls a method with JSON messages; the answers as JSON on one line each.</summary>
    private async Task<(GrpcResult Result, List<string> Answers)> CallAsync(string service, string method, string[] requests, TimeSpan? deadline = null, ProtoSchema? schema = null, params KeyValuePair<string, string>[] metadata)
    {
        schema ??= server.Schema;
        var described = schema.Services[service].Methods.Single(m => m.Name == method);
        var json = new ProtoJson(schema);
        var answers = new List<string>();
        var result = await GrpcClient.CallAsync(server.Client, server.Address, $"{service}/{method}", metadata, Messages(), answer =>
        {
            answers.Add(Compact(json.Decode(described.Output, answer)));
            return ValueTask.CompletedTask;
        }, deadline, Token);
        return (result, answers);

        async IAsyncEnumerable<byte[]> Messages()
        {
            foreach (var request in requests)
            {
                await Task.Yield();
                using var document = JsonDocument.Parse(request);
                yield return json.Encode(described.Input, document.RootElement);
            }
        }
    }

    private static string Compact(string json) => JsonSerializer.Serialize(JsonElement.Parse(json));

    [Fact]
    public async Task Each_kind_of_call_sends_and_receives_its_messages()
    {
        var (one, product) = await CallAsync("contoso.catalog.Catalog", "GetProduct", ["""{ "id": 1 }"""], metadata: new KeyValuePair<string, string>("X-Shop", "athens"));
        Assert.True(one.IsSuccess);
        Assert.Equal("""{"id":1,"name":"Chess","category":"CATEGORY_GAME","price":{"currency":"EUR","units":"25"},"tags":["wood","two players"],"addedAt":"2026-12-01T10:30:00Z"}""", Assert.Single(product));
        Assert.Contains(one.Headers, h => h is { Key: "x-shop", Value: "athens" });
        Assert.Contains(one.Trailers, h => h is { Key: "x-cost", Value: "1" });

        var (_, games) = await CallAsync("contoso.catalog.Catalog", "ListProducts", ["""{ "category": "CATEGORY_GAME" }"""]);
        Assert.Equal(["Chess", "Go"], games.Select(g => JsonElement.Parse(g).GetProperty("name").GetString()));

        var (_, added) = await CallAsync("contoso.catalog.Catalog", "AddProducts", ["""{ "name": "One" }""", """{ "name": "Two" }""", "{}"]);
        Assert.Equal("""{"added":3}""", Assert.Single(added));

        var (_, prices) = await CallAsync("contoso.catalog.Catalog", "PriceProducts", ["""{ "id": 2 }""", """{ "id": 3 }"""]);
        Assert.Equal(["""{"currency":"EUR","units":"12"}""", """{"currency":"EUR","units":"40"}"""], prices);
    }

    [Fact]
    public async Task A_stream_in_both_directions_answers_while_it_is_open()
    {
        var json = new ProtoJson(server.Schema);
        var answered = System.Threading.Channels.Channel.CreateUnbounded<string>();
        var sent = 0;
        var result = await GrpcClient.CallAsync(server.Client, server.Address, "contoso.catalog.Catalog/PriceProducts", [], Messages(), async answer =>
            await answered.Writer.WriteAsync(json.Decode("contoso.shared.Money", answer), Token), null, Token).WaitAsync(TimeSpan.FromSeconds(30), Token);
        Assert.True(result.IsSuccess);
        Assert.Equal(3, sent);

        async IAsyncEnumerable<byte[]> Messages()
        {
            for (var id = 1; id <= 3; id++)
            {
                using var request = JsonDocument.Parse($$"""{ "id": {{id}} }""");
                yield return json.Encode("contoso.catalog.GetProductRequest", request.RootElement);
                await answered.Reader.ReadAsync(Token); // the next is sent only once this one is answered
                sent++;
            }
        }
    }

    [Fact]
    public async Task An_error_has_its_code_and_text_and_a_deadline_ends_a_call()
    {
        var (missing, none) = await CallAsync("contoso.catalog.Catalog", "GetProduct", ["""{ "id": 9 }"""]);
        Assert.Equal((5, "NOT_FOUND", "There is no product 9 – sorry"), (missing.Code, missing.CodeName, missing.Message));
        Assert.Empty(none);

        var (late, _) = await CallAsync("contoso.catalog.Catalog", "Wait", ["{}"], TimeSpan.FromMilliseconds(300));
        Assert.Equal("DEADLINE_EXCEEDED", late.CodeName);

        // Nothing listens on this port.
        using var client = new HttpClient();
        await Assert.ThrowsAsync<HttpRequestException>(() => GrpcClient.CallAsync(client, new Uri("http://127.0.0.1:1"), "a.B/C", [], NoMessages(), _ => ValueTask.CompletedTask, null, Token));

        static async IAsyncEnumerable<byte[]> NoMessages()
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    [Fact]
    public async Task The_servers_reflection_describes_its_services()
    {
        Assert.Equal(["contoso.catalog.Catalog", "contoso.catalog.Samples"], await GrpcClient.ServicesAsync(server.Client, server.Address, [], Token));
        var schema = await GrpcClient.ReflectAsync(server.Client, server.Address, [], "contoso.catalog.Catalog", Token);
        Assert.NotNull(schema);
        Assert.Empty(schema.MissingFiles);
        var (_, product) = await CallAsync("contoso.catalog.Catalog", "GetProduct", ["""{ "id": 2 }"""], schema: schema);
        Assert.Contains("Dune", Assert.Single(product), StringComparison.Ordinal);
        Assert.Null(await GrpcClient.ReflectAsync(server.Client, server.Address, [], "contoso.catalog.Nothing", Token));

        var (process, address) = await server.StartAsync("--reflection", "false");
        try
        {
            Assert.Null(await GrpcClient.ServicesAsync(server.Client, address, [], Token));
        }
        finally
        {
            ProcessTree.Kill(process);
            process.Dispose();
        }
    }

    public static TheoryData<string> EveryKindOfField => new(
        "{}",
        """{ "aDouble": 1.5, "aFloat": 0.1, "anInt32": -7, "anInt64": "-9223372036854775808", "aUint32": 4294967295, "aUint64": "18446744073709551615", "aSint32": -2147483648, "aSint64": "-3" }""",
        """{ "aFixed32": 4000000000, "aFixed64": "9", "anSfixed32": -5, "anSfixed64": "-6", "aBool": true, "aString": "κόσμος \"x\"\n", "someBytes": "AAEC/w==", "category": "CATEGORY_BOOK" }""",
        """{ "aDouble": "NaN", "aFloat": "-Infinity", "category": 77, "maybe": 0, "number": 0 }""",
        """{ "inner": { "name": "a", "parent": { "inner": { "name": "b" }, "text": "" } }, "numbers": [1, -1, 300], "categories": ["CATEGORY_GAME", "CATEGORY_UNSPECIFIED"], "inners": [{}, { "name": "c" }] }""",
        """{ "counts": { "one": 1, "zero": 0 }, "byId": { "-3": { "name": "d" } }, "byFlag": { "true": "yes" } }""",
        """{ "when": "2026-12-31T10:20:30.123456789Z", "howLong": "-1.500s", "mask": "aString,anInt32", "wrapped": "0", "wrappedText": "" }""",
        """{ "when": "1969-12-31T23:59:59.500Z", "howLong": "3s", "extra": { "a": null, "b": [1, "x", { "c": true }], "d": {} }, "value": null, "list": [] }""",
        """{ "any": { "@type": "type.googleapis.com/contoso.catalog.Product", "id": 4, "tags": ["t"] }, "anyTime": { "@type": "type.googleapis.com/google.protobuf.Duration", "value": "2s" } }""");

    /// <summary>What Google's library reads from our bytes, and what we read from its bytes, is the same JSON.</summary>
    [Theory]
    [MemberData(nameof(EveryKindOfField))]
    public async Task Messages_are_what_googles_own_library_makes_of_the_same_json(string message)
    {
        var (written, theirs) = await CallAsync("contoso.catalog.Samples", "ToJson", [message]);
        Assert.True(written.IsSuccess, written.Message);
        var expected = JsonElement.Parse(theirs[0]).GetProperty("value").GetString()!;

        var (read, ours) = await CallAsync("contoso.catalog.Samples", "FromJson", [$$"""{ "value": {{JsonSerializer.Serialize(message)}} }"""]);
        Assert.True(read.IsSuccess, read.Message);
        Assert.True(JsonElement.DeepEquals(JsonElement.Parse(expected), JsonElement.Parse(ours[0])), $"Google: {Compact(expected)}\nOurs:   {ours[0]}");
    }

    [Theory]
    [InlineData("""{ "colour": 1 }""", "colour: ")]
    [InlineData("""{ "anInt32": 3000000000 }""", "anInt32: 3000000000 is out of range")]
    [InlineData("""{ "anInt32": 1.5 }""", "anInt32: 1.5 doesn't fit")]
    [InlineData("""{ "inners": [{}, { "name": 5 }] }""", "inners[1].name: 5 doesn't fit")]
    [InlineData("""{ "category": "BOOK" }""", "category: \"BOOK\" doesn't fit here. Expected: \"CATEGORY_UNSPECIFIED\", \"CATEGORY_BOOK\"")]
    [InlineData("""{ "text": "a", "number": 1 }""", "number: Only one of a oneof's fields can be set, and text is set already.")]
    [InlineData("""{ "when": "noon" }""", "when: \"noon\" doesn't fit")]
    [InlineData("[]", "[] doesn't fit")]
    public void Json_that_does_not_fit_says_where(string json, string expected)
    {
        using var document = JsonDocument.Parse(json);
        var error = Assert.Throws<ProtoJsonException>(() => new ProtoJson(server.Schema).Encode("contoso.catalog.Everything", document.RootElement));
        Assert.StartsWith(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_broken_proto_file_says_what_the_compiler_said()
    {
        var file = Path.Combine(server.Folder, "broken" + Environment.TickCount64.ToString(CultureInfo.InvariantCulture) + ".proto");
        await File.WriteAllTextAsync(file, "syntax = \"proto3\";\nmessage A { strin name = 1; }\n", Token);
        var broken = await ProtoCompiler.CompileAsync([file], [server.Folder], null, Token);
        Assert.Null(broken.Schema);
        Assert.Contains("strin", broken.Error, StringComparison.Ordinal);

        var none = await ProtoCompiler.CompileAsync([file], [server.Folder], Path.Combine(server.Folder, "no-packages"), Token);
        Assert.Contains("Grpc.Tools", none.Error, StringComparison.Ordinal);
    }

    /// <summary>The package's compiler for macOS was for Intel, and has been one for both processors since 2.85: no Mac found that one (nightly 53103858732).</summary>
    [Theory]
    [InlineData("macosx_universal", "macosx_x64", "2.85.0")]
    [InlineData("macosx_x64", "macosx_universal", "2.85.0")]
    [InlineData("macosx_x64", "linux_x64", "2.72.0")]
    public void The_compiler_for_macOS_is_found_under_either_name(string newest, string older, string expected)
    {
        var packages = Path.Combine(server.Folder, "packages-" + Guid.NewGuid().ToString("N"));
        foreach (var (version, platform) in new[] { ("2.72.0", expected == "2.72.0" ? newest : older), ("2.85.0", expected == "2.72.0" ? older : newest) })
        {
            var tools = Directory.CreateDirectory(Path.Combine(packages, "grpc.tools", version, "tools", platform));
            File.WriteAllText(Path.Combine(tools.FullName, "protoc"), string.Empty);
        }

        var found = ProtoCompiler.Find(packages, System.Runtime.InteropServices.OSPlatform.OSX);
        Assert.Equal(Path.Combine(packages, "grpc.tools", expected, "tools", newest, "protoc"), found?.Protoc);
    }
}

/// <summary>gRPC requests in <c>.http</c> files (M83): the GRPC line, metadata, streams, deadlines, stopping, and what a mistake says.</summary>
public class GrpcRequestTests(GrpcServerFixture server) : IClassFixture<GrpcServerFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string File => Path.Combine(server.Folder, "Catalog.http");

    private HttpService Service(bool described = true) => new()
    {
        Schemas = new GrpcSchemas(() => described
            ? [new ProtoSource(Path.Combine(server.Folder, "Catalog.csproj"), [(Path.Combine(server.Folder, "Protos", "catalog.proto"), server.Folder), (Path.Combine(server.Folder, "Protos", "shared", "money.proto"), server.Folder)])]
            : []),
    };

    private async Task<HttpExchange> SendAsync(HttpService http, string text, int line = 1) =>
        (await http.SendAsync(File, text.Replace("{url}", server.Address.AbsoluteUri + "contoso.catalog.Catalog", StringComparison.Ordinal), line, Token))!;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_grpc_line_calls_the_method_described_by_the_proto_files_or_the_servers_reflection(bool described)
    {
        using var http = Service(described);
        var one = await SendAsync(http, "# @name chess\nGRPC {url}/GetProduct\nx-shop: athens\n\n{ \"id\": 1 }\n");
        Assert.Null(one.Error);
        Assert.True(one is { IsRunning: false, Request.Method: "GRPC", Response: { IsSuccess: true, Messages: 1, Grpc.CodeName: "OK" } });
        Assert.Contains(one.Response!.Headers, h => h is { Key: "x-shop", Value: "athens" });
        Assert.Contains(one.Response.Grpc!.Trailers, h => h.Key == "x-cost");

        // A later request uses the answer, as with HTTP.
        var again = await SendAsync(http, "GRPC {url}/ListProducts\n\n{ \"category\": \"{{chess.response.body.$.category}}\" }");
        Assert.Equal(["Chess", "Go"], JsonElement.Parse(again.Response!.Body).EnumerateArray().Select(p => p.GetProperty("name").GetString()));
        Assert.Equal(2, http.History.Count);

        // Several messages one after the other, for a method that takes a stream.
        var added = await SendAsync(http, "GRPC {url}/AddProducts\n\n{ \"name\": \"One\" }\n{ \"name\": \"Two\" } // a comment\n===\n{}\n");
        Assert.Equal(3, JsonElement.Parse(added.Response!.Body).GetProperty("added").GetInt32());
        Assert.Equal(0, JsonElement.Parse((await SendAsync(http, "GRPC {url}/AddProducts")).Response!.Body).GetProperty("added").GetInt32());
    }

    [Fact]
    public async Task A_failed_call_has_its_status_and_a_mistake_says_what_to_write()
    {
        using var http = Service();
        var none = await SendAsync(http, "GRPC {url}/GetProduct\n\n{ \"id\": 99 }");
        Assert.True(none.Response is { IsSuccess: false, Grpc: { CodeName: "NOT_FOUND", Message.Length: > 0 } }, none.ToString());

        Assert.Contains("GetProduct, ListProducts", (await SendAsync(http, "GRPC {url}/Get\n\n{}")).Error, StringComparison.Ordinal);
        Assert.Contains("2", (await SendAsync(http, "GRPC {url}/GetProduct\n\n{}\n{}")).Error, StringComparison.Ordinal);
        Assert.Contains("nmae", (await SendAsync(http, "GRPC {url}/AddProducts\n\n{ \"nmae\": \"One\" }")).Error, StringComparison.Ordinal);
        var unclosed = (await SendAsync(http, "GRPC {url}/AddProducts\n\n{ \"id\": 1 }\n===\n{ \"id\": 2")).Error!;
        Assert.Contains("line 3", unclosed, StringComparison.Ordinal);
        Assert.DoesNotContain("BytePositionInLine", unclosed, StringComparison.Ordinal);
        Assert.Contains("https://host:port/package.Service/Method", (await SendAsync(http, "GRPC localhost:5001/Greeter")).Error, StringComparison.Ordinal);
        Assert.Contains("contoso.Missing", (await SendAsync(http, $"GRPC {server.Address}contoso.Missing/Call")).Error, StringComparison.Ordinal);
        Assert.Contains("5S", (await SendAsync(http, "GRPC {url}/Wait\ngrpc-timeout: soon")).Error, StringComparison.Ordinal);
        Assert.Equal("DEADLINE_EXCEEDED", (await SendAsync(http, "GRPC {url}/Wait\ngrpc-timeout: 300m")).Response!.Grpc!.CodeName);
        Assert.All(http.History, h => Assert.False(h.IsRunning));
    }

    [Fact]
    public async Task A_running_call_is_in_the_history_and_can_be_stopped()
    {
        using var http = Service();
        var call = SendAsync(http, "GRPC {url}/Wait");
        while (http.History is not [{ IsRunning: true }])
        {
            Assert.False(call.IsCompleted);
            await Task.Delay(20, Token);
        }

        http.Cancel(http.History[0].Id);
        var stopped = await call;
        Assert.False(stopped.IsRunning);
        Assert.Equal(stopped, Assert.Single(http.History));
    }

    [Fact]
    public void Completion_offers_services_methods_fields_and_values()
    {
        // The caret is the |; what is offered, and the text after taking an item (its first tab stop is the ^).
        (string[] Labels, Func<string, string> Take) At(string request)
        {
            var text = "@host = https://localhost:5001\n\n### first\nGET https://example.com\n\n### second\n" + request + "\n\n### third\nGET https://example.com\n";
            var caret = text.IndexOf('|', StringComparison.Ordinal);
            text = text.Remove(caret, 1);
            var found = GrpcCompletion.At(text, caret, [server.Schema]);
            return ([.. (found?.Items ?? []).Select(i => i.Label)], label =>
            {
                var item = found!.Items.Single(i => i.Label == label);
                return text.Remove(found.Start, caret + found.Tail - found.Start).Insert(found.Start, item.Snippet.Replace("$0", "^", StringComparison.Ordinal)).Split('\n')[(text.AsSpan(0, caret).Count('\n'))];
            });
        }

        const string Catalog = "GRPC {{host}}/contoso.catalog.Catalog/";
        Assert.Equal(["contoso.catalog.Catalog", "contoso.catalog.Samples"], At("GRPC {{host}}/con|").Labels);
        Assert.Equal("GRPC https://localhost:5001/contoso.catalog.Samples", At("GRPC https://localhost:5001/|").Take("contoso.catalog.Samples"));
        Assert.Equal(["GetProduct", "ListProducts", "AddProducts", "PriceProducts", "Wait"], At(Catalog + "|").Labels);
        Assert.Equal(Catalog + "ListProducts", At(Catalog + "Li|").Take("ListProducts"));
        Assert.Empty(At("GRPC {{ho|").Labels);

        var product = Catalog + "AddProducts\nx-shop: athens\n\n";
        Assert.Equal(["id", "name", "category", "price", "tags", "addedAt"], At(product + "{ | }").Labels);
        Assert.Equal("{ \"name\": \"^\" }", At(product + "{ \"na|\" }").Take("name"));
        Assert.Equal("{ \"name\": \"^\" }", At(product + "{ na| }").Take("name"));
        Assert.Equal("{ \"name\": 1 }", At(product + "{ \"|\": 1 }").Take("name"));
        Assert.Equal(["name", "category", "price", "tags", "addedAt"], At(product + "{ \"id\": 1, | }").Labels);
        Assert.Equal("{ \"category\": \"CATEGORY_GAME\" }", At(product + "{ \"category\": \"|\" }").Take("CATEGORY_GAME"));
        Assert.Equal("{ \"category\": \"CATEGORY_GAME\" }", At(product + "{ \"category\": CAT| }").Take("CATEGORY_GAME"));
        Assert.Equal(["currency", "units"], At(product + "{ \"id\": 1, \"price\": { | } }").Labels.Take(2));
        Assert.Equal(["category", "price", "tags", "addedAt"], At(product + "{ \"name\": \"One\" }\n{ \"id\": 2, \"name\": \"{ [ \\\" \", |}").Labels);
        Assert.Empty(At(product + "{ \"name\": \"|\" }").Labels);
        Assert.Empty(At(product + "{ \"id\": 1 | }").Labels);
        Assert.Empty(At(product + "{ // |\n }").Labels);
        Assert.Empty(At(Catalog + "AddProducts\nx-|\n\n{}").Labels);

        const string Everything = "GRPC {{host}}/contoso.catalog.Samples/ToJson\n\n";
        Assert.Equal(["true", "false"], At(Everything + "{ \"aBool\": | }").Labels);
        Assert.Contains("CATEGORY_BOOK", At(Everything + "{ \"categories\": [\"CATEGORY_GAME\", \"|\"] }").Labels);
        Assert.Equal(["name", "parent"], At(Everything + "{ \"byId\": { \"1\": { | } } }").Labels);
        Assert.Equal(["name", "parent"], At(Everything + "{ \"inners\": [{ \"name\": \"x\" }, { | }] }").Labels);
        Assert.Empty(At(Everything + "{ \"when\": { | } }").Labels);
        Assert.Empty(At(Everything + "{ \"nothing\": { | } }").Labels);
    }

    [Fact]
    public async Task A_generated_message_is_one_the_method_takes()
    {
        Assert.Equal("""
            {
              "id": 0,
              "name": "",
              "category": "CATEGORY_UNSPECIFIED",
              "price": {
                "currency": "",
                "units": 0
              },
              "tags": [],
              "addedAt": "2026-01-31T12:00:00Z"
            }
            """, GrpcCompletion.Template(server.Schema, "contoso.catalog.Product"), ignoreLineEndingDifferences: true);
        using var http = Service();
        var sent = await SendAsync(http, $"GRPC {server.Address}contoso.catalog.Samples/ToJson\n\n" + GrpcCompletion.Template(server.Schema, "contoso.catalog.Everything"));
        Assert.True(sent.Response is { IsSuccess: true }, sent.Error);
    }

    [Fact]
    public async Task A_changed_proto_file_is_read_again()
    {
        var folder = Directory.CreateTempSubdirectory("codalus-proto").FullName;
        try
        {
            var (a, b) = (Path.Combine(folder, "a.proto"), Path.Combine(folder, "b.proto"));
            await System.IO.File.WriteAllTextAsync(b, "syntax = \"proto3\"; message M { int32 one = 1; }", Token);
            await System.IO.File.WriteAllTextAsync(a, "syntax = \"proto3\"; import \"b.proto\"; service S { rpc Call (M) returns (M); }", Token);
            using var schemas = new GrpcSchemas(() => [new ProtoSource(Path.Combine(folder, "P.csproj"), [(a, folder)])]);
            var first = (await schemas.FindAsync(null, "S", Token)).Found!.Schema;
            Assert.Same(first, (await schemas.FindAsync(null, "S", Token)).Found!.Schema);

            // The imported file, which isn't one of the project's items.
            await System.IO.File.WriteAllTextAsync(b, "syntax = \"proto3\"; message M { int32 two = 1; }", Token);
            System.IO.File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddMinutes(1));
            Assert.Equal("two", (await schemas.FindAsync(null, "S", Token)).Found!.Schema.Messages["M"].Fields[0].Name);

            await System.IO.File.WriteAllTextAsync(a, "syntax = \"proto3\"; service S { rpc Call (Missing) returns (Missing); }", Token);
            System.IO.File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddMinutes(2));
            var (found, errors) = await schemas.FindAsync(null, "S", Token);
            Assert.Null(found);
            Assert.Contains("Missing", Assert.Single(errors), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
