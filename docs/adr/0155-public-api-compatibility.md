# 0155. Public API compatibility: the SDK's own comparison, run in a build of the project

- **Status:** accepted (2026-12-25; [D77](../roadmap.md#decision-register) settled by the maintainer; [M84](../roadmap.md#m84--public-api-compatibility))
- **Date:** 2026-12-25
- **Deciders:** maintainer
- **Builds on:** ADR 0012 (packages through the SDK's NuGet in the build host), ADR 0004 (trusted folders)

## Context

A library's breaking change is found by its users after it ships. The .NET SDK can compare a library with its last release (ApiCompat, which its package validation runs after `dotnet pack`), but only from the command line, and only once the package is made.

## Decision

**The SDK's own comparison decides what breaks**, not one of ours, so the IDE and `dotnet pack` never disagree. `packages/compareApi` in the build host builds the project with one more target, which runs the SDK's `ValidateAssembliesTask` on the built assembly with the options the project sets for package validation. It needs no pack, so a project that isn't packable can be compared too.

**Its results are read from the suppression files it writes, not from its messages**, which are translated text. It runs twice: as package validation does, for the breaking changes, and in strict mode, for every difference. A type or member that only strict mode misses is one the project added. Each difference is a rule (`CP0002`) and a documentation id, which name the symbol on both sides.

**The baseline** is a version of the project's package, downloaded through the solution's own sources into the global packages folder, where package validation looks for it too, or a built assembly. Each of the project's frameworks is compared with the release's nearest one, and the release's frameworks that the project no longer serves are named.

**The build is the user's**: the active configuration, in a `dotnet` of its own, only in trusted folders.

## Consequences

- It needs the .NET 8 SDK or later; an older one is said, not worked around.
- The project is built first, so a project that doesn't compile can't be compared.
- A project with several frameworks is built and compared once for each.
