namespace Codalus.Workbench.Ai.Rules;

/// <summary>The rules that hold for changed files (M94): what a review of them is guided by.</summary>
public static class AgentRulesReview
{
    /// <summary>The most characters of one rules file in a review: they come after the change itself.</summary>
    internal const int MaxCharacters = 20_000;

    /// <summary>
    /// The rules files of <paramref name="root"/> whose folder holds a changed file, the repository's first: every
    /// <c>AGENTS.md</c>, or where the repository has none the files of one other agent (Claude's, Copilot's, Gemini's), as
    /// their rules mostly say the same. A file with nothing but a link to another is left out.
    /// </summary>
    public static async Task<IReadOnlyList<AiContextItem>> ForAsync(string root, IEnumerable<string> changed, CancellationToken cancellationToken)
    {
        var files = await Task.Run(() => AgentRulesFiles.Find(root, cancellationToken), cancellationToken).ConfigureAwait(false);
        var paths = changed.ToList();
        AgentRulesKind[] order = [AgentRulesKind.Agents, AgentRulesKind.Claude, AgentRulesKind.Copilot, AgentRulesKind.Gemini];
        foreach (var kind in order)
        {
            var items = new List<AiContextItem>();
            foreach (var file in files.Where(f => f.Kind == kind && paths.Any(p => p.StartsWith(Path.TrimEndingDirectorySeparator(f.Scope) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))))
            {
                try
                {
                    var text = await File.ReadAllTextAsync(file.Path, cancellationToken).ConfigureAwait(false);
                    if (text.Split('\n').Any(l => l.Trim() is { Length: > 0 } line && line[0] != '@'))
                    {
                        items.Add(new AiContextItem(AiContextKind.Rules, file.RelativePath, text.Length > MaxCharacters ? text[..MaxCharacters] : text) { Path = file.Path, Language = "markdown" });
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            if (items.Count > 0)
            {
                return items;
            }
        }

        return [];
    }
}
