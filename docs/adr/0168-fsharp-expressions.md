# 0168. F# expressions in the debugger

- **Status:** accepted (D90: settled by what was measured at the plan; a better way than its default for where the compiler runs)
- **Date:** 2026-12-31
- **Deciders:** maintainer
- **Builds on:** ADR 0068 (F#), ADR 0094 (the Codalus debugger, and expressions compiled for it)

## Context

F# code could be stepped through, but Watch, the Debug Console and breakpoint conditions read C#: `=` was `==`, a list's `Length` wasn't found, and no F# function could be called. For C# and Visual Basic, the debugger's own evaluator reads what it can, and the C# language host compiles the rest (ADR 0094).

## Decision

**The debugger's evaluator first, the F# compiler for the rest.** In a frame whose source is F#, an F# parser gives the evaluator the same tree as the C# one: names, members, indexers, comparisons, arithmetic, `not`, and the members and values of the file's modules. These answer at once, so conditions stay cheap. Anything else, and any name the evaluator doesn't find, is compiled. The evaluator also accepts `==`, `!=` and `!`, so that conditions saved before keep working.

**The compiler is the one in the .NET SDK, run by the debug adapter.** The roadmap's default was a process of ours with FSharp.Compiler.Service, a component to download. The SDK beside the program's runtime already has the compiler (`sdk/<version>/FSharp/fsc.dll`). One process for each new expression takes 0.5 to 0.7 seconds, and the same expression at the same place is compiled once. So there is nothing to download or to keep up to date. The adapter needs no project and no question to the IDE: it works when attached, without the solution open, and on a remote machine that has an SDK.

**What is compiled** is a small library with one function. Its parameters are the variables that the expression names, typed from the metadata and the local signatures. The opens are the namespace and modules the stopped method is in. The library's function gets the frame's type parameters. The adapter loads it into the program and calls it, as for C#.

**Private members.** F# checks accessibility itself, so attributes that the runtime honors aren't enough. The compiler gets copies of the program's assemblies that name the expression's assembly as a friend, which opens `internal`. Private functions and values of the file's modules are called by reflection, through functions with the same names and types.

**Values look like F#**: lists, options, records, unions and tuples are written as F# writes them, up to 10 elements, 4 levels and 200 characters. No code of the program runs for it.

**What never compiles:** a data tip, because the pointer passes over names; the parts of a type's `[DebuggerDisplay]`, which are C# and are tried as F# first; and the expressions of a snapshot point, which has milliseconds.

**`target <- value` assigns in the Debug Console only.** A watch or a condition is read again and again, so there it says so and changes nothing.

## Consequences

- Where no SDK is beside the program's runtime (a container with the runtime alone, a self-contained program on a machine without .NET), what the evaluator reads still works, and the rest says what is missing.
- An expression's first evaluation takes about a second. A condition that has to be compiled costs that once.
- The compiler's own words are the error, with its number (`FS0039: …`).
- Inside a lambda, only what it captured is there. The variables around it aren't in the program.
- netcoredbg stays with C#'s subset.

## Alternatives

- **FSharp.Compiler.Service in a host of its own**: faster after its start, but tens of megabytes to download and update, and a second F# compiler that can differ from the program's.
- **Asking FsAutoComplete**: it checks code and has no request that compiles.
- **Translating F# to C#** and using the C# host: pipelines, unions and `match` have no direct form there, and errors would be about code the user didn't write.
