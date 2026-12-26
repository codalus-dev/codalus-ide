# 0153. F#, round 2: tools that update by themselves, C# references built when missing, tests read from the source

- **Status:** accepted (2026-12-24; the maintainer's answers, D89: the tools update with no question; a missing C# project is built by itself, with a setting; Codalus reads F# tests itself)
- **Date:** 2026-12-24
- **Deciders:** maintainer
- **Builds on:** ADR 0067 (F# through FsAutoComplete), ADR 0068 (F# tests), ADR 0010 (the Test Explorer), ADR 0004 (trusted folders)

## Context

M36 pinned FsAutoComplete 0.85.3 and Fantomas 7.0.3 and had no way to update them. Two gaps met everyone who cloned a repository with F# in it: FsAutoComplete reads a referenced C# project from its assembly, so the C# types were errors until a build, and F# tests showed only after one.

What was found:
- FsAutoComplete 0.86 and later run on .NET 10 only; an older SDK installs a placeholder that doesn't start. 0.87 and later support F# 8 and later, and load only analyzers built with FSharp.Analyzers.SDK 0.43. Fantomas 8 lays some code out differently.
- FsAutoComplete doesn't notice an assembly that appears after it loaded the project, not even when the F# file is touched. Only a restart does it.
- Its `fsharp/testDetected` covers xUnit, NUnit and Expecto in files that aren't open, after about 7 s on a small solution, but not MSTest, and needs the tools installed.

## Decision

**The tools update by themselves.** `FSharpTools` has the current pair of versions and the previous one. The previous pair keeps working; when an F# file opens, the current one is installed beside it in the background, once a session, and the server starts again on it. Nothing is asked: the user agreed to the tools once. Without the .NET 10 SDK, or when the install fails, the old pair stays and the language service's output says why. The old folders are deleted at a later start, when nothing runs from them. `fsharp.languageService: off` stops updates too. The versions are looked at before each minor release (`docs/release/releasing.md`).

**A missing C# or Visual Basic project is built.** The project model says which assemblies an open F# file's project needs, through its F# references too. The projects whose assembly isn't there are built in the background, once while the solution is open, in trusted folders only; `fsharp.buildReferences` turns it off. The server restarts once an assembly it missed is there, whoever built it. A build the user starts waits for the background one and then runs, and a failed background build puts its errors in the Error List without bringing it to the front.

**F# tests are read by Codalus.** `FSharpDeclarationScanner.Tests` reads a file's text with the lexer that already places CodeLens rows: attributes for xUnit, NUnit, MSTest and FsCheck, and for Expecto the lists and tests of `[<Tests>]` values. `WorkbenchProposedApi.FindTestCandidatesAsync` answers `.fs` files with it, open documents by their current text, and starts no server. The build host's watcher reports F# files written outside the editor, as nothing else reads them (`FilesChangedParams.SourceFiles`).

The names are those the runners report, checked against their results: `Contoso.Tests+Inner` for a nested module, `…Module` beside a type of the same name, an Expecto test's lists joined with dots. The runners' full names can't be split back when a name has dots or parentheses of its own, so the .NET test plugin gives such a test the source's names when its full name is the same.

## Options

| Question | Options | Verdict |
|---|---|---|
| New tools | At once; offered; by themselves in the background | **By themselves** (the maintainer) |
| A missing C# project | Say it needs a build; offer it; build it | **Build it**, with a setting (the maintainer) |
| F# tests before a build | FsAutoComplete's `fsharp/testDetected`; a reader of our own; both | **Our own** (the maintainer): it needs no tools, is there at once and covers MSTest |

## Consequences

- A clone of a mixed solution opens without false errors on C# types, and with its tests listed.
- The reader works on syntax. It doesn't know attributes that derive from a framework's under a name that doesn't end in `Fact`, `Theory` or `TestMethod`, inherited tests, or Expecto names that aren't plain strings: those come after a build, as before.
- C# edits still reach F# only through a build.
- A project on F# 7 or earlier, or with older analyzers, is served less well by the new tools than by the old ones; the user guide says so.
