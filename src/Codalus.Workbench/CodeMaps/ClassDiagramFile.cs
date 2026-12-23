using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Codalus.Workbench.CodeMaps;

/// <summary>
/// A class diagram as the classic IDE's <c>.cd</c> file keeps it (M78c, ADR 0142): only the layout. Each type is named by
/// its full name, placed in inches (<c>Position</c>), with the file it's in (<c>TypeIdentifier</c>), the properties shown
/// as associations, its collapsed compartments and its hidden members; the types' members are the code's, never the
/// file's. What this doesn't edit (comments, nested types' shapes, line routes, the font) is written back as it was read.
/// </summary>
public sealed class ClassDiagramFile
{
    public const double PixelsPerInch = 96;

    /// <summary>The type shape's width the classic IDE gives a new shape, in inches.</summary>
    public const double DefaultWidth = 1.5;

    /// <summary>The element names of the type kinds, as the format writes them.</summary>
    public static readonly IReadOnlyList<string> TypeElements = ["Class", "Interface", "Struct", "Enum", "Delegate"];

    public List<ClassDiagramShape> Shapes { get; } = [];

    /// <summary>The elements this doesn't read (comments, the font), in order, written back after the types.</summary>
    public List<XElement> Kept { get; } = [];

    /// <summary>The root's version attributes, as read (1.1 for a new diagram).</summary>
    public (string Major, string Minor) Version { get; set; } = ("1", "1");

    /// <summary>An empty diagram.</summary>
    public static ClassDiagramFile Empty() => new() { Kept = { new XElement("Font", new XAttribute("Name", "Segoe UI"), new XAttribute("Size", "9")) } };

    /// <summary>Reads a <c>.cd</c> file; throws <see cref="XmlException"/> when it isn't one.</summary>
    public static ClassDiagramFile Parse(string text)
    {
        var document = XDocument.Parse(text);
        var root = document.Root;
        if (root is null || root.Name.LocalName != "ClassDiagram")
        {
            throw new XmlException("The file isn't a class diagram: its root isn't ClassDiagram.");
        }

        var file = new ClassDiagramFile
        {
            Version = (root.Attribute("MajorVersion")?.Value ?? "1", root.Attribute("MinorVersion")?.Value ?? "1"),
        };
        foreach (var element in root.Elements())
        {
            if (TypeElements.Contains(element.Name.LocalName) && element.Attribute("Name")?.Value is { Length: > 0 })
            {
                file.Shapes.Add(ClassDiagramShape.Read(element));
            }
            else
            {
                file.Kept.Add(new XElement(element));
            }
        }

        return file;
    }

    /// <summary>The shape of the type named <paramref name="name"/>, or null.</summary>
    public ClassDiagramShape? Find(string name) => Shapes.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));

    /// <summary>The file's text, as the classic IDE writes it (two-space indent, UTF-8 declaration).</summary>
    public string Write()
    {
        var root = new XElement("ClassDiagram", new XAttribute("MajorVersion", Version.Major), new XAttribute("MinorVersion", Version.Minor));
        foreach (var kept in Kept.Where(k => k.Name.LocalName == "Comment"))
        {
            root.Add(new XElement(kept));
        }

        foreach (var shape in Shapes)
        {
            root.Add(shape.ToElement());
        }

        foreach (var kept in Kept.Where(k => k.Name.LocalName != "Comment"))
        {
            root.Add(new XElement(kept));
        }

        var builder = new StringBuilder();
        using (var writer = XmlWriter.Create(builder, new XmlWriterSettings { Indent = true, IndentChars = "  ", OmitXmlDeclaration = true }))
        {
            root.WriteTo(writer);
        }

        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" + builder.ToString().ReplaceLineEndings("\r\n") + "\r\n";
    }

    internal static string Number(double value) => Math.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture);

    internal static double? ReadNumber(string? text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>
    /// The <c>TypeIdentifier</c>'s hash for a type with these members: 256 bits, one set for each member name's hash, in
    /// base64, as the classic IDE writes it. It only helps find a type that moved; the name and file come first.
    /// </summary>
    public static string HashCode(IEnumerable<string> memberNames)
    {
        var bits = new byte[32];
        foreach (var name in memberNames)
        {
            var hash = 2166136261u;
            foreach (var c in name)
            {
                hash = (hash ^ c) * 16777619u;
            }

            var bit = (int)(hash % 256);
            bits[bit / 8] |= (byte)(1 << (bit % 8));
        }

        return Convert.ToBase64String(bits);
    }
}

/// <summary>A type's shape in a <see cref="ClassDiagramFile"/>; its position and width are in inches.</summary>
public sealed class ClassDiagramShape
{
    /// <summary><c>Class</c>, <c>Interface</c>, <c>Struct</c>, <c>Enum</c> or <c>Delegate</c>.</summary>
    public required string Kind { get; set; }

    /// <summary>The type's full name with its namespace (<c>Contoso.Shapes.Circle</c>, a generic one's parameters in angle brackets).</summary>
    public required string Name { get; set; }

    public double X { get; set; }

    public double Y { get; set; }

    public double Width { get; set; } = ClassDiagramFile.DefaultWidth;

    /// <summary>The shape's height when the classic IDE wrote one (a shape it resized), else null: the members decide.</summary>
    public double? Height { get; set; }

    /// <summary>Only the header shows.</summary>
    public bool Collapsed { get; set; }

    /// <summary>The type's file, relative to its project's folder (the classic IDE's <c>FileName</c>), or null.</summary>
    public string? FileName { get; set; }

    public string? HashCode { get; set; }

