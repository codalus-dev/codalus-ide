# Architecture: code maps and layer diagrams

A **code map** is a picture of your solution's code: its assemblies, namespaces, types and members, and the dependencies between them (calls, references, inheritance, interfaces). It is a `.dgml` document, the classic IDE's format, so a map you save opens in the classic IDE and one made there opens here ([ADR 0142](../adr/0142-code-maps-layers-class-diagrams.md)).

This page covers [code maps](#making-a-map), [layer diagrams](#layer-diagrams) and the [dependency validation](#dependency-validation) that checks your code against them.

Code maps need a solution with C# or Visual Basic projects open, and its C# language service running. A `.dgml` file opened without them still shows, where it was laid out, but nothing expands.

## Making a map

Everything starts from the **Architecture** menu:

- **Generate Code Map for Solution**: the solution's assemblies and the references between them, laid out from top to bottom. Assemblies your code uses but the solution doesn't build are in one **Externals** group.
- **Show on Code Map**: the symbol at the caret (a type or member in C# or Visual Basic code), every type of the file selected in Solution Explorer, or the item selected in Class View, with the namespace, assembly and type it is in. It's also on the editor's context menu, and on Solution Explorer's for `.cs` and `.vb` files. Show on Code Map adds to the map you have open; with none open, it starts one.
- **New Code Map**: an empty map, to fill with Show on Code Map.

Each map opens as a document tab, `CodeMap1.dgml` until you save it.

## Reading and changing a map

- **Groups**: an assembly, a namespace or a type is a group. Its chevron, **+** and **−**, or **Expand** and **Collapse** on its context menu show and hide what's inside. Opening one asks the language service for its children and the dependencies between them; the links show between the deepest items you can see, so collapsing a group folds its links into it.
- **Links**: a link's color and line say what it is (**Calls**, **References**, **Inherits From**, **Implements**); its thickness grows with the number of dependencies it stands for, and its tooltip gives both ends and the count. The **Legend** turns each kind on and off. In high-contrast themes each kind has its own dash pattern instead of its color.
- **Show Related** (a node's context menu): what the node is related to, added to the map: **What It Calls**, **What Calls It**, **References to It**, **Base Types**, **Derived Types**, **Members**, **Fields** and **Containing Type**, as far as each applies to the node.
- **Go To Code** (`Enter`, or double-click): opens the declaration of a type or member. Assemblies, namespaces and externals have no source to open.
- **Remove from Map** (`Delete`): takes the selected nodes off the map.
- **Moving around**: drag a node to move it, drag the background to pan, the mouse wheel scrolls (with `Shift`, sideways), `Ctrl` and the wheel zoom. The toolbar has **Zoom In** (`Ctrl+Plus`), **Zoom Out** (`Ctrl+Minus`), **Zoom to Fit** (`Ctrl+0`), the layout's direction (**Top to Bottom** or **Left to Right**), **Layout** to lay the whole map out again, and **Refresh** to ask for the map's dependencies again after the code changed.
- **The keyboard**: `Home` selects the top-left node, the arrow keys go to the nearest node that way, `Ctrl+A` selects every node and `Esc` none; `Ctrl` and a click add a node to the selection.

The layout is MSAGL's (Microsoft Automatic Graph Layout), computed by the language service. A map of a few hundred nodes takes about a second; one that takes longer than two seconds is laid out with a simpler method, and the map says so. Nodes you moved stay where you put them.

## Saving and sharing

**File → Save** (`Ctrl+S`) writes the map as `.dgml`: its nodes, their groups and positions, the links and their kinds. The first save suggests the solution's folder; a map saved there, outside every project's folder, is added to the solution's **Solution Items** (`.sln` and `.slnx`), so it is in Solution Explorer to open again. A map saved in a project's folder is in that project already. Opening a `.dgml` file from Solution Explorer shows it as it was saved; expanding its groups asks the language service again.

## Layer diagrams

A **layer diagram** draws your application's layers (a UI, its business logic, its data access…), the code each one holds, and which layers may use which. It is a `.layerdiagram` file, the classic IDE's format, with the shapes' places in a `.layerdiagram.layout` file beside it, so a diagram made in the classic IDE opens here and one saved here opens there. **Validate** checks the solution's code against it, and [dependency validation](#dependency-validation) checks it in every build.

### Drawing a diagram

- **Architecture → New Layer Diagram** opens an empty diagram, `LayerDiagram1.layerdiagram` until you save it.
- **Add Layer** (the toolbar, or the background's context menu) adds a layer; with a layer selected, the new one goes inside it. Drag a layer to move it.
- **Architecture → Add to Layer Diagram** links code to a layer: the project selected in Solution Explorer (also on a project's context menu), or the project, namespace or type selected in Class View. It goes to the selected layer while that layer has no code yet, else to a new layer named after it; code that's already in a layer is shown there instead. With no diagram open, it starts one.
- **The side pane** shows the selected layer: its **Name**; **Inside**, the layer that holds it; **May use**, the layers its code may use, with **Both ways** for a dependency that goes in both directions (**Add Dependency** adds one, ✕ removes it); **Linked code**, what's linked to it (a project, a namespace or a type, and *Not validated* for files and other links the classic IDE makes); and its **Namespace rules**: **Required namespaces**, **Forbidden namespaces** and **Forbidden namespace dependencies**, each namespaces separated by semicolons.
- **Remove Layer** (`Delete`, or the layer's context menu) takes the selected layers off the diagram, with their dependencies.
- **Generate Dependencies** draws the dependencies the code has between layers that don't have one yet, and lays the diagram out again so each layer sits below the layers that use it.
- **Layout** lays the whole diagram out again; **Zoom In** (`Ctrl+Plus`), **Zoom Out** (`Ctrl+Minus`) and **Zoom to Fit** (`Ctrl+0`), the mouse and the keyboard work as on a [code map](#reading-and-changing-a-map).

### Validating

**Validate** (the toolbar, or **Architecture → Validate Layer Diagram**) checks every C# and Visual Basic project of the solution against the diagram as it is in the editor, saved or not, whether or not the projects have the package. The **Validation results** list under the diagram says what each problem is and where; double-click it or press `Enter` to open the code, and drag the bar above it to give it more or less room. A dependency the code has and the diagram doesn't allow is drawn red, as are the layers of the code that uses it. It needs a solution with C# or Visual Basic projects open, and its language service running.

### Saving

**File → Save** (`Ctrl+S`) writes the `.layerdiagram` and its `.layerdiagram.layout`. As with code maps, the first save suggests the solution's folder, and a diagram saved there is added to the solution's **Solution Items**.

## Dependency validation

**Dependency validation** reports code that breaks a layer diagram as you type, in the Error List, in `dotnet build` and in CI, whichever IDE or machine builds it. The checks are the `Codalus.DependencyValidation` analyzer package (MIT), which reads the layer diagrams a project lists as `AdditionalFiles` items.

**Add Dependency Validation** (the diagram's toolbar) adds both to each C# and Visual Basic project the diagram links to, after asking: the package as a development dependency (`PrivateAssets="all"`, so it doesn't flow to the projects that reference them), and the diagram as an `AdditionalFiles` item. It needs a [trusted](getting-started.md#opening-a-solution) solution, as every project change does. In a project of your own:

```xml
<ItemGroup>
  <PackageReference Include="Codalus.DependencyValidation" Version="1.0.0" PrivateAssets="all" />
  <AdditionalFiles Include="..\Architecture\Layers.layerdiagram" />
</ItemGroup>
```

| Rule | Reports |
|---|---|
| `DV0001` | Code in one layer uses code in another, and the diagram has no dependency from the first to the second |
| `DV1001` | A type is in a layer whose **Required namespaces** don't include its namespace |
| `DV1002` | Code in a layer uses a namespace in the layer's **Forbidden namespace dependencies** |
| `DV1003` | A type is declared in a namespace in its layer's **Forbidden namespaces** |
| `DV2001` | The project has the package and no layer diagram |
| `DV2002` | A type is in no layer (off by default) |
| `DV3001` | A layer links to a namespace or type the project no longer declares |
| `DV9001` | A layer diagram couldn't be read |

The rule ids are the classic IDE's, so existing suppressions and `.editorconfig` settings still apply. The rules are warnings; set their severity in `.editorconfig` (`dotnet_diagnostic.DV0001.severity = error`) to fail a build.

How code is placed: a type belongs to the layers of its most specific link (the type, then the namespace that holds it most closely, then its project), and a layer holds the code of the layers inside it. Code may use code in its own layer, in a layer that holds it or that it holds, and in the layers its layer, or a layer holding it, may use. Code in no layer isn't checked, and using it is allowed.

## Limits

- Code maps are for C# and Visual Basic code; F# and other languages' code isn't on the map.
- Code a tool wrote (files marked `<auto-generated>`, such as a test platform's entry point) is left off the map.
- The classic IDE's styles, comments, paths and custom properties in a `.dgml` file aren't shown; saving the map here keeps them as they were written.
- Code is linked to a layer with **Add to Layer Diagram**; it can't be dragged from Solution Explorer or Class View onto the diagram yet, and there's no Layer Explorer: the side pane shows one layer at a time.
- Links to files, members and other artifacts the classic IDE can make are kept, and shown as *Not validated*: only projects, namespaces and types are checked.
- A project link names its assembly by the project file's name; a project whose `AssemblyName` differs is linked by namespace or type instead.
- The `Codalus.DependencyValidation` package is published to nuget.org with Codalus IDE's next stable release; until then, Add Dependency Validation can't restore it from nuget.org.
- The Class Designer isn't here yet ([the roadmap](../roadmap.md#m78--code-maps-layer-validation-and-class-diagrams)).
