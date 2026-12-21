using Codalus.Workbench.CodeMaps;

namespace Codalus.Workbench.Tests;

/// <summary>
/// Code maps' graph and file (M78a, ADR 0142): a DGML file read and written as the classic IDE writes it, what it
/// doesn't use kept; links drawn between the deepest visible nodes of their ends, counted, as groups expand and collapse.
/// </summary>
public sealed class CodeMapTests
{
    // As the classic IDE writes a code map: containment links, a collapsed group, a link weight, styles and properties.
    private const string ClassicMap = """
        <?xml version="1.0" encoding="utf-8"?>
        <DirectedGraph GraphDirection="LeftToRight" Layout="Sugiyama" ZoomLevel="-1" xmlns="http://schemas.microsoft.com/vs/2009/dgml">
          <Nodes>
            <Node Id="(@1)" Category="CodeSchema_Assembly" Bounds="10,20,120.5,40" Group="Expanded" Label="App.Core.dll" />
            <Node Id="(@1 Namespace=App.Core)" Category="CodeSchema_Namespace" Group="Collapsed" Label="App.Core" />
            <Node Id="(@2)" Label="App.Web.dll" Group="Collapsed" Foo="bar">
              <Category Ref="CodeSchema_Assembly" />
              <Category Ref="FileSystem.Category.FileOfType.dll" />
            </Node>
          </Nodes>
          <Links>
            <Link Source="(@1)" Target="(@1 Namespace=App.Core)" Category="Contains" />
            <Link Source="(@2)" Target="(@1)" Category="CodeSchema_ProjectReference" Weight="3" />
          </Links>
          <Categories>
            <Category Id="Contains" Label="Contains" IsContainment="True" />
            <Category Id="CodeSchema_ProjectReference" Label="Project Reference" Background="#FF0000FF" />
          </Categories>
          <Properties>
            <Property Id="Bounds" DataType="System.Windows.Rect" />
          </Properties>
          <Styles>
            <Style TargetType="Node" GroupLabel="Assembly" ValueLabel="Has category" />
          </Styles>
        </DirectedGraph>
        """;

    [Fact]
    public void A_classic_code_map_is_read_with_its_groups_links_and_categories()
    {
        var graph = DgmlGraph.Parse(ClassicMap);

        Assert.Equal("LeftToRight", graph.Direction);
        Assert.Equal(3, graph.Nodes.Count);
        var core = graph.Nodes[0];
        Assert.Equal("App.Core.dll", core.Label);
        Assert.Equal("CodeSchema_Assembly", core.Category);
        Assert.Equal(new DgmlBounds(10, 20, 120.5, 40), core.Bounds);
        Assert.Equal("Expanded", core.Group);
        Assert.Equal("(@1)", graph.Nodes[1].Parent);
        Assert.Equal(["CodeSchema_Assembly", "FileSystem.Category.FileOfType.dll"], graph.Nodes[2].Categories);
        Assert.Equal("bar", graph.Nodes[2].Attributes["Foo"]);

        var link = Assert.Single(graph.Links);
        Assert.Equal(("(@2)", "(@1)", "CodeSchema_ProjectReference", 3d), (link.Source, link.Target, link.Category, link.Weight));
        Assert.True(graph.Categories[0].IsContainment);
        Assert.Equal("#FF0000FF", graph.Categories[1].Attributes["Background"]);
    }