    /// <summary>The properties (and fields) drawn as an association line to their type.</summary>
    public List<string> Associations { get; } = [];

    /// <summary>The properties (and fields) drawn as an association line to their collection's item type.</summary>
    public List<string> CollectionAssociations { get; } = [];

    /// <summary>The compartments shown collapsed (<c>Fields</c>, <c>Properties</c>, <c>Methods</c>, <c>Events</c>, <c>Nested Types</c>).</summary>
    public HashSet<string> CollapsedCompartments { get; } = new(StringComparer.Ordinal);

    /// <summary>The members hidden from the shape: their element (<c>Method</c>, <c>Property</c>…) and name.</summary>
    public List<(string Kind, string Name)> HiddenMembers { get; } = [];

    /// <summary>The interfaces' lollipop is shown, and where (null: none written).</summary>
    public double? Lollipop { get; set; }

    /// <summary>The elements this doesn't edit (line routes, nested types), written back as read.</summary>
    public List<XElement> Kept { get; } = [];

    internal static ClassDiagramShape Read(XElement element)
    {
        var shape = new ClassDiagramShape
        {
            Kind = element.Name.LocalName,
            Name = element.Attribute("Name")!.Value,
            Collapsed = string.Equals(element.Attribute("Collapsed")?.Value, "true", StringComparison.OrdinalIgnoreCase),
        };
        foreach (var child in element.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "Position":
                    shape.X = ClassDiagramFile.ReadNumber(child.Attribute("X")?.Value) ?? 0;
                    shape.Y = ClassDiagramFile.ReadNumber(child.Attribute("Y")?.Value) ?? 0;
                    shape.Width = ClassDiagramFile.ReadNumber(child.Attribute("Width")?.Value) ?? ClassDiagramFile.DefaultWidth;
                    shape.Height = ClassDiagramFile.ReadNumber(child.Attribute("Height")?.Value);
                    break;
                case "TypeIdentifier":
                    shape.HashCode = child.Element("HashCode")?.Value;
                    shape.FileName = child.Element("FileName")?.Value;
                    break;
                case "ShowAsAssociation":
                    shape.Associations.AddRange(Names(child));
                    break;
                case "ShowAsCollectionAssociation":
                    shape.CollectionAssociations.AddRange(Names(child));
                    break;
                case "Compartments":
                    foreach (var compartment in child.Elements("Compartment").Where(c => string.Equals(c.Attribute("Collapsed")?.Value, "true", StringComparison.OrdinalIgnoreCase)))
                    {
                        shape.CollapsedCompartments.Add(compartment.Attribute("Name")?.Value ?? string.Empty);
                    }

                    break;
                case "Members":
                    foreach (var member in child.Elements().Where(m => string.Equals(m.Attribute("Hidden")?.Value, "true", StringComparison.OrdinalIgnoreCase)))
                    {
                        shape.HiddenMembers.Add((member.Name.LocalName, member.Attribute("Name")?.Value ?? string.Empty));
                    }

                    break;
                case "Lollipop":
                    shape.Lollipop = ClassDiagramFile.ReadNumber(child.Attribute("Position")?.Value) ?? 0.2;
                    break;
                default:
                    shape.Kept.Add(new XElement(child));
                    break;
            }
        }

        return shape;
    }

    private static IEnumerable<string> Names(XElement list) => list.Elements().Select(e => e.Attribute("Name")?.Value).OfType<string>();

    internal XElement ToElement()
    {
        var element = new XElement(Kind, new XAttribute("Name", Name));
        if (Collapsed)
        {
            element.Add(new XAttribute("Collapsed", "true"));
        }

        var position = new XElement("Position", new XAttribute("X", ClassDiagramFile.Number(X)), new XAttribute("Y", ClassDiagramFile.Number(Y)));
        if (Height is { } height)
        {
            position.Add(new XAttribute("Height", ClassDiagramFile.Number(height)));
        }

        position.Add(new XAttribute("Width", ClassDiagramFile.Number(Width)));
        element.Add(position);
        foreach (var kept in Kept.Where(k => k.Name.LocalName is "AssociationLine" or "InheritanceLine"))
        {
            element.Add(new XElement(kept));
        }

        if (CollapsedCompartments.Count > 0)
        {
            element.Add(new XElement("Compartments", CollapsedCompartments.Order(StringComparer.Ordinal).Select(c => new XElement("Compartment", new XAttribute("Name", c), new XAttribute("Collapsed", "true")))));
        }

        if (HiddenMembers.Count > 0)
        {
            element.Add(new XElement("Members", HiddenMembers.Select(m => new XElement(m.Kind, new XAttribute("Name", m.Name), new XAttribute("Hidden", "true")))));
        }

        foreach (var kept in Kept.Where(k => k.Name.LocalName is not ("AssociationLine" or "InheritanceLine")))
        {
            element.Add(new XElement(kept));
        }

        element.Add(new XElement("TypeIdentifier", new XElement("HashCode", HashCode ?? ClassDiagramFile.HashCode([])), new XElement("FileName", FileName ?? string.Empty)));
        if (Associations.Count > 0)
        {
            element.Add(new XElement("ShowAsAssociation", Associations.Select(a => new XElement("Property", new XAttribute("Name", a)))));
        }

        if (CollectionAssociations.Count > 0)
        {
            element.Add(new XElement("ShowAsCollectionAssociation", CollectionAssociations.Select(a => new XElement("Property", new XAttribute("Name", a)))));
        }

        if (Lollipop is { } lollipop)
        {
            element.Add(new XElement("Lollipop", new XAttribute("Position", ClassDiagramFile.Number(lollipop))));
        }

        return element;
    }
}
