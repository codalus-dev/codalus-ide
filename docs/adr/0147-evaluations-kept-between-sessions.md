# 0147. A solution opened again shows its projects as evaluated last, then evaluates them

- **Status:** accepted (2026-12-22; the maintainer's choice, "Build it", of the three ways to open a large solution faster that the performance review put to them; held for 1.6 by the maintainer the same day and merged after the 1.5 cut)
- **Date:** 2026-12-22
- **Deciders:** maintainer
- **Builds on:** ADR 0004 (MSBuild in the build host, for trusted folders), M34b's design-time build cache, ADR 0049 (the language state between sessions), ADR 0070 (per-solution state in `.codalus/state/`)

## Context

M34b and M34c made a solution opened again cheap for everything but MSBuild's evaluation: the design-time builds come from a cache in each project's `obj`, and the C# service keeps its diagnostics and reference assemblies. What was left is the evaluation of every project, about 50 ms each, which everything else waits for: the Solution Explorer's files, the cache lookups (their key is the evaluation's fingerprint) and the C# service's load.

The performance review of 2026-12-22 measured generated solutions on a 4-processor Linux machine (local numbers: they decide no budget). Opened again, 50 projects had their projects after 1.7 s and C# ready after 2.8 s; 300 projects after 5.6 s and 12.1 s (with the evaluations on every processor, from the same review); 1,000 projects after about 20 s and 33 s. Nearly all of the time to the projects is evaluation, and it grows with their number.

MSBuild has no evaluation that can be trusted without running it: an evaluation reads the project file and its imports, but also the folder (globs), the environment, and files whose absence it relies on (a `Directory.Build.props` that isn't there). The files' dates say when the first two changed, and nothing says the rest.

## Options

1. **Leave it**: the evaluation is the truth, and it takes what it takes.
2. **Keep the evaluations and trust them while the files' dates match**: no evaluation at all for an unchanged solution. A source file added or deleted outside the IDE (a pull, a branch switch) would stay unseen until something else changed.
3. **Keep the evaluations, show them at once, and evaluate everything anyway**: the solution is there as it was a moment after it opens, and what differs is corrected seconds later. The processor time is the same as before; what changes is when the user and the C# service have the projects.

## Decision

Option 3.

**What is kept** (`EvaluationCache`). For each loaded project, what its evaluation gave the build host (`EvaluatedProject`: the project model the shell is sent, its imports, the assets file and its date, the fingerprint, the `obj` folder, what a non-SDK-style project restores), with:
- who wrote it: the build host's and the protocol's module version ids and the SDK folder MSBuild was loaded from. Another build of the IDE or another SDK reads none of it;
- the project's configuration and platform;
- every file the fingerprint stamped (the project file, its imports, the assets file, a non-SDK-style project's `packages.config` and hint paths), each with its size and date, or "missing".

A project that failed to load, or was evaluated with an import MSBuild had read before it changed on disk, isn't kept, and its file is deleted. A file is written only when the project's model or fingerprint differs from what was there, through a temporary file and a rename.

**Where.** `.codalus/state/<solution>/evaluation/<configuration>-<hash>/<project>-<hash of its path>.json`: the solution's own state folder (ADR 0070), one folder per solution configuration, one file per project. Not in `obj`, where the design-time build cache is: a project's `obj` folder is known only once it is evaluated. This amends ADR 0070's "opening a solution writes nothing": opening a *trusted* solution writes these files once its projects are evaluated, as it has written the Code Search index there since ADR 0078 (and into `obj`: restore, the design-time build cache). A folder that can't be written keeps nothing, with a line in the build host's log; there is no fallback in the user's folder, as for the unloaded projects. The paths in the files are absolute, so a solution moved or copied starts without them. After an evaluation of every project, the files of projects the solution no longer has are deleted.

**Opening** (`SolutionSession.ShowKeptEvaluationsAsync`), when the solution is trusted, on open, on Trust, and on a switch of configuration. Before anything is evaluated, each project's file is read, and stands when it is this host's, for the configuration the solution maps the project to now, and every stamped file is as it was (each file asked once for all projects: they import the same SDK files). Projects that need no MSBuild (unloaded ones, those read from their XML, missing files) are read then too.
- **Every project stands**: each is sent to the shell (`project/evaluated`), then `solution/evaluationProgress` completed with `kept`: the solution is loaded. The design-time build cache is asked for their compiler inputs with the kept fingerprints; what it has is sent, and nothing is built from an evaluation that may be an older one. Then every project is evaluated as on any open: the **check**. Its progress carries `checking` and doesn't unload the solution in the shell's eyes; a project whose model differs is sent again, and one whose fingerprint differs, with the projects that reference it, gets its design-time build. Projects the design-time build cache had nothing for build then too, and until then the design-time builds aren't reported as done, so the C# service doesn't report errors that missing projects would make false.
- **Some don't** (a project file edited, a package restored, an `obj` folder deleted, a new version of the IDE): those that stand are shown, and the solution loads as without the cache: by evaluating, with "Loading projects". A project whose own files changed is never shown as it was.

**The check takes half the processors** (`ChecksAtATime`). The shell's views and the C# service's load start as soon as the projects are there, and need the rest: on four processors and 300 projects, with the check on all four the projects were in the window after 1.7 to 2.4 s and C# was ready after 8.0 to 9.2 s; on two, after 0.5 to 0.6 s and 6.7 to 7.0 s, the check done after about 8 s; on one, 0.6 s and 6.2 to 6.4 s, the check done after about 11 s.

**The shell** shows the check as a task in the status bar, "Checking projects" ("Checking project 29 of 96: …"), where a first open says "Loading projects". `SolutionService.CheckProgress` is the check's progress; `Progress` stays completed during it. Nothing else in the shell knows of the cache: a corrected project arrives as any changed project does.

**Edits wait for the check.** The check holds the session's evaluation lock, as every evaluation does, so an edit of a project (a file added, a property changed, a package installed) made in its first seconds runs after it, on the project as it is.

**On by default; `CODALUS_EVALUATION_CACHE=0` turns it off**, as the other two caches have their switch. There is no setting: nothing about it is a preference.

## Consequences

- The 300-project solution opened again (4 processors, the published app, six opens with the kept evaluations and six with `CODALUS_EVALUATION_CACHE=0`, in turn): its projects are in the window after 0.6 to 0.7 s (median 0.7) instead of 5.3 to 7.3 s (5.9), and C# is ready after 7.1 to 10.2 s (8.5) instead of 11.1 to 13.6 s (12.1). The build host shows the 300 projects in about 60 ms; its files take 9 MB. With 1,000 projects (two opens each): the projects after 2.2 and 2.6 s instead of 15 and 18 s, C# ready after 18 and 21 s instead of 27 and 32 s, 32 MB of files. With 50: the projects after 0.5 s instead of 1.0 to 1.2 s, C# ready after 1.8 s instead of 2.0 to 2.1 s.
- For the seconds the check takes, the Solution Explorer and the C# service can show what the last session saw: a source file added outside the IDE appears when its project is checked, a deleted one goes then. Running or building in those seconds builds what is on disk (MSBuild evaluates for itself); what the shell knows of a project (its output type, its frameworks) is the last session's until its check.
- What the files' dates don't say (an environment variable, a `Directory.Build.props` that appeared above the solution, another SDK chosen by a `global.json` outside the stamped files) is shown as it was and corrected by the check, never trusted.
- A change of a project's model with the same fingerprint (an environment variable) rewrites its file, so the next session starts from it.
- The benchmarks' warm opens (`open-solution-*`) now measure this path: `warm_solution_loaded_ms` is when the kept projects are shown, `warm_solution_kept` says they were, and `warm_solution_checked_ms` when the check ended. The processor time of the open includes the check.
- Not done: skipping the check for projects whose folders didn't change (the folder's date doesn't say what a glob three levels down would find), and showing a project whose files changed "as it was" (its compiler inputs would be for another project file).
