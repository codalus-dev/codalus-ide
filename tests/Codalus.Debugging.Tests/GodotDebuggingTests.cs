using System.Text;
using Codalus.Tests;
using Codalus.Workbench.Debugging;
using Codalus.Workbench.Godot;

namespace Codalus.Debugging.Tests;

/// <summary>
/// A Godot game's C# under the debugger (ADR 0121): Godot's own executable starts, loads CoreCLR through hostfxr for the
/// game's assembly, and the debugger attaches when that runtime starts, as for any native host. The game is
/// <c>samples/Godot</c>, built and imported, run headless by the plan Run and F5 make (<see cref="GodotLaunch"/>). Needs
/// Godot's .NET build (<c>CODALUS_GODOT</c>, <c>eng/get-godot.sh</c>).
/// </summary>
public sealed class GodotDebuggingTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _root = Path.Combine(Codalus.Platform.RealPath.Resolve(Path.GetTempPath()), "codalus-godot-" + Guid.NewGuid().ToString("N"));

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => DebuggeeFixture.Delete(_root);

    [Theory]
    [InlineData(DebugService.CodalusAdapter)]
    [InlineData(DebugService.NetcoredbgAdapter)]
    public async Task A_Godot_game_stops_at_a_breakpoint_in_its_CSharp_script_and_runs_to_its_end(string adapter)
    {
        var godot = GodotSample.Executable;
        Assert.SkipWhen(godot is null, GodotSample.SkipReason);
        var netcoredbg = adapter == DebugService.NetcoredbgAdapter ? DebuggeeFixture.Adapter : null;
        Assert.SkipWhen(adapter == DebugService.NetcoredbgAdapter && netcoredbg is null, "netcoredbg is not installed (eng/get-netcoredbg.sh).");
        var game = await GodotSample.CopyAsync(_root, godot, Ct);

        await using var debug = new DebugService(() => netcoredbg)
        {
            AdapterSetting = () => adapter,
            CoreClrAdapter = DebuggeeFixture.CodalusAdapter,
        };
        var output = new StringBuilder();
        debug.Output += (_, o) =>
        {
            lock (output)
            {
                output.Append(o.Text);
            }
        };
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        debug.StateChanged += (_, _) =>
        {
            if (debug.State == DebugState.Stopped)
            {
                stopped.TrySetResult();
            }
            else if (debug.State == DebugState.Idle && stopped.Task.IsCompleted)
            {
                ended.TrySetResult();
            }
        };

        var script = Path.Combine(game, "Main.cs");
        var ready = DebuggeeFixture.Line(script, "main-ready");
        debug.Breakpoints.Set(new BreakpointSpec(script, ready));

        // What Run and F5 start for the game, headless and ending by itself once it has run.
        var plan = GodotLaunch.Plan(godot!, game);
        plan = plan with { ArgumentList = [.. plan.ArgumentList!, "--headless", "--quit-after", "120"] };
        try
        {
            await debug.LaunchAsync(plan, Ct);
            await stopped.Task.WaitAsync(TimeSpan.FromMinutes(2), Ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            Assert.Fail($"The game didn't stop at its breakpoint ({ex.Message}). Debug Console:\n{Text()}");
        }

        for (var i = 0; i < 200 && debug.SelectedFrame is null; i++)
        {
            await Task.Delay(50, Ct);
        }

        Assert.Equal(script, debug.SelectedFrame?.Source?.Path);
        Assert.Equal(ready, debug.SelectedFrame?.Line);
        var ticks = (await debug.EvaluateAsync("_ticks", "watch", Ct)).Result;
        Assert.Equal("0", ticks);

        // Locals the script's lambda captured, which the compiler moved into a closure, read by their names.
        Assert.Equal("\"Score: 0\"", (await debug.EvaluateAsync("start", "watch", Ct)).Result);
        Assert.Equal("{Godot.Sprite2D}", (await debug.EvaluateAsync("player", "watch", Ct)).Result);

        await debug.ContinueAsync();
        try
        {
            await ended.Task.WaitAsync(TimeSpan.FromMinutes(2), Ct);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"The game didn't end after --quit-after. Debug Console:\n{Text()}");
        }

        // Godot's executable is a Windows GUI program, which gets the launcher's output only when it's passed to it: the
        // Codalus debugger's launcher does (GuiProgram); netcoredbg starts it without, so there it writes nowhere
        // (Windows CI, run 48635425969; the user guide's Godot page says so).
        if (!(OperatingSystem.IsWindows() && adapter == DebugService.NetcoredbgAdapter))
        {
            Assert.Contains("Godot sample ready: Main with 4 children", Text(), StringComparison.Ordinal);
        }

        string Text()
        {
            lock (output)
            {
                return output.ToString();
            }
        }
    }

    /// <summary>
    /// A game with C# and GDScript (M77a, ADR 0141): F5's session is the .NET debugger's, which GDScript's debugger
    /// (codalus-gdscripthost) joins. The player's <c>_ready</c> (GDScript, a child's, so first) stops, with its members
    /// read; then <c>Main._Ready</c> (C#); then the game runs to its end, which ends both.
    /// </summary>
    [Theory]
    [InlineData(DebugService.CodalusAdapter)]
    [InlineData(DebugService.NetcoredbgAdapter)]
    public async Task A_game_with_CSharp_and_GDScript_stops_in_both_in_one_session(string adapter)
    {
        var godot = GodotSample.Executable;
        Assert.SkipWhen(godot is null, GodotSample.SkipReason);
        var netcoredbg = adapter == DebugService.NetcoredbgAdapter ? DebuggeeFixture.Adapter : null;
        Assert.SkipWhen(adapter == DebugService.NetcoredbgAdapter && netcoredbg is null, "netcoredbg is not installed (eng/get-netcoredbg.sh).");
        var game = await GodotSample.CopyAsync(_root, godot, Ct);

        await using var session = new GameSession(new DebugService(() => netcoredbg)
        {
            AdapterSetting = () => adapter,
            CoreClrAdapter = DebuggeeFixture.CodalusAdapter,
            GDScriptHost = GDScriptHost,
        });
        var debug = session.Debug;
        var main = Path.Combine(game, "Main.cs");
        var player = Path.Combine(game, "player.gd");
        debug.Breakpoints.Set(new BreakpointSpec(main, DebuggeeFixture.Line(main, "main-ready")));
        debug.Breakpoints.Set(new BreakpointSpec(player, ScriptLine(player, "player-ready")));

        await session.LaunchAsync(HeadlessPlan(godot!, game, csharp: true));
        await session.StoppedAtAsync(player, ScriptLine(player, "player-ready"));
        Assert.Equal("200.0", (await debug.EvaluateAsync("speed", "watch", Ct)).Result);
        Assert.Contains(debug.Threads, t => t.Name.Contains("Main Thread", StringComparison.Ordinal));

        await session.ContinueAsync();
        await session.StoppedAtAsync(main, DebuggeeFixture.Line(main, "main-ready"));
        Assert.Equal("0", (await debug.EvaluateAsync("_ticks", "watch", Ct)).Result);

        await session.ContinueAsync();
        await session.EndedAsync();
    }

    /// <summary>
    /// A game without C# (M77a): F5's session is GDScript's debugger's own, which starts Godot. (The sample's C# runs, not
    /// debugged: its breakpoint isn't hit.)
    /// </summary>
    [Fact]
    public async Task A_GDScript_game_starts_under_GDScripts_debugger_and_runs_to_its_end()
    {
        var godot = GodotSample.Executable;
        Assert.SkipWhen(godot is null, GodotSample.SkipReason);
        var game = await GodotSample.CopyAsync(_root, godot, Ct);

        await using var session = new GameSession(new DebugService(() => null) { GDScriptHost = GDScriptHost });
        var debug = session.Debug;
        var player = Path.Combine(game, "player.gd");
        var line = ScriptLine(player, "player-ready");
        debug.Breakpoints.Set(new BreakpointSpec(player, line));

        await session.LaunchAsync(HeadlessPlan(godot!, game, csharp: false));
        await session.StoppedAtAsync(player, line);
        Assert.Equal("(0.0, 0.0)", (await debug.EvaluateAsync("_start", "watch", Ct)).Result);
        Assert.Equal("200.0", (await debug.EvaluateAsync("speed", "watch", Ct)).Result);

        await session.ContinueAsync();
        await session.EndedAsync();
        Assert.Contains("Godot sample ready: Main with 4 children", session.Text(), StringComparison.Ordinal);
    }

    /// <summary>codalus-gdscripthost, built next to this project's build (a project reference that isn't an assembly's).</summary>
    private static Codalus.Rpc.ProcessLaunchInfo? GDScriptHost() =>
        Path.Combine(DebuggeeFixture.RepoRoot, "src", "Codalus.GDScript.Host", "bin", Metadata("CodalusConfiguration"), RepoBuild.TargetFramework, "codalus-gdscripthost.dll") is var path && File.Exists(path)
            ? Codalus.Rpc.ProcessLaunchInfo.FromPath(path)
            : throw new InvalidOperationException($"codalus-gdscripthost isn't built: {path}");

    private static string Metadata(string key) =>
        typeof(GodotDebuggingTests).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;

    /// <summary>A GDScript line's number by its <c># [marker]</c> comment.</summary>
    private static int ScriptLine(string file, string marker) =>
        Array.FindIndex(File.ReadAllLines(file), l => l.Contains($"# [{marker}]", StringComparison.Ordinal)) + 1 is > 0 and var line
            ? line
            : throw new InvalidOperationException($"No [{marker}] marker in {file}.");

    /// <summary>F5's plan for the game, headless and ending by itself once it has run.</summary>
    private static Codalus.Workbench.Build.LaunchPlan HeadlessPlan(string godot, string game, bool csharp)
    {
        var plan = GodotLaunch.Plan(godot, game);
        return plan with
        {
            ArgumentList = [.. plan.ArgumentList!, "--headless", "--quit-after", "120"],
            Godot = new Codalus.Workbench.Build.GodotGameLaunch(game, csharp),
        };
    }

    /// <summary>A debug session of the game: its stops, its end and its Debug Console, waited for with what it said when they don't come.</summary>
    private sealed class GameSession : IAsyncDisposable
    {
        private readonly StringBuilder _output = new();
        private TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _started;

        public GameSession(DebugService debug)
        {
            Debug = debug;
            debug.Output += (_, o) =>
            {
                lock (_output)
                {
                    _output.Append(o.Text);
                }
            };
            debug.StateChanged += (_, _) =>
            {
                if (debug.State == DebugState.Stopped)
                {
                    _stopped.TrySetResult();
                }
                else if (debug.State == DebugState.Idle && Volatile.Read(ref _started))
                {
                    _ended.TrySetResult();
                }
            };
        }

        public DebugService Debug { get; }

        public string Text()
        {
            lock (_output)
            {
                return _output.ToString();
            }
        }

        public async Task LaunchAsync(Codalus.Workbench.Build.LaunchPlan plan)
        {
            try
            {
                await Debug.LaunchAsync([new DebugLaunch(Path.GetFileName(plan.WorkingDirectory), plan)], Ct, joinable: true);
                Volatile.Write(ref _started, true);
            }
            catch (InvalidOperationException ex)
            {
                Assert.Fail($"The game didn't start ({ex.Message}). Debug Console:\n{Text()}");
            }
        }

        public async Task StoppedAtAsync(string file, int line)
        {
            try
            {
                await _stopped.Task.WaitAsync(TimeSpan.FromMinutes(2), Ct);
            }
            catch (TimeoutException)
            {
                Assert.Fail($"The game didn't stop at {Path.GetFileName(file)}:{line}. Debug Console:\n{Text()}");
            }

            for (var i = 0; i < 200 && Debug.SelectedFrame is null; i++)
            {
                await Task.Delay(50, Ct);
            }

            Assert.True(
                Debug.SelectedFrame is { } frame && frame.Source?.Path == file && frame.Line == line,
                $"Stopped at {Debug.SelectedFrame?.Source?.Path}:{Debug.SelectedFrame?.Line}, not {file}:{line}. Debug Console:\n{Text()}");
        }

        public Task ContinueAsync()
        {
            _stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return Debug.ContinueAsync();
        }

        public async Task EndedAsync()
        {
            try
            {
                await _ended.Task.WaitAsync(TimeSpan.FromMinutes(2), Ct);
            }
            catch (TimeoutException)
            {
                Assert.Fail($"The game didn't end after --quit-after. Debug Console:\n{Text()}");
            }
        }

        public ValueTask DisposeAsync() => Debug.DisposeAsync();
    }
}
