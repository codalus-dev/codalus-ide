using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Diagnostics.Protocol;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Ai.Ide;
using Codalus.Workbench.Diagnostics;

namespace Codalus.Shell.Tests;

/// <summary>
/// The Requests window (M73, ADR 0137): its list, marks, filters and details on a stand-in session, and, live, the app
/// run from the IDE followed while the window is open, read by the agents' app_requests (samples/Diagnostics/Requests).
/// </summary>
[Collection(TableStatesSerial.Name)]
public sealed class RequestsWindowTests
{
    private static readonly DateTimeOffset s_start = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    private static AppCommand Command(double at, double ms, string text, int? reads = null, string? error = null) =>
        new(at, ms, text, "main", "Microsoft.EntityFrameworkCore", reads, Error: error, Parameters: [new AppParameter("@p0", "1", "(DbType = Int32)")]);

    private static AppRequest Request(string id, string method, string path, int status, double ms, IReadOnlyList<AppCommand>? commands = null, IReadOnlyList<string>? exceptions = null, int second = 0) =>
        new(id, s_start.AddSeconds(second), method, path, null, status, ms, commands ?? [], [], exceptions ?? []);

    private static readonly AspNetEndpoint s_orders = new("GET", "/orders/{id:int}", "Program.GetOrder", "MinimalApi", "Requests", "/src/Requests/Requests.csproj",
        new LanguageServices.Protocol.Location("file:///src/Requests/Program.cs", new LanguageServices.Protocol.Range(new Position(40, 0), new Position(40, 10))));

