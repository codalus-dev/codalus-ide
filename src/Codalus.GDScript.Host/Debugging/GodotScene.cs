using System.Globalization;

namespace Codalus.GDScript.Host.Debugging;

/// <summary>A node of a <c>.tscn</c> file: its path from the scene's root (<c>.</c> for the root), what it is, and its properties.</summary>
internal sealed record GodotSceneNode(
    string Path,
    string Name,
    string? Parent,
    string? Type,
    GodotResourceRef? Instance,
    int Line,
    IReadOnlyList<(string Key, object? Value, int Line)> Properties);

/// <summary>
/// A <c>.tscn</c> file (Godot's text scene format, <c>scene/resources/resource_format_text.cpp</c>, MIT): its external
/// resources (id → <c>res://</c> path), its nodes in the file's order, and its signal connections as written.
/// </summary>
internal sealed record GodotScene(
    IReadOnlyDictionary<string, string> ExternalResources,
    IReadOnlyList<GodotSceneNode> Nodes,
    IReadOnlyList<(string Text, int Line)> Connections)
{
    /// <summary>Reads a scene; throws <see cref="FormatException"/> with the line of what it couldn't read.</summary>
    public static GodotScene Parse(string text)
    {
        Dictionary<string, string> external = new(StringComparer.Ordinal);
        List<GodotSceneNode> nodes = [];
        List<(string, int)> connections = [];
        List<(string, object?, int)>? properties = null;
        var position = 0;
        while (true)
        {
            position = SkipSpace(text, position);
            if (position >= text.Length)
            {
                break;
            }

            var line = LineAt(text, position);
            try
            {
                if (text[position] == '[')
                {
                    var (tag, attributes, end) = Header(text, position);
                    var headerText = text[position..end];
                    position = end;
                    properties = null;
                    switch (tag)
                    {
                        case "ext_resource" when attributes.GetValueOrDefault("id") is { } id && attributes.GetValueOrDefault("path") is string path:
                            external[Convert.ToString(id, CultureInfo.InvariantCulture)!] = path;
                            break;
                        case "node" when attributes.GetValueOrDefault("name") is string name:
                            var parent = attributes.GetValueOrDefault("parent") as string;
                            properties = [];
                            nodes.Add(new GodotSceneNode(
                                parent is null ? "." : parent == "." ? name : parent + "/" + name,
                                name,
                                parent,
                                attributes.GetValueOrDefault("type") as string,
                                attributes.GetValueOrDefault("instance") as GodotResourceRef,
                                line,
                                properties));
                            break;
                        case "connection":
                            connections.Add((headerText, line));
                            break;
                    }

                    continue;
                }

                // key = value, the value as long as it runs (arrays and strings span lines).
                var equals = text.IndexOf('=', position);
                if (equals < 0)
                {
                    throw new FormatException("'=' was expected.");
                }

                var key = text[position..equals].Trim();
                if (key.Length >= 2 && key[0] == '"' && key[^1] == '"')
                {
                    key = key[1..^1];
                }

                var (value, valueEnd) = GodotText.ParseAt(text, equals + 1);
                position = valueEnd;
                properties?.Add((key, value, line));
            }
            catch (FormatException ex)
            {
                throw new FormatException($"Line {line}: {ex.Message}", ex);
            }
        }

        return new GodotScene(external, nodes, connections);
    }

    private static (string Tag, Dictionary<string, object?> Attributes, int End) Header(string text, int position)
    {
        position++;
        var start = position;
        while (position < text.Length && (char.IsAsciiLetterOrDigit(text[position]) || text[position] == '_'))
        {
            position++;
        }

        var tag = text[start..position];
        Dictionary<string, object?> attributes = new(StringComparer.Ordinal);
        while (true)
        {
            position = SkipSpace(text, position);
            if (position >= text.Length)
            {
                throw new FormatException($"[{tag}] has no closing ']'.");
            }

            if (text[position] == ']')
            {
                return (tag, attributes, position + 1);
            }

            var keyStart = position;
            while (position < text.Length && text[position] is not ('=' or ']') && !char.IsWhiteSpace(text[position]))
            {
                position++;
            }

            var key = text[keyStart..position];
            position = SkipSpace(text, position);
            if (position >= text.Length || text[position] != '=')
            {
                throw new FormatException($"'=' was expected after {key} in [{tag}].");
            }

            var (value, end) = GodotText.ParseAt(text, position + 1);
            attributes[key] = value;
            position = end;
        }
    }

    private static int SkipSpace(string text, int position)
    {
        while (position < text.Length)
        {
            if (text[position] == ';')
            {
                while (position < text.Length && text[position] != '\n')
                {
                    position++;
                }
            }
            else if (char.IsWhiteSpace(text[position]))
            {
                position++;
            }
            else
            {
                break;
            }
        }

        return position;
    }

    private static int LineAt(string text, int position) => text.AsSpan(0, position).Count('\n') + 1;
}

