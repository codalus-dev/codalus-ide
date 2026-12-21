using System.Xml;
using Codalus.Workbench.CodeMaps;

namespace Codalus.Workbench.Tests;

/// <summary>A class diagram's <c>.cd</c> file (M78c): the classic IDE's layout of types, in inches.</summary>
public sealed class ClassDiagramFileTests
{
    private const string Classic = """
        <?xml version="1.0" encoding="utf-8"?>
        <ClassDiagram MajorVersion="1" MinorVersion="1">
          <Comment CommentText="The shapes the app draws.">
            <Position X="4.5" Y="0.5" Height="0.75" Width="1.7" />
          </Comment>
          <Class Name="Contoso.Shapes.Circle">
            <Position X="0.5" Y="2.75" Width="1.5" />
            <AssociationLine Name="Center" Type="Contoso.Shapes.Point" FixedFromPoint="true">
              <Path>
                <Point X="2" Y="3.375" />
                <Point X="3.25" Y="3.375" />
              </Path>
            </AssociationLine>
            <Compartments>
              <Compartment Name="Fields" Collapsed="true" />
            </Compartments>
            <Members>
              <Method Name="ToString" Hidden="true" />
            </Members>
            <TypeIdentifier>
              <HashCode>AAACAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAA=</HashCode>
              <FileName>Shapes\Circle.cs</FileName>
            </TypeIdentifier>
            <ShowAsAssociation>
              <Property Name="Center" />
            </ShowAsAssociation>
            <Lollipop Position="0.2" />
          </Class>
          <Interface Name="Contoso.Shapes.IShape" Collapsed="true">
            <Position X="0.5" Y="0.5" Height="1.2" Width="1.75" />
            <TypeIdentifier>
              <HashCode>AAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAA=</HashCode>
              <FileName>Shapes\IShape.cs</FileName>
            </TypeIdentifier>
          </Interface>
          <Struct Name="Contoso.Shapes.Point">
            <Position X="3.25" Y="2.75" Width="1.5" />
            <TypeIdentifier>
              <HashCode>AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=</HashCode>
              <FileName>Shapes\Point.cs</FileName>
            </TypeIdentifier>
            <ShowAsCollectionAssociation>
              <Property Name="Neighbors" />
            </ShowAsCollectionAssociation>
          </Struct>
          <Font Name="Segoe UI" Size="9" />
        </ClassDiagram>
        """;

    [Fact]
    public void The_classic_ides_diagram_is_read_with_its_shapes_where_they_were()
    {
        var file = ClassDiagramFile.Parse(Classic);

        Assert.Equal(["Contoso.Shapes.Circle", "Contoso.Shapes.IShape", "Contoso.Shapes.Point"], file.Shapes.Select(s => s.Name));
        var circle = file.Find("Contoso.Shapes.Circle")!;
        Assert.Equal(("Class", 0.5, 2.75, 1.5, (double?)null), (circle.Kind, circle.X, circle.Y, circle.Width, circle.Height));
        Assert.Equal(@"Shapes\Circle.cs", circle.FileName);
        Assert.Equal(["Center"], circle.Associations);
        Assert.Equal(["Fields"], circle.CollapsedCompartments);
        Assert.Equal([("Method", "ToString")], circle.HiddenMembers);
        Assert.Equal(0.2, circle.Lollipop);
        var shape = file.Find("Contoso.Shapes.IShape")!;
        Assert.True(shape.Collapsed);
        Assert.Equal(1.2, shape.Height);
        Assert.Equal(["Neighbors"], file.Find("Contoso.Shapes.Point")!.CollectionAssociations);
    }

    [Fact]
    public void What_it_doesnt_edit_is_written_back_as_it_was()
    {
        var file = ClassDiagramFile.Parse(Classic);
        file.Find("Contoso.Shapes.Circle")!.X = 1.25;

        var again = ClassDiagramFile.Parse(file.Write());

        Assert.Equal(1.25, again.Find("Contoso.Shapes.Circle")!.X);
        var written = file.Write();
        Assert.Contains("<Comment CommentText=\"The shapes the app draws.\">", written, StringComparison.Ordinal);
        Assert.Contains("<AssociationLine Name=\"Center\" Type=\"Contoso.Shapes.Point\" FixedFromPoint=\"true\">", written, StringComparison.Ordinal);
        Assert.Contains("<Font Name=\"Segoe UI\" Size=\"9\" />", written, StringComparison.Ordinal);
        Assert.Contains("<HashCode>AAACAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAA=</HashCode>", written, StringComparison.Ordinal);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<ClassDiagram MajorVersion=\"1\" MinorVersion=\"1\">\r\n  <Comment", written, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_written_unchanged_reads_the_same()
    {
        var file = ClassDiagramFile.Parse(Classic);

        Assert.Equal(file.Write(), ClassDiagramFile.Parse(file.Write()).Write());
    }

    [Fact]
    public void A_new_diagram_with_a_type_is_what_the_classic_ide_writes()
    {
        var file = ClassDiagramFile.Empty();
        file.Shapes.Add(new ClassDiagramShape { Kind = "Class", Name = "App.Core.Order", X = 0.5, Y = 0.5, FileName = "Order.cs", HashCode = ClassDiagramFile.HashCode(["Id", "Total"]) });

        Assert.Equal(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n"
            + "<ClassDiagram MajorVersion=\"1\" MinorVersion=\"1\">\r\n"
            + "  <Class Name=\"App.Core.Order\">\r\n"
            + "    <Position X=\"0.5\" Y=\"0.5\" Width=\"1.5\" />\r\n"
            + "    <TypeIdentifier>\r\n"
            + "      <HashCode>" + ClassDiagramFile.HashCode(["Id", "Total"]) + "</HashCode>\r\n"
            + "      <FileName>Order.cs</FileName>\r\n"
            + "    </TypeIdentifier>\r\n"
            + "  </Class>\r\n"
            + "  <Font Name=\"Segoe UI\" Size=\"9\" />\r\n"
            + "</ClassDiagram>\r\n",
            file.Write());
        Assert.Equal(44, ClassDiagramFile.HashCode(["Id"]).Length);
        Assert.NotEqual(ClassDiagramFile.HashCode(["Id"]), ClassDiagramFile.HashCode(["Total"]));
    }

    [Fact]
    public void A_file_that_isnt_a_class_diagram_says_so()
    {
        Assert.Throws<XmlException>(() => ClassDiagramFile.Parse("<DirectedGraph />"));
        Assert.ThrowsAny<XmlException>(() => ClassDiagramFile.Parse("not xml"));
    }
}
