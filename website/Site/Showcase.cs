namespace Codalus.Website.Site;

/// <summary>
/// One major feature of a release, shown with its picture: the picture from the smoke test (or a video from a story of
/// <c>eng/showcase/</c>, played over it), both listed in <c>website/screenshots.txt</c>, what it does, and its guide page.
/// </summary>
/// <param name="Key">The feature's id on a page (its tab and its section): lower-case letters and dashes.</param>
/// <param name="Tag">A word or two for the home page's tab, beside the title (the menu or window it's in).</param>
/// <param name="Picture">The picture's file in <c>wwwroot/assets/screenshots</c>.</param>
/// <param name="Summary">One sentence: what it does for you.</param>
/// <param name="Points">Two or three lines: what it shows and how you use it.</param>
/// <param name="Guide">Its guide page, relative to the site (<c>docs/debugging/#step-back</c>).</param>
/// <param name="Video">The looping video's file, beside the picture, or none.</param>
internal sealed record ShowcaseFeature(
    string Key, string Title, string Tag, string Picture, string Alt, string Summary, string[] Points, string Guide, string? Video = null)
{
    public string PictureUrl => "assets/screenshots/" + Picture;

    public string? VideoUrl => Video is null ? null : "assets/screenshots/" + Video;
}

/// <summary>A minor release's showcase: its major features, for the version it names (<c>1.4</c>).</summary>
internal sealed record ReleaseShowcase(string Version, IReadOnlyList<ShowcaseFeature> Features);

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
        return s_releases.TryGetValue(name + ".0", out var features) ? new ReleaseShowcase(name, features) : null;
    }

    /// <summary>The releases with a showcase, by their <c>X.Y.0</c> version: each from 1.4.0 on has one.</summary>
    internal static IReadOnlyDictionary<string, ShowcaseFeature[]> Releases => s_releases;

    private static readonly Dictionary<string, ShowcaseFeature[]> s_releases = new(StringComparer.Ordinal)
    {
        ["1.8.0"] =
        [
            new("agent-tasks", "Agents, side by side", "View menu", "agent-tasks.png",
                "The Agents window with two tasks, one ready and one working: the ready one's console, the file it added, and that file's diff in the editor",
                "Give agents several tasks at once, and go on with your own work.",
                ["Each task has a Git worktree and a branch of its own, so nobody edits over anybody",
                 "See which agent works, waits for you or is ready, with its console and its changes",
                 "Merge a finished task as one commit, open a pull request or discard it"],
                "docs/ai/#agents-several-tasks-at-once"),
            new("send-to-agent", "Send to Agent", "A row's menu", "send-to-agent.png",
                "An error in Program.cs handed to Claude in AI Console: the typed prompt names the error and its line, and the agent has read the details from the IDE",
                "Hand a problem to your agent from the window that shows it.",
                ["Errors, failed tests, exceptions, slow requests, hot paths, merge conflicts, search results and output",
                 "The agent reads what the IDE knows: the stack and variables, the test's output, the request's SQL",
                 "You edit the prompt before you send it, and excluded files and secrets stay out"],
                "docs/ai/#send-to-agent"),
        ],
        ["1.7.0"] =
        [
            new("dependency-audit", "Dependency Audit", "Project menu", "dependency-audit.png",
                "Dependency Audit with five packages: Contoso.Json 1.0.0 marked high, its advisories and the lowest safe version beside the list, and the package that brings it in",
                "Every package of the solution in one window, with what's wrong with it and the update that fixes it.",
                ["Known vulnerabilities, deprecated and outdated versions, and licences you don't allow, also in packages that others bring in",
                 "Fix Vulnerable Packages updates the package that brings a vulnerable one in, after a preview",
                 "Export SBOM writes a bill of materials as CycloneDX or SPDX"],
                "docs/packages/#dependency-audit"),
            new("ai-review", "Review Changes with AI", "Git Changes", "ai-review.png",
                "A changed file's diff with the review's comment above the added line: Medium, a leftover from trying things out, remove it",
                "A review of what you're about to commit, as comments on its lines.",
                ["In a list, the most serious first, and in the diffs, with Fix with AI and Dismiss",
                 "It reads the diff, the IDE's own errors, failed tests and breaking API changes, and your AGENTS.md",
                 "On demand, or before every commit when you turn that on; a branch comparison can be reviewed too"],
                "docs/ai/#review-changes-before-a-commit"),
            new("api-changes", "Compare API with a release", "Project menu", "api-changes.png",
                "API Changes with a removed type marked Breaking, its released declaration and what it does to the library's users, and the same change as a warning in the Error List",
                "What changed in your library's public API since its last release, before you pack.",
                ["Types and members added, removed or changed, with the declaration in the release and now",
                 "Breaking changes are in the Error List too",
                 "Accept an intended one with a reason, in the .NET SDK's own suppression file"],
                "docs/packages/#compare-the-api-with-a-release"),
            new("dependency-graph", "Dependency graph", "Project menu", "dependency-graph.png",
                "The dependency graph of four projects: two versions of one package outlined, and the package that one of them brings in drawn dashed",
                "The solution's projects and packages as a graph, with no build.",
                ["Transitive Packages adds what your packages bring in, and Why Is This Here shows every path to one",
                 "Packages in several versions and projects in a cycle are marked",
                 "Save it as a .dgml code map"],
                "docs/architecture/#the-dependency-graph"),
        ],
        ["1.6.0"] =
        [
            new("agent-activity", "See what an agent does", "AI Console", "agent-activity.png",
                "An agent at work in AI Console: Calculator.cs with a pencil on its tab and the method it just added lit in the editor, CalculatorTests.cs with an eye, the agent's plan beside the console, and the status bar saying what it edits",
                "The files an agent reads and changes, marked as it works, with its plan and what it's on now.",
                ["An eye on each file it has read and a pencil on each it has changed, on the tabs and in Solution Explorer; the lines it writes light up",
                 "Its to-do list beside its console or in AI Chat, and a status bar item that says when it waits for you",
                 "Follow Agent opens the file it's on in the preview tab, and leaves the editors alone while you type"],
                "docs/ai/#see-what-an-agent-is-doing"),
            new("agent-rules", "Agent rules", "Tools menu", "agent-rules.png",
                "A generated AGENTS.md with the solution's commands and projects, listed under Agent Rules in Solution Explorer, and a link in it to a file that doesn't exist in the Error List",
                "One place for what agents should know about your code, checked against the code.",
                ["Generate Agent Rules writes a first AGENTS.md from the solution, without a model: its commands, projects and conventions",
                 "Links, imports, paths and commands that name what isn't there show in the editor and the Error List",
                 "Solution Explorer lists every agent's rules files, and one command has Claude and Gemini CLI follow the same one"],
                "docs/ai/#agent-rules"),
            new("tunnels", "Public tunnels", "Start button", "tunnels.png",
                "The Tunnels window with a tunnel through Cloudflare for anyone with the URL, used when the app starts, and local port 8080 open at a public trycloudflare.com address",
                "A public URL for the web app you're running, for a phone, a webhook or a colleague.",
                ["Through your own cloudflared, with no account, or your own ngrok",
                 "Each new tunnel asks who can open it: only the email addresses you list, or anyone with the URL",
                 "Pick it in the Start button's drop-down and the browser opens at the public URL; Expose a Port does it for anything else that listens"],
                "docs/web/#public-tunnels"),
            new("css-colors", "CSS colors", "Editor", "css-colors.png",
                "A stylesheet with a square of its color before each color, and the color picker open on an OKLCH color with its area, hue and opacity bars, its numbers and the file's other colors",
                "Every color in your styles shown beside its code, with a picker that writes the code.",
                ["In CSS, SCSS and Less, and in the CSS of HTML and Razor",
                 "The code changes as you drag, in HEX, RGB, HSL, HWB, Lab, LCH, Oklab, OKLCH or by name",
                 "Shift+click a square to go through the formats, or use Edit Color from the keyboard"],
                "docs/web/#css-colors"),
            new("fsharp", "F# from a fresh clone", "F#", "fsharp-tests.png",
                "An F# solution that was never built: its Expecto tests in the Test Explorer, and a run icon beside each in the editor",
                "Open an F# solution you've just cloned and its tests and references are there, before any build.",
                ["xUnit, NUnit, MSTest and Expecto tests listed from the source, with run icons in the editor",
                 "A C# or Visual Basic project your F# needs is built in the background, once",
                 "The F# language service and formatter keep themselves up to date"],
                "docs/fsharp/"),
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
    };
}
