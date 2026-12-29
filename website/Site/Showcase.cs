namespace Codalus.Website.Site;

/// <summary>
/// One major feature of a release, shown with its picture: from the smoke test, or a still of the video that a story of
/// <c>eng/showcase/</c> records and that plays over it, each listed in <c>website/screenshots.txt</c>; what it does, and its
/// guide page. The points, the note and how to try it take <c>**bold**</c> and <c>`code`</c> (<see cref="RichText"/>).
/// </summary>
/// <param name="Key">The feature's id on a page (its tab and its section): lower-case letters and dashes.</param>
/// <param name="Tag">A word or two for the home page's tab, beside the title (the menu or window it's in).</param>
/// <param name="Picture">The picture's file in <c>wwwroot/assets/screenshots</c>.</param>
/// <param name="Summary">One sentence: what it does for you.</param>
/// <param name="Points">A few lines: what it shows and how you use it.</param>
/// <param name="Guide">Its guide page, relative to the site (<c>docs/debugging/#step-back</c>).</param>
/// <param name="Video">The looping video's file, beside the picture, or none.</param>
/// <param name="Try">Where it is in the IDE, for the What's new page.</param>
/// <param name="Note">What the video doesn't show as it is: a stand-in, a wait that's sped up or left out.</param>
internal sealed record ShowcaseFeature(
    string Key, string Title, string Tag, string Picture, string Alt, string Summary, string[] Points, string Guide, string? Video = null,
    string? Try = null, string? Note = null)
{
    public string PictureUrl => "assets/screenshots/" + Picture;

    public string? VideoUrl => Video is null ? null : "assets/screenshots/" + Video;
}

/// <summary>What a release made faster, as a chart on the What's new page: the changelog's own measurements.</summary>
/// <param name="Note">How it was measured.</param>
internal sealed record ShowcaseTimings(string Key, string Title, ShowcaseTiming[] Rows, string[] Points, string Guide, string Try, string Note);

/// <summary>One measurement, in seconds, before the release and with it.</summary>
internal sealed record ShowcaseTiming(string What, double Before, double After);

/// <summary>Some of a release's smaller changes, under a heading: the changelog below them has them all.</summary>
internal sealed record ShowcaseGroup(string Title, string[] Points);

/// <summary>A minor release's showcase: its major features, for the version it names (<c>1.4</c>).</summary>
internal sealed record ReleaseShowcase(string Version, IReadOnlyList<ShowcaseFeature> Features)
{
    public ShowcaseTimings? Timings { get; init; }

    public IReadOnlyList<ShowcaseGroup> Smaller { get; init; } = [];
}

/// <summary>
/// Each minor release's major new features, with a picture or a video each (docs/release/releasing.md, "Before"): the
/// What's new page shows them above the release notes, the home page in its <b>New in X.Y</b> spotlight in place of the
/// changelog's first entries, and the Features page in its <b>New in X.Y</b> section. A patch release shows its minor
/// release's (1.4.1 shows 1.4.0's), so the pages keep them until the next minor release is out.
/// </summary>
internal static class Showcases
{
    /// <summary>The showcase of a stable release's minor version, or <see langword="null"/> when it has none.</summary>
    public static ReleaseShowcase? For(string? version)
    {
        if (version is null || version.Split('.') is not [var major, var minor, ..])
        {
            return null;
        }

        var name = $"{major}.{minor}";
        return s_releases.TryGetValue(name + ".0", out var features)
            ? new ReleaseShowcase(name, features)
            {
                Timings = s_timings.GetValueOrDefault(name + ".0"),
                Smaller = s_smaller.GetValueOrDefault(name + ".0") ?? [],
            }
            : null;
    }

    /// <summary>The releases with a showcase, by their <c>X.Y.0</c> version: each from 1.0.0 on has one.</summary>
    internal static IReadOnlyDictionary<string, ShowcaseFeature[]> Releases => s_releases;

