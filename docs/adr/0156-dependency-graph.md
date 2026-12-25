# 0156. The project dependency graph

- **Status:** proposed (2026-12-25; the `.dgml` code map is the maintainer's choice, the rest D80's recommended answers until the maintainer settles them)
- **Date:** 2026-12-25
- **Deciders:** maintainer
- **Builds on:** ADR 0142 (code maps, their canvas and layout), ADR 0012 (packages), ADR 0154 (the dependency audit)

## Context

Which projects reference which, and what brings a package in, is spread over the Dependencies nodes of Solution Explorer and the package manager's *Why is this package here*, one project and one package at a time. M78's code maps draw the solution's code, not its projects and packages.

## Decision

**A code map document.** *View Dependency Graph* opens an untitled `.dgml` code map, with the same canvas, layout, legend and Save, and a toolbar and menu of its own. The file says it's a dependency graph and whether it showed transitive packages (attributes of `DirectedGraph`), so it opens as one again, drawn as it was saved. It reads the solution only when it's asked to show something else.

**Read from what's loaded.** The graph is built in the Workbench (`CodeMaps/DependencyGraph.cs`) from each project's `ProjectInfo`: its references and its restored packages, which the build host already sends. No request, no build and no network, so it opens at once and follows the projects as they change, until it's saved.

**Projects and the packages they reference first.** Packages that only other packages ask for are a toggle, off to begin with: a large solution has hundreds. A package in several versions is a node for each, marked, and projects that reference each other in a cycle are marked with their links.

**A path stays in one restore.** *Why Is This Here* shows every path from the projects to a node. The same package can bring in another version of a package in another project (a direct reference lifts it), so each edge knows the restores it's in, and a path to a package is followed back within one of them; joining the edges of all projects would name projects that never get that version. The name filter shows its matches the same way.

**Remove Reference** goes through the package and project reference edits the IDE has, after a question.

## Consequences

- A project that isn't restored shows what it asks for, and the graph names it.
- The layout is the C# language host's, as for code maps; without it the simple one draws.
- The classic IDE opens the file, with colors for the categories.

## Alternatives

- **A window of its own**: a second graph to build and to learn, and nothing to save or share.
- **`dotnet nuget why`**: one package and one process at a time, with text to parse, for what the assets file already says.
- **Merging a package's versions into one node**: smaller, but the difference between versions is what people look for.
