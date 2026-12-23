using System.Collections.Concurrent;
using System.Text.Json;
using Codalus.Debugging;
using Codalus.GDScript.Host.Debugging;
using Codalus.Tests;

namespace Codalus.GDScript.Host.Tests;

/// <summary>
/// The GDScript debugger (M77a, ADR 0141): Godot's Variant format, and a game run in the real Godot
/// (<c>eng/get-godot.sh</c>) under <c>codalus-gdscripthost --dap</c>, stopped at a breakpoint in <c>_ready</c>.
/// </summary>
public sealed class GodotDebuggerTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-gddebug-" + Guid.NewGuid().ToString("N"));

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }

        return ValueTask.CompletedTask;
    }

    // ------------------------------------------------------------------ the Variant format

    [Fact]
    public void Values_of_each_kind_come_back_as_they_were_sent()
    {
        object?[] values =
        [
            null, true, 42L, 1L << 40, 1.5, "héllo", new GodotStringName("jump"),
            new GodotMath(GodotType.Vector2, [3, 4]), new GodotMath(GodotType.Vector3i, [1, 2, 3]),
            new GodotMath(GodotType.Color, [1, 0.5, 0, 1]), new GodotMath(GodotType.Transform2D, [1, 0, 0, 1, 5, 6]),
            new GodotObjectId(123456789), new GodotRid(7), new GodotSignal("moved", 9),
            new GodotPacked(GodotType.PackedByteArray, [1L, 2L, 3L]), new GodotPacked(GodotType.PackedStringArray, ["a", "bc"]),
            new GodotPacked(GodotType.PackedVector2Array, [new GodotMath(GodotType.Vector2, [1, 2])]),
        ];
        foreach (var value in values)
        {
            var back = GodotVariant.Decode(GodotVariant.Encode(value));
            Assert.Equal(GodotDisplay.Value(value), GodotDisplay.Value(back));
            Assert.Equal(GodotDisplay.Type(value), GodotDisplay.Type(back));
        }

        var nested = new WireArray([1L, new WireDictionary([new("a", new WireArray(["x"]))]), GodotNodePath.Parse("/root/Main:position")]);
        Assert.Equal("[1, { \"a\": [\"x\"] }, ^\"/root/Main:position\"]", GodotDisplay.Value(GodotVariant.Decode(GodotVariant.Encode(nested))));
    }

    [Fact]
    public void A_message_is_its_length_then_an_array_of_name_thread_and_data()
    {
        // As Godot's editor frames one (RemoteDebuggerPeerTCP): little-endian length, then the encoded Array.
        var framed = GodotDebugPeer.Frame("breakpoint", 1, ["res://main.gd", 12L, true]);
        Assert.Equal(framed.Length - 4, BitConverter.ToInt32(framed, 0));
        Assert.Equal((uint)GodotType.Array, BitConverter.ToUInt32(framed, 4));
        var message = GodotDebugPeer.Parse(GodotVariant.Decode(framed.AsSpan(4)));
        Assert.Equal("breakpoint", message.Name);
        Assert.Equal(1UL, message.ThreadId);
        Assert.Equal(["res://main.gd", 12L, true], message.Data);
    }

    [Fact]
    public async Task The_game_connection_can_be_ended_twice()
    {
        // An attached session's Disconnect ends the connection, then the adapter's await using ends it again; the
        // second call threw ObjectDisposedException and the host printed an unhandled exception (M77a QA).
        var peer = GodotDebugPeer.Listen(0);
        await peer.DisposeAsync();
        await peer.DisposeAsync();
        Assert.True(peer.Closed.IsCompleted);
    }

    [Fact]
    public async Task The_peers_port_stays_known_once_the_game_connected()
    {
        // The launch names the port in the log after it started the game; a game that connected first had stopped the
        // listener, and reading its port failed the launch (Windows CI, run 51207509098).
        await using var peer = GodotDebugPeer.Listen(0);
        var port = peer.Port;
        Assert.NotEqual(0, port);
        using var game = new System.Net.Sockets.TcpClient();
        await game.ConnectAsync(System.Net.IPAddress.Loopback, port, Ct);
        await peer.Connected.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(port, peer.Port);
    }

    [Fact]
    public void Godots_own_bytes_decode()
    {
        // Bytes written by Godot 4.8's encode_variant: an Int, a 32-bit Vector2, a String padded to 4 bytes, a NodePath.
        byte[] integer = [2, 0, 0, 0, 7, 0, 0, 0];
        Assert.Equal(7L, GodotVariant.Decode(integer));
        byte[] vector = [5, 0, 0, 0, 0, 0, 0x40, 0x40, 0, 0, 0x80, 0x40];
        Assert.Equal("(3.0, 4.0)", GodotDisplay.Value(GodotVariant.Decode(vector)));
        byte[] text = [4, 0, 0, 0, 2, 0, 0, 0, (byte)'h', (byte)'i', 0, 0];
        Assert.Equal("hi", GodotVariant.Decode(text));
        byte[] path = [22, 0, 0, 0, 1, 0, 0, 0x80, 0, 0, 0, 0, 0, 0, 0, 0, 4, 0, 0, 0, (byte)'M', (byte)'a', (byte)'i', (byte)'n'];
        Assert.Equal("Main", GodotVariant.Decode(path)!.ToString());
        Assert.Throws<InvalidDataException>(() => GodotVariant.Decode([4, 0, 0, 0, 9, 0, 0, 0, (byte)'x']));
    }

    [Fact]
    public void Values_typed_in_the_Locals_window_are_GDScripts_literals()
    {
        Assert.Equal(12L, GodotDebugSession.ParseValue("12"));
        Assert.Equal(-1.5, GodotDebugSession.ParseValue("-1.5"));
        Assert.Equal("a\"b", GodotDebugSession.ParseValue("\"a\\\"b\""));
        Assert.Equal(true, GodotDebugSession.ParseValue("true"));
        Assert.Null(GodotDebugSession.ParseValue("null"));
        Assert.Throws<Codalus.Debugging.Host.Mono.DapRequestException>(() => GodotDebugSession.ParseValue("Vector2(1, 2)"));
        Assert.Equal(("res://my scene/a.gd", 4), GodotDebugSession.ParseBreakpoint("res://my%20scene/a.gd:4"));
    }

    // ------------------------------------------------------------------ in Godot

    [Fact]
    public async Task A_GDScript_game_stops_in_ready_shows_its_values_steps_and_runs_to_its_end()
    {
        var godot = GodotSample.Executable;
        Assert.SkipWhen(godot is null, GodotSample.SkipReason);
        var game = Path.Combine(_root, "game");
        Copy(Path.Combine(AppContext.BaseDirectory, "DebugGame"), game);
        var script = Path.Combine(game, "main.gd");
        var ready = Line(script, "bp-ready");
        var inAdd = Line(script, "in-add");

        var port = TestPorts.Free();
        await using var adapter = await DebugAdapter.StartAsync(new DebugAdapterStartInfo("dotnet", [HostSession.HostPath, "--dap", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture)]), Ct);
        var events = new ConcurrentQueue<DapEvent>();
        var arrived = new SemaphoreSlim(0);
        var output = new System.Text.StringBuilder();
        adapter.EventReceived += e =>
        {
            if (e.Name == DapEvents.Output)
            {
                lock (output)
                {
                    output.Append(e.Body.GetProperty("output").GetString());
                }
            }

            events.Enqueue(e);
            arrived.Release();
            return Task.CompletedTask;
        };

        await adapter.LaunchAsync(
            new GodotDebugArguments(game, godot, ["--path", game, "--headless", "--remote-debug", $"tcp://127.0.0.1:{port}", "--breakpoints", $"res://main.gd:{ready}"], Request: "launch"),
            DapJsonContext.Default.GodotDebugArguments,
            Ct);
        await adapter.Initialized.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var set = await adapter.SetBreakpointsAsync(script, [new SourceBreakpoint(ready)], Ct);
        Assert.True(set.Single().Verified);
        Assert.False((await adapter.SetBreakpointsAsync(Path.Combine(game, "notes.txt"), [new SourceBreakpoint(1)], Ct)).Single().Verified);
        await adapter.ConfigurationDoneAsync(Ct);

        var stop = await NextAsync(DapEvents.Stopped);
        Assert.Equal("breakpoint", stop.GetProperty("reason").GetString());
        Assert.Equal(set.Single().Id, stop.GetProperty("hitBreakpointIds")[0].GetInt32());
        var thread = stop.GetProperty("threadId").GetInt32();
        Assert.Equal("Main Thread", (await adapter.ThreadsAsync(Ct)).Single(t => t.Id == thread).Name);

        var frames = (await adapter.StackTraceAsync(thread, 20, Ct)).StackFrames;
        Assert.Equal("_ready", frames[0].Name);
        Assert.Equal(script, frames[0].Source?.Path);
        Assert.Equal(ready, frames[0].Line);

        var scopes = await adapter.ScopesAsync(frames[0].Id, Ct);
        var locals = await adapter.VariablesAsync(scopes.Single(s => s.Name == "Locals").VariablesReference, Ct);
        Assert.Contains(locals, v => v is { Name: "count", Value: "5", Type: "int" });
        Assert.Contains(locals, v => v is { Name: "label", Value: "\"hello\"", Type: "String" });
        var members = await adapter.VariablesAsync(scopes.Single(s => s.Name == "Members").VariablesReference, Ct);
        Assert.Contains(members, v => v is { Name: "score", Value: "3" });
        Assert.Contains(members, v => v is { Name: "speed", Value: "200.0", Type: "float" });
        var items = members.Single(v => v.Name == "items");
        Assert.Equal("[1, \"two\", (3.0, 4.0)]", items.Value);
        Assert.Equal(["1", "\"two\"", "(3.0, 4.0)"], (await adapter.VariablesAsync(items.VariablesReference, Ct)).Select(v => v.Value));
        Assert.Equal("{ \"a\": 1 }", members.Single(v => v.Name == "table").Value);

        // self: the node, by its id, expanded through Godot's inspector.
        var self = members.Single(v => v.Name == "self");
        Assert.StartsWith("<Node2D#", self.Value, StringComparison.Ordinal);
        var properties = await adapter.VariablesAsync(self.VariablesReference, Ct);
        Assert.Contains(properties, v => v is { Name: "position", Value: "(3.0, 4.0)" });
        Assert.Contains(properties, v => v is { Name: "score", Value: "3" });

        Assert.Equal("4", (await adapter.EvaluateAsync("score + 1", frames[0].Id, "watch", Ct)).Result);
        Assert.Equal("8", (await adapter.EvaluateAsync("count + score", frames[0].Id, "watch", Ct)).Result);

        // A member changes in the game; a local can't.
        await adapter.SetVariableAsync(scopes.Single(s => s.Name == "Members").VariablesReference, "score", "10", Ct);
        Assert.Equal("10", (await adapter.EvaluateAsync("score", frames[0].Id, "watch", Ct)).Result);
        await Assert.ThrowsAsync<DapException>(() => adapter.SetVariableAsync(scopes.Single(s => s.Name == "Locals").VariablesReference, "count", "1", Ct));

        await adapter.StepInAsync(thread, Ct);
        stop = await NextAsync(DapEvents.Stopped);
        Assert.Equal("step", stop.GetProperty("reason").GetString());
        frames = (await adapter.StackTraceAsync(thread, 20, Ct)).StackFrames;
        Assert.Equal(["add", "_ready"], frames.Select(f => f.Name));
        Assert.Equal(inAdd, frames[0].Line);
        Assert.Equal("5", (await adapter.EvaluateAsync("amount", frames[0].Id, "watch", Ct)).Result);

        await adapter.ContinueAsync(thread, Ct);
        var exited = await NextAsync(DapEvents.Exited);
        Assert.Equal(0, exited.GetProperty("exitCode").GetInt32());
        await NextAsync(DapEvents.Terminated);
        lock (output)
        {
            Assert.Contains("debug game: score 15 hello", output.ToString(), StringComparison.Ordinal);
        }

        async Task<JsonElement> NextAsync(string name)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(1);
            while (DateTime.UtcNow < deadline)
            {
                while (events.TryDequeue(out var e))
                {
                    if (e.Name == name)
                    {
                        return e.Body;
                    }
                }

                await arrived.WaitAsync(TimeSpan.FromSeconds(1), Ct);
            }

            lock (output)
            {
                Assert.Fail($"No {name} event. The game wrote:\n{output}");
            }

            return default;
        }
    }

    /// <summary>
    /// A game that connects before the IDE has set its breakpoints still stops at <c>--breakpoints</c>' line in
    /// <c>_ready</c>: the adapter took that line away on the connection, as the IDE hadn't set it yet, and the game ran
    /// past it (a CI failure of <c>GodotDebuggingTests</c>, docs/ci-flakes.md).
    /// </summary>
    [Fact]
    public async Task A_game_connected_before_the_breakpoints_are_set_still_stops_in_ready()
    {
        var godot = GodotSample.Executable;
        Assert.SkipWhen(godot is null, GodotSample.SkipReason);
        var game = Path.Combine(_root, "game");
        Copy(Path.Combine(AppContext.BaseDirectory, "DebugGame"), game);
        var script = Path.Combine(game, "main.gd");
        var ready = Line(script, "bp-ready");

        var port = TestPorts.Free();
        await using var adapter = await DebugAdapter.StartAsync(new DebugAdapterStartInfo("dotnet", [HostSession.HostPath, "--dap", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture)]), Ct);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new System.Text.StringBuilder();
        adapter.EventReceived += e =>
        {
            if (e.Name == DapEvents.Output)
            {
                var text = e.Body.GetProperty("output").GetString();
                lock (output)
                {
                    output.Append(text);
                }

            }
            else if (e.Name == DapEvents.Stopped)
            {
                stopped.TrySetResult(e.Body);
            }

            return Task.CompletedTask;
        };
        adapter.Log += (_, line) => // the adapter's own log, its stderr
        {
            if (line.Contains("The game connected.", StringComparison.Ordinal))
            {
                connected.TrySetResult();
            }
        };

        await adapter.LaunchAsync(
            new GodotDebugArguments(game, godot, ["--path", game, "--headless", "--remote-debug", $"tcp://127.0.0.1:{port}", "--breakpoints", $"res://main.gd:{ready}"], Breakpoints: [$"res://main.gd:{ready}"], Request: "launch"),
            DapJsonContext.Default.GodotDebugArguments,
            Ct);
        await adapter.Initialized.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await connected.Task.WaitAsync(TimeSpan.FromMinutes(1), Ct);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct); // the game reaches _ready meanwhile

        var set = await adapter.SetBreakpointsAsync(script, [new SourceBreakpoint(ready)], Ct);
        await adapter.ConfigurationDoneAsync(Ct);
        JsonElement stop;
        try
        {
            stop = await stopped.Task.WaitAsync(TimeSpan.FromMinutes(1), Ct);
        }
        catch (TimeoutException)
        {
            lock (output)
            {
                Assert.Fail($"The game didn't stop. It wrote:\n{output}");
            }

            return;
        }

        Assert.Equal("breakpoint", stop.GetProperty("reason").GetString());
        Assert.Equal(set.Single().Id, stop.GetProperty("hitBreakpointIds")[0].GetInt32());
        var frames = (await adapter.StackTraceAsync(stop.GetProperty("threadId").GetInt32(), 20, Ct)).StackFrames;
        Assert.Equal(ready, frames[0].Line);
        await adapter.ContinueAsync(stop.GetProperty("threadId").GetInt32(), Ct);
    }

    /// <summary>
    /// Break All (M77a's QA pass): Godot's <c>break</c> stops the game in its own loop, outside GDScript, where there's
    /// nothing to show; the game goes on to its next line of GDScript, which is where the pause is reported.
    /// </summary>
    [Fact]
    public async Task Break_All_stops_a_running_game_at_its_next_line_of_GDScript()
    {
        var godot = GodotSample.Executable;
        Assert.SkipWhen(godot is null, GodotSample.SkipReason);
        var game = Path.Combine(_root, "game");
        Copy(Path.Combine(AppContext.BaseDirectory, "DebugGame"), game);
        var script = Path.Combine(game, "loop.gd");

        var port = TestPorts.Free();
        await using var adapter = await DebugAdapter.StartAsync(new DebugAdapterStartInfo("dotnet", [HostSession.HostPath, "--dap", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture)]), Ct);
        var stopped = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new System.Text.StringBuilder();
        adapter.EventReceived += e =>
        {
            if (e.Name == DapEvents.Output)
            {
                lock (output)
                {
                    output.Append(e.Body.GetProperty("output").GetString());
                    if (output.ToString().Contains("loop running", StringComparison.Ordinal))
                    {
                        running.TrySetResult();
                    }
                }
            }
            else if (e.Name == DapEvents.Stopped)
            {
                stopped.TrySetResult(e.Body);
            }

            return Task.CompletedTask;
        };

        await adapter.LaunchAsync(
            new GodotDebugArguments(game, godot, ["--path", game, "--headless", "--remote-debug", $"tcp://127.0.0.1:{port}", "res://loop.tscn"], Request: "launch"),
            DapJsonContext.Default.GodotDebugArguments,
            Ct);
        await adapter.Initialized.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await adapter.ConfigurationDoneAsync(Ct);
        await running.Task.WaitAsync(TimeSpan.FromMinutes(1), Ct);

        var thread = (await adapter.ThreadsAsync(Ct)).Single().Id;
        await adapter.PauseAsync(thread, Ct);
        var stop = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal("pause", stop.GetProperty("reason").GetString());
        var frames = (await adapter.StackTraceAsync(stop.GetProperty("threadId").GetInt32(), 20, Ct)).StackFrames;
        Assert.Equal("_process", frames[0].Name);
        Assert.Equal(script, frames[0].Source?.Path);
        Assert.Equal(Line(script, "in-process"), frames[0].Line);

        await adapter.DisconnectAsync(terminateDebuggee: true, Ct);
    }

    private static int Line(string path, string marker) =>
        File.ReadAllLines(path).Select((text, i) => (text, i)).Single(l => l.text.Contains("# " + marker, StringComparison.Ordinal)).i + 1;

    private static void Copy(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }
    }
}
