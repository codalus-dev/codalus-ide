namespace Codalus.GDScript.Host.Project;

/// <summary>
/// A node of a scene: its path from the scene's root (<c>.</c> for the root, <c>Body/Sprite2D</c> below it), its type
/// (null for an instanced scene's root, whose type is that scene's), the script attached to it and the scene it
/// instances (<c>res://</c> paths), whether it has a unique name (<c>%Name</c>), and its heading's 0-based line.
/// </summary>
internal sealed record SceneNode(string Name, string Path, string? Type, string? Script, string? Instance, bool IsUnique, int Line);

/// <summary>
/// A scene in Godot's text format (<c>.tscn</c>), read for the GDScript host: its nodes, with the scripts attached to them.
/// TODO(issue): share the scene readers of <c>src/Codalus.Godot</c> once both are merged.
/// </summary>
internal sealed class SceneFile
{
    private SceneFile(string? uid, IReadOnlyList<SceneNode> nodes)
    {
        Uid = uid;
        Nodes = nodes;
    }

    /// <summary>The scene's <c>uid://</c>, if it has one.</summary>
    public string? Uid { get; }

    public IReadOnlyList<SceneNode> Nodes { get; }

    public SceneNode? Root => Nodes.FirstOrDefault(n => n.Path == ".");

    public static SceneFile Parse(string text)
    {
        var sections = GodotText.Read(text);
        string? uid = null;
        var resources = new Dictionary<string, (string? Type, string? Path)>(StringComparer.Ordinal);
        var nodes = new List<SceneNode>();
        foreach (var section in sections)
        {
            switch (section.Tag)
            {
                case "gd_scene":
                    uid = section.Attribute("uid");
                    break;
                case "ext_resource" when section.Attribute("id") is { } id:
                    resources[id] = (section.Attribute("type"), section.Attribute("path"));
                    break;
                case "node" when section.Attribute("name") is { } name:
                {
                    var parent = section.Attribute("parent");
                    var path = parent is null ? "." : parent == "." ? name : parent + "/" + name;
                    var script = GodotText.ExtResourceId(section.Property("script")) is { } scriptId && resources.TryGetValue(scriptId, out var s) ? s.Path : null;
                    var instance = GodotText.ExtResourceId(section.Attribute("instance")) is { } sceneId && resources.TryGetValue(sceneId, out var i) ? i.Path : null;
                    nodes.Add(new SceneNode(name, path, section.Attribute("type"), script, instance, section.Property("unique_name_in_owner") == "true", section.Line));
                    break;
                }
            }
        }

        return new SceneFile(uid, nodes);
    }

    /// <summary>
    /// The path of <paramref name="node"/> relative to <paramref name="from"/> (<c>Sprite2D</c>, <c>Body/Label</c>), for
    /// <c>$</c> in the script attached to <paramref name="from"/>; null when it isn't below it.
    /// </summary>
    public static string? RelativePath(SceneNode from, SceneNode node)
    {
        if (from.Path == ".")
        {
            return node.Path == "." ? null : node.Path;
        }

        return node.Path.StartsWith(from.Path + "/", StringComparison.Ordinal) ? node.Path[(from.Path.Length + 1)..] : null;
    }

    /// <summary>The node at <paramref name="relative"/> (a <c>$</c> path) from <paramref name="from"/>, or null.</summary>
    public SceneNode? Resolve(SceneNode from, string relative)
    {
        relative = relative.Trim().TrimStart('/');
        if (relative.Length == 0 || relative == ".")
        {
            return from;
        }

        if (relative.StartsWith('%'))
        {
            return Nodes.FirstOrDefault(n => n.IsUnique && n.Name == relative[1..]);
        }

        var full = from.Path == "." ? relative : from.Path + "/" + relative;
        return Nodes.FirstOrDefault(n => n.Path == full);
    }
}
