# Testing

Codalus IDE finds, runs and debugs **xUnit** (v2 and v3), **NUnit**, **MSTest** and **TUnit** tests, on both
test platforms: **VSTest** (the classic `Microsoft.NET.Test.Sdk` projects) and **Microsoft.Testing.Platform** (MTP:
xUnit v3, `MSTest.Sdk`, TUnit, and projects that enable it). Each project uses the platform it is set up for. Run with
Coverage measures code coverage with [Coverlet](https://github.com/coverlet-coverage/coverlet). Tests and coverage work on every .NET version from .NET Core 2.0, with the test SDK and adapter versions each one supports ([Older .NET versions](dotnet-versions.md)).
A Godot game's GDScript tests, **GdUnit4** and **GUT**, run and debug from the same Test Explorer ([Godot games' tests](#godot-games-tests)).

## The Test Explorer

Test → Test Explorer (`Ctrl+E T`). It lists every test of the solution, grouped by project, namespace and class.

- **Before any build**, tests come from your source code: methods with `[Fact]`, `[Theory]`, `[Test]`, `[TestCase]`,
  `[TestMethod]`, `[DataTestMethod]` and similar attributes. Once the solution has loaded and its packages are
  restored, C# and Visual Basic projects also show the tests a class **inherits** from a base class, tests whose attribute
  derives from a framework's **under a name of its own** (`[AvaloniaTest]`, your own `[SlowTest]`), and those inside an
  `#if` of the active configuration. An inherited test opens where the base class declares it. MSTest takes inherited tests in classes
  marked `[TestClass]`, TUnit in those marked `[InheritsTests]`, as when they run.
- **After a build**, the test runners list the tests themselves, so theory cases, data rows and generated tests appear
  too. Until then a theory or data-driven test says *cases listed after a build*. F# tests come from the
  source too, [but for a few of Expecto's](fsharp.md#tests).
- **The list follows your files**: an edit, and a file changed outside the editor (a branch switched, an agent's edit),
  show without a build.
- **Outcomes** are shown with an icon and a color: ✓ passed, ✗ failed, – skipped, ○ not run. Groups show the worst
  outcome under them. The summary above the list counts them.
- **During a run**, the list and the summary catch up with the results up to five times a second, and show the final
  state when the run ends. While the Test Explorer is closed or hidden it does no work, and it catches up when you
  show it. Editors update their test glyphs and CodeLens the same way: for their own file's tests, once they show.
- **Group by** project, namespace and class (the default), project, outcome, traits (xUnit traits, NUnit and MSTest
  categories) or duration.
- **Search** filters as you type. Plain words match test names. Fields narrow further:
  - `outcome:failed` (also `passed`, `skipped`, `notrun`, `running`)
  - `project:Calculator.Tests`
  - `trait:Category=Integration`, or just `trait:Integration`
  - `-` excludes: `-outcome:passed`. Quotes keep words together: `"Divide by zero"`.
- **Details** of the selected test appear below the list: the message, expected and actual values, the stack trace
  (click a frame to open its source), the test's output, the files it attached (pictures inline: see
  [Pictures of failed UI tests](#pictures-of-failed-ui-tests); click one to open it) and its earlier results. Long text is cut: the last 32,000 characters
  of output and the first 32,000 of a message or value, marked with **…**; **Show full output** opens all of it in a
  read-only editor tab, and **Copy Details** copies it. Each test keeps the last 1,000,000 characters of its output, with a
  line saying how many earlier ones weren't kept.
- **Output → Tests** fills while the tests run. It's cleared when a run starts with no other run going.
- **Keys**: `Enter` runs the selection, `Ctrl+Enter` debugs it, `F12` (or double-click) opens the test,
  `Left`/`Right` collapse and expand.

## Running tests

| Command | Shortcut |
|---|---|
| Run All Tests | `Ctrl+R A` |
| Debug All Tests | `Ctrl+R Ctrl+A` |
| Run Tests at Cursor (the test or class around the caret) | `Ctrl+R T` |
| Debug Tests at Cursor | `Ctrl+R Ctrl+T` |
| Repeat Last Run | `Ctrl+R L` |
| Run Failed Tests | `Ctrl+R F` |
| Run Tests That Have Not Run, Run with Coverage, Cancel | Test menu, Test Explorer toolbar |

Running builds the projects first (saving open documents, like a build). Results stream in while the tests run; the
status bar shows the totals afterwards, and the run's log is in Output → Tests. **Cancel** stops the run, and stops
test processes that don't stop by themselves after a few seconds.

**In the editor**, a glyph in the margin marks each test and test class with its last outcome. Click it to run, debug,
or run the test with coverage, or to show it in the Test Explorer. The editor's context menu has the same commands.
Test → Go to Next Failed Test opens the failing line of the next failed test.

With a coding agent connected, **Send to Agent** in the menu of a failed test, or of a class or project with failed tests, hands it the
failures with their output ([Send to Agent](ai.md#send-to-agent)). **Hand to Agent…** makes fixing them a task that an agent works on by itself, in a folder of its
own ([Handing work over](ai.md#agents-several-tasks-at-once)).
A test that several classes inherit has one glyph and one CodeLens at the base class's method, for all of them: they show a
failure in any, and running it there runs it in each.

**Debugging** a test stops at your breakpoints like any program (see [Debugging](debugging.md)); stopping the
debugger ends the run.

## Code coverage

**Run with Coverage** (Test → Run All Tests with Coverage, the coverage button in the Test Explorer, or a test glyph's
menu) runs the tests and measures which lines of your code they ran. It works for every framework and both test
platforms, and your projects don't need to reference anything: Codalus brings
[Coverlet](https://github.com/coverlet-coverage/coverlet) with it. (If an MTP project references `coverlet.mtp`, that
is used instead.) Test projects themselves and the test frameworks are not measured.

- **In the editor**, a bar in the gutter and a faint tint mark each line that can be covered: **blue** covered,
  **amber** partly covered (the line ran, but not every branch of its conditions did), **red** not covered. Hover the
  bar for the hit count and branches. After you edit a file, its colors fade, because the lines may have moved; run
  again to refresh them. Test → Toggle Coverage Coloring turns the colors off and on.
- **Coverage Results** (Test → Coverage Results, which opens by itself after a coverage run) lists assemblies,
  namespaces, classes and methods with the share of lines and branches covered. Double-click a class or method to
  open it. The search box filters by name.
- **Export** writes the results as a Cobertura XML file (Test → Export Coverage), which
  [ReportGenerator](https://github.com/danielpalme/ReportGenerator) and most CI services read. **Clear Coverage**
  removes the results and the colors.
- Each coverage run replaces the previous results. Settings → Testing → `coverage.include` and `coverage.exclude` take
  Coverlet filters such as `[MyApp.*]*` or `[*]MyApp.Generated.*`.

## Mutation testing

Coverage says which lines your tests run, not whether they would notice a mistake in them. **Mutation testing** makes
small changes to your code, one at a time (`>` becomes `>=`, `&&` becomes `||`, a statement is removed), and runs the tests
that reach each one. A change that no test fails on shows what they miss.

- **Test → Mutation Tests → Run Mutation Tests** checks the C# files you changed: since your branch left the
  repository's main branch, with uncommitted and new files too. **Run Mutation Tests on All Code** checks everything, which
  can take from minutes to hours in a large project. With a project selected in Solution Explorer, a run checks only that
  project, or what that test project tests. **Stop Mutation Tests** ends a run and keeps what it found so far.
- **[Stryker.NET](https://stryker-mutator.io/docs/stryker-net/introduction/)** (Apache-2.0) does the work. Codalus IDE
  uses the solution's own tool or the one you installed for yourself. With neither, it offers to install it as a local tool
  of the solution. A `stryker-config.json` beside the test project applies. Your source files aren't changed.
- **Mutation Results** opens with the run. It lists each project and file with its **score**, the share of the changes
  that a test noticed, and the changes that none did: a change that *survived* ran under tests that still passed, and *no
  test runs it* is code without a test. A button in the toolbar shows the noticed ones too, and the search box filters by
  name or code.
- **Select a change** to see the code before and after it and the tests that run it. `Enter` goes to the code, **Show the
  Change** opens it as a diff, and **Run These Tests** runs those tests.
- **In the editor**, a mark left of the line numbers shows each line with a change that no test noticed: a warning sign
  where a change survived, a crossed-out eye where no test runs the code, or only failing ones do. Hover it for the
  changes, and click it for the same actions. A mark goes when you edit its code, and all of them with **Clear Mutation
  Results**.
- **Tests that already fail** can't notice a change, so mutation tests need passing tests to tell you something. When some
  fail before any change is made, the window says so above the results, and the changes that only those tests run say
  *only failing tests run it*. They count as not noticed, so the score may be too low: fix the tests, then run again.

Not every change that survives is a missing test: some make no difference to what the program does.

## Continuous testing

Turn on **Test → Toggle Continuous Testing**, or the toggle on the Test Explorer's toolbar, and saving a file runs the tests its edits reach, in the background:

- **Which tests.** The C# language service follows the edited members through the solution's call graph: every method that calls them, directly or through other calls, overrides and interface implementations, up to the test methods (xUnit, NUnit and MSTest). An edit inside one test runs that test; an edit of a library method runs every test that reaches it, in every test project. Editing a type's header, attributes or base list counts as editing all of its members.
- **Edits it can't follow.** A project file, a resource, a JSON file, or the usings and namespace of a C# file run the tests of the test projects that depend on the edited project (Settings → Testing → **Continuous Testing: Edits It Can't Follow** runs every test or nothing instead).
- **When.** A run builds what it tests first, as any run does. Saves close together run once, and a later save cancels the run under way and runs again with both saves' edits. Nothing runs in an untrusted folder, while the projects load, during a build, during a test run of yours or while debugging: the save waits for it to end. Starting a run yourself stops a continuous one.
- **Results** show where every run's do: in the Test Explorer, the editor's test glyphs and CodeLens. The status bar says what continuous testing is doing, then how its last run went; its tooltip says when it ran whole test projects and why. **Repeat Last Test Run** repeats your own last run, not a continuous one.

Code reached only through reflection, dependency injection by convention, source generators or XAML bindings isn't in the call graph: a test that reaches an edit only that way doesn't run.

## Pictures of failed UI tests

An [Avalonia](avalonia.md) UI test that runs headless (`Avalonia.Headless.XUnit`) can leave a picture of each window it opened when it fails, shown with its result in the Test Explorer: the window as the test left it, at the size it had, without running the app again.

- **Turn it on** by adding the `Codalus.Testing.Avalonia` package to the test project. When such a test fails in a project without it, the details offer **Add pictures of failed tests**, which adds it.
- **What it takes.** A test that fails takes a picture of each window it opened (at most 8), or of every open window when it opened none, after the test's own code and before the window is closed. Passing tests take none. The pictures are the test's attachments (`Window 1 - <title>.png`), so a test results file and other tools see them too.
- **What it needs.** xUnit v3 with Avalonia's headless platform drawing with Skia (`UseHeadlessDrawing = false` in the test application's `AppBuilder`): with headless drawing alone there is nothing to picture, and the test says so in a warning.
- **Turn it off** for a project with `<CodalusPicturesOfFailedTests>false</CodalusPicturesOfFailedTests>`; then `[PicturesOfFailedTests]` on a class or a test method turns it on for those alone.

Any test framework's attachments show the same way: xUnit v3's `TestContext.Current.AddAttachment`, MSTest's `TestContext.AddResultFile` and NUnit's `TestContext.AddTestAttachment`.

## Settings

Settings → Testing:

| Setting | What it does |
|---|---|
| `testing.platform` | VSTest or Microsoft.Testing.Platform, for projects that support both (`auto`: what the project enables). |
| `testing.runSettingsFile` | A `.runsettings` file for VSTest projects, relative to the solution folder. MTP projects read their own `testconfig.json`. |
| `testing.targetFramework` | The framework to test in multi-targeted projects (empty: all of them; each framework's results are shown under the test). |
| `testing.architecture` | The process architecture of VSTest test hosts. |
| `testing.parallel` | Run test projects in parallel. |
| `testing.environment` | Environment variables for test processes, as `NAME=value`. |
| `testing.discoverAfterBuild` | After a build, ask the runners for the tests (default: on). |
| `testing.runAfterBuild` | After a build, run the tests of the projects it built. |
| `testing.historyLength` | How many earlier results to keep per test. |
| `testing.showExplorerOnRun` | Open the Test Explorer when a run starts. |
| `testing.continuous` | [Continuous testing](#continuous-testing): saving a C# file runs the tests its edits reach (default: off). |
| `testing.continuousUnboundedEdits` | What continuous testing runs for an edit the call graph can't follow: the tests of the test projects that depend on the edited project (`projectTests`, the default), `all` or `skip`. |

## Playlists

A playlist is a saved set of tests: pick it in the Test Explorer's playlist box to see and run only those.

- **Create**: select tests, right-click → Add to Playlist… (or Test → New Playlist…).
- **Import** a classic IDE `.playlist` file with Test → Import Test Playlist (.playlist)….
- Playlists are saved as JSON in `.codalus/playlists/` next to the solution, with paths relative to it, so you can
  commit and share them. Add `.codalus/` to `.gitignore` if you don't want to.

## Test results files (TRX)

- **Export**: Test → Export Test Results (TRX)… writes the results shown in the Test Explorer, in the format
  `dotnet test --logger trx` writes.
- **Import**: Test → Import Test Results (TRX)… shows a results file (from CI, for example) on the matching tests.
  Tests are matched by name; the notification says how many matched.
- **A test's files** go both ways: an exported file lists each test's attachments (the pictures of a failed UI test,
  for example) as its result files, and an imported one shows a test's result files with its result, when they are
  still where the file says (next to it, in `dotnet test`'s `<run>/In/<execution id>` folders).

## Running tests in another environment

A `testenvironments.json` next to the solution (or in a folder above it, up to the repository's root) lists other places to run the tests: a WSL distribution, a Docker image, or a machine over SSH. It's the format other IDEs read:

```json
{
  "version": "1",
  "environments": [
    { "name": "Ubuntu", "type": "wsl", "wslDistribution": "Ubuntu" },
    { "name": ".NET SDK image", "type": "docker", "dockerImage": "mcr.microsoft.com/dotnet/sdk:10.0" },
    { "name": "Build server", "type": "ssh", "remoteUri": "ssh://me@buildbox:22" }
  ]
}
```

The Test Explorer's toolbar then has a **target environment** list: **Local** and the environments. With an environment picked, running tests works like this:
1. The test projects are built here.
2. Their output runs there with `dotnet test <assembly>`, filtered to the tests you picked.
3. The results come back onto the tree, and the run shows in the history under the environment's name.
4. The **Tests** output channel shows what ran there.

Each type of environment:
- **WSL** runs the output through `/mnt/<drive>/`. Windows only.
- **Docker** starts a container from the image (or builds `dockerFile`, relative to the solution) with your docker or podman. It mounts the solution's folder at `/workspaces/<folder>` and keeps the container for the next run. The project outputs must be under the solution's folder.
- **SSH** copies each project's output to `~/.codalus-tests/` there, with your own `ssh` and its keys or agent.

The environment needs the .NET SDK (`dotnet test`) and the runtime of the test projects' framework; `~/.dotnet` is used when it's there. Debugging and coverage run locally only, and Run Failed Tests, Run Tests That Have Not Run and Repeat Last Run run locally too.

## Godot games' tests

A [Godot game](godot.md)'s GDScript tests show in the Test Explorer under the game's name, as soon as its folder opens:
the suites of [GdUnit4](https://github.com/godot-gdunit-labs/gdUnit4) (scripts that extend `GdUnitTestSuite`) and of
[GUT](https://github.com/bitwes/Gut) (scripts that extend `GutTest`, or `res://addons/gut/test.gd`), with each `test_`
function as a test. They're found in the source, so a saved script's new or renamed tests show at once, without Godot.
Each suite carries a **Framework** trait (`trait:GUT`).

**Running** them saves your documents, builds the game's C# project when it has one, and starts Godot headless with the
framework's own runner (GdUnit4's `GdUnitCmdTool.gd`, GUT's `gut_cmdln.gd`), once per framework, the picked suites and
tests only. Godot's output fills Output → Tests, and the JUnit XML the runner writes gives each test its outcome, its
time and, for a failure, the runner's message and the line it failed at. A parameterized GdUnit4 test is one test: it
fails when one of its cases does, and its message names the case.

**Debugging** them (Debug All Tests, `Ctrl+R Ctrl+A`, or a test's Debug) runs the same runner under GDScript's debugger
([Debugging GDScript](godot.md#debugging-gdscript)): your breakpoints in tests and in the game's scripts stop there,
with the C# debugger joined in a C# game.

The framework is the game's own, in its `addons` folder, as Godot's editor installs it: Codalus doesn't download one. A
suite whose framework isn't there is marked with a warning that says so, and its tests show the same message when run.
GdUnit4's C# tests are .NET tests: they run through the test platform, as above.

## Create Unit Tests

Right-click a class or method → **Create Unit Tests…** (also in the Test menu). Pick a test project; Codalus writes
`<Class>Tests.cs` there with a test per public method (or just the method under the cursor), in the project's
framework, adds a reference to the code's project if needed, and opens the file. Each test is an Arrange, Act, Assert
stub that fails until you write it.

## Snapshot testing: Codalus as a diff tool

`codalus diff <left> <right>` shows two files side by side, in the running window if there is one. To use it for
[Verify](https://github.com/VerifyTests/Verify) snapshots, register it once in your test project with DiffEngine's
custom-tool API (shown for DiffEngine 15; check its documentation for your version):

```csharp
DiffTools.AddTool(
    name: "Codalus IDE",
    autoRefresh: true,
    isMdi: false,
    supportsText: true,
    requiresTarget: true,
    launchArguments: new(
        Left: (temp, target) => $"diff \"{target}\" \"{temp}\"",
        Right: (temp, target) => $"diff \"{temp}\" \"{target}\""),
    exePath: @"C:\Program Files\Codalus IDE\codalus.exe", // where codalus is installed
    binaryExtensions: []);
```

## Known limitations

- .NET Framework test projects run and debug on Windows only ([.NET Framework](net-framework.md#tests)), without code coverage.
- Tests that run in child processes they start themselves can't be debugged.
- Debugging a test has no [Step Back](debugging.md#step-back): the debugger attaches to the test host, and only programs it starts are recorded.
- Tests in other environments run but can't be debugged or covered there yet.
- [Pictures of failed UI tests](#pictures-of-failed-ui-tests) are taken for Avalonia's headless tests under xUnit v3 only; WPF, Windows Forms, .NET MAUI and browser tests have none.
- [Godot games' tests](#godot-games-tests) have no code coverage and no continuous testing, and list a parameterized GdUnit4 test's cases as one test.
- [Continuous testing](#continuous-testing) runs on save, not as you type; it finds tests through C# code only (an F# or Visual Basic edit runs its dependents' tests), doesn't run tests in other environments, and doesn't mark the tests an edit made stale before they run again.
- [Mutation testing](#mutation-testing) changes C# code only, needs a test project that references the project it tests, and tells what you changed only in a Git repository. On Windows on Arm, tests that don't use Microsoft.Testing.Platform also need the x64 .NET runtime of their version, as Stryker.NET runs them as x64 there.
