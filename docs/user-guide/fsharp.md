# F#

Codalus IDE edits F# with [FsAutoComplete](https://github.com/ionide/FsAutoComplete), the language server Ionide uses, and formats it with [Fantomas](https://fsprojects.github.io/fantomas/). A solution can mix F# and C# projects.

## Installing the F# language service

The first time an F# file opens, Codalus IDE offers to install FsAutoComplete and Fantomas. It installs them once, into its cache folder, with `dotnet tool install`, so your NuGet sources and proxy apply. They take about 100 MB, and need the .NET 10 SDK or later; your projects can still target older .NET versions.
- **Settings:** **F# Language Service** (Tools → Options → F#, `fsharp.languageService`) asks first (`ask`), installs without asking (`install`), or doesn't use them (`off`, which also stops the ones that are installed).
- **Updates:** when a new version of Codalus IDE brings newer ones, they're installed in the background the next time an F# file opens, and the ones you have work until then. Without the .NET 10 SDK, or when the update can't be downloaded, you keep the ones you have; the **Language Service** output says so.
- **Installing later:** you can also install from the command palette (**Install the F# Language Service**) or Tools → Workloads and Components….

FsAutoComplete loads the projects with MSBuild, so it runs only in trusted folders.

## Editing

`.fs`, `.fsi` and `.fsx` files get:
- **Completion,** including types and modules of namespaces that aren't opened yet (it adds the `open`). Setting: **Complete Unopened Namespaces**.
- **Quick Info,** with the signature and the XML documentation, and **signature help**.
- **Errors and warnings as you type,** and FSharpLint's suggestions (setting: **Linter**).
- **Hints:** unused `open`s and declarations, and names that can be simplified.
- **Semantic coloring.**
- **Navigation:** Go to Definition, Find All References, rename, the outline and folding. In a file that declares types, the navigation bar above the editor lists its modules too, each with its functions, and the Document Outline nests functions and members under their module or type.
- **Quick fixes** (`Ctrl+.`): adding missing match cases, record fields and interface members, and many more.
- **Inlay hints** for inferred types and parameter names (setting: **Inlay Hints**).
- **CodeLens:** each function's signature, and the number of references (settings: **Signature CodeLens**, **References CodeLens**). Their rows are there from the moment a file opens, empty until FsAutoComplete fills them in, so the code doesn't move down.
- **Formatting:** Format Document with Fantomas, which reads the formatting settings from `.editorconfig` (`fsharp_*`, `max_line_length`, `indent_size`). A Fantomas the project has as a local tool (`dotnet tool install fantomas`), or that you've installed as a global tool, is used instead of Codalus IDE's.

**References to C# projects:** FsAutoComplete compiles only F#, so it reads a C# project an F# project references from its built assembly. When that assembly isn't there, as after a fresh clone, Codalus IDE builds the C# (or Visual Basic) project in the background, once while the solution is open and only in trusted folders, and the F# language service starts again to read it. If it doesn't build, its errors are in the Error List and its types stay not defined until it does. After you change the C# code, build it for F# to see the change. Setting: **Build Missing References** (`fsharp.buildReferences`).

**Older F#:** the language service supports F# 8 and later. A project that sets an earlier `LangVersion` can show errors or miss some features in the editor; it still builds and runs.

## Compile order

In F#, a file can only use what the files before it define, so the order of an F# project's files matters. Solution Explorer shows an F# project's files in that order: the compile order, as the project file lists them.
- A folder sits where its first file is.
- A signature file (`Shapes.fsi`) is shown under its implementation (`Shapes.fs`), and moves with it.

To change the order, right-click a file:

| Command | Shortcut | What it does |
|---|---|---|
| **Move Up** | `Alt+Up` | The file moves one place up within its folder. |
| **Move Down** | `Alt+Down` | The file moves one place down within its folder. |
| **Add → Add Above…** | | Add New Item, with the new file placed before the selected one. |
| **Add → Add Below…** | | Add New Item, with the new file placed after the selected one. |

A file added any other way goes last, or, in a program, before the last file, which holds the entry point.

## Projects

- **Add New Item** offers F#'s Source File (a module), Class, Interface, Record, Signature File and Script File.
- **Properties** (`Alt+Enter` on the project): the Application page has F#'s settings:
  - Nullable (F# 9's nullness checking);
  - the F# language version;
  - warnings to turn on (`WarnOn`);
  - other compiler flags (`OtherFlags`).

  The Build page has **Tail calls**.
- **New Project** lists the F# templates as their own rows (F# their first tag); the **F#** language filter shows them alone ([New projects and solutions](solutions.md#new-projects-and-solutions)).

## F# Interactive

F# Interactive runs F# code as you send it, in a terminal of the integrated terminal named **F# Interactive** (`dotnet fsi`). It shows the value of each definition: `val squares: int list = [1; 4; 9]`.

| Command | Where | What it sends |
|---|---|---|
| **Send to F# Interactive** | `Ctrl+E, Ctrl+E` in an F# file; the editor's context menu | The selection, or the current line |
| **Send Line to F# Interactive** | `Alt+'`; the editor's context menu | The current line |
| **Send File to F# Interactive** | Command palette | A saved script with `#load`; any other file's text |
| **Send References to F# Interactive** | A project's context menu in Solution Explorer | Builds the project, then adds it and its references with `#r`, so its types can be used |
| **Reset F# Interactive** | Command palette | Starts it again: everything defined is gone |
| **F# Interactive** | View → Other Windows | Shows it, starting it if needed |

- **Errors** name the file and line the code came from: each submission carries a line directive.
- **Typing** directly into the terminal also works. End a submission with `;;`.
- **Options:** **F# Interactive Options** (`fsharp.fsiExtraParameters`) adds options to `dotnet fsi`, such as `--langversion:preview`.

## Scripts

`.fsx` files are checked like project files:
- `#load "Helpers.fsx"` makes what the loaded script defines known.
- `#r "nuget: Newtonsoft.Json, 13.0.3"` restores the package and makes its types known.

**Run Script**, in the editor's context menu of a script, runs the saved script with `dotnet fsi` in a terminal of its own.

## Type providers

Type providers work as you type: FsAutoComplete runs the provider (once the project's packages are restored; when a restore finishes after the language service loaded the project, it starts again to pick the packages up), so the types and members it provides (FSharp.Data's `JsonProvider`, for example) complete and show in Quick Info. A type provider is code that runs while you edit, which is why the F# language service runs only in trusted folders.

## Analyzers

F# analyzers (built with [FSharp.Analyzers.SDK](https://github.com/ionide/FSharp.Analyzers.SDK)) report their findings as you type when **F# Analyzers** (`fsharp.analyzers`) is on. They're loaded from the folders in **F# Analyzers Path** (`fsharp.analyzersPath`, relative to the solution's folder; `packages/analyzers` and `analyzers` by default). Like type providers, they run only in trusted folders. FsAutoComplete loads only analyzers built with version 0.43 of FSharp.Analyzers.SDK: update a package built with another one.

## Tests

The Test Explorer runs F# tests of xUnit, NUnit, MSTest and [Expecto](https://github.com/haf/expecto). Expecto needs its test adapter in the project (`YoloDev.Expecto.TestSdk` with `Microsoft.NET.Test.Sdk`).
- **When they appear:** as soon as the solution opens, without a build and without the F# language service, with their run icons in the editor. The list follows your edits, and files changed outside the editor.
- **Names:** an Expecto test list shows as a class, and each test in it as a method.
- **After a build only:** a theory's cases, tests inherited from a base class, tests whose attribute is your own under an unrelated name, and the Expecto tests whose names aren't written out in the code: one in no `testList`, a name that is computed or interpolated, a list made with `testLabel`, `testParam` or `testFixture`, and one put together from other values.

## Debugging

F# programs debug like C# ones: breakpoints in `.fs` files, stepping, the call stack, locals and data tips.

**Values look like F#.** A list shows as `[1; 2; 3]`, an option as `Some "gift"` or `None`, a record as `{ Name = "Tea"; Price = 4 }`, a union as its case with its fields (`Boxed (2, 3)`), and a tuple as `("tea", 3)`. Long ones are cut: expand the value for the rest.

**Expressions are F#** (from 1.9), in Watch, QuickWatch, the Debug Console, breakpoint conditions and logpoints:
- Names, members, indexers, comparisons, arithmetic and `not` are read at once: `shapes.Head`, `items.[1].Price`, `count = 3 && name <> "tea"`.
- Everything else is compiled with the F# compiler and run in your program: `items |> List.filter (fun i -> i.Price > 10.0)`, `match note with Some n -> n.Length | None -> 0`, your own functions, and the private values and functions of the file's modules. The first time takes about a second, and the same expression at the same place is compiled once.
- In the Debug Console, `count <- 5` changes a variable.
- C#'s `==`, `!=` and `!` still work, so conditions you saved in an earlier version do.

What to know:
- Compiling uses the .NET SDK on the machine where the program runs. Without one there (some containers and remote machines), the names, members and operators still work.
- Data tips don't compile: hover over a name or a member. Neither do a snapshot point's expressions.
- Inside a lambda or a local function, only the variables it uses are there, as in the program itself.
- Remote Macs with Apple silicon are debugged by netcoredbg, which reads expressions as C#: `==` for `=`, `!=` for `<>`, and no functions or pipelines.
