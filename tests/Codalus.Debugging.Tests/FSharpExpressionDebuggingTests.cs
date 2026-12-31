using System.Diagnostics;
using System.Threading.Channels;
using Codalus.Workbench.Debugging;

namespace Codalus.Debugging.Tests;

/// <summary>An F# program built once for <see cref="FSharpExpressionDebuggingTests"/>: a function, a closure, a generic function, a member, a task and top-level code to stop in.</summary>
public sealed class FSharpProgramFixture : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Codalus.Platform.RealPath.Resolve(Path.GetTempPath()), "codalus fsexpr " + Guid.NewGuid().ToString("N"));

    /// <summary>In a path with spaces, as the .NET runtime's own is on Windows ("C:\Program Files\dotnet").</summary>
    public string Folder => Path.Combine(_root, "Shop");

    public string Orders => Path.Combine(Folder, "Orders.fs");

    public string Program => Path.Combine(Folder, "program.fs");

    public string Dll => Path.Combine(Folder, "bin", "Debug", "net10.0", "Shop.dll");

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Folder);
        Codalus.Tests.FixtureSdk.Pin(_root);
        await File.WriteAllTextAsync(Path.Combine(Folder, "Shop.fsproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><SatelliteResourceLanguages>en</SatelliteResourceLanguages></PropertyGroup>
              <ItemGroup><Compile Include="Orders.fs" /><Compile Include="program.fs" /></ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(Orders, """
            namespace Contoso.Shop

            open System.Threading.Tasks

            type Size =
                | Small
                | Boxed of width: int * height: int

            type Item = { Name: string; Price: float; Size: Size }

            type internal Audit = { Entries: int }

            [<RequireQualifiedAccess>]
            module Rates =
                let tax = 0.25

            module List =
                let second (items: 'a list) = items.Tail.Head

            [<AutoOpen>]
            module Pricing =
                let private discount (rate: float) (price: float) = price * (1.0 - rate)
                let private reported (label: string, price: float) = printfn "%s %f" label price
                let private standard = 0.5
                let internal doubled (price: float) = price * 2.0

                let total (items: Item list) limit (note: string option) =
                    let prices = items |> List.map (fun i -> i.Price)
                    let pair = "tea", 3
                    let audit = { Entries = 2 }
                    let mutable count = items.Length
                    let ``the note`` = note
                    count <- count + 1
                    let sum = List.sum prices
                    reported ("sum", discount standard (doubled sum)) // [total]
                    sum + float (count + limit + snd pair + audit.Entries) + (if ``the note``.IsSome then 1.0 else 0.0)

                let over (limit: float) (items: Item list) =
                    items |> List.filter (fun item ->
                        let price = doubled item.Price
                        price > limit) // [closure]

                let largest<'k when 'k: comparison> (key: Item -> 'k) (items: Item list) =
                    let keys = items |> List.map key
                    List.max keys // [generic]

            type Cart(items: Item list) =
                let mutable visits = 0
                member cart.Items = items
                member cart.Visit(times: int) =
                    visits <- visits + times
                    cart.Items.Length + visits // [member]

            module Work =
                let run (items: Item list) = task {
                    let names = items |> List.map (fun i -> i.Name)
                    do! Task.Delay 1
                    return String.concat "," names // [task]
                }
            """);
        await File.WriteAllTextAsync(Program, """
            open Contoso.Shop

            let items = [ { Name = "Tea"; Price = 4.0; Size = Small }; { Name = "Rack"; Price = 20.0; Size = Boxed(2, 3) } ]
            let private shown = 7
            printfn "%f" (total items 1 (Some "gift"))
            printfn "%d" (over 10.0 items).Length
            printfn "%s" (largest (fun i -> i.Name) items)
            printfn "%d" (Cart(items).Visit 2)
            printfn "%s" ((Work.run items).Result)
            let last = items.Head // [top]
            printfn "%s %d" last.Name shown // [end]
            """);
        var start = new ProcessStartInfo("dotnet", ["build", Folder, "-nologo", "-v", "quiet"]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await output);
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
}

/// <summary>
/// M97 (ADR 0168): F# expressions in an F# frame under the Codalus debugger. What the debugger reads by itself, and the
/// rest compiled by the SDK's F# compiler, with no IDE to ask (<see cref="DebugService.ExpressionCompiler"/> isn't set).
/// </summary>
public sealed class FSharpExpressionDebuggingTests(FSharpProgramFixture program) : IClassFixture<FSharpProgramFixture>, IAsyncDisposable
{
    private readonly Channel<StopInfo> _stops = Channel.CreateUnbounded<StopInfo>();
    private readonly System.Text.StringBuilder _output = new();
    private readonly DebugService _debug = new(() => null) { AdapterSetting = () => DebugService.CodalusAdapter, CoreClrAdapter = DebuggeeFixture.CodalusAdapter };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _debug.DisposeAsync();

    private async Task StopAtAsync(string file, string marker, string? condition = null, string? log = null)
    {
        _debug.Stopped += (_, stop) => _stops.Writer.TryWrite(stop);
        _debug.Output += (_, o) =>
        {
            lock (_output)
            {
                _output.Append(o.Text);
            }
        };
        _debug.Breakpoints.Set(new BreakpointSpec(file, Line(file, marker), Condition: condition, LogMessage: log));
        await _debug.LaunchAsync(DebuggeeFixture.DotnetHost, ["exec", program.Dll], program.Folder, new Dictionary<string, string>(), Ct);
        await NextStopAsync();
    }

    private async Task NextStopAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            await _stops.Reader.ReadAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            Assert.Fail($"No stop within 60 seconds ({_debug.State}).\n{Output()}");
        }
    }

    private string Output()
    {
        lock (_output)
        {
            return _output.ToString();
        }
    }

    private static int Line(string file, string marker) => DebuggeeFixture.Line(file, marker);

    private async Task<string> EvalAsync(string expression)
    {
        try
        {
            return (await _debug.EvaluateAsync(expression, "watch", Ct)).Result;
        }
        catch (Codalus.Debugging.DapException ex)
        {
            return "! " + ex.Message;
        }
    }

    private async Task HoldAsync(params (string Expression, string Value)[] expected)
    {
        var values = new List<(string, string)>();
        foreach (var (expression, _) in expected)
        {
            values.Add((expression, await EvalAsync(expression)));
        }

        Assert.Equal(string.Join('\n', expected.Select(e => $"{e.Expression} => {e.Value}")), string.Join('\n', values.Select(v => $"{v.Item1} => {v.Item2}")));
    }

    [Fact]
    public async Task A_function_s_frame_reads_fsharp()
    {
        await StopAtAsync(program.Orders, "total");

        // Read by the debugger itself.
        await HoldAsync(
            ("count = 3", "true"),
            ("count <> 3 || not (limit = 1)", "false"),
            ("count &&& 1", "1"),
            ("items.[1].Name", "\"Rack\""),
            ("items[0].Price > 3", "true"),
            ("items.Length", "2"),
            ("note = None", "false"),
            ("note.Value", "\"gift\""),
            ("``the note``.Value.Length", "4"),
            ("if limit = 1 then \"one\" else \"more\"", "\"one\""),
            ("count == 3 && note != null", "true"));

        // Compiled.
        await HoldAsync(
            ("items |> List.filter (fun i -> i.Price > 10.0) |> List.length", "1"),
            ("List.length items", "2"),
            ("items |> List.sumBy (fun i -> i.Price)", "24"),
            ("note = Some \"gift\"", "true"),
            ("match note with Some text -> text.Length | None -> 0", "4"),
            ("fst pair + string (snd pair)", "\"tea3\""),
            ("items = [ items.Head; items.Tail.Head ]", "true"),
            ("(List.second items).Size = Boxed(2, 3)", "true"),
            ("Rates.tax * 2.0", "0.5"),
            ("audit.Entries + (let a: Audit = audit in a.Entries)", "4"),
            ("doubled sum", "48"),
            ("discount standard 10.0", "5"),
            ("reported (\"again\", 1.0)", "null"),
            ("let half = sum / 2.0\nhalf + 1.0", "13"));
        Assert.Contains("again 1.0", Output(), StringComparison.Ordinal);

        // The compiler's words for what doesn't compile; what throws says what it threw.
        Assert.Contains("FS0039", await EvalAsync("itemz |> List.length"), StringComparison.Ordinal);
        Assert.Contains("FS0001", await EvalAsync("List.length 3"), StringComparison.Ordinal);
        Assert.Contains("System.ArgumentException", await EvalAsync("List.head (List.filter (fun i -> i.Price > 100.0) items)"), StringComparison.Ordinal);

        // The compiled assemblies aren't the program's modules.
        Assert.DoesNotContain(_debug.Modules, m => m.Name.Contains("CodalusExpression", StringComparison.Ordinal));
    }

    /// <summary>F#'s own values are shown as F# writes them, and a local whose name isn't an identifier can be watched.</summary>
    [Fact]
    public async Task Lists_options_records_cases_and_tuples_show_as_fsharp()
    {
        await StopAtAsync(program.Orders, "total");
        var locals = await _debug.VariablesAsync((await _debug.ScopesAsync(_debug.SelectedFrame!))[0].VariablesReference);
        string Local(string name) => locals.First(v => v.Name == name).Value;
        Assert.Equal("[{ Name = \"Tea\"; Price = 4; Size = Small }; { Name = \"Rack\"; Price = 20; Size = Boxed (2, 3) }]", Local("items"));
        Assert.Equal("Some \"gift\"", Local("note"));
        Assert.Equal("{ Entries = 2 }", Local("audit"));
        Assert.Equal("(\"tea\", 3)", Local("pair"));
        Assert.Equal("Some \"gift\"", await EvalAsync(locals.First(v => v.Name == "the note").EvaluateName!));
        await HoldAsync(
            ("Some (Boxed(1, -2))", "Some (Boxed (1, -2))"),
            ("[ 1 .. 12 ]", "[1; 2; 3; 4; 5; 6; 7; 8; 9; 10; …]"),
            ("([]: int list)", "[]"),
            ("(Ok 3: Result<int, string>)", "Ok 3"),
            ("ValueSome 2", "ValueSome 2"),
            ("[ Some -1; None ]", "[Some (-1); None]"));

        // The members of a compiled value have expressions of their own.
        var second = await _debug.EvaluateAsync("items |> List.rev |> List.head", "watch", Ct);
        var name = (await _debug.VariablesAsync(second.VariablesReference)).First(v => v.Name == "Name");
        Assert.Equal("\"Rack\"", await EvalAsync(name.EvaluateName!));

        // A data tip reads names, and never waits for the compiler.
        Assert.Equal("0.5", (await _debug.EvaluateAsync("standard", "hover", Ct)).Result);
        await Assert.ThrowsAsync<Codalus.Debugging.DapException>(() => _debug.EvaluateAsync("List.length items", "hover", Ct));
    }

    /// <summary><c>&lt;-</c> assigns in the Debug Console, a compiled value too; a watch, read again and again, changes nothing.</summary>
    [Fact]
    public async Task An_assignment_changes_the_program_from_the_debug_console_only()
    {
        await StopAtAsync(program.Orders, "total");
        async Task<string> ReplAsync(string text) => (await _debug.EvaluateAsync(text, "repl", Ct)).Result;
        Assert.Equal("5", await ReplAsync("count <- 5"));
        Assert.Equal("5", await EvalAsync("count"));
        Assert.Equal("9", await ReplAsync("count <- (items |> List.length) + 7"));
        Assert.Equal("9", await EvalAsync("count"));
        var watched = await Assert.ThrowsAsync<Codalus.Debugging.DapException>(() => _debug.EvaluateAsync("count <- 1", "watch", Ct));
        Assert.Contains("Debug Console only", watched.Message, StringComparison.Ordinal);
        Assert.Equal("9", await EvalAsync("count"));
    }

    [Fact]
    public async Task A_closure_a_generic_function_and_a_member_have_their_variables()
    {
        await StopAtAsync(program.Orders, "closure", condition: "item.Name = \"Rack\"");
        await HoldAsync(("limit", "10"), ("price = 40.0", "true"), ("[ limit; price ] |> List.max", "40"), ("doubled limit + item.Price", "40"));

        _debug.Breakpoints.Clear();
        _debug.Breakpoints.Set(new BreakpointSpec(program.Orders, Line(program.Orders, "generic")));
        _debug.Breakpoints.Set(new BreakpointSpec(program.Orders, Line(program.Orders, "member")));
        await _debug.ContinueAsync();
        await NextStopAsync();
        await HoldAsync(("keys |> List.rev |> List.head", "\"Rack\""), ("key items.Head", "\"Tea\""), ("(items |> List.map key) = keys", "true"), ("Set.ofList keys |> Set.count", "2"));

        await _debug.ContinueAsync();
        await NextStopAsync();
        await HoldAsync(("cart.Items.Length", "2"), ("visits + times", "4"), ("cart.Items |> List.map _.Name |> String.concat \"+\"", "\"Tea+Rack\""), ("cart.Visit 0", "4"));
    }

    [Fact]
    public async Task A_task_and_top_level_code_have_theirs()
    {
        await StopAtAsync(program.Orders, "task");
        await HoldAsync(("names.Length", "2"), ("names |> List.map String.length |> List.sum", "7"));

        _debug.Breakpoints.Clear();
        _debug.Breakpoints.Set(new BreakpointSpec(program.Program, Line(program.Program, "end")));
        await _debug.ContinueAsync();
        await NextStopAsync();
        await HoldAsync(("items.Length", "2"), ("last.Name", "\"Tea\""), ("items |> List.exists (fun i -> i = last)", "true"), ("shown + 1", "8"), ("total items 0 None", "32"));
    }

    [Fact]
    public async Task Conditions_and_logpoints_take_compiled_fsharp()
    {
        _debug.Breakpoints.Set(new BreakpointSpec(program.Orders, Line(program.Orders, "total"), LogMessage: "dear: {items |> List.filter (fun i -> i.Price > 10.0) |> List.length}, limit {limit = 1}"));
        await StopAtAsync(program.Orders, "closure", condition: "[ item.Name ] |> List.contains \"Rack\"");
        Assert.Equal("\"Rack\"", await EvalAsync("item.Name"));
        Assert.Contains("dear: 1, limit true", Output(), StringComparison.Ordinal);
    }
}
