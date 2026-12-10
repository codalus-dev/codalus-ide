using System.Collections.Immutable;

namespace Codalus.Godot;

/// <summary>
/// A node of a scene as the game has it once loaded (<see cref="GodotSceneTree"/>): the scene's own nodes and those of
/// the scenes it instances and inherits, with what the scene changes in them.
/// </summary>
public sealed class GodotSceneNode
{
    private readonly List<GodotSceneNode> _children = [];

    internal GodotSceneNode(string name, string? type, string declaredIn, int line)
    {
        Name = name;
        Type = type;
        DeclaredIn = declaredIn;
        Line = line;
    }

    public string Name { get; internal set; }

    /// <summary>The engine class (<c>CharacterBody2D</c>); an instanced scene's root's class for an instance; null when not known.</summary>
    public string? Type { get; internal set; }

    /// <summary>The attached script (a <c>res://</c> path; a built-in script is <c>scene::id</c>); null for none.</summary>
    public string? Script { get; internal set; }

    /// <summary>The scene this node instances (<c>res://</c>), for an instance's root.</summary>
    public string? InstanceOf { get; internal set; }

    /// <summary>The scene file whose <c>[node]</c> made this node, and the line of that tag.</summary>
    public string DeclaredIn { get; internal set; }

    public int Line { get; internal set; }

    public GodotSceneNode? Parent { get; private set; }

    public IReadOnlyList<GodotSceneNode> Children => _children;

    /// <summary>The node that owns this one (the root of the scene it was saved in); null for the root.</summary>
    public GodotSceneNode? Owner { get; internal set; }

    /// <summary><c>unique_name_in_owner</c>: reachable as <c>%Name</c> from its owner's scene.</summary>
    public bool IsUniqueInOwner { get; internal set; }

    /// <summary>The node's children aren't all known: an instance whose scene can't be read (missing, binary), a placeholder.</summary>
    public bool ChildrenUnknown { get; internal set; }

    public ImmutableArray<string> Groups { get; internal set; } = [];

    /// <summary>The properties the scene and the scenes it instances set, the outer one winning.</summary>
    public ImmutableDictionary<string, GodotValue> Properties { get; internal set; } = ImmutableDictionary<string, GodotValue>.Empty.WithComparers(StringComparer.Ordinal);

    /// <summary>The node's path from the tree's root (<c>.</c> for the root, <c>Player/Sprite</c> under it).</summary>
    public string Path
    {
        get
        {
            if (Parent is null)
            {
                return ".";
            }

            var names = new Stack<string>();
            for (var node = this; node.Parent is not null; node = node.Parent)
            {
                names.Push(node.Name);
            }

            return string.Join('/', names);
        }
    }

    public GodotSceneNode? Child(string name) => _children.Find(c => c.Name == name);

    /// <summary>This node and every node under it, parents first.</summary>
    public IEnumerable<GodotSceneNode> DescendantsAndSelf()
    {
        var stack = new Stack<GodotSceneNode>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            for (var i = node._children.Count - 1; i >= 0; i--)
            {
                stack.Push(node._children[i]);
            }
        }
    }

    internal void Add(GodotSceneNode child)
    {
        child.Parent = this;
        _children.Add(child);
    }

    /// <summary>
    /// Where <paramref name="path"/> leads from this node, as <c>Node::get_node</c> walks it: <c>.</c>, <c>..</c>,
    /// <c>%Unique</c> (this node's own unique nodes, then its owner's) and children by name. Unknown where the walk leaves
    /// the tree (above its root, an absolute path) or enters a node whose children aren't known.
    /// </summary>
    public GodotNodeLookup Resolve(GodotNodePath path)
    {
        if (path.IsAbsolute)
        {
            return GodotNodeLookup.Unknown;
        }

        var current = this;
        for (var i = 0; i < path.Names.Length; i++)
        {
            var name = path.Names[i];
            if (name == ".")
            {
                continue;
            }

            if (name == "..")
            {
                if (current.Parent is null)
                {
                    return GodotNodeLookup.Unknown; // above the scene: where the game puts it
                }

                current = current.Parent;
                continue;
            }

            GodotSceneNode? next;
            if (name.Length > 1 && name[0] == '%')
            {
                var unique = name[1..];
                next = current.UniqueOwned(unique) ?? current.Owner?.UniqueOwned(unique);
            }
            else
            {
                next = current.Child(name);
                if (next is null && current.ChildrenUnknown)
                {
                    return GodotNodeLookup.Unknown;
                }
            }

            if (next is null)
            {
                return GodotNodeLookup.NotFoundAt(i, current);
            }

            current = next;
        }

        return GodotNodeLookup.FoundAt(current);
    }

    /// <summary>The node named <paramref name="name"/> this node owns and marks unique.</summary>
    private GodotSceneNode? UniqueOwned(string name) =>
        DescendantsAndSelf().FirstOrDefault(n => n.Owner == this && n.IsUniqueInOwner && n.Name == name);

    public override string ToString() => $"{Path} ({Type ?? InstanceOf ?? "?"})";
}

