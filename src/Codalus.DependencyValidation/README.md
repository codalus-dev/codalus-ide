# Codalus.DependencyValidation

Checks your code against **layer diagrams** (`.layerdiagram`, the classic IDE's format): the layers of your application,
the code each one holds (projects, namespaces, types) and the dependencies allowed between them. Each use of code in
another layer that the diagram doesn't allow is reported as you type, in `dotnet build` and in CI, in C# and Visual Basic.

Add the package and list the diagram as an `AdditionalFiles` item in each project the diagram's layers hold (Codalus
IDE's **Architecture > Add Dependency Validation** does both):

```xml
<ItemGroup>
  <PackageReference Include="Codalus.DependencyValidation" Version="1.0.0" PrivateAssets="all" />
  <AdditionalFiles Include="..\Architecture\Layers.layerdiagram" />
</ItemGroup>
```

| Rule | Reports |
|---|---|
| DV0001 | Code in one layer uses code in another, and the diagram has no dependency from the first to the second |
| DV1001 | A type is in a layer whose Required Namespaces don't include its namespace |
| DV1002 | Code in a layer uses a namespace in the layer's Forbidden Namespace Dependencies |
| DV1003 | A type is declared in a namespace in its layer's Forbidden Namespaces |
| DV2001 | The project has the package and no layer diagram |
| DV2002 | A type is in no layer (off by default) |
| DV3001 | A layer links to a namespace or type the project no longer declares |
| DV9001 | A layer diagram couldn't be read |

The rules are warnings; set their severity in `.editorconfig` (`dotnet_diagnostic.DV0001.severity = error`) to fail a
build. A type belongs to the layers of its most specific link (the type, the namespace that holds it most closely, its
assembly), and a layer holds its nested layers' code. Documentation: <https://codalus-dev.github.io/codalus-ide/docs/architecture/>.

MIT license. Part of [Codalus IDE](https://github.com/codalus-dev/codalus-ide).
