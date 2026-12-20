using Codalus.Debugging.Host.Mono;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Codalus.GDScript.Host.Debugging;

/// <summary>
/// The Live Visual Tree's and Live Property Explorer's agent in a Godot game (M77b, ADR 0141): GDScript's debugger connects
/// to the IDE's live session (<c>LiveSession</c>, the protocol of the Avalonia, WPF and MAUI agents) and answers its
/// requests with Godot's scene debugger, over the game's debugger connection: the scene tree
/// (<c>scene:request_scene_tree</c>), a node's properties (<c>scene:inspect_object</c>) and a change to one
/// (<c>scene:set_object_property</c>), the game's selection box (<c>scene:inspect_objects</c>), picking a node in the game
/// (<c>scene:runtime_node_select_set_node_type</c>), Go to Scene (the node's scene file and its path there), and Hot
/// Reload of a saved file: a script reloads (<c>reload_scripts</c>), a resource reloads (<c>scene:reload_cached_files</c>),
/// and a scene's changes reach its running instances through Godot's live editing (<c>scene:live_*</c>).
/// </summary>
internal sealed class GodotLiveAgent : IAsyncDisposable
{
    private const char Record = '\u001e';
    private const char Field = '\u001f';

    private const long UsageGroup = 1 << 6;
    private const long UsageCategory = 1 << 7;
    private const long UsageSubgroup = 1 << 8;
    private const long UsageReadOnly = 1 << 28;

    private static readonly StringComparer s_paths = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private readonly IGodotGame _game;
    private readonly string _gameDirectory;
    private readonly TextWriter _log;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();

    /// <summary>The game's object ids by the small ids the IDE sees, and back.</summary>
    private readonly Dictionary<ulong, int> _ids = [];
    private readonly Dictionary<int, ulong> _objects = [];

    /// <summary>The last scene tree: each node's parent, name, type and scene file (an instanced scene's root has one).</summary>
    private readonly Dictionary<int, TreeNode> _tree = [];

    /// <summary>Each node's properties' last values, read by <c>props</c>: a typed value's form for <c>set</c>.</summary>
    private readonly Dictionary<(int Node, string Property), (string Name, object? Value)> _properties = [];

    /// <summary>Each scene file as the game has it (read when the game connected, then as each reload left it).</summary>
    private readonly Dictionary<string, string> _scenes = new(StringComparer.Ordinal);

    private TcpClient? _client;
    private StreamWriter? _writer;
    private bool _selectionReady;
    private bool _picking;
    private int _highlights;
    private int _nextLiveId = 1;
    private int _nextId = 1;

    private sealed record TreeNode(int Id, int Parent, string Name, string Type, string SceneFile);

    public GodotLiveAgent(IGodotGame game, string gameDirectory, TextWriter log)
    {
        _game = game;
        _gameDirectory = gameDirectory;
        _log = log;
        _game.MessageReceived += OnGameMessage;
    }

    /// <summary>Reads the game's scenes (the baseline of a scene's Hot Reload), connects to the IDE and serves it until the game ends.</summary>
    public async Task RunAsync(int port, string token)
    {
        await Task.Run(SnapshotScenes).ConfigureAwait(false);
        await WaitForSceneAsync().ConfigureAwait(false);
        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, port, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            client.Dispose();
            await _log.WriteLineAsync($"The Live Visual Tree isn't connected: {ex.Message}").ConfigureAwait(false);
            return;
        }

