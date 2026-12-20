using System.Globalization;

namespace Codalus.Workbench.CodeMaps;

/// <summary>A node on a code map: a code element from the language host, or a node of a DGML file.</summary>
public sealed class MapNode(string id, string label, string? category)
{
    public string Id { get; } = id;

    public string Label { get; set; } = label;

    public string? Category { get; set; } = category;

    /// <summary>The group it's in, or null at the top.</summary>
    public string? Parent { get; set; }

    /// <summary>Whether the language host can add its children (an assembly, a namespace, a type).</summary>
    public bool HasChildren { get; set; }

    /// <summary>Whether its children show (a group that's open); a collapsed group's links go to it.</summary>
    public bool Expanded { get; set; }

    /// <summary>Whether it's only in metadata (an assembly the solution uses, or a type from one).</summary>
    public bool External { get; set; }

    /// <summary>Where it's declared in source, or null.</summary>
    public string? Uri { get; set; }

    public int Line { get; set; }

    public int Character { get; set; }

    /// <summary>Its box where it was last laid out or moved.</summary>
    public DgmlBounds? Bounds { get; set; }

    /// <summary>Whether the user moved it: a new layout keeps it where it is.</summary>
    public bool Pinned { get; set; }

    /// <summary>A DGML file's attributes this model doesn't use, written back as they were.</summary>
    public Dictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);

    /// <summary>A DGML file's categories after the first, written back as they were.</summary>
    public List<string> OtherCategories { get; } = [];
}

/// <summary>
/// A dependency as the language host reports it: from a node on the map to a target, named with its whole ancestor
/// chain (its assembly first), so the map can draw it to the deepest of those nodes it shows.
/// </summary>
public sealed record MapLink(string Source, IReadOnlyList<string> TargetPath, string Category, int Count, string? Label = null)
{
    public string Target => TargetPath[^1];
}

/// <summary>A link as the map draws it: between two visible nodes, the dependencies it stands for counted.</summary>
public sealed record VisibleLink(string Source, string Target, string Category, int Count, string? Label);

/// <summary>
/// A code map's graph (M78a, ADR 0142): its nodes and their groups, the dependencies between them, and what shows. A
/// dependency into a collapsed group, or into something inside one, is drawn to the group; expanding or collapsing a
/// group re-routes the links without asking the language host again.
/// </summary>
public sealed class CodeMap
{
    /// <summary>The id of the group the solution's external assemblies are in.</summary>
    public const string ExternalsId = "@Externals";

    private readonly Dictionary<string, MapNode> _nodes = new(StringComparer.Ordinal);
    private readonly List<MapNode> _order = [];
    private readonly List<MapLink> _links = [];

    public IReadOnlyList<MapNode> Nodes => _order;

    public IReadOnlyList<MapLink> Links => _links;

    /// <summary>Link categories the legend hides.</summary>
    public HashSet<string> HiddenCategories { get; } = new(StringComparer.Ordinal);

    /// <summary>The DGML file it was read from: its categories, properties and styles are written back.</summary>
    public DgmlGraph? Source { get; set; }

    public bool IsEmpty => _order.Count == 0;

    public MapNode? Find(string id) => _nodes.GetValueOrDefault(id);

    public bool Contains(string id) => _nodes.ContainsKey(id);

    public IEnumerable<MapNode> Children(string id) => _order.Where(n => n.Parent == id);

    public bool HasChildrenOnMap(string id) => _order.Any(n => n.Parent == id);

    /// <summary>Whether it can be expanded or collapsed: it has children here, or the host can add them.</summary>
    public bool IsGroup(MapNode node) => node.HasChildren || HasChildrenOnMap(node.Id);

    /// <summary>Adds the nodes it doesn't have; updates the labels and locations of those it has.</summary>
    public void Add(IEnumerable<MapNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (_nodes.TryGetValue(node.Id, out var existing))
            {
                existing.Label = node.Label;
                existing.Category = node.Category ?? existing.Category;
                existing.HasChildren |= node.HasChildren;
                existing.Uri = node.Uri ?? existing.Uri;
                existing.Line = node.Uri is null ? existing.Line : node.Line;
                existing.Character = node.Uri is null ? existing.Character : node.Character;
                existing.Parent ??= node.Parent;
                continue;
            }

            _nodes[node.Id] = node;
            _order.Add(node);
        }

