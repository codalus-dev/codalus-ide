namespace Codalus.Workbench.Ai.Rules;

/// <summary>Whose rules a file holds: every agent's that reads <c>AGENTS.md</c>, or one agent's own.</summary>
public enum AgentRulesKind
{
    /// <summary><c>AGENTS.md</c>: Codex, GitHub Copilot, Grok Build, OpenCode, goose, and Claude where it has no file of its own.</summary>
    Agents,

    /// <summary><c>CLAUDE.md</c>, <c>CLAUDE.local.md</c> and <c>.claude/rules/*.md</c>.</summary>
    Claude,

    /// <summary><c>GEMINI.md</c>.</summary>
    Gemini,

    /// <summary><c>.github/copilot-instructions.md</c> and <c>.github/instructions/*.instructions.md</c>.</summary>
    Copilot,
}

/// <summary>A rules file agents read (M93).</summary>
/// <param name="Path">Its full path.</param>
/// <param name="RelativePath">Its path from the rules' root, with <c>/</c>.</param>
public sealed record AgentRulesFile(string Path, string RelativePath, AgentRulesKind Kind)
{
    /// <summary>The folder whose files it's about: its own, or the one that holds its <c>.claude</c> or <c>.github</c> folder.</summary>
    public string Scope
    {
        get
        {
            var folder = System.IO.Path.GetDirectoryName(Path)!;
            for (var at = folder; at is not null; at = System.IO.Path.GetDirectoryName(at))
            {
                if (System.IO.Path.GetFileName(at) is ".claude" or ".github")
                {
                    return System.IO.Path.GetDirectoryName(at) ?? folder;
                }
            }

            return folder;
        }
    }

    /// <summary>A file Claude reads at its start in place of <c>AGENTS.md</c> (not <c>.claude/rules</c>, which it reads beside it).</summary>
    public bool IsClaudeProject => Kind == AgentRulesKind.Claude && System.IO.Path.GetFileName(Path) is var name
        && (name.Equals("CLAUDE.md", StringComparison.Ordinal) || name.Equals("CLAUDE.local.md", StringComparison.Ordinal));
}

/// <summary>Finds the rules files of a repository or folder (M93): each agent's, nested ones too.</summary>
public static class AgentRulesFiles
{
    public const string AgentsFile = "AGENTS.md";
    public const string ClaudeFile = "CLAUDE.md";
    public const string GeminiFile = "GEMINI.md";

    /// <summary>The most files listed, and folders looked into: a huge tree isn't walked to its end.</summary>
    internal const int MaxFiles = 200;
    internal const int MaxFolders = 20_000;

    /// <summary>Folders that hold no rules of the user's: build output, packages, tools' own state.</summary>
    private static readonly HashSet<string> s_skipped = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules", "TestResults", "artifacts", "packages" };

    /// <summary>
    /// The folder whose rules hold for <paramref name="folder"/>: its repository's root, or itself outside one. A home
    /// folder kept in a repository (dotfiles) isn't a project's.
    /// </summary>
    public static string RootOf(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        for (var at = folder; at is not null && !AgentRulesCheck.AgentPaths.Equals(at, home); at = Path.GetDirectoryName(at))
        {
            if (Path.Exists(Path.Combine(at, ".git")))
            {
                return at;
            }
        }

        return folder;
    }

    /// <summary>
    /// The rules files under <paramref name="root"/>, the nearest to it first. Folders whose name starts with a dot are
    /// left out (but <c>.claude</c> and <c>.github</c>), and so are links, build output, packages and other repositories'
    /// checkouts (worktrees and submodules have rules of their own).
    /// </summary>
    public static IReadOnlyList<AgentRulesFile> Find(string root, CancellationToken cancellationToken)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var found = new List<AgentRulesFile>();
        var folders = new Queue<string>([root]);
        for (var looked = 0; looked < MaxFolders && folders.Count > 0 && found.Count < MaxFiles; looked++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = folders.Dequeue();
            try
            {
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    if (entry is FileInfo)
                    {
                        if (At(root, entry.FullName) is { } file)
                        {
                            found.Add(file);
                        }
                    }
                    else if (entry.LinkTarget is null && Enters(root, entry.FullName, entry.Name))
                    {
                        folders.Enqueue(entry.FullName);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Gone or not readable: its files aren't the user's to edit here.
            }
        }

        return [.. found.OrderBy(f => f.RelativePath.Count(c => c == '/')).ThenBy(f => f.Kind).ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The rules file at <paramref name="path"/>, on the disk or to be; null when a file there isn't one.</summary>
    public static AgentRulesFile? At(string root, string path) => KindOf(root, path) is { } kind ? new AgentRulesFile(path, Relative(root, path), kind) : null;

    /// <summary>Whether <paramref name="path"/>, under <paramref name="root"/>, is a rules file, and whose.</summary>
    public static AgentRulesKind? KindOf(string root, string path)
    {
        var parts = Relative(root, path).Split('/');
        var name = parts[^1];
        if (parts.Contains("..") || !name.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // The innermost of the agents' own folders the file is in, and what's between.
        var own = Array.FindLastIndex(parts, parts.Length - 1, p => p is ".claude" or ".github");
        if (own < 0)
        {
            return name switch
            {
                AgentsFile => AgentRulesKind.Agents,
                ClaudeFile or "CLAUDE.local.md" => AgentRulesKind.Claude,
                GeminiFile => AgentRulesKind.Gemini,
                _ => null,
            };
        }

        var inside = parts[(own + 1)..];
        if (parts[own] == ".claude")
        {
            return inside switch
            {
                [ClaudeFile] => AgentRulesKind.Claude,
                [AgentsFile] => AgentRulesKind.Agents,
                ["rules", ..] => AgentRulesKind.Claude,
                _ => null,
            };
        }

        return inside switch
        {
            ["copilot-instructions.md"] => AgentRulesKind.Copilot,
            ["instructions", ..] when name.EndsWith(".instructions.md", StringComparison.OrdinalIgnoreCase) => AgentRulesKind.Copilot,
            _ => null,
        };
    }

    private static bool Enters(string root, string path, string name)
    {
        var parts = Relative(root, path).Split('/');
        var own = Array.FindLastIndex(parts, p => p is ".claude" or ".github");
        if (own >= 0)
        {
            // Only the folders of rules: .claude also holds skills, commands, and worktrees with a copy of everything.
            return own == parts.Length - 1 || parts[own + 1] == (parts[own] == ".claude" ? "rules" : "instructions");
        }

        return !name.StartsWith('.') && !s_skipped.Contains(name) && !Path.Exists(Path.Combine(path, ".git"));
    }

    internal static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
}
