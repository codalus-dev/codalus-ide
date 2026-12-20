using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Codalus.Debugging;
using Codalus.GDScript.Host.Debugging;
using Codalus.Tests;

namespace Codalus.GDScript.Host.Tests;

/// <summary>
/// A Godot game's live tools (M77b, ADR 0141): Godot's text values and scenes, a saved scene's changes for the running
/// game, a typed value in the Live Property Explorer, and GDScript's debugger as the game's live agent in a real Godot.
/// </summary>
public sealed class GodotLiveTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-gdlive-" + Guid.NewGuid().ToString("N"));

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

    // ------------------------------------------------------------------ Godot's text form

    [Fact]
    public void Godots_text_values_read_as_the_debugger_sends_them()
    {
        Assert.Null(GodotText.Parse("null"));
        Assert.Equal(true, GodotText.Parse("true"));
        Assert.Equal(-12L, GodotText.Parse("-12"));
        Assert.Equal(255L, GodotText.Parse("0xff"));
        Assert.Equal(1.5, GodotText.Parse("1.5"));
        Assert.Equal(1e-3, GodotText.Parse("1e-3"));
        Assert.Equal(double.PositiveInfinity, GodotText.Parse("inf"));
        Assert.Equal("a \"b\"\n\u00e9", GodotText.Parse("\"a \\\"b\\\"\\n\\u00e9\""));
        Assert.Equal(new GodotStringName("jump"), GodotText.Parse("&\"jump\""));
        Assert.Equal("Player/Score:text", GodotText.Parse("^\"Player/Score:text\"")!.ToString());
        Assert.Equal("../Enemy", GodotText.Parse("NodePath(\"../Enemy\")")!.ToString());

        var vector = Assert.IsType<GodotMath>(GodotText.Parse("Vector2(10, -2.5)"));
        Assert.Equal(GodotType.Vector2, vector.Type);
        Assert.Equal([10, -2.5], vector.Values);
        Assert.Equal([1, 0.5, 0, 1], Assert.IsType<GodotMath>(GodotText.Parse("Color(1, 0.5, 0)")).Values); // opaque
        Assert.Equal(GodotType.Transform2D, Assert.IsType<GodotMath>(GodotText.Parse("Transform2D(1, 0, 0, 1, 5, 6)")).Type);

        var strings = Assert.IsType<GodotPacked>(GodotText.Parse("PackedStringArray(\"a\", \"b\")"));
        Assert.Equal(["a", "b"], strings.Items);
        var points = Assert.IsType<GodotPacked>(GodotText.Parse("PackedVector2Array(1, 2, 3, 4)"));
        Assert.Equal(2, points.Items.Count);
        Assert.Equal([1L, 2L, 3L], Assert.IsType<GodotPacked>(GodotText.Parse("PackedByteArray(\"AQID\")")).Items); // base64

        var array = Assert.IsType<WireArray>(GodotText.Parse("[1, \"two\", [3],]"));
        Assert.Equal(3, array.Items.Count);
        Assert.Equal(2, Assert.IsType<WireArray>(GodotText.Parse("Array[int]([1, 2])")).Items.Count);
        var dictionary = Assert.IsType<WireDictionary>(GodotText.Parse("{\n\"hp\": 3,\n&\"name\": Vector2i(1, 2)\n}"));
        Assert.Equal(2, dictionary.Entries.Count);
        Assert.Equal(new GodotResourceRef(true, "1_abc"), GodotText.Parse("ExtResource(\"1_abc\")"));

        Assert.Throws<FormatException>(() => GodotText.Parse("Vector2(1)"));
        Assert.Throws<FormatException>(() => GodotText.Parse("Bogus(1)"));
        Assert.Throws<FormatException>(() => GodotText.Parse("\"open"));
    }

    [Fact]
    public void A_typed_value_takes_the_propertys_form()
    {
        // As the Live Property Explorer shows a value, so it can be typed back.
        var position = new GodotMath(GodotType.Vector2, [1, 2]);
        Assert.Equal([5, 6], Assert.IsType<GodotMath>(GodotLiveAgent.ParseAs("(5, 6)", position)).Values);
        Assert.Equal([5, 6], Assert.IsType<GodotMath>(GodotLiveAgent.ParseAs("Vector2(5, 6)", position)).Values);
        Assert.Throws<FormatException>(() => GodotLiveAgent.ParseAs("Vector3(1, 2, 3)", position));
        Assert.Equal("Hello there", GodotLiveAgent.ParseAs("Hello there", "old"));
        Assert.Equal("quoted", GodotLiveAgent.ParseAs("\"quoted\"", "old"));
        Assert.Equal(new GodotStringName("idle"), GodotLiveAgent.ParseAs("idle", new GodotStringName("run")));
        Assert.Equal(3.0, GodotLiveAgent.ParseAs("3", 1.5));
        Assert.Equal(4L, GodotLiveAgent.ParseAs("4", 1L));
        Assert.Equal("res://icon.svg", GodotLiveAgent.ParseAs("res://icon.svg", new GodotObjectId(42)));
        Assert.Throws<FormatException>(() => GodotLiveAgent.ParseAs("(1, 2", 1.0));
    }

    // ------------------------------------------------------------------ scenes and their changes

    private const string Scene = """
        [gd_scene load_steps=3 format=3 uid="uid://b1"]

        [ext_resource type="Script" path="res://live.gd" id="1_live"]
        [ext_resource type="PackedScene" path="res://enemy.tscn" id="2_enemy"]

        [sub_resource type="RectangleShape2D" id="Shape_1"]
        size = Vector2(4, 4)

        [node name="Live" type="Node2D"]
        script = ExtResource("1_live")

        [node name="Player" type="Node2D" parent="."]
        position = Vector2(10, 20)
        metadata/tags = PackedStringArray("hero")

        [node name="Score" type="Label" parent="Player"]
        text = "0
        points"

        [node name="Enemy" parent="." instance=ExtResource("2_enemy")]

        [connection signal="ready" from="Player" to="." method="_on_ready"]
        """;

    [Fact]
    public void A_scene_reads_as_its_nodes_their_paths_and_properties()
    {
        var scene = GodotScene.Parse(Scene);
        Assert.Equal(["res://live.gd", "res://enemy.tscn"], scene.ExternalResources.Values);
        Assert.Equal([".", "Player", "Player/Score", "Enemy"], scene.Nodes.Select(n => n.Path));
        var player = scene.Nodes[1];
        Assert.Equal("Node2D", player.Type);
        Assert.Equal(["position", "metadata/tags"], player.Properties.Select(p => p.Key));
        Assert.Equal("0\npoints", scene.Nodes[2].Properties.Single().Value); // a string over two lines
        Assert.Equal(new GodotResourceRef(true, "2_enemy"), scene.Nodes[3].Instance);
        Assert.Equal(12, player.Line);
        Assert.Single(scene.Connections);

        var broken = Assert.Throws<FormatException>(() => GodotScene.Parse("[node name=\"A\" type=\"Node\"]\nposition = Vector2(1,\n"));
        Assert.StartsWith("Line 2:", broken.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_saved_scenes_changes_are_the_running_instances_edits()
    {
        var before = GodotScene.Parse(Scene);
        var after = GodotScene.Parse(Scene
            .Replace("position = Vector2(10, 20)", "position = Vector2(7, 8)\nrotation = 0.5", StringComparison.Ordinal)
            .Replace("[ext_resource type=\"Script\" path=\"res://live.gd\" id=\"1_live\"]", "[ext_resource type=\"Script\" path=\"res://live.gd\" id=\"9_new\"]", StringComparison.Ordinal)
            .Replace("script = ExtResource(\"1_live\")", "script = ExtResource(\"9_new\")", StringComparison.Ordinal)
            .Replace("[node name=\"Enemy\"", "[node name=\"Help\" type=\"Label\" parent=\"Player\"]\ntext = \"hi\"\n\n[node name=\"Enemy2\" parent=\".\" instance=ExtResource(\"2_enemy\")]\n\n[node name=\"Gone\"", StringComparison.Ordinal)
            .Replace("[node name=\"Gone\" parent=\".\" instance=ExtResource(\"2_enemy\")]", string.Empty, StringComparison.Ordinal));

        var (edits, restarts) = GodotSceneDiff.Compare(before, after);
        Assert.Empty(restarts);
        Assert.Equal(
        [
            "remove Enemy",
            "set Player.position (7.0, 8.0)",
            "set Player.rotation 0.5",
            "create Player Label Help",
            "set Player/Help.text \"hi\"",
            "instantiate . res://enemy.tscn Enemy2",
        ],
        edits.Select(Describe));
    }

    [Fact]
    public void What_a_running_instance_cant_take_asks_for_a_restart()
    {
        var before = GodotScene.Parse(Scene);
        var after = GodotScene.Parse(Scene
            .Replace("metadata/tags = PackedStringArray(\"hero\")\n", string.Empty, StringComparison.Ordinal)
            .Replace("position = Vector2(10, 20)", "position = Vector2(10, 20)\nshape = SubResource(\"Shape_1\")", StringComparison.Ordinal)
            .Replace("method=\"_on_ready\"", "method=\"_on_player_ready\"", StringComparison.Ordinal));

        var (edits, restarts) = GodotSceneDiff.Compare(before, after);
        Assert.Empty(edits);
        Assert.Contains(restarts, r => r.Reason.Contains("tags went back to its default", StringComparison.Ordinal));
        Assert.Contains(restarts, r => r.Reason.Contains("embedded", StringComparison.Ordinal) && r.Line == 14);
        Assert.Contains(restarts, r => r.Reason.Contains("signal connection is new", StringComparison.Ordinal));
        Assert.Contains(restarts, r => r.Reason.Contains("signal connection was removed", StringComparison.Ordinal));

        var retyped = GodotScene.Parse(Scene.Replace("[node name=\"Player\" type=\"Node2D\"", "[node name=\"Player\" type=\"Sprite2D\"", StringComparison.Ordinal));
        var (replaced, _) = GodotSceneDiff.Compare(before, retyped);
        Assert.Equal(["remove Player", "create . Sprite2D Player"], replaced.Take(2).Select(Describe)); // a new type: a new node, its children with it
    }

    private static string Describe(SceneEdit edit) => edit switch
    {
        RemoveNodeEdit e => "remove " + e.Path,
        SetPropertyEdit e => $"set {e.Path}.{e.Property} {GodotDisplay.Value(e.Value)}",
        SetResourceEdit e => $"resource {e.Path}.{e.Property} {e.Resource}",
        CreateNodeEdit e => $"create {e.Parent} {e.Type} {e.Name}",
        InstantiateNodeEdit e => $"instantiate {e.Parent} {e.Scene} {e.Name}",
        _ => edit.ToString(),
    };

    // ------------------------------------------------------------------ the live agent in a real game

    /// <summary>
    /// GDScript's debugger connects to the IDE's live session (a stand-in for <c>LiveSession</c> here) and answers it
    /// from a real game: its tree, a node's properties and a change to one, Go to Scene, a saved scene's changes and a
    /// saved script reloaded in the running game.
    /// </summary>
    [Fact]
    public async Task The_live_tools_see_and_change_a_running_game()
    {
        var godot = GodotSample.Executable;
        Assert.SkipWhen(godot is null, GodotSample.SkipReason);
        var game = Path.Combine(_root, "game");
        Directory.CreateDirectory(game);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "DebugGame")))
        {
            File.Copy(file, Path.Combine(game, Path.GetFileName(file)));
        }

        using var ide = new TcpListener(IPAddress.Loopback, 0);
        ide.Start();
        var livePort = ((IPEndPoint)ide.LocalEndpoint).Port;
        var port = TestPorts.Free();
        await using var adapter = await DebugAdapter.StartAsync(new DebugAdapterStartInfo("dotnet", [HostSession.HostPath, "--dap", "--port", port.ToString(CultureInfo.InvariantCulture)]), Ct);
        var output = new StringBuilder();
        var after = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        adapter.EventReceived += e =>
        {
            if (e.Name == DapEvents.Output)
            {
                lock (output)
                {
                    output.Append(e.Body.GetProperty("output").GetString());
                    if (output.ToString().Contains("word: after", StringComparison.Ordinal))
                    {
                        after.TrySetResult();
                    }
                }
            }

            return Task.CompletedTask;
        };

        await adapter.LaunchAsync(
            new GodotDebugArguments(game, godot, ["--path", game, "--headless", "--remote-debug", $"tcp://127.0.0.1:{port}", "res://live.tscn"], Request: "launch", LivePort: livePort, LiveToken: "T0K3N"),
            DapJsonContext.Default.GodotDebugArguments,
            Ct);
        await adapter.Initialized.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await adapter.ConfigurationDoneAsync(Ct);

        using var client = await ide.AcceptTcpClientAsync(Ct).AsTask().WaitAsync(TimeSpan.FromMinutes(1), Ct);
        using var live = new LiveClient(client);
        Assert.Equal("hello\tT0K3N", await live.ReadAsync());

        var window = (await live.AskAsync("windows")).Split('\u001f');
        Assert.Equal("res://live.tscn", window[1]);
        var tree = await TreeAsync(live, window[0]);
        Assert.Equal("Window", tree.Single(n => n.Parent == "0").Type);
        var player = tree.Single(n => n.Name == "Player");
        Assert.Equal("Node2D", player.Type);
        Assert.Equal(tree.Single(n => n.Name == "Live").Id, player.Parent);
        var score = tree.Single(n => n.Name == "Score");
        Assert.Equal("Label", score.Type);
        Assert.Equal("live.gd", tree.Single(n => n.Name == "Live").Type); // a script without class_name: its file, not its path

        var liveProps = await PropertiesAsync(live, tree.Single(n => n.Name == "Live").Id);
        Assert.Equal("live.gd", liveProps["frames"].Source); // a script's member, under its script as Godot's inspector has it

        var props = await PropertiesAsync(live, player.Id);
        Assert.Equal(("(10.0, 20.0)", "Vector2", "Node2D"), props["position"]);
        await live.AskAsync("set", player.Id, "position", "(5, 6)");
        Assert.Equal("(5.0, 6.0)", (await PropertiesAsync(live, player.Id))["position"].Value);

        // Text shows as it's typed: a StringName, a NodePath and a String without Godot's quotes; the scene debugger's own
        // path is read-only, under Node.
        Assert.Equal("Player", props["name"].Value);
        Assert.Equal(("/root/Live/Player", "Node"), (props["path"].Value, props["path"].Source));
        Assert.Contains("path\u001f/root/Live/Player\u001fNodePath\u001fNode\u001f1", await live.AskAsync("props", player.Id), StringComparison.Ordinal);
        await live.AskAsync("set", score.Id, "text", "typed");
        Assert.Equal("typed", (await PropertiesAsync(live, score.Id))["text"].Value);
        Assert.StartsWith("error\t", await live.AskRawAsync("styles", player.Id), StringComparison.Ordinal);

        Assert.Equal("res://live.tscn\tPlayer/Score", await live.AskAsync("path", score.Id));

        // A saved scene: a property changed and a node added reach the running instance.
        var scene = File.ReadAllText(Path.Combine(game, "live.tscn"))
            .Replace("text = \"0\"", "text = \"42\"", StringComparison.Ordinal)
            + "\n[node name=\"Extra\" type=\"Node\" parent=\".\"]\n";
        Assert.Equal("applied\t2", await ReloadAsync(live, Path.Combine(game, "live.tscn"), scene));
        Assert.Equal("42", (await PropertiesAsync(live, score.Id))["text"].Value);
        Assert.Contains(await TreeAsync(live, window[0]), n => n.Name == "Extra");

        // A saved script reloads in the running game.
        var script = File.ReadAllText(Path.Combine(game, "live.gd")).Replace("\"before\"", "\"after\"", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(game, "live.gd"), script);
        Assert.Equal("applied\t1", await ReloadAsync(live, Path.Combine(game, "live.gd"), script));
        await after.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // A saved script that doesn't parse isn't sent (Godot would stop on it): the reply says where the error is.
        var broken = script.Replace("func word() -> String:", "func word( -> String:", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(game, "live.gd"), broken);
        var failed = (await ReloadAsync(live, Path.Combine(game, "live.gd"), broken)).Split('\t');
        Assert.Equal(("failed", "6"), (failed[0], failed[1]));

        Assert.Equal("none", await ReloadAsync(live, Path.Combine(_root, "elsewhere.gd"), "extends Node"));
        await adapter.DisconnectAsync(terminateDebuggee: true, Ct);
    }

    private static Task<string> ReloadAsync(LiveClient live, string path, string text) =>
        live.AskAsync("reload", "-", "-", "-", "0", Convert.ToBase64String(Encoding.UTF8.GetBytes(text)), path);

    private sealed record Node(string Id, string Parent, string Type, string Name);

    private static async Task<List<Node>> TreeAsync(LiveClient live, string root) =>
        [.. (await live.AskAsync("tree", root, "logical")).Split('\u001e').Select(r => r.Split('\u001f')).Select(f => new Node(f[0], f[1], f[2], f[3]))];

    private static async Task<Dictionary<string, (string Value, string Type, string Source)>> PropertiesAsync(LiveClient live, string id) =>
        (await live.AskAsync("props", id)).Split('\u001e').Select(r => r.Split('\u001f')).ToDictionary(f => f[0], f => (f[1], f[2], f[3]));

    /// <summary>The IDE's end of the live agent's connection, as <c>LiveSession</c> speaks it: a request a line, its answer a line.</summary>
    private sealed class LiveClient(TcpClient client) : IDisposable
    {
        private readonly StreamReader _reader = new(client.GetStream(), new UTF8Encoding(false));
        private readonly StreamWriter _writer = new(client.GetStream(), new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
        private int _next;

        public void Dispose()
        {
            _reader.Dispose();
            _writer.Dispose();
        }

        public async Task<string> ReadAsync() =>
            await _reader.ReadLineAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Ct) ?? throw new IOException("The agent closed the connection.");

        public async Task<string> AskRawAsync(params string[] request)
        {
            var id = (++_next).ToString(CultureInfo.InvariantCulture);
            await _writer.WriteLineAsync(id + "\t" + string.Join('\t', request));
            while (true)
            {
                var line = await ReadAsync();
                if (line.StartsWith(id + "\t", StringComparison.Ordinal))
                {
                    return line[(id.Length + 1)..];
                }
            }
        }

        public async Task<string> AskAsync(params string[] request)
        {
            var reply = await AskRawAsync(request);
            Assert.True(reply.StartsWith("ok\t", StringComparison.Ordinal), $"{request[0]}: {reply}");
            return reply[3..];
        }
    }
}
