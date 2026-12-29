# 0163. Where a project's packages come from

- **Status:** accepted (2026-12-29; the maintainer's request, and the pick of two of four designs)
- **Date:** 2026-12-29
- **Deciders:** maintainer
- **Builds on:** ADR 0012 (the NuGet Package Manager), ADR 0156 (the dependency graph)

## Context

A project gets packages it doesn't reference: from its packages, and from the projects it references and theirs. Solution Explorer nested a package's packages under it, but showed nothing under a referenced project, so a package that came through one was nowhere in the tree, nor found by its search. The package manager listed every transitive package, but said where one comes from only after selecting it, as lines of names, and some of those started at a project that only another project references. The dependency graph and the audit answer for the whole solution, not "what does this project get, and through what".

## Decision

**A list in Solution Explorer and the source in the package manager**, the maintainer's pick from four designs:

| Design | Decision |
|---|---|
| A flat list in Dependencies, each package with what brings it in | **Built.** One look answers both questions, and the search finds a package under every project that gets it |
| The list grouped by source in Dependencies | Not in the tree: a package with several sources is in it several times. It's **Group by Source** in the package manager |
| Referenced projects that expand to what they bring | Not built: it answers "what does this project give me" but still hides a package three levels down |
| The source under each package in the package manager | **Built**, with the ways to a package as a tree |

**A source is a reference of the project itself**: the package or project you'd change to be rid of it. A package can have several. Every way to a package starts at one of them, and only steps that lead to the package are in it.

**The IDE works it out from what an evaluation already sends.** The build host reads each restored project with its dependencies from `project.assets.json`, beside the packages it read before (`ProjectInfo.ReferencedProjects`), and `PackageOrigins` does the rest in the IDE. Solution Explorer, the package manager and Properties agree because they ask the same code, and none waits for a request. `packages/why`, which the build host answered for the package manager alone, is gone.

**Made when looked at.** The trees of a solution are built on the UI thread and most packages never show, so the list's rows are made when it's expanded or searched, and a step's next steps when that step is. A graph where packages depend on each other can have more paths than could ever be listed: expanding opens at most 100 steps at once, and the rest open on request. The search looks at the packages, not at the steps under them.

## Consequences

- A project's evaluation result is larger by its referenced projects' names, paths and dependencies.
- A package change in a referenced project changes what the projects above it get. The package lists now follow it.
- A project that isn't restored has no list: what it would get isn't known before.
- .NET Framework projects with `packages.config` have no list either: that file names every package, whoever needs it.