        _client = client;
        var stream = client.GetStream();
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
        await WriteAsync("hello\t" + token).ConfigureAwait(false);
        using var reader = new StreamReader(stream, new UTF8Encoding(false));
        try
        {
            while (await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false) is { } line)
            {
                var parts = line.Split('\t');
                if (parts.Length < 2)
                {
                    continue;
                }

                string reply;
                try
                {
                    reply = parts[0] + "\tok\t" + await HandleAsync(parts[1], parts[2..]).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is DapRequestException or FormatException or InvalidOperationException or IOException)
                {
                    reply = parts[0] + "\terror\t" + OneLine(ex.Message);
                }

                await WriteAsync(reply).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// The game connects to the debugger before it loads its main scene: the IDE is told the game is there once its tree
    /// has a scene (the Live Visual Tree reads it then), or after 30 seconds without one.
    /// </summary>
    private async Task WaitForSceneAsync()
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTime.UtcNow < until && !_stop.IsCancellationRequested)
        {
            try
            {
                await RefreshTreeAsync().ConfigureAwait(false);
                lock (_gate)
                {
                    if (MainScene() is not null)
                    {
                        return;
                    }
                }
            }
            catch (DapRequestException)
            {
                // Stopped at a breakpoint before its first frame, or busy: the next try.
            }

            try
            {
                await Task.Delay(250, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task WriteAsync(string line)
    {
        if (_writer is not { } writer)
        {
            return;
        }

        await _write.WaitAsync().ConfigureAwait(false);
        try
        {
            await writer.WriteLineAsync(line).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
        finally
        {
            _write.Release();
        }
    }

    private static string OneLine(string text) => text.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    internal async Task<string> HandleAsync(string command, string[] arguments)
    {
        switch (command)
        {
            case "windows":
                {
                    await RefreshTreeAsync().ConfigureAwait(false);
                    lock (_gate)
                    {
                        return _tree.Values.FirstOrDefault(n => n.Parent == 0) is { } root
                            ? string.Join(Field, Id(root.Id), MainScene() ?? root.Name, "Window")
                            : string.Empty;
                    }
                }

            case "tree":
                {
                    await RefreshTreeAsync().ConfigureAwait(false);
                    lock (_gate)
                    {
                        return string.Join(Record, _tree.Values.Select(n => string.Join(Field, Id(n.Id), Id(n.Parent), Clean(ShownType(n.Type)), Clean(n.Name), "0")));
                    }
                }

            case "props":
                return await PropertiesAsync(Int(arguments, 0)).ConfigureAwait(false);
            case "set":
                await SetAsync(Int(arguments, 0), Arg(arguments, 1), Arg(arguments, 2)).ConfigureAwait(false);
                return string.Empty;
            case "highlight":
                await HighlightAsync(Arg(arguments, 0) == "none" ? null : Int(arguments, 0)).ConfigureAwait(false);
                return string.Empty;
            case "pick":
                await PickAsync(Arg(arguments, 0) == "on").ConfigureAwait(false);
                return string.Empty;
            case "path":
                return Path(Int(arguments, 0));
            case "reload":
                return await ReloadAsync(Encoding.UTF8.GetString(Convert.FromBase64String(Arg(arguments, 4))), Arg(arguments, 5)).ConfigureAwait(false);
            case "bindings" or "xbreaks":
                return string.Empty; // a Godot game has neither
            case "styles":
                throw new InvalidOperationException("A Godot node has no styles: a Theme sets a Control's look (its theme_override_ properties are among its properties).");
            default:
                throw new InvalidOperationException($"'{command}' isn't available in a Godot game.");
        }
    }

    private static string Arg(string[] arguments, int index) => index < arguments.Length ? arguments[index] : string.Empty;

    private static int Int(string[] arguments, int index) =>
        int.TryParse(Arg(arguments, index), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);

    private static string Clean(string text) => text.Replace(Record, ' ').Replace(Field, ' ').Replace('\t', ' ').Replace('\n', ' ');

    private int IdOf(ulong objectId)
    {
        if (!_ids.TryGetValue(objectId, out var id))
        {
            id = _nextId++;
            _ids[objectId] = id;
            _objects[id] = objectId;
        }

        return id;
    }

    private ulong ObjectOf(int id)
    {
        lock (_gate)
        {
            return _objects.TryGetValue(id, out var objectId) ? objectId : throw new InvalidOperationException("The node isn't in the game's tree any more.");
        }
    }

    // ------------------------------------------------------------------ the tree

    /// <summary>The game's scene tree (<c>SceneDebuggerTree</c>: depth first, each node's child count, name, type, id, scene file, flags).</summary>
    private async Task RefreshTreeAsync()
    {
        var message = await _game.QueryAsync("scene:request_scene_tree", [], m => m.Name == "scene:scene_tree").ConfigureAwait(false);
        lock (_gate)
        {
            _tree.Clear();
            var items = message.Data;
            Stack<(int Id, long Left)> parents = new();
            for (var i = 0; i + 6 <= items.Count; i += 6)
            {
                if (items[i] is not long children || items[i + 1] is not string name || items[i + 2] is not string type || items[i + 3] is not (long or GodotObjectId))
                {
                    break;
                }

                var objectId = items[i + 3] is long raw ? unchecked((ulong)raw) : ((GodotObjectId)items[i + 3]!).Id;
                while (parents.Count > 0 && parents.Peek().Left == 0)
                {
                    parents.Pop();
                }

                var parent = 0;
                if (parents.Count > 0)
                {
                    var (parentId, left) = parents.Pop();
                    parents.Push((parentId, left - 1));
                    parent = parentId;
                }

                var id = IdOf(objectId);
                _tree[id] = new TreeNode(id, parent, name, type, items[i + 4] as string ?? string.Empty);
                if (children > 0)
                {
                    parents.Push((id, children));
                }
            }
        }
    }

    /// <summary>The main scene's file, from the tree's first instanced scene (the root's child the game runs).</summary>
    private string? MainScene() => _tree.Values.FirstOrDefault(n => n.Parent != 0 && n.SceneFile.Length > 0)?.SceneFile;

    /// <summary>
    /// Go to Scene: the scene file the node is in (its nearest instanced scene's root, itself included) and the node's
    /// path from that root (<c>.</c> for the root), as <c>LiveSession.PathAsync</c> reads them.
    /// </summary>
    private string Path(int id)
    {
        lock (_gate)
        {
            List<string> names = [];
            var node = _tree.GetValueOrDefault(id) ?? throw new InvalidOperationException("The node isn't in the game's tree any more.");
            while (node.SceneFile.Length == 0)
            {
                names.Add(node.Name);
                if (_tree.GetValueOrDefault(node.Parent) is not { } parent)
                {
                    throw new InvalidOperationException("The node isn't in a scene file: the game's code made it.");
                }

                node = parent;
            }

            names.Reverse();
            return node.SceneFile + "\t" + string.Join('/', names.Select(n => Clean(n).Replace('/', ' ').Replace(':', ' ')));
        }
    }

    // ------------------------------------------------------------------ properties

    /// <summary>The first parse error of a script's saved text, or null when it parses.</summary>
    internal static Codalus.GDScript.ParserError? ScriptError(string text, string path)
    {
        var parser = new Codalus.GDScript.GDScriptParser();
        parser.Parse(text, path, forCompletion: false);
        return parser.GetErrors().Count > 0 ? parser.GetErrors()[0] : null;
    }

    /// <summary>
    /// A value as the Live Property Explorer shows it: text as it is (a String, a StringName, a NodePath), as it's typed
    /// in to change it, and anything else as the debugger shows it.
    /// </summary>
    internal static string Shown(object? value, string? className = null) => value switch
    {
        string text => text,
        GodotStringName name => name.Value,
        GodotNodePath path => path.ToString(),
        _ => GodotDisplay.Value(value, className),
    };

    /// <summary>A node's type in the tree: its class, or its script's file name for a script with no <c>class_name</c> (Godot sends its path).</summary>
    internal static string ShownType(string type) =>
        type.StartsWith("res://", StringComparison.Ordinal) || type.StartsWith("uid://", StringComparison.Ordinal) ? type[(type.LastIndexOf('/') + 1)..] : type;

    private async Task<string> PropertiesAsync(int id)
    {
        var objectId = ObjectOf(id);
        var message = await _game.QueryAsync("scene:inspect_object", [unchecked((long)objectId)], m => m.Name == "scene:inspect_object").ConfigureAwait(false);
        if (message.Data is not [_, _, WireArray properties, ..])
        {
            throw new InvalidOperationException("The node was freed.");
        }

        List<string> rows = [];
        var source = "Object";

        // The script's members (Members/, Constants/) come first, before the categories: their source is the script's.
        var script = properties.Items.OfType<WireArray>()
            .Select(i => i.Items is [string n, _, _, _, long u, ..] && (u & UsageCategory) != 0 ? n : null)
            .FirstOrDefault(n => n is not null && (n.EndsWith(".gd", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)));
        lock (_gate)
        {
            foreach (var key in _properties.Keys.Where(k => k.Node == id).ToList())
            {
                _properties.Remove(key);
            }

            foreach (var item in properties.Items)
            {
                // [name, type, hint, hint string, usage, value] (SceneDebuggerObject)
                if (item is not WireArray { Items: [string name, _, var hint, var hintString, long usage, var value, ..] })
                {
                    continue;
                }

                if ((usage & UsageCategory) != 0)
                {
                    source = name; // the class (or script) the properties after it belong to, as Godot's inspector groups them
                    continue;
                }

                if ((usage & (UsageGroup | UsageSubgroup)) != 0)
                {
                    continue;
                }

                // The scene debugger's own: Node/path and Node/multiplayer_authority, which Godot's inspector shows read-only.
                var debuggers = name.StartsWith("Node/", StringComparison.Ordinal);
                var constant = name.StartsWith("Constants/", StringComparison.Ordinal);
                var shown = name.StartsWith("Members/", StringComparison.Ordinal) ? name["Members/".Length..]
                    : constant ? name["Constants/".Length..]
                    : debuggers ? name["Node/".Length..]
                    : name;
                var className = hint is 24L && hintString is string h && h.Length > 0 ? h : null; // PROPERTY_HINT_OBJECT_ID
                _properties[(id, shown)] = (name, value);
                rows.Add(string.Join(Field,
                    Clean(shown),
                    Clean(Shown(value, className)),
                    Clean(GodotDisplay.Type(value, className)),
                    Clean(debuggers ? "Node" : shown != name && !debuggers && script is not null ? script : source),
                    constant || debuggers || (usage & UsageReadOnly) != 0 ? "1" : "0"));
            }
        }

        return string.Join(Record, rows);
    }

    private async Task SetAsync(int id, string property, string text)
    {
        var objectId = ObjectOf(id);
        (string Name, object? Value)? Known()
        {
            lock (_gate)
            {
                return _properties.TryGetValue((id, property), out var found) ? found : null;
            }
        }

        // The value's type decides how the text reads, so a property not read yet is read first.
        if (Known() is null)
        {
            await PropertiesAsync(id).ConfigureAwait(false);
        }

        var known = Known() ?? (property, null);

        var value = ParseAs(text, known.Value);
        await _game.TellAsync("scene:set_object_property", [unchecked((long)objectId), known.Name, value]).ConfigureAwait(false);
    }

    /// <summary>
    /// A value typed in the Live Property Explorer, as the property's current value has it: Godot's text form
    /// (<c>Vector2(1, 2)</c>, <c>"text"</c>), a math value as it shows (<c>(1.0, 2.0)</c>), a string or name without quotes,
    /// a resource by its <c>res://</c> path (the game loads it).
    /// </summary>
    internal static object? ParseAs(string text, object? current)
    {
        var trimmed = text.Trim();
        if (current is GodotMath math && trimmed.StartsWith('('))
        {
            trimmed = GodotDisplay.TypeName(math.Type) + trimmed;
        }

        object? parsed;
        try
        {
            parsed = GodotText.Parse(trimmed);
        }
        catch (FormatException) when (current is string or GodotStringName or GodotNodePath or GodotObjectId)
        {
            parsed = text; // typed without quotes
        }

        return (current, parsed) switch
        {
            (GodotStringName, string s) => new GodotStringName(s),
            (GodotNodePath, string s) => GodotNodePath.Parse(s),
            (string, GodotStringName n) => n.Value,
            (double, long l) => (double)l,
            (long, double d) when d == Math.Floor(d) && !double.IsInfinity(d) => (long)d,
            (GodotMath m, GodotMath p) when m.Type != p.Type => throw new FormatException($"Type a {GodotDisplay.TypeName(m.Type)}: {GodotDisplay.TypeName(m.Type)}(…), or its numbers in parentheses."),
            (_, GodotResourceRef) => throw new FormatException("Give a resource by its res:// path."),
            _ => parsed,
        };
    }

    // ------------------------------------------------------------------ the game's selection and picking

    /// <summary>The game's node selection (Godot's runtime node select), set up once with the editor's look.</summary>
    private async Task EnsureSelectionAsync()
    {
        if (_selectionReady)
        {
            return;
        }

        _selectionReady = true;
        var accent = new GodotMath(GodotType.Color, [0.44, 0.73, 0.98, 1.0]);
        await _game.TellAsync("scene:runtime_node_select_setup", [new WireDictionary(
        [
            new("debugger/max_node_selection", 1L),
            new("editor_scale", 1.0),
            new("accent_color", accent),
            new("axis_x_color", new GodotMath(GodotType.Color, [0.96, 0.2, 0.32, 1.0])),
            new("axis_y_color", new GodotMath(GodotType.Color, [0.53, 0.84, 0.01, 1.0])),
        ])]).ConfigureAwait(false);
    }

    private async Task HighlightAsync(int? id)
    {
        await EnsureSelectionAsync().ConfigureAwait(false);
        if (id is not { } node)
        {
            await _game.TellAsync("scene:clear_selection", []).ConfigureAwait(false);
            return;
        }

        var objectId = ObjectOf(node);
        Interlocked.Increment(ref _highlights); // its remote_objects_selected isn't a pick
        await _game.TellAsync("scene:inspect_objects", [new WireArray([unchecked((long)objectId)]), true]).ConfigureAwait(false);
    }

    private async Task PickAsync(bool on)
    {
        await EnsureSelectionAsync().ConfigureAwait(false);
        int type;
        if (on)
        {
            Interlocked.Exchange(ref _highlights, 0); // a highlight of a freed node got no answer
        }

        lock (_gate)
        {
            _picking = on;
            // 3D when the scene has 3D nodes (Node3D, Camera3D…), else 2D (Node2D, Control): Godot picks one kind at a time.
            type = !on ? 0 : _tree.Values.Any(n => n.Type.EndsWith("3D", StringComparison.Ordinal)) ? 2 : 1;
        }

        await _game.TellAsync("scene:runtime_node_select_set_node_type", [(long)type]).ConfigureAwait(false);
    }

    private void OnGameMessage(GodotMessage message)
    {
        if (message.Name != "remote_objects_selected")
        {
            return;
        }

        if (Interlocked.Decrement(ref _highlights) >= 0)
        {
            return; // the answer to a highlight
        }

        Interlocked.Exchange(ref _highlights, 0);
        bool picking;
        lock (_gate)
        {
            picking = _picking;
        }

        if (!picking || message.Data is not [WireArray { Items: [var raw, ..] }, ..])
        {
            return;
        }

        var objectId = raw is long l ? unchecked((ulong)l) : raw is GodotObjectId o ? o.Id : 0;
        _ = Task.Run(async () =>
        {
            try
            {
                // The picked node may be newer than the tree the IDE has: read it again, so the pick names a node it gets.
                await RefreshTreeAsync().ConfigureAwait(false);
                int id;
                lock (_gate)
                {
                    id = IdOf(objectId);
                }

                await PickAsync(false).ConfigureAwait(false);
                await WriteAsync($"event\tpicked\t{Id(id)}\t{Id(id)}").ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DapRequestException or IOException or InvalidOperationException)
            {
                await _log.WriteLineAsync("Picking a node: " + ex.Message).ConfigureAwait(false);
            }
        });
    }

    // ------------------------------------------------------------------ Hot Reload

    private void SnapshotScenes()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_gameDirectory, "*.tscn", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden }))
            {
                var relative = System.IO.Path.GetRelativePath(_gameDirectory, file);
                if (relative.StartsWith(".godot", StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    _scenes[ResPath(file)] = File.ReadAllText(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string ResPath(string path) =>
        "res://" + System.IO.Path.GetRelativePath(_gameDirectory, System.IO.Path.GetFullPath(path)).Replace('\\', '/');

    /// <summary>
    /// A saved file in the running game, as <c>LiveSession.ReloadAsync</c> reads the answer: <c>applied</c> and the number
    /// of changes, <c>failed</c> with the line, column and what needs a restart, or <c>none</c> for a file the game
    /// doesn't reload.
    /// </summary>
    internal async Task<string> ReloadAsync(string text, string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        var relative = System.IO.Path.GetRelativePath(_gameDirectory, full);
        if (relative.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(relative))
        {
            return "none";
        }

        var res = ResPath(full);
        switch (System.IO.Path.GetExtension(full).ToLowerInvariant())
        {
            case ".gd":
                // A script that doesn't parse isn't sent: Godot would stop the game on its parse error, and keep the old
                // code anyway. The language service lists the error; the reply says where it is.
                if (ScriptError(text, res) is { } error)
                {
                    return string.Join('\t', "failed", Id(error.StartLine), Id(error.StartColumn), Clean(error.Message));
                }

                await _game.TellAsync("reload_scripts", [res]).ConfigureAwait(false);
                return "applied\t1";
            case ".tres" or ".res" or ".gdshader" or ".gdshaderinc":
                await _game.TellAsync("scene:reload_cached_files", [new GodotPacked(GodotType.PackedStringArray, [res])]).ConfigureAwait(false);
                return "applied\t1";
            case ".tscn":
                return await ReloadSceneAsync(res, text).ConfigureAwait(false);
            default:
                return "none";
        }
    }

    private async Task<string> ReloadSceneAsync(string res, string text)
    {
        string? before;
        lock (_gate)
        {
            before = _scenes.GetValueOrDefault(res);
        }

        GodotScene saved;
        try
        {
            saved = GodotScene.Parse(text);
        }
        catch (FormatException ex)
        {
            var line = ex.Message.StartsWith("Line ", StringComparison.Ordinal) && int.TryParse(ex.Message.AsSpan(5, ex.Message.IndexOf(':', StringComparison.Ordinal) - 5), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : 1;
            return $"failed\t{Id(line)}\t1\t{OneLine(ex.Message)}";
        }

        // Scenes instanced later use the saved file; those running now take its changes through live editing.
        await _game.TellAsync("scene:reload_cached_files", [new GodotPacked(GodotType.PackedStringArray, [res])]).ConfigureAwait(false);
        lock (_gate)
        {
            _scenes[res] = text;
        }

        if (before is null)
        {
            return "applied\t0"; // a scene the game didn't have when it started: nothing of it runs
        }

        GodotScene loaded;
        try
        {
            loaded = GodotScene.Parse(before);
        }
        catch (FormatException)
        {
            return "applied\t0";
        }

        var (edits, restarts) = GodotSceneDiff.Compare(loaded, saved);
        await _game.TellAsync("scene:live_set_root", [GodotNodePath.Parse("/root"), res]).ConfigureAwait(false);
        Dictionary<string, long> paths = new(StringComparer.Ordinal);
        async Task<long> NodeAsync(string path)
        {
            if (!paths.TryGetValue(path, out var id))
            {
                id = Interlocked.Increment(ref _nextLiveId);
                paths[path] = id;
                await _game.TellAsync("scene:live_node_path", [GodotNodePath.Parse(path), id]).ConfigureAwait(false);
            }

            return id;
        }

        foreach (var edit in edits)
        {
            switch (edit)
            {
                case RemoveNodeEdit remove:
                    await _game.TellAsync("scene:live_remove_node", [GodotNodePath.Parse(remove.Path)]).ConfigureAwait(false);
                    break;
                case CreateNodeEdit create:
                    await _game.TellAsync("scene:live_create_node", [GodotNodePath.Parse(create.Parent), create.Type, create.Name]).ConfigureAwait(false);
                    break;
                case InstantiateNodeEdit instantiate:
                    await _game.TellAsync("scene:live_instantiate_node", [GodotNodePath.Parse(instantiate.Parent), instantiate.Scene, instantiate.Name]).ConfigureAwait(false);
                    break;
                case SetPropertyEdit set:
                    await _game.TellAsync("scene:live_node_prop", [await NodeAsync(set.Path).ConfigureAwait(false), set.Property, set.Value]).ConfigureAwait(false);
                    break;
                case SetResourceEdit resource:
                    await _game.TellAsync("scene:live_node_prop_res", [await NodeAsync(resource.Path).ConfigureAwait(false), resource.Property, resource.Resource]).ConfigureAwait(false);
                    break;
            }
        }

        if (restarts.Count == 0)
        {
            return "applied\t" + Id(edits.Count);
        }

        var first = restarts.MinBy(r => r.Line)!;
        var reasons = string.Join("; ", restarts.Select(r => r.Reason).Distinct(StringComparer.Ordinal));
        var applied = edits.Count > 0 ? $"{Id(edits.Count)} changes applied; " : string.Empty;
        return $"failed\t{Id(first.Line)}\t1\t{OneLine(applied + "a restart applies the rest: " + reasons + ".")}";
    }

    public async ValueTask DisposeAsync()
    {
        _game.MessageReceived -= OnGameMessage;
        await _stop.CancelAsync().ConfigureAwait(false);
        _client?.Dispose();
        _writer = null;
    }
}

/// <summary>The game's debugger connection as the live agent uses it (<see cref="GodotDebugSession"/>, or a test's stand-in).</summary>
internal interface IGodotGame
{
    /// <summary>A message the game sent on its own (a node picked in it).</summary>
    event Action<GodotMessage>? MessageReceived;

    /// <summary>Sends a command (to the stopped thread, else the main one) and waits for the game's answer.</summary>
    Task<GodotMessage> QueryAsync(string command, IReadOnlyList<object?> data, Func<GodotMessage, bool> isAnswer);

    /// <summary>Sends a command that has no answer.</summary>
    Task TellAsync(string command, IReadOnlyList<object?> data);
}
