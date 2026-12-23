using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Codalus.Projects.Protocol;

namespace Codalus.Workbench.Ai.Rules;

/// <summary>A project as the generated rules describe it.</summary>
/// <param name="Path">Its full path.</param>
/// <param name="Kind">What it is, in a few words: "library", "tests".</param>
public sealed record AgentRulesProject(string Name, string Path, string Kind, IReadOnlyList<string> Frameworks, bool IsTest = false, bool Runs = false)
{
    /// <summary>What an evaluated project is, in a few words.</summary>
    public static string KindOf(ProjectInfo project) =>
        project.IsTestProject ? "tests"
        : project.IsAspireHost ? "the Aspire AppHost, which starts the app's services"
        : project.UsesMaui ? "a .NET MAUI app"
        : project.OutputType switch
        {
            "Exe" => project.References.Any(r => r.Kind == ReferenceKinds.Framework && r.Name.Equals("Microsoft.AspNetCore.App", StringComparison.OrdinalIgnoreCase)) ? "a web app or service" : "a program",
            "WinExe" or "AppContainerExe" => "a desktop app",
            _ => "a library",
        };
}

/// <summary>What the generated rules say, read from the solution and the files beside it (M93).</summary>
public sealed record AgentRulesFacts(string Name, string Root, string? SolutionPath, IReadOnlyList<AgentRulesProject> Projects)
{
    /// <summary>The project the user starts, when it's known.</summary>
    public string? StartupProject { get; init; }

    /// <summary><c>global.json</c>'s SDK version.</summary>
    public string? Sdk { get; init; }

    /// <summary><c>global.json</c> has <c>dotnet test</c> run on Microsoft.Testing.Platform: its arguments differ.</summary>
    public bool TestingPlatform { get; init; }

    /// <summary>The local tools of <c>dotnet-tools.json</c>.</summary>
    public IReadOnlyList<string> Tools { get; init; } = [];

    /// <summary>The scripts of the <c>package.json</c> at the root.</summary>
    public IReadOnlyList<string> NpmScripts { get; init; } = [];

    public bool HasEditorConfig { get; init; }

    /// <summary>The <c>.editorconfig</c>'s settings for C# files at the root.</summary>
    public IReadOnlyDictionary<string, string> Style { get; init; } = new Dictionary<string, string>();

    public bool CentralPackages { get; init; }

    /// <summary>The properties <c>Directory.Build.props</c> sets for every project.</summary>
    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>();

    /// <summary>The analyzer packages <c>Directory.Build.props</c> and <c>Directory.Packages.props</c> give every project.</summary>
    public IReadOnlyList<string> Analyzers { get; init; } = [];

    /// <summary>The documents at the root a newcomer reads first.</summary>
    public IReadOnlyList<string> Documents { get; init; } = [];

    private static readonly string[] s_documents = ["README.md", "CONTRIBUTING.md", "ARCHITECTURE.md", "docs/architecture.md"];

    /// <summary>These facts with what the files at the root say. Reads the disk: not on the UI thread.</summary>
    public AgentRulesFacts WithFiles()
    {
        var (sdk, platform) = GlobalJson(Path.Combine(Root, "global.json"));
        var props = Xml(Path.Combine(Root, "Directory.Build.props"));
        var packages = Xml(Path.Combine(Root, "Directory.Packages.props"));
        var editorConfig = Path.Combine(Root, ".editorconfig");
        return this with
        {
            // An open folder: its solution, when there's one.
            SolutionPath = SolutionPath ?? (Projects.Count == 0 ? OnlySolution(Root) : null),
            Sdk = sdk,
            TestingPlatform = platform,
            Tools = [.. ToolsOf(Path.Combine(Root, ".config", "dotnet-tools.json")).Union(ToolsOf(Path.Combine(Root, "dotnet-tools.json")), StringComparer.Ordinal)],
            NpmScripts = File.Exists(Path.Combine(Root, "package.json")) ? AgentRulesCheck.Scripts(Path.Combine(Root, "package.json")) ?? [] : [],
            HasEditorConfig = File.Exists(editorConfig),
            Style = StyleOf(Read(editorConfig) ?? string.Empty),
            CentralPackages = packages?.Descendants().Any(e => e.Name.LocalName == "ManagePackageVersionsCentrally" && Is(e.Value, "true")) == true,

            // Without a condition: what holds for every project.
            Properties = (props?.Root?.Elements().Where(e => e.Name.LocalName == "PropertyGroup" && e.Attribute("Condition") is null) ?? [])
                .SelectMany(g => g.Elements()).Where(p => p.Attribute("Condition") is null && !p.HasElements)
                .GroupBy(p => p.Name.LocalName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last().Value.Trim(), StringComparer.OrdinalIgnoreCase),
            Analyzers = [.. new[] { props, packages }.OfType<XDocument>().SelectMany(d => d.Descendants())
                .Where(e => e.Name.LocalName is "PackageReference" or "GlobalPackageReference").Select(e => e.Attribute("Include")?.Value).OfType<string>()
                .Where(n => n.Contains("Analyzer", StringComparison.OrdinalIgnoreCase) || n is "StyleCop.Analyzers" or "Roslynator" or "Meziantou.Analyzer").Distinct(StringComparer.OrdinalIgnoreCase)],
            Documents = [.. s_documents.Where(d => File.Exists(Path.Combine(Root, d)))],
        };
    }

