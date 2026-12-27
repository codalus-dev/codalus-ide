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

    /// <summary>The releases with a showcase, by their <c>X.Y.0</c> version: each from 1.4.0 on has one.</summary>
    internal static IReadOnlyDictionary<string, ShowcaseFeature[]> Releases => s_releases;

    private static readonly Dictionary<string, ShowcaseFeature[]> s_releases = new(StringComparer.Ordinal)
    {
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
    };
}