    private static readonly Dictionary<string, ShowcaseFeature[]> s_releases = new(StringComparer.Ordinal)
    {
        ["1.8.0"] =
        [
            new("agent-tasks", "Agents, side by side", "View menu", "agent-tasks.jpg",
                "The Agents window with two tasks, one ready and one working: the ready one's console, the two files it changed, and the diff of Cart.cs in the editor",
                "Give agents several tasks at once, and go on with your own work.",
                ["Each task has a Git worktree and a branch of its own, so nobody edits over anybody",
                 "See which agent works, waits for you or is ready, with its console and its changes",
                 "Merge a finished task as one commit, open a pull request or discard it"],
                "docs/ai/#agents-several-tasks-at-once", "agent-tasks.mp4",
                "View → Agents, then New Task.",
                "The agent's command line is a script here, so no model answers. Its edits, the diff and the merge are real."),
            new("hand-to-agent", "Hand to Agent", "A row's menu", "hand-to-agent.jpg",
                "The Agents window's New Task with two TODO comments of Cart.cs, one of them open as a prompt to edit, and the button Start 2 Tasks",
                "Make tasks for agents of the work your IDE already lists.",
                ["TODO comments, failed tests, and GitHub, GitLab and Azure DevOps issues, one or several at once",
                 "Read and edit each prompt first: nothing starts by itself",
                 "Each merge suggests the TODO, the test or the issue as its message"],
                "docs/ai/#agents-several-tasks-at-once", "hand-to-agent.mp4",
                "Right-click a row of the Task List, a failed test in Test Explorer or a row of Work Items, then Hand to Agent.",
                "The agent's command line is a script here, so no model answers. Its edits are real."),
            new("send-to-agent", "Send to Agent", "A row's menu", "send-to-agent.jpg",
                "An error in Receipt.cs handed to Claude in AI Console: the prompt names the error and its line, the agent has read the details from the IDE and fixed it, and the editor offers to keep or undo the change",
                "Hand a problem to your agent from the window that shows it.",
                ["Errors, failed tests, exceptions, slow requests, hot paths, merge conflicts, search results and output",
                 "The agent reads what the IDE knows: the stack and variables, the test's output, the request's SQL",
                 "You edit the prompt before you send it, and excluded files and secrets stay out"],
                "docs/ai/#send-to-agent", "send-to-agent.mp4",
                "Right-click a row of the Error List, a failed test, a request or a conflicted file, then Send to Agent.",
                "The agent's command line is a script here, so no model answers. What it reads from the IDE and its edit are real."),
            new("agent-history", "Agent History", "View menu, Other Windows", "agent-history.jpg",
                "Cart.cs with blame, the lines an agent wrote marked with an icon; below, Agent History shows the prompt that wrote them, its steps, the files it changed and the commit",
                "Find the prompt behind a line, long after the session ended.",
                ["Blame marks the lines an agent wrote, and a click opens the prompt that wrote them",
                 "Each session keeps its prompts, the files it read and changed, the commands it ran and its commits",
                 "Everything stays on your computer, and nothing is added to your commits unless you turn it on"],
                "docs/ai/#agent-history", "agent-history.mp4",
                "Git → Toggle Blame, then the icon beside a commit; or View → Other Windows → Agent History.",
                "A script stood in for the agent when these lines were written, so no model wrote them."),
            new("ai-requests", "AI Requests", "Tools menu, AI", "ai-requests.jpg",
                "AI Requests under a finished AI review: the review's request selected, its prompt scrolled to the changed lines of Cart.cs as they were sent, numbered",
                "See what an AI action asked, and everything that came back.",
                ["Commit messages, pull request texts, **Fix with AI** and **reviews**, each with its model, time and state",
                 "The **whole prompt**, word for word, as it was sent: excluded files and secrets aren't in it",
                 "The **whole reply** as it streams in, with an external agent's thinking and the tools it was refused",
                 "Kept in memory only: closing the IDE forgets it"],
                "docs/ai/#see-the-prompt-and-the-reply", "ai-requests.mp4",
                "Tools → AI → AI Requests.",
                "A script stands in for the model here, so its reply was written beforehand. The prompt is the IDE's own."),
        ],
        ["1.7.0"] =
        [
            new("dependency-audit", "Dependency Audit", "Project menu", "dependency-audit.jpg",
                "Dependency Audit with a solution's nineteen packages: Microsoft.Extensions.Caching.Memory 8.0.0 selected, with its high advisory, the lowest version without one, and the package that brings it in",
                "Every package of the solution in one window, with what's wrong with it and the update that fixes it.",
                ["**Known vulnerabilities**, deprecated and outdated versions, and licences you don't allow",
                 "Packages that **others bring in** are checked too, and each says who brings it in",
                 "**Fix Vulnerable Packages** updates the package that brings a vulnerable one in, after a preview",
                 "**Export SBOM** writes a bill of materials as CycloneDX or SPDX"],
                "docs/packages/#dependency-audit", "dependency-audit.mp4",
                "Project → Audit Dependencies.",
                "The packages and their advisories are nuget.org's own. The check and the restore are sped up."),
            new("ai-review", "Review Changes with AI", "Git Changes", "ai-review.jpg",
                "A changed file's diff with the review's comments above their lines, one opened: High, a discount over 100 makes the total negative, with Fix with AI and Dismiss",
                "A review of what you're about to commit, as comments on its lines.",
                ["In a list, **the most serious first**, and in the diffs, each with **Fix with AI** and **Dismiss**",
                 "It reads the diff, **the IDE's own errors, failed tests and breaking API changes**, and your `AGENTS.md`",
                 "On demand, or **before every commit** when you turn that on",
                 "A comparison of branches or commits can be reviewed too"],
                "docs/ai/#review-changes-before-a-commit", "ai-review.mp4",
                "The review button under the commit message in Git Changes, or Git → Review Changes with AI.",
                "A script stands in for the model here, so its comments and its fix were written beforehand. The waits are sped up."),
            new("api-changes", "Compare API with a release", "Project menu", "api-changes.jpg",
                "API Changes for a library compared with its version 1.4.0: four breaking changes and two additions, the changed property's declaration in the release and now, and the breaking ones as warnings in the Error List",
                "What changed in your library's public API since its last release, before you pack.",
                ["Types and members added, removed or changed, with the declaration **in the release and now**",
                 "What each change **does to the code that uses the library**",
                 "**Breaking changes** are in the Error List too",
                 "**Accept** an intended one with a reason, and `dotnet pack` accepts it too"],
                "docs/packages/#compare-the-api-with-a-release", "api-changes.mp4",
                "Select a library in Solution Explorer, then Project → Compare API with Released Version.",
                "The build is sped up."),
            new("dependency-graph", "Dependency graph", "Project menu", "dependency-graph.jpg",
                "The dependency graph of four projects: two versions of Newtonsoft.Json outlined, and the packages that others bring in drawn dashed",
                "The solution's projects and packages as a graph, with no build.",
                ["**Transitive Packages** adds what your packages bring in",
                 "**Why Is This Here** shows every path that leads to a package",
                 "Packages in **several versions** and projects in a cycle are marked",
                 "Save it as a code map (`.dgml`)"],
                "docs/architecture/#the-dependency-graph", "dependency-graph.mp4",
                "Project → View Dependency Graph."),
            new("grok-build", "Grok Build", "AI Chat", "grok-build.jpg",
                "Grok Build in Codalus: its answer in AI Chat to a question about Greeter, after reading the file, and its own command line in AI Console",
                "xAI's coding agent, connected in a few clicks, beside Claude, Codex, Gemini CLI and GitHub Copilot.",
                ["With your **Grok account**, an **xAI API key**, or a sign-in you already have on the computer",
                 "Connect shows **the command it will run**, and saves nothing until its test passes",
                 "In AI Chat it has **the IDE's tools**, and asks before it changes a file or runs a command",
                 "**AI Console** runs its own command line, and each console comes back with its conversation after a restart"],
                "docs/ai/#connecting-one", "grok-build.mp4",
                "Tools → AI → Connect to Grok Build, or its button in AI Chat.",
                "Grok Build is the real one. A script stands in for its model, so nobody is signed in and the answer was written beforehand. A wait is cut and the test is sped up."),
            new("file-system", "Solution and File System", "Solution Explorer", "file-system.jpg",
                "Solution Explorer in its File System view: the folders and files beside the projects, a compose file open in the editor, and a file just added to the docs folder",
                "One switch goes from the projects to every file in the solution's folder.",
                ["**Docs, scripts, workflows and compose files** that no project has, a click away",
                 "A file that another program writes **shows by itself**, with its Git status",
                 "The other way round, one click brings the **projects** back"],
                "docs/solutions/#the-solution-and-file-system-views", "file-system.mp4",
                "The switch at the start of Solution Explorer's toolbar."),
        ],
        ["1.6.0"] =
        [
            new("agent-activity", "See what an agent does", "AI Console", "agent-activity.jpg",
                "An agent at work in AI Console: Cart.cs with a pencil on its tab and in Solution Explorer, the method the agent just added lit in the editor, and its plan beside the console with the first of four steps done",
                "The files an agent reads and changes, marked as it works, with its plan and what it's on now.",
                ["An **eye** marks each file it has read and a **pencil** each file it has changed, on tabs and in Solution Explorer",
                 "The lines it writes **light up** in the open editor",
                 "Its **plan** is a checklist beside the console, or above the prompt in AI Chat",
                 "The **status bar** says what it's on, and when it waits for you",
                 "**Follow Agent** opens the file it's on, and leaves the editors alone while you type. It's off until you turn it on"],
                "docs/ai/#see-what-an-agent-is-doing", "agent-activity.mp4",
                "Tools → AI → AI Console, then the eye button for Follow Agent.",
                "The agent here is a script standing in for Claude's CLI. It calls the same hooks the real one does, and the edits and the test run, which is sped up a little, are real."),
            new("tunnels", "Public tunnels", "Start button", "tunnels.jpg",
                "The Tunnels window with the Demo tunnel's public trycloudflare.com address, open to one email address, while the web app runs",
                "A public URL for the web app you're running, for a phone, a webhook or a colleague.",
                ["Through your own **cloudflared**, with no account, or your own **ngrok**",
                 "Each new tunnel asks **who can open it**, with nothing picked for you: the email addresses you list, or anyone with the URL",
                 "The URL **stays the same between runs** while the tunnel is open, and the app reads it from `CODALUS_TUNNEL_URL`",
                 "**Expose a Port** does it for anything else that listens on your machine"],
                "docs/web/#public-tunnels", "tunnels.mp4",
                "The Start button's drop-down → Tunnel → New Tunnel.",
                "cloudflared is a stand-in here, so the address isn't live. The build is sped up."),
            new("css-colors", "CSS colors", "Editor", "css-colors.jpg",
                "A stylesheet with a square of its color before each color, and the color picker open on the brand color with its area, hue and opacity bars, its value and the file's other colors",
                "Every color in your styles shown beside its code, with a picker that writes the code.",
                ["A **square of its color** before each color, in CSS, SCSS and Less, and in the CSS of HTML and Razor",
                 "Click it, and **the code changes as you drag**",
                 "Rewrite a color as **HEX, RGB, HSL, HWB, Lab, LCH, Oklab, OKLCH** or its name",
                 "**Shift+click** goes through the formats without the picker"],
                "docs/web/#css-colors", "css-colors.mp4",
                "Open any stylesheet. From the keyboard: Edit → Advanced → Edit Color."),
            new("agent-rules", "Agent rules", "Tools menu", "agent-rules.jpg",
                "A generated AGENTS.md with the solution's commands and projects, listed under Agent Rules in Solution Explorer, and a link in it to a file that doesn't exist in the Error List",
                "One place for what agents should know about your code, checked against the code.",
                ["**Generate Agent Rules** writes a first `AGENTS.md` from the solution, without a model: its commands, projects and conventions",
                 "Links, imports, paths and commands that **name what isn't there** show in the editor and the Error List",
                 "Solution Explorer **lists every agent's rules files**, nested ones too",
                 "One command has Claude and Gemini CLI follow the same file"],
                "docs/ai/#agent-rules", "agent-rules.mp4",
                "Tools → AI → Generate Agent Rules (AGENTS.md)."),
            new("fsharp", "F# from a fresh clone", "F#", "fsharp-tests.jpg",
                "An F# solution that was never built: its Expecto tests in the Test Explorer, and a run icon beside each in the editor",
                "Open an F# solution you've just cloned and its tests and references are there, before any build.",
                ["**Tests are listed before any build**, with run icons in the editor: xUnit, NUnit, MSTest and Expecto",
                 "A **C# or Visual Basic project your F# needs** is built in the background, once",
                 "The F# language service and formatter **update by themselves**"],
                "docs/fsharp/", "fsharp-tests.mp4",
                "Open an F# solution you've just cloned, then Test → Test Explorer.",
                "Nothing was built before this recording. The F# language service was already installed. A wait is cut and the tests' build is sped up."),
        ],
        ["1.5.0"] =
        [
            new("agent-changes", "Agent Changes", "AI", "agent-changes.png",
                "Agent Changes with a turn, Replace Unused with Square and Cube, and the two files it changed; Calculator.cs open as a diff from before the turn, its change with Keep and Undo beside it",
                "What each turn of an AI agent changed, to keep or undo change by change, and a rewind to before any of them.",
                ["Every turn checkpointed before and after, for the agents' own CLIs in AI Console and for AI Chat, outside your repository",
                 "Keep and Undo for each change, the selected lines or the whole file, in the diff and in the editor",
                 "Undo merges with your own edits since, and Rewind puts the workspace's files back to before a turn"],
                "docs/ai/#agent-changes"),
            new("kubernetes", "Kubernetes", "View menu", "kubernetes.png",
                "The Kubernetes window on a development cluster: the kinds of resources, the pods of a namespace with one in CrashLoopBackOff in red, and what Describe says of it",
                "Your clusters in the IDE, through your own kubectl: resources, logs, shells, port forwards and the debugger.",
                ["Edit YAML and Apply to Cluster show the cluster's own dry run as a diff before anything changes",
                 "Attach Debugger debugs .NET in a pod, also in one whose image has no shell",
                 "Manifests checked and completed as you type, and a context marked as production asks for its name before every change"],
                "docs/kubernetes/"),
            new("class-diagrams", "Class diagrams", "Architecture menu", "class-diagram.png",
                "A class diagram with an interface, an abstract class and the two classes derived from it, their members and the arrows between them, and Class Details below with the selected class's members",
                "The Class Designer, with the .cd files you have: your types drawn from the code, and changed from the diagram.",
                ["Rename, add or delete a member on a shape and the C# or Visual Basic code changes with it",
                 "Class Details edits each member's name, type, access and summary",
                 "Drag types from Solution Explorer or Class View, and add new ones from the Toolbox"],
                "docs/architecture/#class-diagrams"),
            new("code-maps", "Code maps", "Architecture menu", "code-map.png",
                "A code map of a solution: two test projects with arrows to the Calculator project, opened to show its namespace, and to the external assemblies",
                "The solution's projects, namespaces, types and members as a graph, with what references and calls what.",
                ["Generate Code Map for Solution draws it all, and Show on Code Map adds the type or member you're on",
                 "Groups open level by level, their links rolled up to what's visible, and a node opens its code",
                 "Saved as .dgml, the format of the maps you already have"],
                "docs/architecture/"),
            new("layer-diagrams", "Layer diagrams", "Architecture menu", "layer-diagram.png",
                "A layer diagram with Tests and Calculator, the arrow between them red after Validate, and the three problems found listed below with the code line of each",
                "Which part of your code may use which, drawn once and checked against every C# and Visual Basic project.",
                ["Validate lists each dependency the diagram doesn't allow, and opens its code",
                 "Generate Dependencies draws the ones the code has today",
                 "Add Dependency Validation checks them in every build, on your machine and in CI"],
                "docs/architecture/#layer-diagrams"),
        ],
        ["1.4.0"] =
        [
            new("step-back", "Step Back", "Alt+[", "step-back.png",
                "Stopped in a method, with the Timeline below the editor: the method's recorded calls in order, Twice, Join and Shout, each with its arguments, the value it returned, its duration and its time",
                "Go back over the calls your code made before a stop, which the call stack no longer shows, with their arguments, this and what they returned or threw.",
                ["Step Back (Alt+[) shows the newest recorded call, then the one before it, its line marked in the editor and its values in Locals",
                 "Step Forward, Step Out and Return to Live, and the Timeline of the calls, searchable by name, argument or result",
                 "Recorded in the programs the Codalus debugger starts, on by default, your own code only"],
                "docs/debugging/#step-back"),
            new("snapshot-points", "Snapshot points", "Shift+Alt+F9", "snapshot-points.png",
                "A snapshot point on a line of Program.cs, and the Snapshots window below with its capture: the location, the method, the thread and how long it held the program, and the capture's Call Stack and Locals",
                "A breakpoint that doesn't break: each hit captures the thread's call stack and values in a few milliseconds, and the program goes on.",
                ["Arguments, locals, properties and the expressions you list, captured up to a limit and a time budget per point",
                 "The Snapshots window shows each capture as a stop would: its Call Stack, a frame's values and the expressions",
                 "Captures exported to a file and read back, on this machine, remote machines and containers"],
                "docs/debugging/#snapshot-points"),
            new("continuous-testing", "Continuous testing", "Test Explorer", "continuous-testing.png",
                "Test Explorer with the xUnit test projects, CalculatorTests.cs with each test's result in the margin and in CodeLens, Coverage Results below, and the status bar saying Continuous testing: 1 passed",
                "Save a file and the tests its edits reach run in the background, found through the C# call graph.",
                ["An edit of a library method runs every xUnit, NUnit or MSTest test that calls it, and an edit inside a test runs that test",
                 "Results in the Test Explorer, the editor's margin and the status bar, as for any run",
                 "Saves close together run once, and nothing runs during a build, a test run of yours or a debug session"],
                "docs/testing/#continuous-testing"),
            new("godot", "Godot games", "C# and GDScript", "godot.png",
                "A Godot game's Main.cs stopped at a breakpoint under the Codalus debugger, the game started by Godot 4.8, and the Debug Console with Godot's banner and a variable evaluated",
                "Godot 4 games in C#, GDScript or both open, run and debug with the Godot you installed.",
                ["F5 debugs the game's C# and GDScript in one session, and Run Current Scene runs the open scene",
                 "C# checked against your scenes, and GDScript with Godot's errors and warnings, completion and rename",
                 "The whole game in Solution Explorer, and New Project's Godot Game without Godot's editor"],
                "docs/godot/"),
            new("database-explorer", "Database Explorer", "13 engines", "database-explorer.png",
                "The Database Explorer with a SQLite database's tables, and the Products table's data open in a grid with a filter, Add Row, Commit and Revert, and one change pending",
                "SQL Server, PostgreSQL, MySQL, SQLite, DuckDB, ClickHouse, Redshift, Snowflake, Cassandra, MongoDB, Redis, Cosmos DB and DynamoDB, from one explorer.",
                ["Table data edited in a grid, a query editor with completion and plans, and every change shown before it's committed",
                 "Signed in with your Azure or AWS account, and connected through an SSH host or a Kubernetes cluster",
                 "Schema compare, with the script that brings one database level with the other"],
                "docs/data/#the-database-explorer"),
        ],
        ["1.3.0"] =
        [
            new("diff-editing", "Edit in the diff", "Git Changes", "diff-editing.jpg",
                "A diff of Greeter.cs with completion open in its working tree side: DateTime.Now offered while a new line is typed, and the staged version beside it",
                "The working tree's side of a diff is a full editor, so you fix what you see where you see it.",
                ["Completion, the lightbulb, refactorings, Rename, Go to Definition and Find **work in the diff**",
                 "It's **the same file as its editor tab**: the text, the undo history and the save are shared",
                 "Either side of a **file comparison**, and the working-tree side of a comparison with a revision, edit the same way"],
                "docs/git/#editing-in-a-diff", "diff-editing.mp4",
                "View → Git Changes, then double-click a changed file."),
            new("read-only", "Read-only files ask first", "Editor", "read-only.jpg",
                "Greeter.cs with a bar above the code that says it's read-only, and the question that saving it asks: Overwrite, Save As or Cancel",
                "A read-only file opens and edits as any other, and says so before a save fails.",
                ["A bar above the editor says the file is read-only, with **Make Writable**",
                 "Saving it asks: **Overwrite**, **Save As…** or **Cancel**",
                 "A **source control plugin** is asked to check the file out at the first edit, while you keep typing"],
                "docs/editing/#files-and-tabs", "read-only.mp4",
                "Open a read-only file and type in it."),
            new("display-language", "Code messages in your language", "Options", "display-language.jpg",
                "The IDE in French: a compiler error in French in the Error List, and in Quick Info over the code it's about",
                "Compiler messages, code fixes and Quick Info come in the language the rest of the IDE is in.",
                ["The compiler's and the analyzers' messages in **German, French and Italian**, in the editor, the Error List and a build",
                 "The language services' **own messages and hovers** too, in Greek as well",
                 "**Compiler Messages Language** keeps them in English, for searching an error on the web"],
                "docs/settings/#compiler-messages-language", "display-language.mp4",
                "Tools → Options → Environment → Display Language, and Language Services → Compiler Messages Language."),
        ],
        ["1.2.0"] =
        [
            new("checkout-changes", "Check out with uncommitted changes", "Git", "checkout-changes.jpg",
                "Checking out feature/farewell with one uncommitted file: bring the changes, with no conflicts expected, stash them or discard them",
                "Checking out a branch asks what to do with the changes you haven't committed.",
                ["**Bring them** to the branch, and the dialog says whether conflicts are expected",
                 "**Stash** them, new files too, or **discard** them",
                 "`git.switchWithChanges` always brings or stashes them, without asking"],
                "docs/git/#the-branch-drop-down", "checkout-changes.mp4",
                "Click the branch in the status bar, then another branch."),
            new("change-peek", "Stage or undo from the editor", "Editor margin", "change-peek.jpg",
                "A change's diff open between the lines of Cart.cs, with Stage Lines and Undo Lines above it",
                "Click a change marker and that change's diff opens between the lines, to stage it or undo it.",
                ["**Stage Lines** stages the change, or only the lines you select",
                 "**Undo Lines** puts the staged version back, as an edit that Undo takes back",
                 "The lines below **move down to make room**, so the diff covers no code"],
                "docs/git/#in-the-editor", "change-peek.mp4",
                "Click a change's marker beside the line numbers, or right-click its line → Git → Peek Change."),
            new("program-output", "Each program's output apart", "Debug Console", "program-output.jpg",
                "The Debug Console with the lines of two programs, each starting with [Kitchen] or [Waiter], and the program picker above them",
                "Debug several programs at once and see which one wrote each line.",
                ["Each line **starts with its program's name**",
                 "A **program picker** shows one program's output alone",
                 "On Linux and macOS a debugged console or web app gets **a terminal of its own**, with input, unless you choose the Debug Console"],
                "docs/debugging/#several-startup-projects", "program-output.mp4",
                "Start several projects with F5. On Linux and macOS, set `debug.console` to `internalConsole` first."),
            new("plugins-page", "A new Plugins page", "Tools menu", "plugins.png",
                "The Plugins page with its Browse, Installed and Updates tabs, the plugins in a list and the selected one's details beside it",
                "Browse, install and update plugins on a page laid out as the NuGet Package Manager is.",
                ["**Browse, Installed and Updates** tabs over one search box",
                 "The selected plugin's **permissions and what it adds**, before you install it",
                 "The changes that **wait for a restart** in one bar"],
                "docs/settings/#plugins", null,
                "Tools → Browse Plugins."),
        ],
        ["1.1.0"] =
        [
            new("new-instance", "Start New Instance", "Solution Explorer", "new-instance.jpg",
                "The Waiter project's menu in Solution Explorer, open at Debug, Start New Instance, while the Kitchen program is being debugged",
                "Add another project to the session you're already debugging, without stopping it.",
                ["A console app, a **web app with its page**, a container, a device's or a remote machine's project: each joins as one more program",
                 "**Step Into New Instance** stops at its first line, and **Attach to Process** joins the session too",
                 "The **Processes window** ends one program alone, and **Restart** brings them all back"],
                "docs/debugging/#starting-another-project-while-you-debug", "new-instance.mp4",
                "Right-click a project in Solution Explorer → Debug → Start New Instance."),
            new("codelens-popup", "CodeLens in a popup", "Editor", "codelens-popup.jpg",
                "The usages of the Describe method listed in a popup under its CodeLens count, each with its line of code, file and project",
                "Click a count above a type or member to see what it counts, right there.",
                ["**Usages** with their lines, and a click goes to one",
                 "The types that **derive from a class**, and the **implementations** of an interface, an abstract or a virtual member",
                 "**CodeLens Style** opens them in the References window instead, if you like"],
                "docs/editing/#inline-information", "codelens-popup.mp4",
                "Open a C# file and click the usages count above a method."),
            new("dotnet-sdks", "A .NET SDK manager", "Tools menu", "dotnet-sdks.jpg",
                "The .NET SDKs window with SDK 10.0.401 selected: a security update to 10.0.405, and the command the update runs",
                "The .NET SDKs and runtimes on your machine: install, update and remove them in one window.",
                ["Marks **security updates**, and versions **out of support**",
                 "Shows **the exact command or folders** before it installs, updates or removes anything",
                 "Works **however .NET was installed**: a script, a package manager or Microsoft's installer",
                 "Opens with the right SDK selected when a `global.json` asks for **one you don't have**"],
                "docs/solutions/#managing-the-installed-sdks", "dotnet-sdks.mp4",
                "Tools → .NET SDKs…"),
            new("launch-profiles", "Launch profiles of several projects", "Toolbar", "launch-profiles.jpg",
                "The Startup Projects page with a shared launch profile, Dinner service, that starts two projects, and the same profile chosen in the toolbar",
                "Name a set of projects that start together, and pick it in the toolbar.",
                ["Each project of a set has **its own action and launch profile**",
                 "**Share profile** saves the set beside the solution, for your team to commit; without it, it's yours alone",
                 "Kept in **the classic IDE's launch files**, so both read the same sets"],
                "docs/debugging/#launch-profiles-of-several-projects", "launch-profiles.mp4",
                "Debug → Startup and Launch → Configure Startup Projects…"),
        ],
        ["1.0.0"] =
        [
            new("codalus-debugger", "The Codalus debugger", "F5", "debugging.png",
                "A C# program paused at a breakpoint, its line marked in the editor, and the Exception Settings window below",
                "A .NET debugger of the IDE's own, and the default.",
                ["**Hot Reload** while you debug, and the method you're stopped in goes on in its new code",
                 "**Values shown in the editor**, the async call stack, and Step Over an `await`",
                 "**Set Next Statement**, and the Disassembly, Registers and Memory windows",
                 "Debugs **.NET Framework** on Windows too"],
                "docs/debugging/#the-codalus-debugger", "editor.mp4",
                "Open a project and press F5."),
            new("windows-forms", "Windows desktop apps", "Designer", "winforms.png",
                "The Windows Forms designer with an order form, the Toolbox on the left and the Properties window on the right",
                "Windows Forms, WPF and WinUI 3, with the designer and the previewer they need.",
                ["The **Windows Forms designer** runs on your app's own Windows Forms, with its Toolbox and Properties window",
                 "The **WPF XAML Previewer** draws as you type, and the Live Visual Tree looks into the running app",
                 "Projects **open and build on every OS**; they run, debug and preview on Windows"],
                "docs/windows-desktop/#the-windows-forms-designer", "winforms.mp4",
                "On Windows, open a form from Solution Explorer."),
            new("avalonia", "Avalonia", ".axaml", "xaml-preview.png",
                "An Avalonia .axaml file in the editor with the XAML Previewer rendering it beside the code",
                "Avalonia's XAML with a preview that follows every edit, on Windows, macOS and Linux.",
                ["**Completion and checked binding paths** in `.axaml` files",
                 "**XAML Hot Reload** in the running app, with its Live Visual Tree and Live Property Explorer",
                 "**Rename across C# and XAML**, and breakpoints on bindings in the XAML"],
                "docs/avalonia/", "avalonia.mp4",
                "Open an `.axaml` file."),
            new("ai-console", "Coding agents", "AI Console", "ai-console.png",
                "AI Console at the bottom of the window, beside the Output and the Terminal: the agent's own CLI with its label, the IDE's tools connected, and a reference to Greeter.cs typed into its prompt",
                "Claude, Codex, Gemini CLI, GitHub Copilot and others inside the IDE. AI is off until you turn it on.",
                ["In **AI Console** with their own command-line interface, or in **AI Chat**",
                 "They get **the IDE's own tools**: symbols through the compiler, builds, tests and the debugger",
                 "**Inline and next edit suggestions** with the provider you choose, or a model on your machine"],
                "docs/ai/#ai-console", "ai-console.mp4",
                "Tools → AI → AI Console."),
            new("code-search", "Code Search", "Ctrl+T", "code-search.png",
                "The Code Search window over the editor: filter chips, two-line results for Greet with Greeter selected, and Greeter.cs in the preview below",
                "One box that goes to any file, type, member or line of text in the solution.",
                ["Type a few letters of a name, or its **capitals**: `PSF` finds `ProcessShippingFee`",
                 "**Filters** for files, types, members and text, or their prefixes, such as `t:Order`",
                 "The result shows in a **preview you can edit** and save"],
                "docs/editing/#code-search", null,
                "Press Ctrl+T."),
        ],
    };