public enum GodotNodeLookupResult
{
    Found,
    NotFound,

    /// <summary>The path leaves what the scene says (above its root, into an instance that can't be read): it may be there when the game runs.</summary>
    Unknown,
}

/// <summary>Where a node path led: the node, or the name it failed at (index in the path's names) and the node it was looked for under.</summary>
public sealed record GodotNodeLookup(GodotNodeLookupResult Result, GodotSceneNode? Node, int FailedAt, GodotSceneNode? FailedUnder)
{
    public static GodotNodeLookup Unknown { get; } = new(GodotNodeLookupResult.Unknown, null, -1, null);

    public static GodotNodeLookup FoundAt(GodotSceneNode node) => new(GodotNodeLookupResult.Found, node, -1, null);

    public static GodotNodeLookup NotFoundAt(int index, GodotSceneNode under) => new(GodotNodeLookupResult.NotFound, null, index, under);
}

/// <summary>
/// A scene's tree as the game loads it (<c>SceneState::instantiate</c>): its nodes, the scenes it instances expanded in
/// place (their nodes owned by the instance), an inherited scene's nodes under its root (owned by it), and the changes
/// the scene makes to nodes it didn't declare. Instances are followed 32 levels deep, a scene that instances itself
/// isn't, and a tree stops growing at 50,000 nodes.
/// </summary>
public sealed class GodotSceneTree
{
    private const int MaxDepth = 32;
    private const int MaxNodes = 50_000;

    private GodotSceneTree(string scenePath, GodotSceneNode? root)
    {
        ScenePath = scenePath;
        Root = root;
    }

    public string ScenePath { get; }

    /// <summary>The root; null when the scene can't be read or has no nodes.</summary>
    public GodotSceneNode? Root { get; }

    public IEnumerable<GodotSceneNode> Nodes => Root?.DescendantsAndSelf() ?? [];

    /// <param name="scenePath">The scene's <c>res://</c> path.</param>
    /// <param name="load">The text scene at a <c>res://</c> path; null when there's none or it isn't text.</param>
    /// <param name="resolve">The <c>res://</c> path an <c>[ext_resource]</c> of the scene at the first argument names (by uid, then path).</param>
    public static GodotSceneTree Compose(string scenePath, Func<string, GodotTextResource?> load, Func<string, GodotExtResource, string?> resolve)
    {
        var count = 0;
        return new GodotSceneTree(scenePath, Build(scenePath, load, resolve, [], ref count));
    }