/// <summary>A change to the running game that makes a scene's instances match its saved file (Godot's live editing messages).</summary>
internal abstract record SceneEdit(int Line);

internal sealed record SetPropertyEdit(string Path, string Property, object? Value, int Line) : SceneEdit(Line);

/// <summary>A property set to a resource by its <c>res://</c> path, which the game loads (a script, a texture).</summary>
internal sealed record SetResourceEdit(string Path, string Property, string Resource, int Line) : SceneEdit(Line);

internal sealed record CreateNodeEdit(string Parent, string Type, string Name, int Line) : SceneEdit(Line);

internal sealed record InstantiateNodeEdit(string Parent, string Scene, string Name, int Line) : SceneEdit(Line);

internal sealed record RemoveNodeEdit(string Path, int Line) : SceneEdit(Line);

/// <summary>What a saved scene changed that its running instances can't take without a restart, and why.</summary>
internal sealed record SceneRestart(string Reason, int Line);

internal static class GodotSceneDiff
{
    /// <summary>
    /// The edits that turn <paramref name="before"/>'s running instances into <paramref name="after"/>: nodes removed (the
    /// topmost of each removed branch), properties changed or added, nodes added (each with its properties) in the
    /// file's order; and what needs a restart (a property back to its default, an embedded resource, a signal connection,
    /// a node's type).
    /// </summary>
    public static (List<SceneEdit> Edits, List<SceneRestart> Restarts) Compare(GodotScene before, GodotScene after)
    {
        List<SceneEdit> edits = [];
        List<SceneRestart> restarts = [];
        var old = before.Nodes.ToDictionary(n => n.Path, StringComparer.Ordinal);
        var now = after.Nodes.ToDictionary(n => n.Path, StringComparer.Ordinal);
        HashSet<string> removed = new(StringComparer.Ordinal);
        foreach (var node in before.Nodes)
        {
            if (!now.TryGetValue(node.Path, out var kept) || !SameKind(before, node, after, kept))
            {
                if (node.Path == ".")
                {
                    restarts.Add(new SceneRestart("the scene's root changed", kept?.Line ?? 1));
                    return (edits, restarts);
                }

                if (!removed.Any(r => node.Path.StartsWith(r + "/", StringComparison.Ordinal)))
                {
                    edits.Add(new RemoveNodeEdit(node.Path, kept?.Line ?? 1));
                }

                removed.Add(node.Path);
            }
        }

        foreach (var node in after.Nodes)
        {
            if (old.TryGetValue(node.Path, out var was) && !removed.Contains(node.Path))
            {
                var previous = was.Properties.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
                foreach (var (key, value, line) in node.Properties)
                {
                    if (!previous.TryGetValue(key, out var earlier) || !Same(before, earlier, after, value))
                    {
                        Set(after, node.Path, key, value, line, edits, restarts);
                    }
                }

                foreach (var (key, _, _) in was.Properties.Where(p => !node.Properties.Any(q => q.Key == p.Key)))
                {
                    restarts.Add(new SceneRestart($"{node.Name}'s {key} went back to its default", node.Line));
                }

                continue;
            }

            var parent = node.Parent ?? ".";
            if (node.Instance is { External: true } instance && after.ExternalResources.TryGetValue(instance.Id, out var scene))
            {
                edits.Add(new InstantiateNodeEdit(parent, scene, node.Name, node.Line));
            }
            else if (node.Type is { } type)
            {
                edits.Add(new CreateNodeEdit(parent, type, node.Name, node.Line));
            }
            else
            {
                restarts.Add(new SceneRestart($"the node {node.Name} is new and comes from an instanced scene", node.Line));
                continue;
            }

            foreach (var (key, value, line) in node.Properties)
            {
                Set(after, node.Path, key, value, line, edits, restarts);
            }
        }

        var connections = before.Connections.Select(c => c.Text).ToHashSet(StringComparer.Ordinal);
        foreach (var (text, line) in after.Connections.Where(c => !connections.Contains(c.Text)))
        {
            restarts.Add(new SceneRestart("a signal connection is new", line));
        }

        if (before.Connections.Select(c => c.Text).Except(after.Connections.Select(c => c.Text), StringComparer.Ordinal).Any())
        {
            restarts.Add(new SceneRestart("a signal connection was removed", 1));
        }

        return (edits, restarts);
    }

