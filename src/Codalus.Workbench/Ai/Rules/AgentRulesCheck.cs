using System.Text.Json;
using System.Text.RegularExpressions;

namespace Codalus.Workbench.Ai.Rules;

public enum AgentRulesProblemKind
{
    /// <summary>A link's target doesn't exist.</summary>
    Link,

    /// <summary>An <c>@path</c> import's file doesn't exist.</summary>
    Import,

    /// <summary>A path of this repository that doesn't exist.</summary>
    Path,

    /// <summary>A command names a project, solution or script that doesn't exist.</summary>
    Command,

    /// <summary>Claude doesn't read the <c>AGENTS.md</c>, because of this file.</summary>
    HidesAgents,
}

/// <summary>Something a rules file tells an agent that isn't so.</summary>
/// <param name="Name">What doesn't exist, as the file has it.</param>
/// <param name="Line">0-based.</param>
/// <param name="Column">0-based.</param>
public sealed record AgentRulesProblem(AgentRulesProblemKind Kind, string Name, int Line, int Column, int Length);

/// <summary>
/// Checks a rules file against the files on the disk (M93). It says only what it's sure of: a path counts as the
/// repository's when its first folder is there, so a branch, a media type or an example isn't taken for a broken path.
/// </summary>
public static partial class AgentRulesCheck
{
    /// <summary>Folders that come and go: a path in them isn't broken because it isn't there now.</summary>
    private static readonly HashSet<string> s_made = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules", "TestResults", "artifacts", "dist", "publish", ".git", ".vs" };

    private static readonly string[] s_projects = [".sln", ".slnx", ".slnf", ".csproj", ".fsproj", ".vbproj", ".proj"];

    /// <summary>What a path in prose or a command can't hold: a pattern, a placeholder, a variable.</summary>
    [GeneratedRegex(@"[*?<>{}$|""'`,;%…#]|\.\.\.", RegexOptions.CultureInvariant)]
    private static partial Regex NotAPath();

