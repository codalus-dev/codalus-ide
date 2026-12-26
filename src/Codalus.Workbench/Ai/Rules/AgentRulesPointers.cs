namespace Codalus.Workbench.Ai.Rules;

/// <summary>A file that must import an <c>AGENTS.md</c> for its agent to follow it (M93).</summary>
/// <param name="Path">The file to change, or to create.</param>
/// <param name="Import">The line to add: <c>@AGENTS.md</c>, or <c>@../AGENTS.md</c> from <c>.claude</c>.</param>
public sealed record AgentRulesPointer(string Path, string Import, bool Creates);

/// <summary>
/// One source of rules (D86): <c>AGENTS.md</c>. Codex, GitHub Copilot, OpenCode and goose read it, and Claude does where
/// it has no file of its own, so only the others get a line that imports it: a Claude file beside it, and
/// <c>GEMINI.md</c> when Gemini CLI is used.
/// </summary>
public static class AgentRulesPointers
{
    /// <summary>The pointers the <c>AGENTS.md</c> at the root needs. Reads the disk: not on the UI thread.</summary>
    public static IReadOnlyList<AgentRulesPointer> Missing(string root, IReadOnlyList<AgentRulesFile> files, bool usesGemini)
    {
        var agents = Path.Combine(root, AgentRulesFiles.AgentsFile);
        var here = files.Where(f => AgentRulesCheck.AgentPaths.Equals(f.Scope, Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)))).ToList();
        var missing = new List<AgentRulesPointer>();

        // The shared file first: CLAUDE.local.md is the user's own, not committed.
        if (here.Where(f => f.IsClaudeProject).OrderBy(f => f.Path.EndsWith("CLAUDE.local.md", StringComparison.Ordinal)).ToList() is [var claude, ..] all
            && all.All(f => AgentRulesCheck.HidesAgents(f, Text(f.Path), [f, new AgentRulesFile(agents, AgentRulesFiles.AgentsFile, AgentRulesKind.Agents)]) is not null))
        {
            missing.Add(new(claude.Path, "@" + AgentRulesFiles.Relative(Path.GetDirectoryName(claude.Path)!, agents), Creates: false));
        }

        if (here.Find(f => f.Kind == AgentRulesKind.Gemini) is { } gemini)
        {
            if (!AgentRulesCheck.Imports(gemini, Text(gemini.Path), agents))
            {
                missing.Add(new(gemini.Path, "@" + AgentRulesFiles.AgentsFile, Creates: false));
            }
        }
        else if (usesGemini)
        {
            missing.Add(new(Path.Combine(root, AgentRulesFiles.GeminiFile), "@" + AgentRulesFiles.AgentsFile, Creates: true));
        }

        return missing;
    }

    /// <summary><paramref name="text"/> with the import as its first line, in its own line endings.</summary>
    public static string Add(string text, string import)
    {
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return text.Trim().Length == 0 ? import + newLine : import + newLine + newLine + text;
    }

    private static string Text(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }
}
