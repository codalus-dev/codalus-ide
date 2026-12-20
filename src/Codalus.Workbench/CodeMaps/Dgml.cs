using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Codalus.Workbench.CodeMaps;

/// <summary>A node's box in a DGML file's <c>Bounds</c> (<c>x,y,width,height</c>).</summary>
public readonly record struct DgmlBounds(double X, double Y, double Width, double Height)
{
    public static DgmlBounds? Parse(string? text)
    {
        var parts = text?.Split(',');
        if (parts is not { Length: 4 })
        {
            return null;
        }

        var values = new double[4];
        for (var i = 0; i < 4; i++)
        {
            if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || !double.IsFinite(values[i]))
            {
                return null;
            }
        }

        return values[2] < 0 || values[3] < 0 ? null : new DgmlBounds(values[0], values[1], values[2], values[3]);
    }

    public override string ToString() => string.Join(',', new[] { X, Y, Width, Height }.Select(v => Math.Round(v, 2).ToString(CultureInfo.InvariantCulture)));
}

/// <summary>A node of a DGML graph: its id, label, categories, whether it's a group and its other attributes, kept as they were.</summary>
public sealed class DgmlNode(string id)
{
    public string Id { get; } = id;

    public string? Label { get; set; }

    /// <summary>The node's categories: its <c>Category</c> attribute first, then its <c>Category</c> elements.</summary>
    public List<string> Categories { get; } = [];

    public string? Category => Categories.Count > 0 ? Categories[0] : null;

    /// <summary><c>Expanded</c> or <c>Collapsed</c> for a group, else null.</summary>
    public string? Group { get; set; }

    public DgmlBounds? Bounds { get; set; }

    /// <summary>The group it's in: the source of its first containment link.</summary>
    public string? Parent { get; set; }

    /// <summary>The node's other attributes, by name, in the file's order.</summary>
    public Dictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);
}

/// <summary>A link of a DGML graph (not a containment link: those are <see cref="DgmlNode.Parent"/>).</summary>
public sealed class DgmlLink(string source, string target)
{
    public string Source { get; } = source;

    public string Target { get; } = target;

    public string? Category { get; set; }

    public string? Label { get; set; }

    public double? Weight { get; set; }

    public Dictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);
}

/// <summary>A category the file declares: its label, whether it's containment, its other attributes (colors, icons).</summary>
public sealed class DgmlCategory(string id)
{
    public string Id { get; } = id;

    public string? Label { get; set; }

    public bool IsContainment { get; set; }

    public Dictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// A Directed Graph Markup Language file (<c>.dgml</c>), the classic IDE's code map format (M78a, ADR 0142): its nodes,
/// links, categories and direction. What this model doesn't use (properties, styles, paths, unknown attributes and
/// elements) is written back as it was read.
/// </summary>
public sealed class DgmlGraph
{
    public static readonly XNamespace Namespace = "http://schemas.microsoft.com/vs/2009/dgml";

    /// <summary>The category of a containment link: a group's link to a node in it.</summary>
    public const string ContainsCategory = "Contains";

    private static readonly string[] s_known = ["Nodes", "Links", "Categories"];

    private XElement? _root;

    /// <summary><c>TopToBottom</c>, <c>BottomToTop</c>, <c>LeftToRight</c> or <c>RightToLeft</c>.</summary>
    public string Direction { get; set; } = "TopToBottom";

    public List<DgmlNode> Nodes { get; } = [];

    public List<DgmlLink> Links { get; } = [];

    public List<DgmlCategory> Categories { get; } = [];

    /// <summary>The <c>DirectedGraph</c> element's other attributes (<c>Layout</c>, <c>Title</c>, …).</summary>
    public Dictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);

    /// <summary>Reads a DGML file's text; throws <see cref="XmlException"/> when it isn't DGML.</summary>
    /// <summary>Takes <paramref name="source"/>'s sections this model doesn't edit (properties, styles, paths), to write them back.</summary>
    public void KeepSectionsOf(DgmlGraph source) => _root = source._root;

