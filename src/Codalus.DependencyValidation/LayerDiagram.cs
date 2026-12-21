using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace Codalus.DependencyValidation;

/// <summary>
/// A layer diagram: the classic IDE's <c>.layerdiagram</c> (the LayerDesigner DSL's <c>layerModel</c>): layers, nested in
/// each other, each linked to code (assemblies or projects, namespaces, types) and allowed to depend on other layers. What
/// this model doesn't edit (comments, colors, other properties, links of other kinds) is written back as it was read.
/// </summary>
public sealed class LayerDiagram
{
    public static readonly XNamespace Xmlns = "http://schemas.microsoft.com/VisualStudio/TeamArchitect/LayerDesigner";

    private static readonly XNamespace s_dm0 = "http://schemas.microsoft.com/VisualStudio/2008/DslTools/Core";
    private static readonly XNamespace s_dm1 = "http://schemas.microsoft.com/dsltools/SimpleShapesModel";

    // The root's own attributes and children other than layers (comments), kept as read.
    private readonly List<XAttribute> _rootAttributes = [];
    private readonly List<XElement> _rootElements = [];

    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>The top-level layers.</summary>
    public List<Layer> Layers { get; } = [];

    /// <summary>Every layer, nested ones included, parents before their children.</summary>
    public IEnumerable<Layer> AllLayers => Layers.SelectMany(l => l.SelfAndDescendants);

    public Layer? Find(string id) => AllLayers.FirstOrDefault(l => l.Id == id);

    /// <summary>The layer holding <paramref name="layer"/>, or null for a top-level one.</summary>
    public Layer? ParentOf(Layer layer) => AllLayers.FirstOrDefault(l => l.Children.Contains(layer));

    /// <summary>Reads a diagram; throws <see cref="FormatException"/> when the text isn't one.</summary>
    public static LayerDiagram Parse(string text)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(text);
        }
        catch (System.Xml.XmlException ex)
        {
            throw new FormatException("The layer diagram isn't valid XML: " + ex.Message, ex);
        }

        if (document.Root is not { } root || root.Name.LocalName != "layerModel")
        {
            throw new FormatException("The file isn't a layer diagram: its root element isn't layerModel.");
        }

        var diagram = new LayerDiagram { Id = (string?)root.Attribute("Id") ?? Guid.NewGuid().ToString() };
        foreach (var attribute in root.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName != "Id"))
        {
            diagram._rootAttributes.Add(new XAttribute(attribute));
        }

        foreach (var element in root.Elements())
        {
            if (element.Name.LocalName == "layers")
            {
                diagram.Layers.AddRange(element.Elements().Where(e => e.Name.LocalName == "layer").Select(Layer.Read));
            }
            else
            {
                diagram._rootElements.Add(new XElement(element));
            }
        }

        return diagram;
    }

    /// <summary>The diagram's XML, as the classic IDE writes it.</summary>
    public string Write()
    {
        var root = new XElement(
            Xmlns + "layerModel",
            new XAttribute(XNamespace.Xmlns + "dm0", s_dm0),
            new XAttribute(XNamespace.Xmlns + "dm1", s_dm1));
        if (!_rootAttributes.Any(a => a.Name.LocalName == "dslVersion"))
        {
            root.Add(new XAttribute("dslVersion", "1.0.0.0"));
        }

        root.Add(_rootAttributes.Select(a => new XAttribute(a)));
        root.Add(new XAttribute("Id", Id));
        root.Add(_rootElements.Select(e => new XElement(e)));
        if (Layers.Count > 0)
        {
            root.Add(new XElement(Xmlns + "layers", Layers.Select(l => l.ToXml())));
        }

        // The classic IDE's files: a UTF-8 declaration, two-space indents, Windows line ends.
        var text = new System.Text.StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
        var settings = new System.Xml.XmlWriterSettings { OmitXmlDeclaration = true, Indent = true, IndentChars = "  ", NewLineChars = "\r\n" };
        using (var writer = System.Xml.XmlWriter.Create(text, settings))
        {
            root.WriteTo(writer);
        }

        return text.Append("\r\n").ToString();
    }

    /// <summary>An empty diagram, as File ▸ New makes it.</summary>
    public static LayerDiagram CreateEmpty() => new();

    internal static XName Name(string local) => Xmlns + local;
}

/// <summary>
/// One layer: its name, the code linked to it, the layers it may depend on, its nested layers, and the classic IDE's
/// namespace rules (each a <c>;</c>-separated list of namespaces).
/// </summary>
public sealed class Layer
{
    private readonly List<XAttribute> _attributes = [];
    private readonly List<XElement> _elements = [];