    private static readonly Dictionary<string, ShowcaseTimings> s_timings = new(StringComparer.Ordinal)
    {
        ["1.6.0"] = new("reopening", "Large solutions reopen faster",
            [new("300 projects: files in Solution Explorer", 5.9, 0.7), new("300 projects: C# ready", 9.0, 5.2), new("1,000 projects: C# ready", 21.2, 10.9)],
            ["The projects show **as you left them**, and are checked again in the background",
             "C# errors and warnings kept from the last session show **before the files are read again**",
             "A project whose project file, imports or packages changed is evaluated **before it's shown**"],
            "docs/solutions/#opening-a-solution-again",
            "Open a large solution, close it, and open it again.",
            "Medians of three to six opens on a 4-processor Linux machine. The first row is one change and the other two a second one, each timed on its own."),
    };

    private static readonly Dictionary<string, ShowcaseGroup[]> s_smaller = new(StringComparer.Ordinal)
    {
        ["1.7.0"] =
        [
            new("Editor and Git",
                ["`Ctrl+Enter` in the commit message commits, where it added a line",
                 "CodeLens no longer says \"0 usages\" while a solution loads"]),
            new("Agents",
                ["Connect says when an agent refused the API key, and asks for another",
                 "Escape cancels Connect while it tests or installs",
                 "Commands of agents that set `NPM_CONFIG_PROGRESS` are no longer refused",
                 "Manage Agents names each agent as you know it"]),
            new("Windows and diagrams",
                ["Dialogs keep their text and buttons in a narrow window",
                 "Enter and Escape go to the dialog in front, also in one without a text box",
                 "No thin lines between the terminal's rows on a painted background",
                 "Zoom to Fit fits very large code maps"]),
        ],
        ["1.6.0"] =
        [
            new("Projects and builds",
                ["Source generators built in the same solution work after each build, without a restart",
                 "Packages are restored on open when every project has several target frameworks",
                 "Publish works for projects with several target frameworks",
                 "New Project warns about a folder inside another project",
                 "The NuGet source list is no longer blank"]),
            new("Tests and debugging",
                ["More tests listed before a build: inherited ones, custom attributes, `#if DEBUG` and Visual Basic",
                 "An inherited test shows the result of every class that has it",
                 "A netcoredbg session that freezes at the start is started again",
                 "Edits made while debugging survive the Visual Basic workload arriving"]),
            new("Safety and polish",
                ["AI is no longer sent the changes of an excluded file whose name has a space or a quote",
                 "MySQL and MariaDB connections check the server's certificate properly",
                 "Refactoring previews show only the lines that change",
                 "Enter in a dialog opened from the Start menu no longer starts the app",
                 "Plugins can open the merge editor (plugin API 1.8.0)"]),
        ],
        ["1.3.0"] =
        [
            new("Smaller, and in your language",
                ["Packages about 130 MB smaller on disk: what only some features use is downloaded the first time, after you agree",
                 "Tools → Components lists those downloads, and exports and imports them for machines that are offline"]),
            new("Projects and plugins",
                ["Copy and Paste of a file into its own folder makes a copy beside it",
                 "Plugins can show dialogs of their own (plugin API 1.6.0)"]),
        ],
        ["1.2.0"] =
        [
            new("The window",
                ["On Linux the menu is in the title bar, as on Windows, which leaves more room for code",
                 "The interface in German, Greek, French and Italian"]),
            new("Finding text",
                ["The editor's find box is laid out as the classic IDE's, and searches the document, the project or the solution",
                 "A regular expression in Find and Replace in Files can match a line break"]),
        ],
        ["1.1.0"] =
        [
            new("Mobile and desktop apps",
                [".NET 11 apps debug on Android and iOS with the Codalus debugger",
                 "An Archive Manager signs and publishes .NET MAUI apps",
                 "Visual Basic forms open in the Windows Forms designer"]),
            new("Speed and looks",
                ["Large solutions open, search and analyze faster",
                 "The UI has its own font, text size and smoothing"]),
            new("Git",
                ["A diff's scroll bar marks every added and removed line",
                 "The editor's Git menu has Undo Changes, View History, Blame and more"]),
        ],
        ["1.0.0"] =
        [
            new("Languages and apps",
                ["Visual Basic, F# and .NET MAUI",
                 ".NET Framework projects run, debug and test on Windows",
                 "Compose services and Aspire projects under the debugger"]),
            new("Work anywhere",
                ["Open a folder over SSH, in WSL, in a container or in a Dev Container",
                 "Settings Sync and profiles",
                 "Sign in to GitHub, GitLab and Azure DevOps"]),
            new("The IDE",
                ["Four theme families beside the Classic themes",
                 "Plugins, with a gallery and a stable API",
                 "A setup on the first run that imports your settings"]),
        ],
    };
}