    public static DgmlGraph Parse(string text)
    {
        var document = XDocument.Parse(text, LoadOptions.None);
        var root = document.Root;
        if (root is null || root.Name.LocalName != "DirectedGraph")
        {
            throw new XmlException("The file's root element isn't a DirectedGraph.");
        }

        var ns = root.Name.Namespace;
        var graph = new DgmlGraph { _root = root };
        foreach (var attribute in root.Attributes().Where(a => !a.IsNamespaceDeclaration))
        {
            if (attribute.Name.LocalName == "GraphDirection")
            {
                graph.Direction = attribute.Value;
            }
            else
            {
                graph.Attributes[attribute.Name.LocalName] = attribute.Value;
            }
        }

        foreach (var element in root.Elements(ns + "Categories").Elements(ns + "Category"))
        {
            if ((string?)element.Attribute("Id") is not { Length: > 0 } id)
            {
                continue;
            }

            var category = new DgmlCategory(id);
            foreach (var attribute in element.Attributes())
            {
                switch (attribute.Name.LocalName)
                {
                    case "Id":
                        break;
                    case "Label":
                        category.Label = attribute.Value;
                        break;
                    case "IsContainment":
                        category.IsContainment = string.Equals(attribute.Value, "True", StringComparison.OrdinalIgnoreCase);
                        break;
                    default:
                        category.Attributes[attribute.Name.LocalName] = attribute.Value;
                        break;
                }
            }

            graph.Categories.Add(category);
        }

        var containment = graph.Categories.Where(c => c.IsContainment).Select(c => c.Id).Append(ContainsCategory).ToHashSet(StringComparer.Ordinal);
        var byId = new Dictionary<string, DgmlNode>(StringComparer.Ordinal);
        DgmlNode NodeFor(string id)
        {
            if (!byId.TryGetValue(id, out var node))
            {
                node = new DgmlNode(id);
                byId[id] = node;
                graph.Nodes.Add(node);
            }

            return node;
        }

        foreach (var element in root.Elements(ns + "Nodes").Elements(ns + "Node"))
        {
            if ((string?)element.Attribute("Id") is not { Length: > 0 } id)
            {
                continue;
            }

            var node = NodeFor(id);
            foreach (var attribute in element.Attributes())
            {
                switch (attribute.Name.LocalName)
                {
                    case "Id":
                        break;
                    case "Label":
                        node.Label = attribute.Value;
                        break;
                    case "Category":
                        node.Categories.Insert(0, attribute.Value);
                        break;
                    case "Group":
                        node.Group = attribute.Value;
                        break;
                    case "Bounds":
                        node.Bounds = DgmlBounds.Parse(attribute.Value);
                        break;
                    default:
                        node.Attributes[attribute.Name.LocalName] = attribute.Value;
                        break;
                }
            }

            node.Categories.AddRange(element.Elements(ns + "Category").Select(c => (string?)c.Attribute("Ref")).OfType<string>().Where(c => !node.Categories.Contains(c)));
        }

        foreach (var element in root.Elements(ns + "Links").Elements(ns + "Link"))
        {
            if ((string?)element.Attribute("Source") is not { Length: > 0 } source || (string?)element.Attribute("Target") is not { Length: > 0 } target)
            {
                continue;
            }

            // A link's ends are nodes, declared or not (DGML makes the missing ones).
            NodeFor(source);
            var to = NodeFor(target);
            var categories = new List<string>();
            if ((string?)element.Attribute("Category") is { } first)
            {
                categories.Add(first);
            }

            categories.AddRange(element.Elements(ns + "Category").Select(c => (string?)c.Attribute("Ref")).OfType<string>());
            if (categories.Any(containment.Contains))
            {
                to.Parent ??= source == target ? null : source;
                continue;
            }

            var link = new DgmlLink(source, target) { Category = categories.FirstOrDefault() };
            foreach (var attribute in element.Attributes())
            {
                switch (attribute.Name.LocalName)
                {
                    case "Source" or "Target" or "Category":
                        break;
                    case "Label":
                        link.Label = attribute.Value;
                        break;
                    case "Weight" when double.TryParse(attribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var weight):
                        link.Weight = weight;
                        break;
                    default:
                        link.Attributes[attribute.Name.LocalName] = attribute.Value;
                        break;
                }
            }

            graph.Links.Add(link);
        }

        // A containment cycle would hide its nodes for good: the link that closes it is dropped.
        foreach (var node in graph.Nodes)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { node.Id };
            for (var parent = node.Parent; parent is not null; parent = byId.TryGetValue(parent, out var p) ? p.Parent : null)
            {
                if (!seen.Add(parent))
                {
                    node.Parent = null;
                    break;
                }
            }
        }