    private static GodotSceneNode? Build(string scenePath, Func<string, GodotTextResource?> load, Func<string, GodotExtResource, string?> resolve, List<string> stack, ref int count)
    {
        if (stack.Count >= MaxDepth || stack.Contains(scenePath, StringComparer.Ordinal) || count >= MaxNodes
            || load(scenePath) is not { Kind: GodotTextResourceKind.Scene } scene)
        {
            return null;
        }

        stack.Add(scenePath);
        try
        {
            GodotSceneNode? root = null;
            foreach (var entry in scene.Nodes)
            {
                if (count >= MaxNodes)
                {
                    break;
                }

                var instancePath = scene.ExtResource(entry.InstanceId) is { } instance ? resolve(scenePath, instance) : null;
                if (entry.Parent is null)
                {
                    if (root is not null)
                    {
                        continue; // Godot accepts one root
                    }

                    // An inherited scene's root is its base's, renamed; the base's nodes are owned by it.
                    root = entry.InstanceId is not null
                        ? (instancePath is not null ? Build(instancePath, load, resolve, stack, ref count) : null) ?? Unknown(entry, scenePath, instancePath)
                        : new GodotSceneNode(entry.Name, entry.Type, scenePath, entry.Line);
                    root.Name = entry.Name;
                    root.DeclaredIn = scenePath;
                    root.Line = entry.Line;
                    root.InstanceOf = null;
                    root.Owner = null;
                    if (entry.Type is not null)
                    {
                        root.Type = entry.Type;
                    }

                    Apply(root, entry, scene, scenePath, resolve);
                    count++;
                    continue;
                }

                if (root is null || Find(root, entry.Parent) is not { } parent)
                {
                    continue; // Godot reports a missing parent and drops the node
                }

                if (entry.Type is null && entry.InstanceId is null && entry.InstancePlaceholder is null && parent.Child(entry.Name) is { } existing)
                {
                    // A node of an instanced or inherited scene that this scene changes.
                    Apply(existing, entry, scene, scenePath, resolve);
                    continue;
                }

                GodotSceneNode node;
                if (entry.InstanceId is not null)
                {
                    node = (instancePath is not null ? Build(instancePath, load, resolve, stack, ref count) : null) ?? Unknown(entry, scenePath, instancePath);
                    node.Name = entry.Name;
                    node.InstanceOf = instancePath;
                    node.DeclaredIn = scenePath;
                    node.Line = entry.Line;
                }
                else if (entry.InstancePlaceholder is not null)
                {
                    node = new GodotSceneNode(entry.Name, null, scenePath, entry.Line) { ChildrenUnknown = true, InstanceOf = entry.InstancePlaceholder };
                }
                else
                {
                    node = new GodotSceneNode(entry.Name, entry.Type, scenePath, entry.Line);
                }

                node.Owner = root;
                Apply(node, entry, scene, scenePath, resolve);
                parent.Add(node);
                count++;
            }

            return root;
        }
        finally
        {
            stack.RemoveAt(stack.Count - 1);
        }
    }

    private static GodotSceneNode Unknown(GodotNodeEntry entry, string scenePath, string? instancePath) =>
        new(entry.Name, entry.Type, scenePath, entry.Line) { ChildrenUnknown = true, InstanceOf = instancePath };

    /// <summary>The node at a <c>parent</c> path of the scene (<c>.</c>, <c>A/B</c>).</summary>
    private static GodotSceneNode? Find(GodotSceneNode root, string path)
    {
        var node = root;
        foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (name == ".")
            {
                continue;
            }

            node = node.Child(name);
            if (node is null)
            {
                return null;
            }
        }

        return node;
    }

    private static void Apply(GodotSceneNode node, GodotNodeEntry entry, GodotTextResource scene, string scenePath, Func<string, GodotExtResource, string?> resolve)
    {
        foreach (var property in entry.Properties)
        {
            node.Properties = node.Properties.SetItem(property.Name, property.Value);
        }

        if (entry.SetsScript)
        {
            node.Script = entry.Property("script") switch
            {
                GodotConstruct { ExtResourceId: { } id } => scene.ExtResource(id) is { } ext ? resolve(scenePath, ext) : null,
                GodotConstruct { SubResourceId: { } id } => scenePath + "::" + id,
                _ => null,
            };
        }

        if (entry.UniqueNameInOwner is { } unique)
        {
            node.IsUniqueInOwner = unique;
        }

        if (!entry.Groups.IsEmpty)
        {
            node.Groups = [.. node.Groups.Union(entry.Groups, StringComparer.Ordinal)];
        }
    }
}