    public string Id { get; set; } = Guid.NewGuid().ToString();

    public string Name { get; set; } = string.Empty;

    /// <summary>The dependencies drawn from this layer.</summary>
    public List<LayerDependency> Dependencies { get; } = [];

    public List<LayerReference> References { get; } = [];

    public List<Layer> Children { get; } = [];

    /// <summary>"Forbidden Namespace Dependencies": the code in this layer must not use these namespaces (DV1002).</summary>
    public List<string> ForbiddenNamespaceDependencies { get; } = [];

    /// <summary>"Forbidden Namespaces": the code in this layer must not be declared in these namespaces (DV1003).</summary>
    public List<string> ForbiddenNamespaces { get; } = [];

    /// <summary>"Required Namespaces": the code in this layer must be declared in one of these namespaces (DV1001).</summary>
    public List<string> RequiredNamespaces { get; } = [];

    public IEnumerable<Layer> SelfAndDescendants => new[] { this }.Concat(Children.SelectMany(c => c.SelfAndDescendants));

    // The properties' names as the DSL serializes them, and the names the classic IDE's error list uses for them.
    private static readonly string[] s_forbiddenDependencies = ["forbiddenNamespaceDependencies", "unreferenceableNamespaces"];
    private static readonly string[] s_forbidden = ["forbiddenNamespaces", "disallowedNamespaceNames"];
    private static readonly string[] s_required = ["requiredNamespaces", "allowedNamespaceNames"];

    internal static Layer Read(XElement element)
    {
        var layer = new Layer
        {
            Id = (string?)element.Attribute("Id") ?? Guid.NewGuid().ToString(),
            Name = (string?)element.Attribute("name") ?? string.Empty,
        };
        foreach (var attribute in element.Attributes())
        {
            var name = attribute.Name.LocalName;
            if (name is "Id" or "name")
            {
                continue;
            }

            if (Array.IndexOf(s_forbiddenDependencies, name) >= 0)
            {
                layer.ForbiddenNamespaceDependencies.AddRange(Split(attribute.Value));
            }
            else if (Array.IndexOf(s_forbidden, name) >= 0)
            {
                layer.ForbiddenNamespaces.AddRange(Split(attribute.Value));
            }
            else if (Array.IndexOf(s_required, name) >= 0)
            {
                layer.RequiredNamespaces.AddRange(Split(attribute.Value));
            }
            else
            {
                layer._attributes.Add(new XAttribute(attribute));
            }
        }

        foreach (var child in element.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "dependencyToLayers":
                    layer.Dependencies.AddRange(child.Elements().Where(e => e.Name.LocalName == "dependencyFromLayerToLayer").Select(LayerDependency.Read));
                    break;
                case "references":
                    layer.References.AddRange(child.Elements().Where(e => e.Name.LocalName == "reference").Select(LayerReference.Read));
                    break;
                case "childLayers":
                    layer.Children.AddRange(child.Elements().Where(e => e.Name.LocalName == "layer").Select(Read));
                    break;
                default:
                    layer._elements.Add(new XElement(child));
                    break;
            }
        }

        return layer;
    }

    internal XElement ToXml()
    {
        var element = new XElement(LayerDiagram.Name("layer"), new XAttribute("Id", Id), new XAttribute("name", Name));
        element.Add(_attributes.Select(a => new XAttribute(a)));
        Join(s_forbiddenDependencies[0], ForbiddenNamespaceDependencies);
        Join(s_forbidden[0], ForbiddenNamespaces);
        Join(s_required[0], RequiredNamespaces);
        element.Add(_elements.Select(e => new XElement(e)));
        if (Dependencies.Count > 0)
        {
            element.Add(new XElement(LayerDiagram.Name("dependencyToLayers"), Dependencies.Select(d => d.ToXml())));
        }

        if (Children.Count > 0)
        {
            element.Add(new XElement(LayerDiagram.Name("childLayers"), Children.Select(c => c.ToXml())));
        }

        if (References.Count > 0)
        {
            element.Add(new XElement(LayerDiagram.Name("references"), References.Select(r => r.ToXml())));
        }

        return element;

        void Join(string name, List<string> values)
        {
            if (values.Count > 0)
            {
                element.Add(new XAttribute(name, string.Join(";", values)));
            }
        }
    }

    internal static IEnumerable<string> Split(string value) =>
        value.Split(';').Select(v => v.Trim()).Where(v => v.Length > 0);
}

/// <summary>A dependency drawn from one layer to another: forward only, or both ways.</summary>
public sealed class LayerDependency
{
    private readonly List<XAttribute> _attributes = [];

    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>The layer depended on.</summary>
    public string Target { get; set; } = string.Empty;