        // A node whose parent isn't on the map is at the top.
        foreach (var node in _order.Where(n => n.Parent is { } parent && !_nodes.ContainsKey(parent)))
        {
            node.Parent = null;
        }
    }

    /// <summary>
    /// Adds dependencies. <paramref name="replacing"/>: the sources whose links these replace (the host answered for them
    /// again); a link already on the map from another source stays.
    /// </summary>
    public void AddLinks(IEnumerable<MapLink> links, IReadOnlySet<string>? replacing = null)
    {
        if (replacing is not null)
        {
            _links.RemoveAll(l => replacing.Contains(l.Source));
        }

        foreach (var link in links)
        {
            if (!_nodes.ContainsKey(link.Source) || link.TargetPath.Count == 0)
            {
                continue;
            }

            var index = _links.FindIndex(l => l.Source == link.Source && l.Category == link.Category && l.TargetPath.SequenceEqual(link.TargetPath));
            if (index >= 0)
            {
                _links[index] = link;
            }
            else
            {
                _links.Add(link);
            }
        }
    }

    /// <summary>Takes a node, everything in it and their links off the map.</summary>
    public void Remove(string id)
    {
        if (!_nodes.ContainsKey(id))
        {
            return;
        }

        var removed = new HashSet<string>(StringComparer.Ordinal) { id };
        bool more;
        do
        {
            more = false;
            foreach (var node in _order.Where(n => n.Parent is { } parent && removed.Contains(parent) && !removed.Contains(n.Id)))
            {
                removed.Add(node.Id);
                more = true;
            }
        }
        while (more);

        _order.RemoveAll(n => removed.Contains(n.Id));
        foreach (var gone in removed)
        {
            _nodes.Remove(gone);
        }

        _links.RemoveAll(l => removed.Contains(l.Source));
    }

    /// <summary>Its ancestors on the map, the top one first.</summary>
    public List<MapNode> Ancestors(string id)
    {
        var chain = new List<MapNode>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { id };
        for (var parent = Find(id)?.Parent; parent is not null && _nodes.TryGetValue(parent, out var node) && seen.Add(parent); parent = node.Parent)
        {
            chain.Insert(0, node);
        }

        return chain;
    }

    /// <summary>Whether it shows: no group it's in is collapsed.</summary>
    public bool IsVisible(string id) => _nodes.ContainsKey(id) && Ancestors(id).All(a => a.Expanded);

    /// <summary>What a node is drawn as: itself, or the outermost collapsed group it's in.</summary>
    public string? VisibleFor(string id)
    {
        if (!_nodes.ContainsKey(id))
        {
            return null;
        }

        return Ancestors(id).FirstOrDefault(a => !a.Expanded)?.Id ?? id;
    }

    /// <summary>The nodes that show, groups before what's in them.</summary>
    public IEnumerable<MapNode> VisibleNodes() => _order.Where(n => IsVisible(n.Id));

    /// <summary>The links as drawn: each dependency between the visible nodes that stand for its ends, counted, those of a hidden category left out.</summary>
    public List<VisibleLink> VisibleLinks()
    {
        var result = new Dictionary<(string, string, string), (int Count, string? Label)>();
        var order = new List<(string, string, string)>();
        foreach (var link in _links)
        {
            if (HiddenCategories.Contains(link.Category) || VisibleFor(link.Source) is not { } source)
            {
                continue;
            }

            string? target = null;
            for (var i = link.TargetPath.Count - 1; i >= 0 && target is null; i--)
            {
                target = VisibleFor(link.TargetPath[i]);
            }

            if (target is null || target == source || IsAncestor(source, target) || IsAncestor(target, source))
            {
                continue;
            }

            var key = (source, target, link.Category);
            if (result.TryGetValue(key, out var existing))
            {
                result[key] = (existing.Count + link.Count, existing.Label);
            }
            else
            {
                result[key] = (link.Count, link.Label);
                order.Add(key);
            }
        }

        return [.. order.Select(k => new VisibleLink(k.Item1, k.Item2, k.Item3, result[k].Count, result[k].Label))];
    }

    /// <summary>The link categories on the map, in the order they first appear.</summary>
    public List<string> LinkCategories() => [.. _links.Select(l => l.Category).Distinct(StringComparer.Ordinal)];

    private bool IsAncestor(string ancestor, string id) => Ancestors(id).Any(a => a.Id == ancestor);

    /// <summary>The map as a DGML file: the visible links counted (<c>Weight</c>), each node's group, box and location.</summary>
    public DgmlGraph ToDgml(string direction)
    {
        var graph = new DgmlGraph { Direction = direction };
        if (Source is { } source)
        {
            foreach (var (name, value) in source.Attributes)
            {
                graph.Attributes[name] = value;
            }

            graph.Categories.AddRange(source.Categories);
            graph.KeepSectionsOf(source);
        }

        foreach (var node in _order)
        {
            var element = new DgmlNode(node.Id) { Label = node.Label, Parent = node.Parent, Bounds = node.Bounds };
            if (node.Category is { } category)
            {
                element.Categories.Add(category);
            }

            element.Categories.AddRange(node.OtherCategories);

            if (IsGroup(node))
            {
                element.Group = node.Expanded ? "Expanded" : "Collapsed";
            }

            foreach (var (name, value) in node.Attributes)
            {
                element.Attributes[name] = value;
            }

            if (node.HasChildren)
            {
                element.Attributes["HasChildren"] = "True";
            }

            if (node.External)
            {
                element.Attributes["External"] = "True";
            }

            if (node.Uri is { } uri)
            {
                element.Attributes["FilePath"] = uri;
                element.Attributes["Line"] = node.Line.ToString(CultureInfo.InvariantCulture);
                element.Attributes["Character"] = node.Character.ToString(CultureInfo.InvariantCulture);
            }

            graph.Nodes.Add(element);
        }

        var hidden = HiddenCategories.ToList();
        HiddenCategories.Clear();
        try
        {
            foreach (var link in VisibleLinks())
            {
                graph.Links.Add(new DgmlLink(link.Source, link.Target) { Category = link.Category.Length == 0 ? null : link.Category, Label = link.Label, Weight = link.Count > 1 ? link.Count : null });
            }
        }
        finally
        {
            HiddenCategories.UnionWith(hidden);
        }

        foreach (var category in LinkCategories().Where(c => c.Length > 0 && !graph.Categories.Any(k => k.Id == c)))
        {
            graph.Categories.Add(new DgmlCategory(category) { Label = category });
        }

        return graph;
    }

    /// <summary>A map from a DGML file: any graph, a code map's ids and locations kept.</summary>
    public static CodeMap FromDgml(DgmlGraph graph)
    {
        var map = new CodeMap { Source = graph };
        var parents = graph.Nodes.Where(n => n.Parent is not null).Select(n => n.Parent!).ToHashSet(StringComparer.Ordinal);
        map.Add(graph.Nodes.Select(n =>
        {
            var node = new MapNode(n.Id, n.Label ?? n.Id, n.Category)
            {
                Parent = n.Parent,
                Bounds = n.Bounds,
                Expanded = n.Group is null ? parents.Contains(n.Id) : string.Equals(n.Group, "Expanded", StringComparison.OrdinalIgnoreCase),
            };
            foreach (var (name, value) in n.Attributes)
            {
                switch (name)
                {
                    case "HasChildren":
                        node.HasChildren = string.Equals(value, "True", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "External":
                        node.External = string.Equals(value, "True", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "FilePath":
                        node.Uri = value;
                        break;
                    case "Line" when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var line):
                        node.Line = line;
                        break;
                    case "Character" when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var character):
                        node.Character = character;
                        break;
                    default:
                        node.Attributes[name] = value;
                        break;
                }
            }

            // A group the file had collapsed keeps that; one without children here is something the host can fill.
            node.HasChildren |= n.Group is not null && !parents.Contains(n.Id);
            node.OtherCategories.AddRange(n.Categories.Skip(1));
            node.Pinned = n.Bounds is not null;
            return node;
        }));

        map.AddLinks(graph.Links.Select(l => new MapLink(l.Source, [l.Target], l.Category ?? string.Empty, (int)Math.Max(1, Math.Round(l.Weight ?? 1)), l.Label)));
        return map;
    }
}