    /// <summary>A line number at a path's end (<c>src/App.cs:12</c>, <c>#L10</c>).</summary>
    [GeneratedRegex(@"(:\d+([:-]\d+)?|#L\d+(-L\d+)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex Position();

    /// <summary>The problems of <paramref name="file"/> with the text <paramref name="text"/>. Reads the disk: not on the UI thread.</summary>
    public static IReadOnlyList<AgentRulesProblem> Check(AgentRulesFile file, string text, string root, IReadOnlyList<AgentRulesFile> all)
    {
        var problems = new List<AgentRulesProblem>();
        var folder = Path.GetDirectoryName(file.Path)!;
        string[] bases = [.. new[] { folder, file.Scope, root }.Distinct(AgentPaths)];
        void Add(AgentRulesProblemKind kind, string name, AgentRulesSpan span, int offset = 0) =>
            problems.Add(new(kind, name, span.Line, span.Column + offset, name.Length));

        foreach (var span in AgentRulesText.Read(text))
        {
            switch (span.Kind)
            {
                case AgentRulesSpanKind.Link when LocalTarget(span.Text) is { } target:
                    // A link from the root (/docs/x.md) is the repository's, as GitHub reads it.
                    var at = target.StartsWith('/') ? Combine(root, target.TrimStart('/')) : Combine(folder, target);
                    if (at is not null && !Path.Exists(at))
                    {
                        Add(AgentRulesProblemKind.Link, span.Text, span);
                    }

                    break;
                case AgentRulesSpanKind.Import when IsImport(file, span.Text) && Combine(folder, Home(span.Text)) is { } import && !File.Exists(import):
                    Add(AgentRulesProblemKind.Import, "@" + span.Text, span, -1);
                    break;
                case AgentRulesSpanKind.Code or AgentRulesSpanKind.Command:
                    CheckCode(span, bases, Add);
                    break;
            }
        }

        if (HidesAgents(file, text, all) is { } hidden)
        {
            problems.Add(new(AgentRulesProblemKind.HidesAgents, hidden.RelativePath, 0, 0, text.AsSpan().IndexOfAny('\r', '\n') is var end and >= 0 ? end : text.Length));
        }

        return problems;
    }

    /// <summary>
    /// The <c>AGENTS.md</c> Claude doesn't read because of <paramref name="file"/>: one beside it (or beside its
    /// <c>.claude</c> folder) that no Claude file there imports. Claude reads it by itself only where it has no file of
    /// its own.
    /// </summary>
    public static AgentRulesFile? HidesAgents(AgentRulesFile file, string text, IReadOnlyList<AgentRulesFile> all) =>
        file.IsClaudeProject && all.FirstOrDefault(f => f.Kind == AgentRulesKind.Agents && AgentPaths.Equals(f.Scope, file.Scope)) is { } agents
            && !Imports(file, text, agents.Path) && !SameFile(file.Path, agents.Path)
            && !all.Any(f => f != file && f.IsClaudeProject && AgentPaths.Equals(f.Scope, file.Scope) && ImportsOnDisk(f, agents.Path))
            ? agents : null;

    /// <summary>Whether <paramref name="text"/> imports <paramref name="target"/> with an <c>@path</c>.</summary>
    public static bool Imports(AgentRulesFile file, string text, string target) =>
        AgentRulesText.Read(text).Any(s => s.Kind == AgentRulesSpanKind.Import && Combine(Path.GetDirectoryName(file.Path)!, Home(s.Text)) is { } path && AgentPaths.Equals(path, target));

    private static bool ImportsOnDisk(AgentRulesFile file, string target)
    {
        try
        {
            return SameFile(file.Path, target) || Imports(file, File.ReadAllText(file.Path), target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether a file is a link to another (<c>CLAUDE.md</c> linked to <c>AGENTS.md</c>).</summary>
    private static bool SameFile(string path, string target)
    {
        try
        {
            return new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true) is { } link && AgentPaths.Equals(link.FullName, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>File names compare as the file system does.</summary>
    internal static StringComparer AgentPaths => Activity.AgentActivity.PathComparer;

    private static void CheckCode(AgentRulesSpan span, string[] bases, Action<AgentRulesProblemKind, string, AgentRulesSpan, int> add)
    {
        var text = span.Text;
        var words = Words(text).TakeWhile(w => !w.Text.StartsWith('#')).ToList(); // the rest is a comment
        if (words.Count == 0 || (span.Kind == AgentRulesSpanKind.Code && words.Count > 1 && bases.Any(b => Combine(b, text) is { } whole && Path.Exists(whole))))
        {
            return; // nothing, or one path with spaces
        }

        // cd changes the folder the next words are read from, and mkdir makes one: nothing sure to say about them.
        var isCommand = span.Kind == AgentRulesSpanKind.Command || words.Count > 1;
        if (isCommand && words.Exists(w => w.Text is "cd" or "pushd" or "mkdir" or "md"))
        {
            return;
        }

        if (isCommand && NpmScript(words, bases) is { } script)
        {
            add(AgentRulesProblemKind.Command, script.Text, span, script.At);
        }

        var output = false;
        var previous = string.Empty;
        foreach (var (word, at) in words)
        {
            // What a command writes needn't be there: > file, -o folder, --output folder.
            var written = output;
            output = word is "-o" or "--output" or "--results-directory" or ">" or ">>";
            // A folder an option names may be one the command makes: --user-data-dir .work/data.
            var optional = isCommand && previous.StartsWith('-') && previous is not ("--project" or "--solution") && !Path.HasExtension(word);
            previous = word;
            var name = Position().Replace(word, string.Empty);
            if (written || optional || name.Length == 0 || name.StartsWith('-') || NotAPath().IsMatch(name) || name.Contains("://", StringComparison.Ordinal) || Path.IsPathRooted(name) || name.StartsWith('~'))
            {
                continue;
            }

            var project = isCommand && s_projects.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
            if (!project && (name.Contains(' ', StringComparison.Ordinal) || !IsOfRepository(name, bases))) // a quoted sentence isn't a path
            {
                continue;
            }

            if (!bases.Any(b => Combine(b, name) is { } path && Path.Exists(path)))
            {
                add(isCommand ? AgentRulesProblemKind.Command : AgentRulesProblemKind.Path, name, span, at);
            }
        }
    }

    /// <summary>Whether a relative path is one of this repository's: it has a folder, and its first one is there.</summary>
    private static bool IsOfRepository(string name, string[] bases)
    {
        var parts = name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).SkipWhile(p => p == ".").ToArray();
        return parts.Length > 1 && parts[0] != ".." && !parts.Any(s_made.Contains) && bases.Any(b => Directory.Exists(Path.Combine(b, parts[0])));
    }

    /// <summary>The script <c>npm run x</c> (or <c>yarn</c>, <c>pnpm</c>) names, when no <c>package.json</c> here has it.</summary>
    private static (string Text, int At)? NpmScript(List<(string Text, int At)> words, string[] bases)
    {
        var at = words.FindIndex(w => w.Text is "npm" or "pnpm" or "yarn");
        if (at < 0 || at + 2 >= words.Count || words[at + 1].Text is not ("run" or "run-script") || words[at + 2].Text.StartsWith('-') || NotAPath().IsMatch(words[at + 2].Text)
            || words.Exists(w => w.Text is "--prefix" or "-C" or "--workspace" or "-w" or "--filter" or "--cwd"))
        {
            return null;
        }

        var packages = bases.Select(b => Path.Combine(b, "package.json")).Where(File.Exists).ToList();
        return packages.Count > 0 && !packages.Any(p => Scripts(p) is not { } scripts || scripts.Contains(words[at + 2].Text)) ? words[at + 2] : null;
    }

    /// <summary>A <c>package.json</c>'s scripts; null when it can't be read.</summary>
    internal static IReadOnlyList<string>? Scripts(string package)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(package), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Object
                ? [.. scripts.EnumerateObject().Select(s => s.Name)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<(string Text, int At)> Words(string text)
    {
        for (var i = 0; i < text.Length;)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }

            // A quoted word, as a path with spaces is given, without its quotes.
            if (text[i] is '"' or '\'' && text.IndexOf(text[i], i + 1) is var close and > 0 && (close + 1 == text.Length || char.IsWhiteSpace(text[close + 1])))
            {
                yield return (text[(i + 1)..close], i + 1);
                i = close + 1;
                continue;
            }

            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            yield return (text[start..i], start);
        }
    }

    /// <summary>A link's file without its anchor, unescaped; null for a web address, an anchor or a mail address.</summary>
    private static string? LocalTarget(string target)
    {
        var path = target.Split('#', '?')[0];
        return path.Length == 0 || path.Contains(':', StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) || NotAPath().IsMatch(path) ? null : Uri.UnescapeDataString(path);
    }

    /// <summary>Whether <c>@text</c> is an import: Claude's and Gemini's, of a Markdown file or a path; not a person or a package.</summary>
    private static bool IsImport(AgentRulesFile file, string text) =>
        file.Kind != AgentRulesKind.Copilot && !NotAPath().IsMatch(text)
        && (text.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || text.StartsWith("./", StringComparison.Ordinal) || text.StartsWith("../", StringComparison.Ordinal) || text.StartsWith("~/", StringComparison.Ordinal));

    private static string Home(string path) =>
        path.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]) : path;

    private static string? Combine(string folder, string path)
    {
        try
        {
            return Path.GetFullPath(path.Replace('\\', Path.DirectorySeparatorChar), folder);
        }
        catch (ArgumentException)
        {
            return null; // a character no path has
        }
    }
}