    /// <summary>The classic IDE's "Bidirectional": each layer may use the other.</summary>
    public bool Bidirectional { get; set; }

    internal static LayerDependency Read(XElement element)
    {
        var dependency = new LayerDependency
        {
            Id = (string?)element.Attribute("Id") ?? Guid.NewGuid().ToString(),
            Bidirectional = string.Equals((string?)element.Attribute("direction"), "Bidirectional", StringComparison.OrdinalIgnoreCase),
            Target = (string?)element.Elements().FirstOrDefault(e => e.Name.LocalName == "layerMoniker")?.Attribute("Id") ?? string.Empty,
        };
        dependency._attributes.AddRange(element.Attributes().Where(a => a.Name.LocalName is not ("Id" or "direction")).Select(a => new XAttribute(a)));
        return dependency;
    }

    internal XElement ToXml() => new(
        LayerDiagram.Name("dependencyFromLayerToLayer"),
        new XAttribute("Id", Id),
        new XAttribute("direction", Bidirectional ? "Bidirectional" : "Forward"),
        _attributes.Select(a => new XAttribute(a)),
        new XElement(LayerDiagram.Name("layerMoniker"), new XAttribute("Id", Target)));
}

/// <summary>
/// A layer's link to code: the classic IDE's <c>reference</c>, with the DGML node it was made from (<c>ArtifactNode</c>)
/// and, for a project, the assembly it builds (<c>ExpandedNode</c>).
/// </summary>
public sealed class LayerReference
{
    private XElement? _element;

    public string Id { get; private set; } = Guid.NewGuid().ToString();

    /// <summary>The name the diagram shows for it.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>The DGML category of the linked node: <c>CodeSchema_Project</c>, <c>CodeSchema_Namespace</c>, <c>CodeSchema_Class</c>…</summary>
    public string Category { get; private set; } = string.Empty;

    /// <summary>The code element linked, or null for a link validation doesn't understand (a file, a member).</summary>
    public ArtifactId? Artifact { get; private set; }

    /// <summary>A new link to an assembly, a project (its file, relative to the diagram, and the assembly it builds), a namespace or a type.</summary>
    public static LayerReference Create(string name, string category, ArtifactId artifact, string? projectFile = null)
    {
        var node = new XElement(
            LayerDiagram.Name("ArtifactNode"),
            new XAttribute("Label", name),
            new XAttribute("Category", category),
            new XAttribute("Id", projectFile is null ? artifact.ToDgmlId() : "(Assembly=\"" + projectFile.Replace('\\', '/') + "\")"));
        var element = new XElement(LayerDiagram.Name("reference"), new XAttribute("Id", Guid.NewGuid().ToString()), new XAttribute("name", name), node);
        if (projectFile is not null)
        {
            node.Add(new XElement(LayerDiagram.Name("Category"), new XAttribute("Ref", "CodeSchema_SourceFile")));
            element.Add(new XElement(
                LayerDiagram.Name("ExpandedNode"),
                new XAttribute("Id", artifact.ToDgmlId()),
                new XAttribute("Label", artifact.Assembly + ".dll"),
                new XAttribute("Category", "FileSystem.Category.FileOfType.dll"),
                new XElement(LayerDiagram.Name("LinkCategory"), new XAttribute("Ref", "Produces")),
                new XElement(LayerDiagram.Name("LinkCategory"), new XAttribute("Ref", "Represents"))));
        }

        return Read(element);
    }

    internal static LayerReference Read(XElement element)
    {
        var artifact = element.Elements().FirstOrDefault(e => e.Name.LocalName == "ArtifactNode");
        var expanded = element.Elements().FirstOrDefault(e => e.Name.LocalName == "ExpandedNode");
        var category = (string?)artifact?.Attribute("Category") ?? string.Empty;

        // A project's link names the project file; the assembly it builds is the expanded node's.
        var id = ArtifactId.Parse((string?)expanded?.Attribute("Id")) is { Kind: ArtifactKind.Assembly } built && category == "CodeSchema_Project"
            ? built
            : ArtifactId.Parse((string?)artifact?.Attribute("Id"));
        return new LayerReference
        {
            _element = new XElement(element),
            Id = (string?)element.Attribute("Id") ?? Guid.NewGuid().ToString(),
            Name = (string?)element.Attribute("name") ?? (string?)artifact?.Attribute("Label") ?? string.Empty,
            Category = category,
            Artifact = id,
        };
    }

    internal XElement ToXml() => new(_element!);
}
