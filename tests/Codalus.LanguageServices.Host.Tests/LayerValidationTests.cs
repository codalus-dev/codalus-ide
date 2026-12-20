using Codalus.LanguageServices.Host.Features;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// <c>codalus/layerValidation</c> (M78b): a layer diagram checked against a C# and a Visual Basic project with the
/// Codalus.DependencyValidation analyzer's rules, without the package in either, and the dependencies between its layers.
/// </summary>
public sealed class LayerValidationTests
{
    private const string Core = """
        namespace App.Core.Data
        {
            public class Repository
            {
                public object Load() => new App.Core.Order();
            }
        }

        namespace App.Core
        {
            public class Order
            {
                public App.Core.Data.Repository Repository = new App.Core.Data.Repository();
            }
        }
        """;

    private const string Ui = """
        Namespace Global.App.UI
            Public Class OrderPage
                Public Repository As Global.App.Core.Data.Repository
                Public Order As New Global.App.Core.Order()
            End Class
        End Namespace
        """;

    private const string Diagram = """
        <?xml version="1.0" encoding="utf-8"?>
        <layerModel xmlns:dm0="http://schemas.microsoft.com/VisualStudio/2008/DslTools/Core" dslVersion="1.0.0.0" Id="m" xmlns="http://schemas.microsoft.com/VisualStudio/TeamArchitect/LayerDesigner">
          <layers>
            <layer Id="ui" name="UI">
              <dependencyToLayers>
                <dependencyFromLayerToLayer Id="d1" direction="Forward"><layerMoniker Id="business" /></dependencyFromLayerToLayer>
              </dependencyToLayers>
              <references>
                <reference Id="r1" name="App.UI"><ArtifactNode Label="App.UI" Category="CodeSchema_Project" Id="(Assembly=&quot;../App.UI/App.UI.vbproj&quot;)" /><ExpandedNode Id="(Assembly=App.UI)" Label="App.UI.dll" Category="FileSystem.Category.FileOfType.dll" /></reference>
              </references>
            </layer>
            <layer Id="business" name="Business">
              <dependencyToLayers>
                <dependencyFromLayerToLayer Id="d2" direction="Forward"><layerMoniker Id="data" /></dependencyFromLayerToLayer>
              </dependencyToLayers>
              <references>
                <reference Id="r2" name="App.Core"><ArtifactNode Label="App.Core" Category="CodeSchema_Namespace" Id="(Assembly=App.Core Namespace=App.Core)" /></reference>
              </references>
            </layer>
            <layer Id="data" name="Data">
              <references>
                <reference Id="r3" name="App.Core.Data"><ArtifactNode Label="App.Core.Data" Category="CodeSchema_Namespace" Id="(Assembly=App.Core Namespace=App.Core.Data)" /></reference>
              </references>
            </layer>
          </layers>
        </layerModel>
        """;

    private static readonly string s_folder = Path.Combine(Path.GetTempPath(), "codalus-layers");
    private static readonly string s_core = Path.Combine(s_folder, "App.Core", "Code.cs");
    private static readonly string s_ui = Path.Combine(s_folder, "App.UI", "OrderPage.vb");

    private static Solution Solution(AdhocWorkspace workspace)
    {
        var framework = WorkspaceManager.FrameworkReferences(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory());
        var core = ProjectId.CreateNewId("App.Core");
        var ui = ProjectId.CreateNewId("App.UI");
        return workspace.CurrentSolution
            .AddProject(ProjectInfo.Create(core, VersionStamp.Default, "App.Core", "App.Core", LanguageNames.CSharp, filePath: Path.Combine(s_folder, "App.Core", "App.Core.csproj"),
                metadataReferences: framework, compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)))
            .AddDocument(DocumentId.CreateNewId(core), "Code.cs", SourceText.From(Core), filePath: s_core)
            .AddProject(ProjectInfo.Create(ui, VersionStamp.Default, "App.UI", "App.UI", LanguageNames.VisualBasic, filePath: Path.Combine(s_folder, "App.UI", "App.UI.vbproj"),
                metadataReferences: framework, projectReferences: [new ProjectReference(core)],
                compilationOptions: new Microsoft.CodeAnalysis.VisualBasic.VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary)))
            .AddDocument(DocumentId.CreateNewId(ui), "OrderPage.vb", SourceText.From(Ui), filePath: s_ui);
    }

    private static async Task<LayerValidationResult> RunAsync(string mode, string diagram = Diagram)
    {
        using var workspace = new AdhocWorkspace();
        return await LayerValidationFeature.RunAsync(Solution(workspace), new LayerValidationParams(diagram, Path.Combine(s_folder, "Layers.layerdiagram"), mode), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Validate_finds_each_dependency_the_diagram_doesnt_allow_in_every_language_with_its_layers()
    {
        var result = await RunAsync(LayerValidationParams.Validate);

        Assert.Null(result.Error);
        Assert.Equal(2, result.Violations.Length);
        var data = Assert.Single(result.Violations, v => v.Uri == DocumentUris.FromPath(s_core));
        Assert.Equal("DV0001", data.Rule);
        Assert.Equal(4, data.Range!.Start.Line);
        Assert.Equal(["data"], data.FromLayers);
        Assert.Equal(["business"], data.ToLayers);
        Assert.Contains("'App.Core.Data.Repository' (Data) uses 'App.Core.Order' (Business)", data.Message, StringComparison.Ordinal);

        var ui = Assert.Single(result.Violations, v => v.Uri == DocumentUris.FromPath(s_ui));
        Assert.Equal(2, ui.Range!.Start.Line);
        Assert.Equal(["ui"], ui.FromLayers);
        Assert.Equal(["data"], ui.ToLayers);
    }

    [Fact]
    public async Task Dependencies_counts_the_uses_between_layers()
    {
        var result = await RunAsync(LayerValidationParams.Dependencies);

        Assert.Empty(result.Violations);
        Assert.Equal(
            ["business -> data", "data -> business", "ui -> business", "ui -> data"],
            result.Dependencies.Select(d => $"{d.From} -> {d.To}"));
        Assert.All(result.Dependencies, d => Assert.True(d.Count > 0));
    }

    [Fact]
    public async Task A_diagram_that_cant_be_read_says_why()
    {
        var result = await RunAsync(LayerValidationParams.Validate, "<layerModel");

        Assert.Contains("isn't valid XML", result.Error, StringComparison.Ordinal);
        Assert.Empty(result.Violations);
    }
}