        return graph;
    }

    /// <summary>The DGML text, with the containment links for <see cref="DgmlNode.Parent"/>.</summary>
    public string Save()
    {
        var ns = Namespace;
        var root = new XElement(ns + "DirectedGraph", new XAttribute("GraphDirection", Direction));
        foreach (var (name, value) in Attributes)
        {
            root.SetAttributeValue(name, value);
        }

        root.Add(new XElement(ns + "Nodes", Nodes.Select(node =>
        {
            var element = new XElement(ns + "Node", new XAttribute("Id", node.Id));
            if (node.Label is not null)
            {
                element.SetAttributeValue("Label", node.Label);
            }

            if (node.Category is { } category)
            {
                element.SetAttributeValue("Category", category);
            }

            if (node.Group is not null)
            {
                element.SetAttributeValue("Group", node.Group);
            }

            if (node.Bounds is { } bounds)
            {
                element.SetAttributeValue("Bounds", bounds.ToString());
            }

            foreach (var (name, value) in node.Attributes)
            {
                element.SetAttributeValue(name, value);
            }

            element.Add(node.Categories.Skip(1).Select(c => new XElement(ns + "Category", new XAttribute("Ref", c))));
            return element;
        })));

        var containment = Categories.FirstOrDefault(c => c.IsContainment)?.Id ?? ContainsCategory;
        root.Add(new XElement(ns + "Links",
            Nodes.Where(n => n.Parent is not null).Select(n => new XElement(ns + "Link", new XAttribute("Source", n.Parent!), new XAttribute("Target", n.Id), new XAttribute("Category", containment))),
            Links.Select(link =>
            {
                var element = new XElement(ns + "Link", new XAttribute("Source", link.Source), new XAttribute("Target", link.Target));
                if (link.Category is not null)
                {
                    element.SetAttributeValue("Category", link.Category);
                }

                if (link.Label is not null)
                {
                    element.SetAttributeValue("Label", link.Label);
                }

                if (link.Weight is { } weight)
                {
                    element.SetAttributeValue("Weight", weight.ToString(CultureInfo.InvariantCulture));
                }

                foreach (var (name, value) in link.Attributes)
                {
                    element.SetAttributeValue(name, value);
                }

                return element;
            })));

        var categories = Categories.ToList();
        if (Nodes.Any(n => n.Parent is not null) && !categories.Any(c => c.IsContainment))
        {
            categories.Insert(0, new DgmlCategory(ContainsCategory) { Label = ContainsCategory, IsContainment = true });
        }

        root.Add(new XElement(ns + "Categories", categories.Select(category =>
        {
            var element = new XElement(ns + "Category", new XAttribute("Id", category.Id));
            if (category.Label is not null)
            {
                element.SetAttributeValue("Label", category.Label);
            }

            if (category.IsContainment)
            {
                element.SetAttributeValue("IsContainment", "True");
            }

            foreach (var (name, value) in category.Attributes)
            {
                element.SetAttributeValue(name, value);
            }

            return element;
        })));

        // The sections this model doesn't edit (Properties, Styles, Paths, …), as they were read.
        if (_root is not null)
        {
            foreach (var element in _root.Elements().Where(e => !s_known.Contains(e.Name.LocalName)))
            {
                root.Add(new XElement(element));
            }
        }

        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        using var writer = new Utf8StringWriter();
        document.Save(writer, SaveOptions.None);
        return writer.ToString();
    }

    private sealed class Utf8StringWriter : StringWriter
    {
        public Utf8StringWriter()
            : base(CultureInfo.InvariantCulture)
        {
        }

        public override System.Text.Encoding Encoding => new System.Text.UTF8Encoding(false);
    }
}
