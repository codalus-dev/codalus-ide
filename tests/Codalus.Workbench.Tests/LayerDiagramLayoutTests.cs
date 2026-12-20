using System.Xml.Linq;
using Codalus.DependencyValidation;
using Codalus.Workbench.CodeMaps;

namespace Codalus.Workbench.Tests;

/// <summary>A layer diagram's <c>.layerdiagram.layout</c> (M78b): the classic IDE's shapes, in inches.</summary>
public sealed class LayerDiagramLayoutTests
{
    private const string Classic = """
        <?xml version="1.0" encoding="utf-8"?>
        <layerDiagram dslVersion="1.0.0.0" Id="83702789-c211-4f80-bc6b-e3625e7e6358" absoluteBounds="0, 0, 11, 8.5" name="Contoso">
          <layerModelMoniker Id="3e0f4654-0c28-4ec9-93f4-23952c1414cb" />
          <nestedChildShapes>
            <layerShape Id="c45a96a9-d0c0-436b-bfdf-27a6661a7156" absoluteBounds="2, 1.25, 2, 0.75" customColor="161, 199, 231">
              <layerMoniker Id="ui" />
            </layerShape>
            <layerShape Id="821933c6-32b5-4335-a878-33dc2432829e" absoluteBounds="2, 3.125, 4, 2" customColor="255, 128, 0">
              <layerMoniker Id="business" />
              <nestedChildShapes>
                <layerShape Id="f7b98044-695e-4855-9ba1-d873bab6ebee" absoluteBounds="2.25, 3.5, 2, 0.75" customColor="161, 199, 231">
                  <layerMoniker Id="rules" />
                </layerShape>
              </nestedChildShapes>
            </layerShape>
            <dependencyConnector edgePoints="[(2.96875 : 2); (2.96875 : 3.125)]" fixedFrom="Algorithm" fixedTo="Algorithm" customColor="113, 111, 110">
              <dependencyFromLayerToLayerMoniker Id="6c598ebe-1e17-4f7e-83fd-77acd377a7cc" />
              <relativeChildShapes />
              <nodes>
                <layerShapeMoniker Id="c45a96a9-d0c0-436b-bfdf-27a6661a7156" />
                <layerShapeMoniker Id="821933c6-32b5-4335-a878-33dc2432829e" />
              </nodes>
            </dependencyConnector>
          </nestedChildShapes>
        </layerDiagram>
        """;

    [Fact]
    public void The_classic_layout_reads_in_pixels_and_writes_back_nested_with_its_shapes_and_colors()
    {
        var layout = LayerDiagramLayout.Parse(Classic);
        Assert.Equal(new DgmlBounds(192, 120, 192, 72), layout.Boxes["ui"]);
        Assert.Equal(new DgmlBounds(216, 336, 192, 72), layout.Boxes["rules"]);
        Assert.Equal(("821933c6-32b5-4335-a878-33dc2432829e", "255, 128, 0"), layout.Shapes["business"]);

        var diagram = new LayerDiagram { Id = "3e0f4654-0c28-4ec9-93f4-23952c1414cb" };
        var ui = new Layer { Id = "ui", Name = "UI" };
        var business = new Layer { Id = "business", Name = "Business" };
        var rules = new Layer { Id = "rules", Name = "Rules" };
        var added = new Layer { Id = "added", Name = "Data" };
        business.Children.Add(rules);
        ui.Dependencies.Add(new LayerDependency { Id = "dep", Target = "business" });
        diagram.Layers.AddRange([ui, business, added]);
        layout.Boxes["added"] = new DgmlBounds(480, 120, 192, 72);

        var text = layout.Write(diagram, "Contoso");
        var root = XDocument.Parse(text).Root!;
        var ns = XNamespace.None; // as the classic IDE writes it
        Assert.Equal("Contoso", root.Attribute("name")?.Value);
        Assert.Equal(diagram.Id, root.Element(ns + "layerModelMoniker")?.Attribute("Id")?.Value);
        var top = root.Element(ns + "nestedChildShapes")!;
        var businessShape = top.Elements(ns + "layerShape").Single(s => s.Element(ns + "layerMoniker")?.Attribute("Id")?.Value == "business");
        Assert.Equal("821933c6-32b5-4335-a878-33dc2432829e", businessShape.Attribute("Id")?.Value);
        Assert.Equal("255, 128, 0", businessShape.Attribute("customColor")?.Value);
        Assert.Equal("rules", businessShape.Element(ns + "nestedChildShapes")?.Element(ns + "layerShape")?.Element(ns + "layerMoniker")?.Attribute("Id")?.Value);
        Assert.Contains(top.Elements(ns + "layerShape"), s => s.Attribute("absoluteBounds")?.Value == "5, 1.25, 2, 0.75" && s.Attribute("customColor")?.Value == LayerDiagramLayout.DefaultLayerColor);

        // A dependency is a connector between its layers' shapes.
        var connector = Assert.Single(top.Elements(ns + "dependencyConnector"));
        Assert.Equal("dep", connector.Element(ns + "dependencyFromLayerToLayerMoniker")?.Attribute("Id")?.Value);
        Assert.Equal(
            ["c45a96a9-d0c0-436b-bfdf-27a6661a7156", "821933c6-32b5-4335-a878-33dc2432829e"],
            connector.Element(ns + "nodes")!.Elements().Select(e => e.Attribute("Id")?.Value));
        Assert.StartsWith("[(", connector.Attribute("edgePoints")?.Value, StringComparison.Ordinal);

        // Written and read again: the same boxes.
        var again = LayerDiagramLayout.Parse(text);
        Assert.Equal(layout.Boxes["rules"], again.Boxes["rules"]);
        Assert.Equal(layout.Boxes["added"], again.Boxes["added"]);
    }

    [Fact]
    public void A_layout_that_is_not_xml_or_has_bad_bounds_is_left_out()
    {
        Assert.Empty(LayerDiagramLayout.Parse("not xml").Boxes);
        var layout = LayerDiagramLayout.Parse("""
            <layerDiagram xmlns="http://schemas.microsoft.com/VisualStudio/TeamArchitect/LayerDesigner">
              <nestedChildShapes>
                <layerShape Id="a" absoluteBounds="1, 1, 0, 0"><layerMoniker Id="zero" /></layerShape>
                <layerShape Id="b" absoluteBounds="one, 1, 2, 1"><layerMoniker Id="words" /></layerShape>
                <layerShape Id="c" absoluteBounds="1, 1, 2, 1" />
              </nestedChildShapes>
            </layerDiagram>
            """);
        Assert.Empty(layout.Boxes);
        Assert.Equal(["zero", "words"], layout.Shapes.Keys);
    }
}
