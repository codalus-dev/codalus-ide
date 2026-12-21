# 0142. Code maps, layer validation and class diagrams

- **Status:** accepted (2026-12-20; the maintainer's answers, D70: all three in one milestone; code maps as `.dgml` documents; layer diagrams drawn in the IDE and checked by an analyzer package of our own, in the IDE, `dotnet build` and CI; the classic IDE's `.layerdiagram` format; a Class Designer that changes the code, in C# and Visual Basic; MSAGL for layout; three pull requests)
- **Date:** 2026-12-20
- **Deciders:** maintainer
- **Builds on:** ADR 0016 (the language platform and the `codalus/` extensions), ADR 0017 (navigation, Class View, Object Browser), ADR 0018 (refactorings), ADR 0139 (the repository's own architecture analyzers)

## Context

The roadmap's candidate "Code maps and dependency diagrams, architecture validation, Class Designer" is the largest of the classic IDE's features Codalus doesn't have. The classic IDE has three:

- **Code Map**: a graph document (`.dgml`, an open XML format) of a solution's assemblies, namespaces, types and members and the dependencies between them, built by *Generate Code Map for Solution* or by *Show on Code Map* from the editor, expanded group by group, with related items (calls, callers, bases, derived types, references) added on request.
- **Dependency validation**: a layer diagram (`.layerdiagram` in a modeling project) whose layers are linked to namespaces, projects and types, with the dependencies allowed between them; a NuGet analyzer package reports the code that breaks it as you type and in builds. That package (`Microsoft.DependencyValidation.Analyzers`) is under a Microsoft license that asks for acceptance, so Codalus can't ship it, and the modeling project (`.modelproj`) doesn't load in SDK-style builds.
- **Class Designer**: a class diagram (`.cd`) that keeps only the layout; the types are the code, and editing the diagram (a member added, renamed or retyped, an inheritance drawn) edits the code.

All three need a graph layout that handles hundreds of nodes, nested groups and routed edges. Microsoft Automatic Graph Layout (MSAGL, MIT, pure .NET) is the layout the classic IDE's graph viewer grew from. It isn't trim-clean (its debug helpers use `BinaryFormatter`), so it can't be in the Native AOT shell, and a layered layout of a few hundred nodes takes a second or more, which is out-of-process work anyway.

## Decision

**Layout in the language host.** MSAGL (`AutomaticGraphLayout`) is a dependency of `codalus-languagehost`, which already holds the Roslyn solution every diagram is computed from. `codalus/graphLayout` lays out a graph: nodes with sizes and the group each is in, links, a direction; it returns each node's box (a group's computed around its children) and each link's route as a polyline. The shell measures the boxes' text, asks for the layout and draws it with its own control; it keeps positions the user moved.

**Code maps (M78a).** `codalus/codeMap` answers four requests over the host's solution: the solution's assemblies and their references (`solution`), a node's children with the dependencies of everything inside each child rolled up to it (`expand`), the symbols at editor positions with their ancestors (`symbols`), and a node's calls, callers, bases, derived types, references, fields or members (`related`). Ids are stable (an assembly's name, then a documentation comment id), so a saved map expands again. A link names its target's whole ancestor chain, and the shell shows it between the deepest visible nodes of both ends, so expanding or collapsing a group re-routes the links without asking the host again. A map is a `.dgml` document: the classic IDE's format, read and written by the Workbench (nodes, links, categories, groups, `Bounds`), and any `.dgml` opens as a graph. *Architecture → Generate Code Map for Solution* and *Show on Code Map* (editor, Solution Explorer, Class View) make one; groups expand and collapse, the related items come from a node's context menu, a legend filters link categories, a node opens its code, and the map saves.

**Layer validation (M78b).** A layer diagram is the classic IDE's `.layerdiagram`, drawn in a layer diagram document: layers (nested), the namespaces, projects and types linked to each, and the dependencies allowed between layers (one way or both), with the classic IDE's layer properties (forbidden and required namespaces, forbidden namespace dependencies). Its shapes are in the classic IDE's `.layerdiagram.layout` beside it. It lives in the repository, referenced from the projects directly as an `AdditionalFiles` item, not through a modeling project. The checks are an analyzer of our own, `Codalus.DependencyValidation` (MIT, published to nuget.org with each stable release as `Codalus.Plugins.Abstractions` is): it reads the diagrams a project has and reports each dependency the diagram doesn't allow, with the classic IDE's rule ids (`DV0001` …), so the same warnings show in the editor, in `dotnet build` and in CI. *Add Dependency Validation* adds the package (as a development dependency) and the diagram to the projects that a diagram's layers link to. *Validate* runs the same analyzer in the language host over the whole solution, with or without the package, and the diagram's view lists what it found, draws the broken dependencies red and marks the layers of the code that broke them; *Generate Dependencies* draws the dependencies the code has.

How code is placed and checked, set while building M78b (defaults of ours, not the maintainer's answers): a type belongs to the layers of its most specific link (the type, then the namespace that holds it most closely, then its assembly); a layer holds its nested layers' code; code may use code in its own layer, in a layer that holds or is held by its own, and in a layer that its layer, or a layer holding it, has a dependency to (a bidirectional dependency allows both ways); code in no layer is neither checked nor checked against. The rules are warnings (an `.editorconfig` makes them errors), and `DV2002` (a type in no layer) is off by default. A project link's assembly is the project file's name. Links are added from Solution Explorer's projects and Class View's projects, namespaces and types with *Add to Layer Diagram*, and the layer's properties are in a side pane of the document rather than a Layer Explorer.

**Class Designer (M78c).** A `.cd` file in the classic IDE's format opens as a class diagram: the types it lists, laid out where it says (the format's inches), with their members, inheritance and associations, kept in step with the code as it changes. Types are added by dragging from Solution Explorer or Class View, or by *View Class Diagram*. Edits change the code through the language host's refactorings, in C# and Visual Basic: add a member, rename it, change its type or accessibility, delete it, draw an inheritance or an interface, show a property as an association; each is one undoable edit. A type that's only in metadata shows read-only.

## Consequences

- Diagrams need the C# language host and a loaded solution; a `.dgml` opened with neither still shows, with its saved positions or a simple layout, and no expansion.
- MSAGL's layout is MSAGL's: no hand-tuned look of the classic IDE's viewer, and a layout recomputed after a change keeps the nodes the user moved only where it can.
- Dependency validation reads only the classic IDE's layer properties and link kinds that have a meaning without a modeling project; a diagram's comments and colors are kept as they were written.
- The analyzer package is a public contract of its own: its rule ids and the file it reads don't change within a major version.

## Alternatives

- **The layout in the shell, our own**: no dependency, but a layered layout with nested groups and routing is a project of its own, and the EF model diagram's simple layout doesn't scale to a solution's graph.
- **A tool window instead of `.dgml` documents**: quicker to build, but a map couldn't be saved, shared or opened from the classic IDE.
- **The checks in the IDE only**: a broken layer would pass in `dotnet build` and CI, which is where the classic IDE's checks matter.
- **A JSON layer format of our own**: easier to read and diff, but every existing diagram would need importing, and the classic IDE couldn't open ours.
- **A Class Designer that only lays out**: smaller, but the classic IDE's users expect to edit there.