    [AvaloniaFact]
    public async Task Requests_list_the_newest_first_with_marks_filters_and_details()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        var service = new DiagnosticsService(() => null);
        var copied = new List<string>();
        var opened = new List<string>();
        AppRequest? asHttp = null;
        AspNetEndpoint? went = null;
        var vm = new RequestsViewModel(service, () => new RequestThresholds(), r => r.Path.StartsWith("/orders/", StringComparison.Ordinal) ? s_orders : null)
        {
            CopyText = text => { copied.Add(text); return Task.CompletedTask; },
            OpenCommand = text => { opened.Add(text); return Task.CompletedTask; },
            CopyHttp = r => { asHttp = r; return Task.CompletedTask; },
            OpenEndpoint = e => { went = e; return Task.CompletedTask; },
        };
        var monitor = new RequestMonitor(service, "r1", DiagnosticsTarget.Process(4242));
        vm.Attach(new RequestTarget("Requests", 4242, "/src/Requests/Requests.csproj", RequestTarget.Run, "http://127.0.0.1:5174"), monitor);
        var view = new RequestsView { DataContext = vm };
        var window = new Window { Width = 1200, Height = 700, Content = view };
        window.Show();
        try
        {
            // An N+1 (six of the same query), a fast request, a slow one and a failed one.
            var repeated = Enumerable.Range(0, 6).Select(i => Command(5 + i, 0.4, "SELECT \"c\".\"Name\" FROM \"Customers\" AS \"c\" WHERE \"c\".\"Id\" = @p0 LIMIT 2", reads: 2)).ToList();
            monitor.OnRequests(
            [
                Request("a", "GET", "/orders", 200, 30, [Command(1, 2, "SELECT * FROM \"Orders\"", reads: 7), .. repeated], second: 0),
                Request("b", "GET", "/orders/2", 200, 5, [Command(1, 1, "SELECT 1", reads: 2)], second: 1),
                Request("c", "GET", "/slow", 200, 1200, [Command(1100, 150, "SELECT COUNT(*) FROM \"Orders\"", reads: 2)], second: 2),
                Request("d", "GET", "/fail", 500, 3, exceptions: ["System.InvalidOperationException: The order could not be found."], second: 3),
            ]);
            await ShellFixture.PumpUntil(() => vm.Rows.Count == 4, seconds: 10);
            Assert.Equal(["/fail", "/slow", "/orders/2", "/orders"], vm.Rows.Select(r => r.Path));
            Assert.Contains("4 requests", vm.Status, StringComparison.Ordinal);

            var orders = vm.Rows.Single(r => r.Path == "/orders");
            Assert.Equal("N+1 (6)", orders.Marks);
            // The UI's numbers are in the user's culture: "4,4 ms" in Greek or German.
            Assert.Equal($"7 in {4.4.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture)} ms", orders.Commands);
            Assert.Equal("/orders/{id:int}", vm.Rows.Single(r => r.Path == "/orders/2").Route);
            Assert.Equal("slow commands (1), slow", vm.Rows.Single(r => r.Path == "/slow").Marks);
            var failed = vm.Rows.Single(r => r.Path == "/fail");
            Assert.True(failed.IsError);
            Assert.Equal("exception", failed.Marks);
            Assert.False(vm.Rows.Single(r => r.Path == "/orders/2").IsMarked);

            // The view's table follows its header.
            ShellFixture.Pump();
            var header = view.GetVisualDescendants().OfType<TableHeader>().First(h => h.Name == "Header");
            Assert.Equal(8, header.Columns.Count);
            Assert.Equal(4, ((ListBox)header.Target!).GetVisualDescendants().OfType<ListBoxItem>().Count());

            // Filters: by path, by status, and only the marked ones.
            vm.Filter = "orders";
            Assert.Equal(["/orders/2", "/orders"], vm.Rows.Select(r => r.Path));
            vm.Filter = "500";
            Assert.Equal(["/fail"], vm.Rows.Select(r => r.Path));
            vm.Filter = string.Empty;
            vm.MarkedOnly = true;
            Assert.Equal(["/fail", "/slow", "/orders"], vm.Rows.Select(r => r.Path));
            vm.MarkedOnly = false;

            // The details: the commands, the first marked one selected, its text with its parameters.
            vm.Selected = orders;
            Assert.Equal(7, vm.CommandRows.Count);
            Assert.Equal("2", vm.SelectedCommand!.Number);
            Assert.True(vm.SelectedCommand.IsRepeated);
            Assert.Equal("1", vm.SelectedCommand.Rows);
            Assert.Contains("@p0 = 1 (DbType = Int32)", vm.CommandDetails, StringComparison.Ordinal);
            Assert.Equal("GET /orders → 200 in 30 ms, 7 commands", vm.SelectedSummary);
            Assert.False(vm.HasEndpoint);
            await vm.OpenCommandAsync();
            Assert.StartsWith("SELECT \"c\".\"Name\"", Assert.Single(opened), StringComparison.Ordinal);
            await vm.CopyAsync();
            Assert.Contains("[N+1: 6 repeated commands in 1 group(s)]", Assert.Single(copied), StringComparison.Ordinal);

            vm.Selected = vm.Rows.Single(r => r.Path == "/orders/2");
            Assert.True(vm.HasEndpoint);
            Assert.EndsWith("; handled by Program.GetOrder (/orders/{id:int})", vm.SelectedSummary, StringComparison.Ordinal);
            await vm.GoToEndpointAsync();
            Assert.Same(s_orders, went);
            await vm.CopyAsHttpAsync();
            Assert.Equal("b", asHttp!.Id);

            vm.Selected = failed;
            Assert.True(vm.HasExceptions);
            Assert.Equal("System.InvalidOperationException: The order could not be found.", vm.SelectedExceptions);

            // A threshold changed: the marks again.
            var strict = new RequestsViewModel(service, () => new RequestThresholds(RepeatedCommands: 10), _ => null);
            strict.Attach(new RequestTarget("Requests", 4242, null, RequestTarget.Run, null), monitor);
            monitor.OnRequests([Request("e", "GET", "/orders", 200, 30, [.. repeated], second: 4)]);
            await ShellFixture.PumpUntil(() => strict.Rows.Count == 1, seconds: 10);
            Assert.Equal(string.Empty, strict.Rows[0].Marks);

            // What the agents' tool gives: the newest first, to a path.
            Assert.StartsWith("GET /orders → 200", vm.Describe(1, commands: false), StringComparison.Ordinal);
            Assert.StartsWith("GET /orders/2 → 200", vm.Describe(5, commands: false, path: "/orders/"), StringComparison.Ordinal);

            vm.Clear();
            Assert.Empty(vm.Rows);
            Assert.True(vm.IsEmpty);
        }
        finally
        {
            window.Close();
            vm.Dispose();
            TableStates.Restore(null);
        }
    }

    [AvaloniaFact]
    public async Task The_window_keeps_following_its_app_and_says_when_the_host_is_missing()
    {
        await using var f = ShellFixture.Create();
        var vm = new RequestsViewModel(new DiagnosticsService(() => null), () => new RequestThresholds(), _ => null);
        Assert.Equal("Run, debug or profile an ASP.NET Core app to see the requests it serves.", vm.Status);

        var run = new RequestTarget("Requests", 100, "/a.csproj", RequestTarget.Run, null);
        var debugged = new RequestTarget("Api", 200, "/b.csproj", RequestTarget.Debugged, null);
        vm.SetTargets([run]);
        Assert.Same(run, vm.Target);
        Assert.False(vm.HasChoice);
        await ShellFixture.PumpUntil(() => vm.Status!.Contains("codalus-diaghost", StringComparison.Ordinal), seconds: 10);

        // A newer app starts: the window keeps the one it follows, and offers both.
        vm.SetTargets([debugged, run with { Address = "http://localhost:5000" }]);
        Assert.Equal(100, vm.Target!.ProcessId);
        Assert.Equal("http://localhost:5000", vm.Target.Address);
        Assert.True(vm.HasChoice);
        Assert.Equal("Api (debugged, 200)", debugged.Title);

        // Its app ends: the newest is followed.
        vm.SetTargets([debugged]);
        Assert.Same(debugged, vm.Target);

        vm.SetTargets([]);
        Assert.Null(vm.Target);
        await ShellFixture.PumpUntil(() => vm.Status == "Run, debug or profile an ASP.NET Core app to see the requests it serves.", seconds: 10);
    }

    [AvaloniaFact]
    public async Task Another_app_starts_an_empty_list_and_a_restart_of_the_same_app_keeps_it()
    {
        // Found by hand: switching from the back compose service to the front kept the back's rows under "front: 2 requests".
        await using var f = ShellFixture.Create();
        var service = new DiagnosticsService(() => null);
        var vm = new RequestsViewModel(service, () => new RequestThresholds(), _ => null);
        var socket = Path.Combine(Path.GetTempPath(), "codalus-diag");
        var back = new RequestTarget("back", 0, "/src/Back/Back.csproj", RequestTarget.Compose, null, Path.Combine(socket, "back.sock"));
        var front = new RequestTarget("front", 0, "/src/Front/Front.csproj", RequestTarget.Compose, null, Path.Combine(socket, "front.sock"));
        var monitor = new RequestMonitor(service, "r1", back.Diagnostics);
        vm.Attach(back, monitor);
        monitor.OnRequests([Request("a", "GET", "/", 200, 9), Request("b", "GET", "/missing", 404, 12, second: 1)]);
        await ShellFixture.PumpUntil(() => vm.Rows.Count == 2, seconds: 10);

        // The same app in a new process (dotnet watch restarted it): its requests stay.
        var watch = new RequestTarget("App", 300, "/src/App/App.csproj", RequestTarget.Watch, null);
        var watchMonitor = new RequestMonitor(service, "r2", watch.Diagnostics);
        vm.Attach(watch, watchMonitor);
        Assert.Empty(vm.Rows); // another app than the back
        watchMonitor.OnRequests([Request("c", "GET", "/orders", 200, 5)]);
        await ShellFixture.PumpUntil(() => vm.Rows.Count == 1, seconds: 10);
        Assert.Equal("Following App (dotnet watch, 300): 1 request", vm.Status); // not "1 requests"
        vm.SetTargets([watch with { ProcessId = 301 }]);
        Assert.Equal(301, vm.Target!.ProcessId);
        Assert.Equal(["/orders"], vm.Rows.Select(r => r.Path));

        // Another app picked in the box: none of the first one's requests are listed under it.
        vm.SetTargets([watch with { ProcessId = 301 }, front]);
        vm.Target = front;
        Assert.Empty(vm.Rows);
        Assert.True(vm.IsEmpty);
    }

    [AvaloniaFact]
    public async Task Compose_services_aspire_resources_and_dotnet_watch_apps_are_targets_of_their_own()
    {
        // M73b: a compose service is reached through the diagnostic port its runtime connects to, the others by their id.
        await using var f = ShellFixture.Create();
        var vm = new RequestsViewModel(new DiagnosticsService(() => null), () => new RequestThresholds(), _ => null);
        var socket = Path.Combine(Path.GetTempPath(), "codalus-diag", "web.sock");
        var compose = new RequestTarget("web", 0, "/src/Web/Web.csproj", RequestTarget.Compose, null, socket);
        var watch = new RequestTarget("App", 300, "/src/App/App.csproj", RequestTarget.Watch, null);
        var aspire = new RequestTarget("api", 400, "/src/Api/Api.csproj", RequestTarget.Aspire, null);
        Assert.Equal("web (compose service)", compose.Title);
        Assert.Equal("App (dotnet watch, 300)", watch.Title);
        Assert.Equal("api (Aspire resource, 400)", aspire.Title);
        Assert.Equal(socket, compose.Key);
        Assert.Equal(new DiagnosticsTarget(0, socket), compose.Diagnostics);
        Assert.Equal(DiagnosticsTarget.Process(300), watch.Diagnostics);

        vm.SetTargets([compose]);
        Assert.Same(compose, vm.Target);

        // Newer apps start: the window keeps following the service (by its port, not its id, which is 0).
        vm.SetTargets([watch, aspire, compose with { Address = "http://localhost:8080" }]);
        Assert.Equal(socket, vm.Target!.Port);
        Assert.Equal("http://localhost:8080", vm.Target.Address);

        // dotnet watch restarts the app (a rude edit): the new process is followed.
        vm.Target = watch;
        vm.SetTargets([watch with { ProcessId = 301 }, aspire]);
        Assert.Equal(301, vm.Target!.ProcessId);
        Assert.Equal(RequestTarget.Watch, vm.Target.Kind);

        vm.SetTargets([]);
        Assert.Null(vm.Target);
    }

    [AvaloniaFact]
    public async Task The_window_follows_the_app_start_with_hot_reload_runs()
    {
        // Start with Hot Reload runs the app under dotnet watch: the window follows the app's process, which the agent
        // names, not the watcher's. It never did from the Output window (the agent wasn't asked to say it; the 1.4 QA pass).
        await using var f = ShellFixture.Create();
        var folder = f.CopySample(Path.Combine("Diagnostics", "Requests"));
        File.WriteAllText(Path.Combine(folder, "Properties", "launchSettings.json"),
            """{ "profiles": { "http": { "commandName": "Project", "applicationUrl": "http://127.0.0.1:0", "environmentVariables": { "ASPNETCORE_ENVIRONMENT": "Development" } } } }""");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "Requests.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 1 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 180);
        f.Shell.SetStartupProject(Path.Combine(folder, "Requests.csproj"));
        try
        {
            f.Shell.ShowRequests();
            await f.Shell.StartWithHotReloadAsync();
            var program = f.Shell.Runs.Running.Single(p => !p.HasExited);
            Assert.NotNull(program.HotReload);
            var address = new Uri(await program.Listening.WaitAsync(TimeSpan.FromSeconds(180)));
            await ShellFixture.PumpUntil(() => f.Shell.Requests.Target is { Kind: RequestTarget.Watch }, seconds: 60);
            Assert.Equal(program.HotReload!.AppProcessId, f.Shell.Requests.Target!.ProcessId);
            Assert.NotEqual(program.ProcessId, f.Shell.Requests.Target.ProcessId);

            // A GET every 2 s until one is listed: the first may come before the window's session reaches the app.
            using var http = new HttpClient { BaseAddress = address };
            var sent = new List<Task<HttpResponseMessage>>();
            var since = System.Diagnostics.Stopwatch.StartNew();
            await ShellFixture.PumpUntil(() =>
            {
                if (f.Shell.Requests.Rows.Any(r => r.Path == "/orders"))
                {
                    return true;
                }

                if (sent.Count == 0 || since.Elapsed > TimeSpan.FromSeconds(2))
                {
                    sent.Add(http.GetAsync("/orders"));
                    since.Restart();
                }

                return false;
            }, seconds: 90, () => "the window didn't list GET /orders: " + f.Shell.Requests.Status);
            foreach (var response in await Task.WhenAll(sent))
            {
                Assert.True(response.IsSuccessStatusCode);
                response.Dispose();
            }
        }
        finally
        {
            foreach (var running in f.Shell.Runs.Running)
            {
                await running.StopAsync();
            }
        }
    }

    [AvaloniaFact]
    public async Task Opened_by_its_view_command_while_the_app_runs_the_window_follows_it()
    {
        // View: Requests (Feature Search, the palette) only showed the window: it stayed idle while the app ran, until the
        // next one started. The same for Diagnostic Tools (the 1.4 hand check).
        await using var f = ShellFixture.Create();
        var folder = f.CopySample(Path.Combine("Diagnostics", "Requests"));
        File.WriteAllText(Path.Combine(folder, "Properties", "launchSettings.json"),
            """{ "profiles": { "http": { "commandName": "Project", "applicationUrl": "http://127.0.0.1:0", "environmentVariables": { "ASPNETCORE_ENVIRONMENT": "Development" } } } }""");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "Requests.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 1 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 180);
        f.Shell.SetStartupProject(Path.Combine(folder, "Requests.csproj"));
        try
        {
            var started = await f.Shell.IdeToolAsync("run_project", JsonElement.Parse("{}"), "Claude", CancellationToken.None);
            Assert.False(started.IsError, started.Text);
            var program = f.Shell.Runs.Running.Single(p => !p.HasExited);
            Assert.False(f.Shell.Layout.IsVisible(RequestsViewModel.ToolWindowId));

            await f.Shell.Workbench.Commands.ExecuteAsync("workbench.view." + RequestsViewModel.ToolWindowId, CancellationToken.None);
            await f.Shell.Workbench.Commands.ExecuteAsync("workbench.view." + DiagnosticToolsViewModel.ToolWindowId, CancellationToken.None);
            await ShellFixture.PumpUntil(() => f.Shell.Requests.Target is not null && f.Shell.DiagnosticTools.ProcessName is { Length: > 0 }, seconds: 10,
                () => $"Requests: {f.Shell.Requests.Target?.Title ?? "no target"} ({f.Shell.Requests.Status}); Diagnostic Tools: '{f.Shell.DiagnosticTools.ProcessName}'");
            Assert.Equal(program.ProcessId, f.Shell.Requests.Target!.ProcessId);
            Assert.Equal(program.Name, f.Shell.DiagnosticTools.ProcessName);
        }
        finally
        {
            foreach (var running in f.Shell.Runs.Running)
            {
                await running.StopAsync();
            }
        }
    }

    [AvaloniaFact]
    public async Task An_agent_reads_the_requests_of_the_app_run_from_the_ide()
    {
        await using var f = ShellFixture.Create();
        var none = await f.Shell.IdeToolAsync("app_requests", JsonElement.Parse("{}"), "Claude", CancellationToken.None);
        Assert.True(none.IsError);
        Assert.Contains("run_project or debug_start", none.Text, StringComparison.Ordinal);

        var folder = f.CopySample(Path.Combine("Diagnostics", "Requests"));
        File.WriteAllText(Path.Combine(folder, "Properties", "launchSettings.json"),
            """{ "profiles": { "http": { "commandName": "Project", "applicationUrl": "http://127.0.0.1:0", "environmentVariables": { "ASPNETCORE_ENVIRONMENT": "Development" } } } }""");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "Requests.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 1 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 180);
        f.Shell.SetStartupProject(Path.Combine(folder, "Requests.csproj"));
        try
        {
            var started = await f.Shell.IdeToolAsync("run_project", JsonElement.Parse("{}"), "Claude", CancellationToken.None);
            Assert.False(started.IsError, started.Text);
            var program = f.Shell.Runs.Running.Single(p => !p.HasExited);
            var address = new Uri(await program.Listening.WaitAsync(TimeSpan.FromSeconds(60)));

            // The first call opens the window, which starts listening to the app.
            var first = await f.Shell.IdeToolAsync("app_requests", JsonElement.Parse("{}"), "Claude", CancellationToken.None);
            Assert.False(first.IsError, first.Text + "\n" + f.Shell.Requests.Status);
            Assert.True(f.Shell.Layout.IsVisible(RequestsViewModel.ToolWindowId));
            Assert.Equal(program.ProcessId, f.Shell.Requests.Target!.ProcessId);

            using var http = new HttpClient { BaseAddress = address };
            var text = string.Empty;
            for (var deadline = DateTime.UtcNow.AddSeconds(60); !text.Contains("GET /orders → 200", StringComparison.Ordinal); await Task.Delay(500))
            {
                Assert.True(DateTime.UtcNow < deadline, "app_requests didn't list GET /orders:\n" + text + "\n" + f.Shell.Requests.Status);
                using (await http.GetAsync("/orders"))
                {
                }

                text = (await f.Shell.IdeToolAsync("app_requests", JsonElement.Parse("""{"path":"/orders"}"""), "Claude", CancellationToken.None)).Text;
            }

            Assert.Contains("N+1", text, StringComparison.Ordinal);
            Assert.Contains("FROM \"Customers\"", text, StringComparison.Ordinal);

            // Closing the window stops listening.
            f.Shell.Layout.CloseToolWindow(RequestsViewModel.ToolWindowId);
            await ShellFixture.PumpUntil(() => f.Shell.Requests.Monitor is null && f.Shell.Requests.Target is null, seconds: 30);
        }
        finally
        {
            foreach (var running in f.Shell.Runs.Running)
            {
                await running.StopAsync();
            }
        }
    }
}
