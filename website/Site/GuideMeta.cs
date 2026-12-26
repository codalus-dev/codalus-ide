namespace Codalus.Website.Site;

/// <summary>
/// What search engines show for the user guide's pages: a title and a description that say what the page is about to
/// someone who hasn't seen the guide ("Debugging" alone could be anything). A page without an entry has its own heading
/// and first paragraph.
/// </summary>
internal static class GuideMeta
{
    /// <summary>The longest description used: search results cut longer ones.</summary>
    public const int DescriptionLength = 160;

    public static (string Title, string Description) Of(GuidePage page) =>
        All.TryGetValue(page.Slug, out var meta) ? meta : ($"{page.Title} · Docs", page.Description);

    /// <summary>Each page's title (" · Codalus IDE" follows it) and description, by its slug.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Title, string Description)> All = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        [""] = ("User guide: C# and .NET development", "How to install and use Codalus IDE, the free, open-source .NET IDE for Windows, macOS and Linux: editing, debugging, testing, Git, databases and more."),
        ["getting-started"] = ("Install on Windows, macOS and Linux", "Install Codalus IDE on Windows, macOS or Linux: what it needs, each installer and package, the first-run setup, and opening your first C# solution."),
        ["solutions"] = ("C# solutions and projects", "Work with .sln and .slnx solutions and C#, F# and Visual Basic projects: Solution Explorer, project properties, templates, references and .NET SDKs."),
        ["packages"] = ("NuGet package manager and .NET tools", "Browse, install, update and consolidate NuGet packages on Windows, macOS and Linux, with Central Package Management, private feeds and .NET tools."),
        ["editing"] = ("C# editor: IntelliSense and refactoring", "The Roslyn-powered C# editor: completion, live diagnostics, code fixes and refactorings with previews, Code Search, navigation and scratch files."),
        ["build-and-run"] = ("Build and run .NET projects", "Build and run .NET solutions with MSBuild from the IDE: configurations, launch profiles, multiple startup projects, and errors in the Error List."),
        ["debugging"] = ("C# and .NET debugger", "Debug C# and .NET on Windows, macOS and Linux: conditional breakpoints, logpoints, Hot Reload, Step Back, data tips, Watch and attach to process."),
        ["web"] = ("ASP.NET Core, Razor and Blazor", "Develop ASP.NET Core and Blazor apps: Razor editing, debugging in the browser, Hot Reload, .http files, an Endpoints Explorer, HTTPS and user secrets."),
        ["data"] = ("EF Core and Database Explorer", "Entity Framework Core migrations, and a Database Explorer for SQL Server, PostgreSQL, MySQL, SQLite, MongoDB and more, with queries and schema compare."),
        ["testing"] = ("Test Explorer for xUnit, NUnit and MSTest", "Run and debug xUnit, NUnit, MSTest and TUnit tests on Windows, macOS and Linux, with code coverage, continuous testing and test marks in the editor."),
        ["git"] = ("Git and pull requests", "Stage hunks, commit, branch, rebase and merge in the IDE, browse the history graph, and work with GitHub, GitLab and Azure DevOps pull requests."),
        ["terminal"] = ("Terminal and C# Interactive (REPL)", "The integrated terminal with your own shells and clickable file links, and C# Interactive, a C# REPL that loads NuGet packages and your project."),
        ["settings"] = ("Settings, themes and window layout", "Change the settings, themes, keyboard scheme and window layout, keep profiles, sync settings between machines, and choose the workloads you use."),
        ["troubleshooting"] = ("Troubleshooting and logs", "What to do when something goes wrong in Codalus IDE: Check Environment, the logs, crash reports that stay on your machine, and how to report a problem."),
        ["dotnet-versions"] = ("Older .NET versions, from .NET Core 2.0", "Open, build, run, debug and test projects of every .NET version from .NET Core 2.0 on, with older SDKs pinned in global.json."),
        ["containers"] = ("Docker, Podman and .NET Aspire", "Build, run and debug .NET apps in Docker or Podman containers, debug compose services and Aspire AppHosts, and publish your apps."),
        ["profiling"] = (".NET profiler: CPU, memory and async", "Profile .NET apps on Windows, macOS and Linux: CPU call trees and flame graphs, memory snapshots with retained sizes, async, counters and requests."),
        ["keyboard"] = ("Keyboard shortcuts on each OS", "The keyboard shortcuts of Codalus IDE on Windows, macOS and Linux, which keys the operating system keeps for itself, and what to press instead."),
        ["avalonia"] = ("Avalonia XAML editor and previewer", "Build Avalonia apps: .axaml completion and checked binding paths, a live XAML previewer beside the code, XAML Hot Reload and the Live Visual Tree."),
        ["remote"] = ("Remote .NET development: SSH and WSL", "Open a .NET solution on another machine over SSH, in WSL, in a container or in a Dev Container: builds, tests, terminals and the debugger run there."),
        ["ai"] = ("AI chat, coding agents and MCP", "Use Claude, Codex, Gemini CLI, GitHub Copilot or Grok Build in a .NET IDE, or your own model, and give agents the compiler, tests and debugger over MCP."),
        ["maui"] = (".NET MAUI on Windows, macOS and Linux", "Build, run and debug .NET MAUI apps for Android and iOS: devices, emulators and simulators, a XAML previewer, Hot Reload, and a paired Mac for iOS."),
        ["visual-basic"] = ("Visual Basic on Windows, macOS and Linux", "Edit, build, test and debug Visual Basic .NET projects, on their own or mixed with C# in one solution, with navigation and rename across both."),
        ["fsharp"] = ("F# editing, F# Interactive and debugging", "Edit F# with FsAutoComplete and Fantomas, order files, run scripts and F# Interactive, and test and debug F# projects on Windows, macOS and Linux."),
        ["godot"] = ("Godot 4 games in C# and GDScript", "Make, run and debug Godot 4 games in C# and GDScript: breakpoints in both, the running game's scene tree, Hot Reload, shaders and tests."),
        ["gdscript"] = ("GDScript editor for Godot 4", "Edit GDScript with Godot's own errors and warnings as you type, completion, Quick Info from the class reference, navigation, rename and formatting."),
        ["wcf"] = ("WCF and CoreWCF on .NET", "Add WCF service references with dotnet-svcutil, build CoreWCF services, and call them from the WCF Test Client on Windows, macOS and Linux."),
        ["windows-desktop"] = ("WinForms designer, WPF and WinUI 3", "Windows Forms, WPF and WinUI 3: edit and build WinForms and WPF on every OS, and use the WinForms designer, the WPF previewer and the debugger on Windows."),
        ["net-framework"] = (".NET Framework projects on any OS", "Open, edit and build .NET Framework 4.x projects, old-style ones too, on Windows, macOS and Linux, and run and debug them on Windows."),
        ["compatibility"] = ("What 1.x keeps stable", "What every Codalus IDE 1.x update keeps working: your settings, the command line, keyboard shortcuts, profiles, window layouts and Settings Sync."),
        ["plugin-api"] = ("Plugin API reference", "Every public type and member of the Codalus IDE plugin API, for writing plugins in C# that run in their own process."),
        ["architecture"] = ("Code maps, layer and class diagrams", "See a .NET solution as a code map, check its dependencies against a layer diagram, and edit C# types on class diagrams."),
        ["kubernetes"] = ("Kubernetes tools for .NET developers", "Browse Kubernetes clusters, follow pod logs, forward ports, debug the .NET app in a pod, check manifests as you type, and apply them after a dry run."),
        ["whats-new"] = ("New since 0.1, and the known limits", "What Codalus IDE has gained since its first preview, what stays stable through every 1.x update, and the known limits of each area."),
    };
}
