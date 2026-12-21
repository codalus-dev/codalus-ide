using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Codalus.DependencyValidation;

namespace Codalus.Workbench.CodeMaps;

/// <summary>
/// Where a layer diagram's layers are drawn (M78b, ADR 0142): the classic IDE's <c>.layerdiagram.layout</c> next to the
/// diagram, its <c>layerShape</c>s nested as the layers are, each with its box (<c>absoluteBounds</c>, in inches) and
/// color, and a <c>dependencyConnector</c> for each dependency. Here boxes are in pixels (96 an inch); a shape's id and
/// color are kept for the layer it draws.
/// </summary>
public sealed class LayerDiagramLayout
{
    public const double PixelsPerInch = 96;

    /// <summary>The classic IDE's default layer color.</summary>
    public const string DefaultLayerColor = "161, 199, 231";

    /// <summary>The classic IDE's default dependency color.</summary>
    public const string DefaultDependencyColor = "113, 111, 110";

    // The classic IDE writes the layout file without a namespace (the diagram has one); either is read.
    private static readonly XNamespace s_xmlns = XNamespace.None;

    /// <summary>Each layer's box, by the layer's id, in pixels.</summary>
    public Dictionary<string, DgmlBounds> Boxes { get; } = new(StringComparer.Ordinal);

    /// <summary>Each layer's shape: its id and color, kept as read.</summary>
    public Dictionary<string, (string ShapeId, string Color)> Shapes { get; } = new(StringComparer.Ordinal);

    /// <summary>The path of a diagram's layout file.</summary>
    public static string PathFor(string diagramPath) => diagramPath + ".layout";

    /// <summary>Reads a layout file; what it can't read is left out (the diagram is laid out again).</summary>
    public static LayerDiagramLayout Parse(string text)
    {
        var layout = new LayerDiagramLayout();
        XDocument document;
        try
        {
            document = XDocument.Parse(text);
        }
        catch (XmlException)
        {
            return layout;
        }

        foreach (var shape in document.Descendants().Where(e => e.Name.LocalName == "layerShape"))
        {
            if (shape.Elements().FirstOrDefault(e => e.Name.LocalName == "layerMoniker")?.Attribute("Id")?.Value is not { Length: > 0 } layer)
            {
                continue;
            }

            layout.Shapes[layer] = (shape.Attribute("Id")?.Value ?? Guid.NewGuid().ToString(), shape.Attribute("customColor")?.Value ?? DefaultLayerColor);
            if (ParseBounds(shape.Attribute("absoluteBounds")?.Value) is { } bounds)
            {
                layout.Boxes[layer] = bounds;
            }
        }

        return layout;
    }

    /// <summary>
    /// The layout file of <paramref name="diagram"/>, its layers at <see cref="Boxes"/>; <paramref name="routes"/> are each
    /// dependency's points (by its id), else it's drawn between its layers' boxes.
    /// </summary>
    public string Write(LayerDiagram diagram, string name, IReadOnlyDictionary<string, IReadOnlyList<(double X, double Y)>>? routes = null)
    {
        var shapeIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var layer in diagram.AllLayers)
        {
            shapeIds[layer.Id] = Shapes.TryGetValue(layer.Id, out var shape) ? shape.ShapeId : Guid.NewGuid().ToString();
        }

        XElement Shape(Layer layer)
        {
            var element = new XElement(
                s_xmlns + "layerShape",
                new XAttribute("Id", shapeIds[layer.Id]),
                new XAttribute("absoluteBounds", FormatBounds(Boxes.TryGetValue(layer.Id, out var box) ? box : new DgmlBounds(0, 0, 2 * PixelsPerInch, 0.75 * PixelsPerInch))),
                new XAttribute("customColor", Shapes.TryGetValue(layer.Id, out var shape) ? shape.Color : DefaultLayerColor),
                new XElement(s_xmlns + "layerMoniker", new XAttribute("Id", layer.Id)));
            if (layer.Children.Count > 0)
            {
                element.Add(new XElement(s_xmlns + "nestedChildShapes", layer.Children.Select(Shape)));
            }

            return element;
        }

        var nested = new XElement(s_xmlns + "nestedChildShapes", diagram.Layers.Select(Shape));
        foreach (var layer in diagram.AllLayers)
        {
            foreach (var dependency in layer.Dependencies.Where(d => shapeIds.ContainsKey(d.Target)))
            {
                var points = routes?.GetValueOrDefault(dependency.Id) is { Count: >= 2 } route
                    ? route
                    : Boxes.TryGetValue(layer.Id, out var from) && Boxes.TryGetValue(dependency.Target, out var to) ? SimpleGraphLayout.Straight(from, to) : [];
                nested.Add(new XElement(
                    s_xmlns + "dependencyConnector",
                    new XAttribute("edgePoints", "[" + string.Join("; ", points.Select(p => "(" + Inches(p.X) + " : " + Inches(p.Y) + ")")) + "]"),
                    new XAttribute("fixedFrom", "Algorithm"),
                    new XAttribute("fixedTo", "Algorithm"),
                    new XAttribute("customColor", DefaultDependencyColor),
                    new XElement(s_xmlns + "dependencyFromLayerToLayerMoniker", new XAttribute("Id", dependency.Id)),
                    new XElement(s_xmlns + "relativeChildShapes"),
                    new XElement(
                        s_xmlns + "nodes",
                        new XElement(s_xmlns + "layerShapeMoniker", new XAttribute("Id", shapeIds[layer.Id])),
                        new XElement(s_xmlns + "layerShapeMoniker", new XAttribute("Id", shapeIds[dependency.Target])))));
            }
        }

        var root = new XElement(
            s_xmlns + "layerDiagram",
            new XAttribute("dslVersion", "1.0.0.0"),
            new XAttribute("Id", Guid.NewGuid().ToString()),
            new XAttribute("absoluteBounds", "0, 0, 11, 8.5"),
            new XAttribute("name", name),
            new XElement(s_xmlns + "layerModelMoniker", new XAttribute("Id", diagram.Id)),
            nested);
        var builder = new StringBuilder();
        using (var writer = XmlWriter.Create(builder, new XmlWriterSettings { Indent = true, IndentChars = "  ", NewLineChars = "\r\n", Encoding = Encoding.UTF8 }))
        {
            new XDocument(new XDeclaration("1.0", "utf-8", null), root).Save(writer);
        }

        // A StringBuilder's writer says utf-16; the file is UTF-8, as the classic IDE writes it.
        return builder.ToString().Replace("encoding=\"utf-16\"", "encoding=\"utf-8\"", StringComparison.Ordinal);
    }

    private static string Inches(double pixels) => (pixels / PixelsPerInch).ToString("0.######", CultureInfo.InvariantCulture);

    private static string FormatBounds(DgmlBounds box) => string.Join(", ", Inches(box.X), Inches(box.Y), Inches(box.Width), Inches(box.Height));

    private static DgmlBounds? ParseBounds(string? value)
    {
        var parts = value?.Split(',', StringSplitOptions.TrimEntries);
        if (parts is not { Length: 4 })
        {
            return null;
        }

        var numbers = new double[4];
        for (var i = 0; i < 4; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }

        return numbers[2] <= 0 || numbers[3] <= 0
            ? null
            : new DgmlBounds(numbers[0] * PixelsPerInch, numbers[1] * PixelsPerInch, numbers[2] * PixelsPerInch, numbers[3] * PixelsPerInch);
    }
}
