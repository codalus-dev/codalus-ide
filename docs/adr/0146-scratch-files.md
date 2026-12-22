# 0146. Scratch files

- **Status:** accepted (2026-12-22; the maintainer's answers, D78: per user, in the user data folder; C#, SQL and HTTP scratches run, the others edit only; `Ctrl+Alt+Shift+Insert`)
- **Date:** 2026-12-22
- **Deciders:** maintainer
- **Builds on:** ADR 0004 (MSBuild in the build host, for trusted folders), the language host's Miscellaneous Files, the data host's query editors, the `.http` editor

## Context

Trying a snippet, a JSON payload, a query or a request means a file in the repository (which then shows in Git) or another editor. C# Interactive (M10) runs code but keeps no file, and a loose `.cs` file opened alone gets only Miscellaneous Files' editing: no packages, no run. Other IDEs keep *scratch files* for this, outside every project.

Since .NET 10 the SDK runs a C# file on its own (`dotnet run app.cs`), a *file-based app*: top-level statements with `#:package`, `#:sdk`, `#:property` and `#:project` directives. The SDK makes a virtual project for it (`app.cs.csproj` beside the file, never written), restores it and builds into a folder of its own (`dotnet/runfile/<name>-<hash>` under the user's local data).

## Decision

**Where they live** (D78 (1), (3)): a scratch is a file in `<user data>/scratches`, the same for every solution and with none open; nothing is written into a solution or repository. A new one is `scratch.<ext>`, then `scratch_1.<ext>` and on (`FileMode.CreateNew`, so two windows never take the same name). The folder also holds `.scratches.json` (what's kept per scratch: a SQL scratch's connection and database) and empty `Directory.Build.props`, `Directory.Build.targets` and `Directory.Packages.props`, which stop MSBuild's search for those files in the folders above: a user data folder inside a repository (a development build's `--user-data-dir .work/user-data`) gave every C# scratch that repository's central package management, and `#:package` failed with NU1008. Dot files and those three aren't scratches.

**Solution Explorer** shows a **Scratches** node after the solution's rows, and on its own under the "No solution is open" message, open by itself then, and whenever a scratch is made. Its rows use Solution Explorer's own Rename and Delete (`F2`, `Delete`), Copy Full Path and Reveal; Delete asks, with Cancel the default, and says the file isn't moved to the trash (Solution Explorer's Delete of a project file is). **Copy to Project…** writes the scratch's text as a new file in a project of the open solution, through the same path as Add → New Item.

**C# scratches are file-based apps** (D78 (2)). The project the language host gets for one is the SDK's own: `dotnet build <file>` as a design-time build (`DesignTimeBuild`, `SkipCompilerExecution`, `ProvideCommandLineArgs`, `-t:Compile`, and `NonExistentFile` so CoreCompile gives its command line even when the last build is up to date), with `-getItem:CscCommandLineArgs` and `-getProperty:TargetFramework;TargetPath` for MSBuild's JSON answer. One process of the user's `dotnet` per load, in the scratch's folder, cancellable, as for any CLI the IDE runs; it also restores the packages. The compiler command line becomes a standalone project of the language service (`LanguageService.SetStandaloneProject`), named as the SDK names it, `<file>.csproj`: it is sent with the solution's projects, the file moves out of Miscellaneous Files into it, and it goes when the file closes, is renamed or deleted. A save that changes the `#:` or `#!` lines loads it again; other edits are the language host's as in any project. Scratches aren't in a solution, so the trust prompt (ADR 0004) isn't asked for the folder: the IDE runs the user's `dotnet` on the user's own file, as `dotnet run` would be typed.

**Running** a C# scratch is `dotnet run <file>` in the Terminal (Run Scratch, and `Ctrl+F5` when no solution is open and the active editor is a C# scratch). **Debugging** is `dotnet build <file>`, then the design-time build's `TargetPath`, launched under the Codalus debugger as a program, with the scratches folder as the working folder (Debug Scratch, and `F5` under the same condition). With a solution open, `F5` and `Ctrl+F5` stay the startup project's; the scratch's own commands are on the editor's and Solution Explorer's context menus and in the palette.

**SQL scratches** are query editors as any `.sql` file is: the connection picked for one is kept in `.scratches.json` and given back when it opens. **HTTP scratches** are `.http` files and send as they do. Every other language edits only, with what the editor has for it.

**The key** (D78 (4)): New Scratch File is `Ctrl+Alt+Shift+Insert` (`primary`, so ⌘ on macOS), free in every keyboard scheme, near the classic IDE's Add New Item keys. It's also File → New → Scratch File… and the palette.

## Consequences

- A scratch works the same in every solution and with none open, and never shows in Git; it isn't shared, synced or backed up with a repository.
- A C# scratch's first load restores its packages (seconds, or minutes for new packages on a slow connection; the status bar says it's loading) and needs the .NET 10 SDK or later on the `dotnet` the IDE finds; a failure is a notification with the SDK's errors in the Scratches output.
- The file-based app's directives follow the SDK's releases: the IDE reads only the SDK's answer, not the directives, so new directives work as the SDK adds them.
- Not yet: the start window's recent list of scratches (the roadmap's scope; a `TODO(issue)`), scratches in a remote window (New Scratch File is off there), and the Error List's Project column for a scratch's diagnostics.
