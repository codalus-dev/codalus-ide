using System.Collections.Concurrent;
using System.Diagnostics;
using Codalus.Diagnostics.Host.Requests;
using Codalus.Diagnostics.Protocol;
using Codalus.Platform;
using Codalus.Rpc;
using Codalus.Workbench.Diagnostics;

namespace Codalus.Workbench.Tests;

/// <summary>samples/Diagnostics/Requests copied to a temp folder and built once (M73).</summary>
public sealed class RequestsAppFixture : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-requests-" + Guid.NewGuid().ToString("N"));

    public string Folder => Path.Combine(_root, "Requests");

    public string Dll => Path.Combine(Folder, "bin", "Debug", "net10.0", "Requests.dll");

    public async ValueTask InitializeAsync()
    {
        var repo = DiagnosticsFixture.Metadata("CodalusRepoRoot");
        Copy(Path.Combine(repo, "samples", "Diagnostics", "Requests"), Folder);
        File.Copy(Path.Combine(repo, "samples", "Directory.Build.props"), Path.Combine(_root, "Directory.Build.props"));
        File.Copy(Path.Combine(repo, "samples", "Directory.Packages.props"), Path.Combine(_root, "Directory.Packages.props"));
        Codalus.Tests.FixtureSdk.Pin(_root);
        var start = new ProcessStartInfo("dotnet", ["build", Path.Combine(Folder, "Requests.csproj"), "-nologo", "-v", "quiet"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(10));
        Assert.True(process.ExitCode == 0, "Requests: " + await output);
    }

    /// <summary>Starts the app on a free port; returns it with its address once it says it started.</summary>
    public async Task<(Process Process, Uri Address)> StartAsync(IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo("dotnet", [Dll, "--urls", "http://127.0.0.1:0"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        var process = Process.Start(start)!;
        while (await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) is { } line)
        {
            if (line.StartsWith("Requests ", StringComparison.Ordinal))
            {
                return (process, new Uri(line.Split(' ')[^1]));
            }
        }

        throw new InvalidOperationException("The app ended before it started: " + await process.StandardError.ReadToEndAsync());
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return ValueTask.CompletedTask;
    }

    private static void Copy(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.EnumerateDirectories(source).Where(d => Path.GetFileName(d) is not ("bin" or "obj")))
        {
            Copy(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }
}

/// <summary>
/// The Requests window's session (M73, ADR 0137) in the diagnostics host, live on samples/Diagnostics/Requests (an
/// ASP.NET Core app with EF Core on SQLite): requests with their commands, parameters, reads, rows and exceptions,
/// the N+1 of /orders, and nothing after the stop.
/// </summary>
public sealed class AppRequestsTests(RequestsAppFixture fixture) : IClassFixture<RequestsAppFixture>, IAsyncLifetime
{
    private DiagnosticsService _diagnostics = null!;

    private static CancellationToken Timeout(int seconds = 120) =>
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken, new CancellationTokenSource(TimeSpan.FromSeconds(seconds)).Token).Token;

    public ValueTask InitializeAsync()
    {
        Assert.True(File.Exists(DiagnosticsFixture.HostPath), $"Diagnostics host not built: {DiagnosticsFixture.HostPath}");
        _diagnostics = new DiagnosticsService(() => ProcessLaunchInfo.FromPath(DiagnosticsFixture.HostPath));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _diagnostics.DisposeAsync();

    [Fact]
    public async Task Requests_arrive_with_their_commands_parameters_and_marks()
    {
        var (app, address) = await fixture.StartAsync();
        try
        {
            var monitor = await _diagnostics.StartRequestsAsync(DiagnosticsTarget.Process(app.Id), Timeout());
            var received = new ConcurrentQueue<AppRequest>();
            monitor.Received += (_, requests) =>
            {
                foreach (var request in requests)
                {
                    received.Enqueue(request);
                }
            };
            using var http = new HttpClient { BaseAddress = address };

            // The session starts listening a moment after the start answers (the bridge enables its listeners as the
            // app's DiagnosticListeners report): a request that isn't seen is sent again until one is.
            await WaitAsync(async () =>
            {
                await http.GetAsync("/orders/2", Timeout());
                return received.Any(r => r.Path == "/orders/2");
            });
            var sent = DateTimeOffset.UtcNow;
            (await http.GetAsync("/orders", Timeout())).EnsureSuccessStatusCode();
            (await http.PostAsync("/orders", null, Timeout())).EnsureSuccessStatusCode();
            Assert.Equal(System.Net.HttpStatusCode.InternalServerError, (await http.GetAsync("/fail?why=test", Timeout())).StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.GetAsync("/orders/999", Timeout())).StatusCode);
            await WaitAsync(() => Task.FromResult(received.Any(r => r.Path == "/orders/999")));

            var thresholds = new RequestThresholds();
            var orders = received.Single(r => r.Path == "/orders" && r.Method == "GET");
            Assert.Equal(200, orders.Status);
            Assert.True(orders.StartedAt >= sent.AddSeconds(-5), $"{orders.StartedAt} vs {sent}");
            Assert.Equal(7, orders.Commands.Count);
            Assert.All(orders.Commands, c => Assert.Equal("EF Core", c.Source));
            Assert.All(orders.Commands, c => Assert.True(c.DurationMilliseconds is >= 0, c.Text));
            Assert.Contains("FROM \"Orders\"", orders.Commands[0].Text, StringComparison.Ordinal);
            Assert.Equal("6", RequestMarks.RowsText(orders.Commands[0]));
            Assert.Equal(["1", "2", "3", "4", "5", "6"], orders.Commands.Skip(1).Select(c => Assert.Single(c.Parameters!).Value));
            Assert.All(orders.Commands.Skip(1), c => Assert.Equal("1", RequestMarks.RowsText(c)));
            var analysis = RequestMarks.Analyze(orders, thresholds);
            Assert.Equal(1, analysis.RepeatedGroups);
            Assert.Equal(6, analysis.RepeatedCommands);
            Assert.Equal(CommandMarks.None, analysis.Commands[0] & CommandMarks.Repeated);
            Assert.All(analysis.Commands.Skip(1), m => Assert.True(m.HasFlag(CommandMarks.Repeated)));
            Assert.False(analysis.Failed);

            var post = received.Single(r => r.Method == "POST");
            Assert.Equal(201, post.Status);
            var insert = Assert.Single(post.Commands);
            Assert.StartsWith("INSERT INTO \"Orders\"", insert.Text, StringComparison.Ordinal);
            Assert.Equal(["1", "99"], insert.Parameters!.Select(p => p.Value));

            var failed = received.Single(r => r.Path == "/fail");
            Assert.Equal("?why=test", failed.Query);
            Assert.Equal(500, failed.Status);
            Assert.Equal("System.InvalidOperationException: The order could not be found.", Assert.Single(failed.Exceptions));
            Assert.True(RequestMarks.Analyze(failed, thresholds).Failed);

            var missing = received.Single(r => r.Path == "/orders/999");
            Assert.Equal(404, missing.Status);
            Assert.Equal("0–1", RequestMarks.RowsText(Assert.Single(missing.Commands)));
            Assert.Contains("GET /orders", RequestMarks.Describe(orders, thresholds, commands: true), StringComparison.Ordinal);
            Assert.Contains("N+1: 6 repeated commands", RequestMarks.Describe(orders, thresholds, commands: false), StringComparison.Ordinal);
            Assert.Equal(received.Count, monitor.Requests.Count);
            Assert.Equal("/orders/999", monitor.Requests[0].Path);

            // Nothing after the stop.
            await monitor.StopAsync(Timeout());
            Assert.False(monitor.IsRunning);
            var count = received.Count;
            (await http.GetAsync("/orders/1", Timeout())).EnsureSuccessStatusCode();
            await Task.Delay(500, TestContext.Current.CancellationToken);
            Assert.Equal(count, received.Count);
        }
        finally
        {
            ProcessTree.Kill(app);
            await app.WaitForExitAsync(TestContext.Current.CancellationToken);
            app.Dispose();
        }
    }

    /// <summary>
    /// M73b: an app whose runtime connects to a diagnostic port's socket (a compose service in fast mode, ADR 0102) is
    /// followed through that socket, as the Requests window follows a compose service.
    /// </summary>
    [Fact]
    public async Task Requests_arrive_through_the_diagnostic_port_socket_the_runtime_connects_to()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A diagnostic port's socket is a Linux and macOS target (M63b).");
        var folder = Path.Combine(Path.GetTempPath(), "codalus-req-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var socket = Path.Combine(folder, "web.sock");
        var (app, address) = await fixture.StartAsync(new Dictionary<string, string> { ["DOTNET_DiagnosticPorts"] = socket + ",connect,nosuspend" });
        try
        {
            var monitor = await _diagnostics.StartRequestsAsync(DiagnosticsTarget.Socket(socket), Timeout());
            Assert.Equal("web", monitor.ProcessName); // the socket's name: the service's
            var received = new ConcurrentQueue<AppRequest>();
            monitor.Received += (_, requests) =>
            {
                foreach (var request in requests)
                {
                    received.Enqueue(request);
                }
            };
            using var http = new HttpClient { BaseAddress = address };
            await WaitAsync(async () =>
            {
                await http.GetAsync("/orders/2", Timeout());
                return received.Any(r => r.Path == "/orders/2" && r.Commands.Count > 0);
            });
            await monitor.StopAsync(Timeout());
        }
        finally
        {
            ProcessTree.Kill(app);
            await app.WaitForExitAsync(TestContext.Current.CancellationToken);
            app.Dispose();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task The_session_ends_when_the_app_exits()
    {
        var (app, _) = await fixture.StartAsync();
        RequestMonitor monitor;
        try
        {
            monitor = await _diagnostics.StartRequestsAsync(DiagnosticsTarget.Process(app.Id), Timeout());
        }
        finally
        {
            ProcessTree.Kill(app);
            await app.WaitForExitAsync(TestContext.Current.CancellationToken);
            app.Dispose();
        }

        Assert.Null(await monitor.Ended.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
        Assert.False(monitor.IsRunning);
    }

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        var token = Timeout(60);
        while (!await condition())
        {
            await Task.Delay(200, token);
        }
    }
}

/// <summary>The requests session's parts without a process (M73): the collector, the marks, the routes.</summary>
public sealed class AppRequestsUnitTests
{
    private static readonly DateTimeOffset s_at = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    private static RequestEvent Event(string source, string name, double ms, int thread = 1, params (string Key, string Value)[] args) =>
        new(source, name, args.ToDictionary(a => a.Key, a => a.Value), s_at.AddMilliseconds(ms), thread);

    [Fact]
    public void The_collector_puts_commands_spans_and_exceptions_in_their_request()
    {
        var collector = new RequestCollector();
        collector.Add(Event(RequestCollector.AspNetCore, "Microsoft.AspNetCore.Hosting.HttpRequestIn.Start", 0, 1, ("Method", "GET"), ("Path", "/a"), ("Query", "?x=1"), ("TraceId", "t1"), ("SpanId", "s1")), 0);
        collector.Add(Event(RequestCollector.AspNetCore, "Microsoft.AspNetCore.Hosting.HttpRequestIn.Start", 1, 2, ("Method", "POST"), ("Path", "/b"), ("TraceId", "t2"), ("SpanId", "s2")), 0);
        collector.Add(Event(RequestCollector.EntityFramework, "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting", 10, 1, ("Id", "c1"), ("Text", " SELECT 1 "), ("Database", "main"), ("TraceId", "t1")), 0);
        collector.Add(Event(RequestCollector.Log, "CommandExecuted", 12, 1, ("Message", "Executed DbCommand (2ms) [Parameters=[@id='5', @name='O''Brien' (Size = 7), @n=NULL], CommandType='Text', CommandTimeout='30']\nSELECT 1")), 0);
        collector.Add(Event(RequestCollector.EntityFramework, "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted", 12, 1, ("Id", "c1"), ("Duration", "00:00:00.0020000"), ("Method", "ExecuteReader")), 0);
        collector.Add(Event(RequestCollector.EntityFramework, "Microsoft.EntityFrameworkCore.Database.Command.DataReaderDisposing", 13, 1, ("Id", "c1"), ("Reads", "3")), 0);
        collector.Add(Event(RequestCollector.EntityFramework, "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting", 14, 2, ("Id", "c2"), ("Text", "UPDATE x"), ("TraceId", "t2")), 0);
        collector.Add(Event(RequestCollector.EntityFramework, "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted", 15, 2, ("Id", "c2"), ("Duration", "00:00:00.0010000"), ("Method", "ExecuteNonQuery"), ("Result", "4")), 0);
        collector.Add(Event("Npgsql", RequestCollector.ActivityStop, 20, 1, ("TraceId", "t1"), ("SpanId", "n1"), ("Duration", "00:00:00.0050000"), ("Tags", "[db.system, postgresql],[db.statement, SELECT a, b FROM t]")), 0);
        collector.Add(Event("System.Net.Http", RequestCollector.ActivityStop, 25, 1, ("TraceId", "t1"), ("SpanId", "h1"), ("Kind", "Client"), ("DisplayName", "GET"), ("Duration", "00:00:00.0040000"), ("Status", "Unset"), ("Tags", "[http.request.method, GET],[url.full, http://x/]")), 0);
        collector.Add(Event(RequestCollector.AspNetCore, "Microsoft.AspNetCore.Diagnostics.UnhandledException", 28, 1, ("Exception", "System.Exception: Boom\r\n   at A.B()"), ("TraceId", "t1")), 0);
        collector.Add(Event(RequestCollector.EntityFramework, "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting", 29, 3, ("Id", "c3"), ("Text", "SELECT outside"), ("TraceId", "elsewhere")), 0);
        collector.Add(Event(RequestCollector.AspNetCore, "Microsoft.AspNetCore.Hosting.HttpRequestIn.Stop", 30, 1, ("Status", "500"), ("TraceId", "t1"), ("SpanId", "s1"), ("Duration", "00:00:00.0300000")), 1000);
        collector.Add(Event(RequestCollector.AspNetCore, "Microsoft.AspNetCore.Hosting.HttpRequestIn.Start", 31, 1, ("Method", "GET"), ("Path", "/c"), ("TraceId", "t3"), ("SpanId", "s3")), 1000);

        Assert.Empty(collector.Drain(1050)); // not settled yet
        var request = Assert.Single(collector.Drain(1100));
        Assert.Equal(("GET", "/a", "?x=1", 500), (request.Method, request.Path, request.Query, request.Status));
        Assert.Equal(30, request.DurationMilliseconds, 3);
        Assert.Equal(s_at, request.StartedAt);
        Assert.Equal("t1-s1", request.Id);
        Assert.Equal(2, request.Commands.Count);
        var ef = request.Commands[0];
        Assert.Equal(("SELECT 1", "main", "EF Core", 10d, 2d, 3), (ef.Text, ef.Database, ef.Source, ef.OffsetMilliseconds, ef.DurationMilliseconds!.Value, ef.Reads!.Value));
        Assert.Equal([("@id", "5", (string?)null), ("@name", "O'Brien", "(Size = 7)"), ("@n", "NULL", null)], ef.Parameters!.Select(p => (p.Name, p.Value, p.Details)));
        var npgsql = request.Commands[1];
        Assert.Equal(("SELECT a, b FROM t", "Npgsql", 15d, 5d), (npgsql.Text, npgsql.Source, npgsql.OffsetMilliseconds, npgsql.DurationMilliseconds!.Value));
        var span = Assert.Single(request.Spans);
        Assert.Equal(("GET", "System.Net.Http", "Client", (string?)null, 21d), (span.Name, span.Source, span.Kind, span.Status, span.OffsetMilliseconds));
        Assert.Equal("http.request.method=GET, url.full=http://x/", span.Tags);
        Assert.Equal("System.Exception: Boom", Assert.Single(request.Exceptions));
        Assert.Equal(2, collector.OpenCount); // /b and /c are still open

        collector.Add(Event(RequestCollector.AspNetCore, "Microsoft.AspNetCore.Hosting.HttpRequestIn.Stop", 40, 2, ("Status", "200"), ("TraceId", "t2"), ("SpanId", "s2")), 2000);
        var post = Assert.Single(collector.Drain(2000, all: true));
        Assert.Equal(39, post.DurationMilliseconds, 3); // from the events' times when the stop has no duration
        Assert.Equal(4, Assert.Single(post.Commands).RowsAffected);
    }

    [Fact]
    public void An_npgsql_span_of_a_command_ef_core_reported_is_not_a_second_command()
    {
        var collector = new RequestCollector();
        collector.Add(Event(RequestCollector.AspNetCore, "Microsoft.AspNetCore.Hosting.HttpRequestIn.Start", 0, 1, ("Method", "GET"), ("Path", "/"), ("TraceId", "t"), ("SpanId", "s")), 0);
        collector.Add(Event(RequestCollector.EntityFramework, "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting", 10, 1, ("Id", "c"), ("Text", "SELECT 1"), ("TraceId", "t")), 0);
        collector.Add(Event(RequestCollector.EntityFramework, "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted", 13, 1, ("Id", "c"), ("Duration", "00:00:00.0030000")), 0);
        collector.Add(Event("Npgsql", RequestCollector.ActivityStop, 12.5, 1, ("TraceId", "t"), ("SpanId", "n"), ("Duration", "00:00:00.0020000"), ("Tags", "[db.query.text, SELECT 1]")), 0);
        collector.Add(Event(RequestCollector.AspNetCore, "Microsoft.AspNetCore.Hosting.HttpRequestIn.Stop", 20, 1, ("Status", "200"), ("TraceId", "t"), ("SpanId", "s")), 0);
        Assert.Single(Assert.Single(collector.Drain(1000)).Commands);
    }

    [Fact]
    public void Literals_are_normalized_so_a_query_per_row_reads_the_same()
    {
        Assert.Equal("SELECT * FROM t WHERE id = ? AND name = ? AND x IN (?)", RequestMarks.Normalize("SELECT *\n  FROM t WHERE id = 42 AND name = N'O''Brien' AND x IN (1, 2,3)"));
        Assert.Equal("SELECT c1, t2.c3 FROM t2 WHERE a = @p0", RequestMarks.Normalize("SELECT c1, t2.c3 FROM t2 WHERE a = @p0"));
        Assert.Equal("SELECT ? LIMIT ?", RequestMarks.Normalize("SELECT -1.5 LIMIT 2"));
    }

    [Fact]
    public void Marks_follow_the_thresholds()
    {
        AppCommand Command(string text, double duration, string? error = null) => new(0, duration, text, null, "EF Core", Error: error);
        var request = new AppRequest("id", s_at, "GET", "/", null, 200, 1500,
            [Command("SELECT 1", 150), .. Enumerable.Range(1, 3).Select(i => Command($"SELECT * FROM t WHERE id = {i}", 1)), Command("UPDATE t", 1, "locked")],
            [], []);
        var analysis = RequestMarks.Analyze(request, new RequestThresholds(RepeatedCommands: 3));
        Assert.True(analysis.Slow);
        Assert.False(analysis.Failed);
        Assert.Equal((1, 3, 1, 1), (analysis.RepeatedGroups, analysis.RepeatedCommands, analysis.SlowCommands, analysis.FailedCommands));
        Assert.Equal([CommandMarks.Slow, CommandMarks.Repeated, CommandMarks.Repeated, CommandMarks.Repeated, CommandMarks.Failed], analysis.Commands);
        Assert.Equal(0, RequestMarks.Analyze(request, new RequestThresholds()).RepeatedGroups);
        Assert.False(RequestMarks.Analyze(request, new RequestThresholds(SlowRequestMilliseconds: 2000)).Slow);
        Assert.Equal("GET http://localhost:5000/orders?x=1\n", RequestMarks.HttpRequest(request with { Path = "/orders", Query = "?x=1" }, "http://localhost:5000/"));
    }

    [Fact]
    public void A_request_finds_the_endpoint_that_served_it()
    {
        (string, string)[] endpoints =
        [
            ("GET", "/orders"),
            ("GET", "/orders/{id:int}"),
            ("POST", "/orders"),
            ("GET", "/orders/{name}"),
            ("*", "/files/{**path}"),
            ("GET,HEAD", "/api/{controller}/{id?}"),
            ("GET", "/report/{name}.{ext}"),
        ];
        Assert.Equal(0, RouteTemplates.Match("GET", "/orders", endpoints));
        Assert.Equal(2, RouteTemplates.Match("POST", "/Orders/", endpoints));
        Assert.Equal(1, RouteTemplates.Match("GET", "/orders/5", endpoints));
        Assert.Equal(3, RouteTemplates.Match("GET", "/orders/latest", endpoints));
        Assert.Equal(4, RouteTemplates.Match("DELETE", "/files/a/b.txt", endpoints));
        Assert.Equal(5, RouteTemplates.Match("HEAD", "/api/items", endpoints));
        Assert.Equal(5, RouteTemplates.Match("GET", "/api/items/3", endpoints));
        Assert.Equal(6, RouteTemplates.Match("GET", "/report/sales.csv", endpoints));
        Assert.Null(RouteTemplates.Match("PUT", "/orders", endpoints));
        Assert.Null(RouteTemplates.Match("GET", "/nothing/here", endpoints));
    }
}
