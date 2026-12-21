namespace Codalus.DependencyValidation.Tests;

/// <summary>The classic IDE's <c>.layerdiagram</c> read and written back, and the DGML ids its links use.</summary>
public sealed class LayerDiagramTests
{
    [Fact]
    public void A_diagram_is_read_with_its_nested_layers_links_dependencies_and_rules()
    {
        var diagram = LayerDiagram.Parse(Diagrams.Layered);

        Assert.Equal(["UI", "Business", "Data"], diagram.Layers.Select(l => l.Name));
        Assert.Equal(["UI", "Business", "Rules", "Data"], diagram.AllLayers.Select(l => l.Name));
        var business = diagram.Layers[1];
        Assert.Equal("Rules", Assert.Single(business.Children).Name);
        Assert.Same(business, diagram.ParentOf(business.Children[0]));
        Assert.Equal(["System.IO"], business.ForbiddenNamespaceDependencies);
        Assert.Equal(["App.Core.Rules"], business.Children[0].RequiredNamespaces);
        Assert.Equal("data", Assert.Single(business.Dependencies).Target);

        // A project's link is the assembly it builds.
        var ui = Assert.Single(diagram.Layers[0].References);
        Assert.Equal("CodeSchema_Project", ui.Category);
        Assert.Equal(ArtifactKind.Assembly, ui.Artifact!.Kind);
        Assert.Equal("App.UI", ui.Artifact.Assembly);
        Assert.Equal("App.Core.Settings", diagram.Layers[2].References[1].Artifact!.FullTypeName);
    }

    [Fact]
    public void A_diagram_is_written_back_with_what_it_doesnt_edit()
    {
        var diagram = LayerDiagram.Parse(Diagrams.Layered);
        diagram.Layers[0].Name = "Presentation";
        diagram.Layers[0].Dependencies[0].Bidirectional = true;
        diagram.Layers[2].ForbiddenNamespaces.Add("App.Core.Legacy");
        diagram.Layers[2].References.Add(LayerReference.Create("App.Core.Cache", "CodeSchema_Namespace", ArtifactId.ForNamespace("App.Core", "App.Core.Cache")));

        var text = diagram.Write();
        var again = LayerDiagram.Parse(text);

        Assert.Contains("Keep the UI thin.", text, StringComparison.Ordinal);
        Assert.Contains("$(DesktopUri)/App/App.UI/App.UI.csproj", text, StringComparison.Ordinal);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", text, StringComparison.Ordinal);
        Assert.Contains("xmlns=\"http://schemas.microsoft.com/VisualStudio/TeamArchitect/LayerDesigner\"", text, StringComparison.Ordinal);
        Assert.Equal("3e0f4654-0c28-4ec9-93f4-23952c1414cb", again.Id);
        Assert.Equal("Presentation", again.Layers[0].Name);
        Assert.True(again.Layers[0].Dependencies[0].Bidirectional);
        Assert.Equal(["App.Core.Legacy"], again.Layers[2].ForbiddenNamespaces);
        Assert.Equal(["App.Core.Data", "App.Core", "App.Core.Cache"], again.Layers[2].References.Select(r => r.Artifact!.Kind == ArtifactKind.Type ? r.Artifact.Assembly : r.Artifact.Namespace));
        Assert.Equal(["App.Core.Rules"], again.AllLayers.Single(l => l.Name == "Rules").RequiredNamespaces);
    }

    [Fact]
    public void A_file_that_isnt_a_layer_diagram_says_why()
    {
        Assert.Contains("isn't valid XML", Assert.Throws<FormatException>(() => LayerDiagram.Parse("<layerModel")).Message, StringComparison.Ordinal);
        Assert.Contains("root element isn't layerModel", Assert.Throws<FormatException>(() => LayerDiagram.Parse("<DirectedGraph />")).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("(Assembly=App.Core)", "Assembly", "App.Core", null, null)]
    [InlineData("(Assembly=\"$(SolutionDir)/src/App.Core/App.Core.csproj\")", "Assembly", "App.Core", null, null)]
    [InlineData("(Assembly=file:///C:/work/bin/App.Core.dll Namespace=App.Core.Orders)", "Namespace", "App.Core", "App.Core.Orders", null)]
    [InlineData("(Assembly=App.Core, Namespace=App.Core, Type=Order)", "Type", "App.Core", "App.Core", "Order")]
    [InlineData("(Assembly=App.Core Namespace=App.Core Type=(Name=Line ParentType=Order))", "Type", "App.Core", "App.Core", "Order+Line")]
    [InlineData("(Assembly=App.Core Namespace=App.Core Type=(Name=Box GenericParameterCount=1))", "Type", "App.Core", "App.Core", "Box`1")]
    public void The_classic_ides_ids_are_read(string id, string kind, string assembly, string? ns, string? type)
    {
        var artifact = ArtifactId.Parse(id);

        Assert.NotNull(artifact);
        Assert.Equal(kind, artifact.Kind.ToString());
        Assert.Equal(assembly, artifact.Assembly);
        Assert.Equal(ns, artifact.Namespace);
        Assert.Equal(type, artifact.Type);
        Assert.Equal(artifact.Type, ArtifactId.Parse(artifact.ToDgmlId())!.Type);
    }

    [Theory]
    [InlineData("(Assembly=App.Core Namespace=App.Core Type=Order Member=Load)")]
    [InlineData("(File=\"README.md\")")]
    [InlineData("not an id")]
    public void Links_validation_doesnt_understand_are_kept_but_not_read(string id) => Assert.Null(ArtifactId.Parse(id));
}