    private static void Set(GodotScene scene, string path, string key, object? value, int line, List<SceneEdit> edits, List<SceneRestart> restarts)
    {
        switch (value)
        {
            case GodotResourceRef { External: true } reference when scene.ExternalResources.TryGetValue(reference.Id, out var resource):
                edits.Add(new SetResourceEdit(path, key, resource, line));
                break;
            case GodotResourceRef:
                restarts.Add(new SceneRestart($"{key} is a resource embedded in the scene", line));
                break;
            case not null when Contains(value, v => v is GodotResourceRef):
                restarts.Add(new SceneRestart($"{key} holds resources", line));
                break;
            default:
                edits.Add(new SetPropertyEdit(path, key, value, line));
                break;
        }
    }

    private static bool SameKind(GodotScene before, GodotSceneNode a, GodotScene after, GodotSceneNode b) =>
        a.Type == b.Type
        && (a.Instance is null) == (b.Instance is null)
        && (a.Instance is not { } x || b.Instance is not { } y || Resource(before, x) == Resource(after, y));

    private static string? Resource(GodotScene scene, GodotResourceRef reference) =>
        reference.External ? scene.ExternalResources.GetValueOrDefault(reference.Id) : "sub:" + reference.Id;

    /// <summary>Whether two values are the same, an external resource by its path (its id can change on save).</summary>
    private static bool Same(GodotScene before, object? a, GodotScene after, object? b) => (a, b) switch
    {
        (GodotResourceRef x, GodotResourceRef y) => Resource(before, x) == Resource(after, y),
        (GodotMath x, GodotMath y) => x.Type == y.Type && x.Values.SequenceEqual(y.Values),
        (WireArray x, WireArray y) => x.Items.Count == y.Items.Count && x.Items.Zip(y.Items).All(p => Same(before, p.First, after, p.Second)),
        (GodotPacked x, GodotPacked y) => x.Type == y.Type && x.Items.Count == y.Items.Count && x.Items.Zip(y.Items).All(p => Same(before, p.First, after, p.Second)),
        (WireDictionary x, WireDictionary y) => x.Entries.Count == y.Entries.Count
            && x.Entries.Zip(y.Entries).All(p => Same(before, p.First.Key, after, p.Second.Key) && Same(before, p.First.Value, after, p.Second.Value)),
        (GodotNodePath x, GodotNodePath y) => x.ToString() == y.ToString(),
        _ => Equals(a, b),
    };

    private static bool Contains(object? value, Func<object?, bool> match) => match(value) || value switch
    {
        WireArray array => array.Items.Any(i => Contains(i, match)),
        WireDictionary dictionary => dictionary.Entries.Any(e => Contains(e.Key, match) || Contains(e.Value, match)),
        _ => false,
    };
}
