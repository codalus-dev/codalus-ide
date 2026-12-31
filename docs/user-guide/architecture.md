# Architecture: code maps, layer diagrams and class diagrams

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

## The dependency graph

**Project → View Dependency Graph** (also on the solution's and a project's context menu) draws the solution's projects and packages instead of its code: which project references which, and the packages each one references, with their versions. It needs no build and no language service, and it follows the projects as you change them until you save it. From a project's menu, that project is selected.

- **Transitive Packages** adds the packages that others bring in, drawn dashed.
- **Why Is This Here** (a node's context menu) shows only the paths from the projects to a package or project. **Show in Dependency Graph**, on a package in Solution Explorer or in the package manager's details, opens the graph with them ([Where a package comes from](packages.md#where-a-package-comes-from)). A path is one project's own restore, so a project where the same package brings in another version isn't on it. **Show All** goes back.
- **The filter** shows the projects and packages with that in their name, and what leads to them.
- **Several versions**: a package the solution has in more than one version is a node for each, outlined in the warning color; the tooltip names the others. [Consolidate](packages.md#the-nuget-package-manager) puts projects on one version.
- **Cycles**: projects that reference each other in a circle can't build. They and their links are red.
- **From a node**: `Enter` or a double-click opens the project's file, or the package in the package manager; the context menu also has **Show in Solution Explorer** and **Remove Reference From**, with the projects that reference it themselves.

It's a `.dgml` document like a code map, so moving, zooming, the legend and saving work as they do there. A saved graph opens as it was; it reads the solution again when you press **Refresh** or change what it shows.

A project that isn't restored shows the versions it asks for, not what its packages bring in, and the graph says which projects those are. .NET Framework projects with `packages.config` show their own packages only.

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

## Class diagrams

The **Class Designer** draws a project's types as the classic IDE does: a shape per class, interface, struct, enum, record, delegate or module, with its members in compartments, the inheritance and interface lines between them, and associations for members whose type is on the diagram. The diagram is a `.cd` file, the classic IDE's format, so a diagram made there opens here and one saved here opens there. What you change on a diagram changes the code: C# and Visual Basic, through the language service's refactorings.

### Making a diagram

- **View Class Diagram** (Architecture menu, or Solution Explorer's context menu on a C# or Visual Basic project or code file) draws the project's, or the file's, types in a new `ClassDiagram1.cd` (the next free number) in the project's folder.
- **New Class Diagram** (Architecture menu) starts an empty one; the first save asks where.
- **Add to Class Diagram** (Architecture menu, and the editor's context menu) adds the type at the caret, Class View's selected type, or Solution Explorer's file or project to the open diagram.
- Drag code files and projects from Solution Explorer, or types from Class View, onto the diagram.
- Any `.cd` file opens from Solution Explorer or File → Open.

Types are drawn where you drop them; **Lay Out Diagram** places base types above what derives from them. Drag shapes to move them (`Ctrl+Arrow` moves the selection), `Delete` removes them from the diagram (the code stays), and `+`/`-` expand and collapse a shape. The toolbar's member format shows members by name, name and type, or full signature. **Refresh** reads the types from the code again; the diagram also follows the code as you edit it, and a type that's gone is drawn as missing until you remove it or undo what removed it.

### Changing the code

A shape's context menu, its members' and the keyboard change the code:

- **Rename** (`F2`, or the context menu) renames a type or member in the shape, and every use of it in the solution. A type's file is renamed with it when the file is named after the type.
- **Add** adds a method, property, field, event or constructor (an enum's member, a delegate has none) to the type, and puts you in its name. In a C# project with nullable reference types, a new property, field or event of a reference type is nullable (`string?`), so it adds no warning.
- **Delete Code** deletes a member or a type from the code; **Remove from Diagram** only takes it off the diagram.
- **Show as Association** and **Show as Collection Association** draw a member as a line to its type's shape; **Show as Member** puts it back. **Show Base Class** adds the base type; **Hide** and **Show All Members** choose which members a shape lists.
- **View Code** (`Enter`, `F12`, or a double-click) opens the type or member in the editor.

The **Class Details** window (Architecture → Class Details, or a shape's context menu) lists the selected type's members by kind, as the classic IDE's does: edit a member's name, type, access and summary in its row, tick **Hide** to leave it off the shape, and type a name in a group's `<add method>` row to add one. A double-click on a row's icon opens the code.

The **Toolbox** has the Class Designer's items while a class diagram is the active document: **Class**, **Enum**, **Interface**, **Abstract Class**, **Struct**, **Record**, **Delegate** and **Module** (Visual Basic) make a new type where you click, drop or press `Enter`; a dialog, like the classic IDE's, asks its name, access, project and file (a new file named after the type, or one of the project's files). **Inheritance** and **Association** draw a line from the shape you click first to the one you click next: the first type then derives from, or implements, the second, or gets a property of its type, drawn as an association. A line's context menu has **Delete Inheritance**, which takes the base class or interface out of the code.

### Undo

Each change is one step on the diagram's **Undo** (`Ctrl+Z`) and **Redo** (`Ctrl+Y`), on its toolbar and Edit → Undo while the diagram has the focus. Undoing a change to the code puts back every file it changed, open or not, in one step: a rename across a solution, a new type's file (deleted again). When a file has changed since, the undo says which and leaves the code as it is.

### Saving

File → Save writes the `.cd` file, with what the classic IDE writes and this IDE doesn't draw (comments, its own settings) kept. Positions are in the classic IDE's units, so a diagram looks the same in both.

## Limits

- Code maps are for C# and Visual Basic code; F# and other languages' code isn't on the map.
- Code a tool wrote (files marked `<auto-generated>`, such as a test platform's entry point) is left off the map.
- The classic IDE's styles, comments, paths and custom properties in a `.dgml` file aren't shown; saving the map here keeps them as they were written.
- Code is linked to a layer with **Add to Layer Diagram**; it can't be dragged from Solution Explorer or Class View onto the diagram yet, and there's no Layer Explorer: the side pane shows one layer at a time.
- Links to files, members and other artifacts the classic IDE can make are kept, and shown as *Not validated*: only projects, namespaces and types are checked.
- A project link names its assembly by the project file's name; a project whose `AssemblyName` differs is linked by namespace or type instead.
- The `Codalus.DependencyValidation` package is published to nuget.org with Codalus IDE's next stable release; until then, Add Dependency Validation can't restore it from nuget.org.
- Class diagrams are for C# and Visual Basic types; F# types can't be drawn, and types in referenced assemblies are drawn but can't be changed.
- Adding an interface or an abstract base class to a class (with **Inheritance**) doesn't add the members it must implement: use the editor's *Implement interface* or *Implement abstract class* fix.
- A member's parameters are edited in the code: Class Details doesn't have the classic IDE's parameter rows.
- Comments in a `.cd` file are kept when it saves but aren't drawn, and there's no **Show Derived Classes** yet.
- In a project that lists its files (an old-style .NET Framework project), a new type's new file isn't added to the project file.
