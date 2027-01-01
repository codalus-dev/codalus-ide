# 0164. Mutation testing with Stryker.NET

- **Status:** accepted (D74, settled by the maintainer 2026-12-30: your changes by default, the whole project on request; a window of its own and marks in the editor)
- **Date:** 2026-12-30
- **Deciders:** maintainer
- **Builds on:** ADR 0010 (the Test Explorer), ADR 0004 (trusted folders)

## Context

Coverage says which lines the tests run, not whether they would notice a change to them. Mutation testing changes the code a little at a time (`>` to `>=`, a statement removed) and runs the tests: a change that no test fails on shows what they miss. For .NET, the tool that does this is Stryker.NET (Apache-2.0), a .NET tool with no window of its own but an HTML report.

## Decision

**Stryker.NET, the user's tool.** The IDE runs it, one process for each test project and project it tests, one after the other, cancellable, and reads its JSON report. It uses the solution's local tool, else the user's global one, else it offers to install it as a local tool, as for `dotnet ef`. An engine of our own would have to redo the hard part (which changes compile, which tests reach them) for no gain. It runs in trusted folders only, since it builds and runs the tests.

**Your changes by default, all code on request.** A run on a whole project takes minutes to hours. *Run Mutation Tests* checks the files changed since the branch's work began, uncommitted and new ones too. That point is the newest commit shared with the remote's default branch, `develop`, `main` or `master`, given to the tool as a commit rather than a branch name, since a branch moves and has others' changes. Test projects whose own code and whose project's code didn't change aren't started at all: the tool would build each one to find nothing to check. *Run Mutation Tests on All Code* is beside it, and offered when nothing changed.

**Several test projects, one result.** When two test projects test the same project, a change counts as noticed when either notices it, with the tests of both.

**A window for the results.** *Mutation Results* lists projects, files and the changes no test noticed (or all of them), each with its code before and after, the change as a diff, and the tests that run the code, which can be run from there.

**Marks in the editor.** A margin marks the lines with a change that no test noticed, with the same actions. A mark is placed only where the file still has the code the run changed, moves with the edits around it, and goes once that code is edited: no mark says something about code it wasn't tested with. They aren't in the Error List, since a survivor isn't always a problem to fix.

**No files left behind.** The report goes to a temporary folder of the run's, not the project's `StrykerOutput`, and the tool changes no source file.

## Consequences

- C# only: Stryker.NET changes no F# or Visual Basic code.
- A score under the project's own threshold isn't a failed run: the report is what counts, not the exit code.
- Tests that fail before any change are said with the results, and so is each change that only they run: nothing can notice it. The score stays Stryker.NET's. Their number is only in its log, and so are those changes in a run on what changed, so both are read from there.
- A project that the tool can't build is named with its error, and the others still run.
- The results are of the code as it was: a diff of a change whose code was edited since says so instead of guessing.

## Alternatives

- **Everything by default**: a first run that takes an hour teaches people not to run it.
- **While you type**, as live test runs do: a run costs a build and many test runs, too much to compete with the user's own build.
- **Stryker's HTML report in a browser tab**: nothing to go to, no diff in the editor and no tests to run from it.
