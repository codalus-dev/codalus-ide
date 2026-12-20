namespace Codalus.DependencyValidation.Tests;

/// <summary>Layer diagrams written as the classic IDE writes them.</summary>
internal static class Diagrams
{
    /// <summary>
    /// UI → Business → Data, as projects (UI's link names its project file, as the classic IDE writes it), with Business
    /// holding a nested Rules layer linked to a namespace.
    /// </summary>
    public const string Layered = """
        <?xml version="1.0" encoding="utf-8"?>
        <layerModel xmlns:dm0="http://schemas.microsoft.com/VisualStudio/2008/DslTools/Core" xmlns:dm1="http://schemas.microsoft.com/dsltools/SimpleShapesModel" dslVersion="1.0.0.0" Id="3e0f4654-0c28-4ec9-93f4-23952c1414cb" xmlns="http://schemas.microsoft.com/VisualStudio/TeamArchitect/LayerDesigner">
          <comments>
            <comment Id="c1" name="Comment1">
              <description>Keep the UI thin.</description>
            </comment>
          </comments>
          <layers>
            <layer Id="ui" name="UI">
              <dependencyToLayers>
                <dependencyFromLayerToLayer Id="d1" direction="Forward">
                  <layerMoniker Id="business" />
                </dependencyFromLayerToLayer>
              </dependencyToLayers>
              <references>
                <reference Id="r1" name="App.UI">
                  <ArtifactNode Label="App.UI" Category="CodeSchema_Project" Id="(Assembly=&quot;$(DesktopUri)/App/App.UI/App.UI.csproj&quot;)">
                    <Category Ref="CodeSchema_SourceFile" />
                  </ArtifactNode>
                  <ExpandedNode Id="(Assembly=App.UI)" Label="App.UI.dll" Category="FileSystem.Category.FileOfType.dll">
                    <LinkCategory Ref="Produces" />
                    <LinkCategory Ref="Represents" />
                  </ExpandedNode>
                </reference>
              </references>
            </layer>
            <layer Id="business" name="Business" forbiddenNamespaceDependencies="System.IO">
              <dependencyToLayers>
                <dependencyFromLayerToLayer Id="d2" direction="Forward">
                  <layerMoniker Id="data" />
                </dependencyFromLayerToLayer>
              </dependencyToLayers>
              <childLayers>
                <layer Id="rules" name="Rules" requiredNamespaces="App.Core.Rules" forbiddenNamespaces="App.Core.Rules.Old">
                  <references>
                    <reference Id="r3" name="App.Core.Rules">
                      <ArtifactNode Label="App.Core.Rules" Category="CodeSchema_Namespace" Id="(Assembly=App.Core Namespace=App.Core.Rules)" />
                    </reference>
                  </references>
                </layer>
              </childLayers>
              <references>
                <reference Id="r2" name="App.Core">
                  <ArtifactNode Label="App.Core" Category="CodeSchema_Namespace" Id="(Assembly=App.Core Namespace=App.Core)" />
                </reference>
              </references>
            </layer>
            <layer Id="data" name="Data">
              <references>
                <reference Id="r4" name="App.Core.Data">
                  <ArtifactNode Label="App.Core.Data" Category="CodeSchema_Namespace" Id="(Assembly=App.Core Namespace=App.Core.Data)" />
                </reference>
                <reference Id="r5" name="Settings">
                  <ArtifactNode Label="Settings" Category="CodeSchema_Class" Id="(Assembly=App.Core Namespace=App.Core Type=Settings)" />
                </reference>
              </references>
            </layer>
          </layers>
        </layerModel>
        """;
}