    [Fact]
    public void A_map_written_back_keeps_what_it_did_not_change()
    {
        var map = CodeMap.FromDgml(DgmlGraph.Parse(ClassicMap));
        var again = DgmlGraph.Parse(map.ToDgml("LeftToRight").Save());

        Assert.Equal(["(@1)", "(@1 Namespace=App.Core)", "(@2)"], again.Nodes.Select(n => n.Id));
        Assert.Equal("(@1)", again.Nodes[1].Parent);
        Assert.Equal("Collapsed", again.Nodes[1].Group);
        Assert.Equal(new DgmlBounds(10, 20, 120.5, 40), again.Nodes[0].Bounds);
        Assert.Equal(["CodeSchema_Assembly", "FileSystem.Category.FileOfType.dll"], again.Nodes[2].Categories);
        Assert.Equal("bar", again.Nodes[2].Attributes["Foo"]);
        Assert.Equal(3d, Assert.Single(again.Links).Weight);
        Assert.Equal("#FF0000FF", again.Categories.Single(c => c.Id == "CodeSchema_ProjectReference").Attributes["Background"]);
        Assert.Equal("-1", again.Attributes["ZoomLevel"]);

        var text = map.ToDgml("LeftToRight").Save();
        Assert.Contains("<Styles>", text, StringComparison.Ordinal);
        Assert.Contains("<Property Id=\"Bounds\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Links_end_at_the_deepest_node_that_shows_and_are_counted()
    {
        var map = Map();
        map.AddLinks([
            new MapLink("Web|T:Web.Page", ["Core", "Core|N:Core", "Core|T:Core.Customer", "Core|M:Core.Customer.Save"], "Calls", 2),
            new MapLink("Web|T:Web.Page", ["Core", "Core|N:Core", "Core|T:Core.Customer"], "References", 1),
            new MapLink("Web|T:Web.Page", ["Core", "Core|N:Core", "Core|T:Core.IStore"], "Implements", 1),
            new MapLink("Web", ["Core"], "References", 1),
        ]);

        // Core collapsed: everything into it ends at Core; the type is in Web, which is expanded, so its links start there.
        Assert.Equal(
            [("Web|T:Web.Page", "Core", "Calls", 2), ("Web|T:Web.Page", "Core", "References", 1), ("Web|T:Web.Page", "Core", "Implements", 1), ("Web", "Core", "References", 1)],
            map.VisibleLinks().Select(l => (l.Source, l.Target, l.Category, l.Count)));

        // Core and its namespace expanded: the links reach the types; the method isn't on the map.
        map.Find("Core")!.Expanded = true;
        map.Find("Core|N:Core")!.Expanded = true;
        Assert.Equal(
            [("Web|T:Web.Page", "Core|T:Core.Customer", "Calls", 2), ("Web|T:Web.Page", "Core|T:Core.Customer", "References", 1), ("Web|T:Web.Page", "Core|T:Core.IStore", "Implements", 1), ("Web", "Core", "References", 1)],
            map.VisibleLinks().Select(l => (l.Source, l.Target, l.Category, l.Count)));

        // Web collapsed: its type's links come from Web, the two References counted as one link.
        map.Find("Web")!.Expanded = false;
        Assert.Equal(
            [("Web", "Core|T:Core.Customer", "Calls", 2), ("Web", "Core|T:Core.Customer", "References", 1), ("Web", "Core|T:Core.IStore", "Implements", 1), ("Web", "Core", "References", 1)],
            map.VisibleLinks().Select(l => (l.Source, l.Target, l.Category, l.Count)));

        // A hidden category is left out.
        map.HiddenCategories.Add("Calls");
        Assert.DoesNotContain(map.VisibleLinks(), l => l.Category == "Calls");
    }

    [Fact]
    public void A_link_inside_one_group_or_to_its_own_group_is_not_drawn_and_removing_takes_the_children()
    {
        var map = Map();
        map.AddLinks([new MapLink("Core|T:Core.Customer", ["Core", "Core|N:Core", "Core|T:Core.IStore"], "Implements", 1)]);
        Assert.Empty(map.VisibleLinks()); // both in the collapsed Core

        map.Find("Core")!.Expanded = true;
        Assert.Empty(map.VisibleLinks()); // both in the collapsed namespace

        map.Find("Core|N:Core")!.Expanded = true;
        Assert.Single(map.VisibleLinks());

        map.Remove("Core|N:Core");
        Assert.False(map.Contains("Core|T:Core.Customer"));
        Assert.Empty(map.Links);
        Assert.True(map.Contains("Core"));
    }

    [Fact]
    public void Links_answered_again_for_a_node_replace_its_old_ones()
    {
        var map = Map();
        map.AddLinks([new MapLink("Web", ["Core"], "References", 1), new MapLink("Web|T:Web.Page", ["Core"], "References", 1)]);
        map.AddLinks([new MapLink("Web", ["Core"], "References", 4)], new HashSet<string>(["Web"]));

        Assert.Equal([("Web|T:Web.Page", 1), ("Web", 4)], map.Links.Select(l => (l.Source, l.Count)));
    }

    [Fact]
    public void A_file_that_is_not_dgml_says_so_and_a_containment_cycle_is_broken()
    {
        Assert.Throws<System.Xml.XmlException>(() => DgmlGraph.Parse("<Graph />"));

        var graph = DgmlGraph.Parse("""
            <DirectedGraph xmlns="http://schemas.microsoft.com/vs/2009/dgml">
              <Links>
                <Link Source="a" Target="b" Category="Contains" />
                <Link Source="b" Target="a" Category="Contains" />
                <Link Source="a" Target="c" />
              </Links>
            </DirectedGraph>
            """);
        Assert.Equal(["a", "b", "c"], graph.Nodes.Select(n => n.Id)); // links make their nodes
        Assert.Contains(graph.Nodes, n => n.Parent is null);
        var map = CodeMap.FromDgml(graph);
        Assert.All(map.Nodes, n => Assert.True(map.Ancestors(n.Id).Count < 3));
    }

    [Theory]
    [InlineData("TopToBottom")]
    [InlineData("LeftToRight")]
    public void The_layout_without_a_host_puts_children_in_their_group_and_links_in_layers(string direction)
    {
        var request = new LayoutRequest(
            [
                new LayoutNode("g", 80, 24, null),
                new LayoutNode("a", 60, 24, "g"),
                new LayoutNode("b", 60, 24, "g"),
                new LayoutNode("c", 60, 24, null),
            ],
            [new LayoutLink("a", "b"), new LayoutLink("b", "a"), new LayoutLink("g", "c"), new LayoutLink("c", "c")],
            direction);

        var result = SimpleGraphLayout.Layout(request);

        var (g, a, b, c) = (result.Boxes["g"], result.Boxes["a"], result.Boxes["b"], result.Boxes["c"]);
        foreach (var child in new[] { a, b })
        {
            Assert.True(child.X >= g.X && child.X + child.Width <= g.X + g.Width && child.Y >= g.Y + 24 && child.Y + child.Height <= g.Y + g.Height, $"{child} in {g}");
        }

        Assert.False(Overlap(a, b));
        Assert.False(Overlap(g, c));
        if (direction == "TopToBottom")
        {
            Assert.True(a.Y + a.Height <= b.Y, "a above b: the cycle's other link is dropped");
            Assert.True(g.Y + g.Height <= c.Y, "the group above what it links to");
        }
        else
        {
            Assert.True(a.X + a.Width <= b.X, "a left of b");
            Assert.True(g.X + g.Width <= c.X, "the group left of what it links to");
        }

        Assert.Equal(4, result.Routes.Count);
        Assert.All(result.Routes, r => Assert.Equal(2, r.Count));
    }

    private static bool Overlap(DgmlBounds x, DgmlBounds y) =>
        x.X < y.X + y.Width && y.X < x.X + x.Width && x.Y < y.Y + y.Height && y.Y < x.Y + x.Height;

    private static CodeMap Map()
    {
        var map = new CodeMap();
        map.Add([
            new MapNode("Core", "Core", "Assembly") { HasChildren = true },
            new MapNode("Core|N:Core", "Core", "Namespace") { Parent = "Core", HasChildren = true },
            new MapNode("Core|T:Core.Customer", "Customer", "Class") { Parent = "Core|N:Core", HasChildren = true },
            new MapNode("Core|T:Core.IStore", "IStore", "Interface") { Parent = "Core|N:Core", HasChildren = true },
            new MapNode("Web", "Web", "Assembly") { HasChildren = true, Expanded = true },
            new MapNode("Web|T:Web.Page", "Page", "Class") { Parent = "Web", HasChildren = true },
        ]);
        return map;
    }
}