    /// <summary>The one solution in a folder or the folders in it; null for none, or more than one.</summary>
    private static string? OnlySolution(string root)
    {
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true };
            var found = Directory.EnumerateFiles(root, "*.sln*", options).Where(f => Path.GetExtension(f) is ".sln" or ".slnx").Take(3).ToList();
            return found is [var one] ? one
                : found is [var a, var b] && Path.ChangeExtension(a, null) == Path.ChangeExtension(b, null) ? (a.EndsWith('x') ? a : b) : null; // in both formats
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool Is(string value, string other) => value.Trim().Equals(other, StringComparison.OrdinalIgnoreCase);

    private static string? Read(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static XDocument? Xml(string path)
    {
        try
        {
            return Read(path) is { } text ? XDocument.Parse(text) : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static JsonDocument? Json(string path)
    {
        try
        {
            return Read(path) is { } text && JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) is { RootElement.ValueKind: JsonValueKind.Object } json ? json : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static (string? Sdk, bool TestingPlatform) GlobalJson(string path)
    {
        using var json = Json(path);
        string? Text(string section, string name) =>
            json is not null && json.RootElement.TryGetProperty(section, out var s) && s.ValueKind == JsonValueKind.Object && s.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return (Text("sdk", "version"), Text("test", "runner") is "Microsoft.Testing.Platform");
    }

    private static IReadOnlyList<string> ToolsOf(string path)
    {
        using var json = Json(path);
        return json is not null && json.RootElement.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Object ? [.. tools.EnumerateObject().Select(t => t.Name)] : [];
    }

    /// <summary>The settings a C# file at the root gets: later sections win, as in EditorConfig.</summary>
    internal static IReadOnlyDictionary<string, string> StyleOf(string text)
    {
        var style = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var applies = false;
        foreach (var line in text.Split('\n').Select(l => l.Trim()))
        {
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var section = line[1..^1];
                applies = section is "*" or "**" or "*.cs" or "**.cs" or "**/*.cs" || Regex.IsMatch(section, @"^\*\.\{([^}]*,)?\s*cs\s*(,[^}]*)?\}$", RegexOptions.CultureInvariant);
            }
            else if (applies && line.Length > 0 && line[0] is not ('#' or ';') && line.IndexOf('=', StringComparison.Ordinal) is var at and > 0)
            {
                style[line[..at].Trim()] = line[(at + 1)..].Split(':')[0].Trim(); // an older severity suffix (file_scoped:warning) left out
            }
        }

        return style;
    }
}

/// <summary>
/// Writes a first <c>AGENTS.md</c> from what the IDE knows of a solution (M93): commands that work, its projects and its
/// conventions. In English, as agents' rules are, and short: agents read it at every start. What only the user knows is
/// left for them to add.
/// </summary>
public static class AgentRulesGenerator
{
    /// <summary>The most projects listed one by one.</summary>
    internal const int MaxProjects = 40;

    public static string Generate(AgentRulesFacts facts)
    {
        var sb = new StringBuilder();
        void Line(string text = "") => sb.Append(text).Append('\n');
        string Relative(string path) => Quote(AgentRulesFiles.Relative(facts.Root, path));

        var frameworks = facts.Projects.SelectMany(p => p.Frameworks).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        Line("# " + facts.Name);
        Line();
        Line(facts.Projects.Count == 0 ? "What an agent needs to know to work in this repository."
            : string.Create(CultureInfo.InvariantCulture, $"A .NET solution with {facts.Projects.Count} project{(facts.Projects.Count == 1 ? "" : "s")}{(frameworks.Count is > 0 and <= 6 ? " (" + string.Join(", ", frameworks) + ")" : "")}."));
        if (facts.Documents.Count > 0)
        {
            Line("Read " + string.Join(" and ", facts.Documents.Select(d => $"[{d}]({d})")) + " for the background.");
        }

        var solution = facts.SolutionPath is { } path ? " " + Relative(path) : null;
        var tests = facts.Projects.Where(p => p.IsTest).ToList();
        var runs = facts.Projects.Where(p => p.Runs && !p.IsTest).ToList();
        var startup = runs.FirstOrDefault(p => p.Path == facts.StartupProject) ?? (runs.Count == 1 ? runs[0] : null);
        var commands = new List<(string Command, string About)>();
        if (facts.Tools.Count > 0)
        {
            commands.Add(("dotnet tool restore", "the local tools: " + string.Join(", ", facts.Tools)));
        }

        if (facts.Projects.Count > 0 || solution is not null)
        {
            var one = facts.Projects.Count == 1 ? " " + Relative(facts.Projects[0].Path) : null;
            commands.Add(("dotnet build" + (solution ?? one), solution is null && one is null ? "in a project's folder" : ""));
            if (tests.Count > 0)
            {
                var all = solution ?? (one is null ? "" : one);
                commands.Add((facts.TestingPlatform && all.Length > 0 ? "dotnet test " + (solution is null ? "--project" : "--solution") + all : "dotnet test" + all, "every test"));
                if (tests.Count > 1 || solution is not null)
                {
                    commands.Add(($"dotnet test {(facts.TestingPlatform ? "--project " : "")}{Relative(tests[0].Path)}", "one project's tests"));
                }
            }

            if (startup is not null)
            {
                commands.Add(("dotnet run --project " + Relative(startup.Path), ""));
            }

            if (facts.HasEditorConfig && (solution ?? one) is { } target)
            {
                commands.Add(("dotnet format" + target, "the style of .editorconfig"));
            }
        }

        commands.AddRange(facts.NpmScripts.Where(s => s is "build" or "test" or "lint" or "start" or "dev").Select(s => ("npm run " + s, "")));
        if (commands.Count > 0)
        {
            Line();
            Line("## Commands");
            Line();
            if (facts.Sdk is { } sdk)
            {
                Line($"`global.json` asks for the .NET SDK {sdk}.");
                Line();
            }

            Line("```bash");
            var width = commands.Where(c => c.About.Length > 0).Select(c => c.Command.Length).DefaultIfEmpty().Max();
            foreach (var (command, about) in commands)
            {
                Line(about.Length == 0 ? command : command.PadRight(width) + "  # " + about);
            }

            Line("```");
        }

        if (facts.Projects.Count > 0)
        {
            Line();
            Line("## Projects");
            Line();
            foreach (var project in facts.Projects.Take(MaxProjects))
            {
                Line($"- `{AgentRulesFiles.Relative(facts.Root, Path.GetDirectoryName(project.Path)!) switch { "." => Path.GetFileName(project.Path), var folder => folder }}`: {project.Name}, {project.Kind}");
            }

            if (facts.Projects.Count > MaxProjects)
            {
                Line(string.Create(CultureInfo.InvariantCulture, $"- and {facts.Projects.Count - MaxProjects} more, in the solution"));
            }
        }

        var conventions = Conventions(facts);
        if (conventions.Count > 0)
        {
            Line();
            Line("## Conventions");
            Line();
            conventions.ForEach(c => Line("- " + c));
        }

        Line();
        Line("## Rules");
        Line();
        Line("<!-- What the code doesn't show: how changes are tested and reviewed, what must not be touched, names to use. Agents don't see this comment as a rule. -->");
        return sb.ToString();
    }

    private static List<string> Conventions(AgentRulesFacts facts)
    {
        var lines = new List<string>();
        bool On(string property, string value = "true") => facts.Properties.TryGetValue(property, out var set) && set.Equals(value, StringComparison.OrdinalIgnoreCase);
        if (facts.Style.TryGetValue("indent_style", out var indent))
        {
            var size = facts.Style.TryGetValue("indent_size", out var s) && int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : (int?)null;
            lines.Add(indent.Equals("tab", StringComparison.OrdinalIgnoreCase) ? "C# is indented with tabs."
                : size is { } spaces ? string.Create(CultureInfo.InvariantCulture, $"C# is indented with {spaces} spaces.") : "C# is indented with spaces.");
        }

        if (facts.Style.TryGetValue("csharp_style_namespace_declarations", out var namespaces))
        {
            lines.Add(namespaces.StartsWith("file", StringComparison.OrdinalIgnoreCase) ? "Namespaces are file-scoped." : "Namespaces are block-scoped.");
        }

        if (On("Nullable", "enable"))
        {
            lines.Add("Nullable reference types are on in every project.");
        }

        if (On("TreatWarningsAsErrors"))
        {
            lines.Add("Warnings are errors: the build fails on them.");
        }

        if (facts.Analyzers.Count > 0)
        {
            lines.Add("Analyzers check every project: " + string.Join(", ", facts.Analyzers.Select(a => $"`{a}`")) + ".");
        }

        if (facts.CentralPackages)
        {
            lines.Add("Package versions are in `Directory.Packages.props`: a project's `PackageReference` has no `Version`.");
        }

        return lines;
    }

    /// <summary>A path as a shell takes it.</summary>
    private static string Quote(string path) => path.Contains(' ', StringComparison.Ordinal) ? $"\"{path}\"" : path;
}
