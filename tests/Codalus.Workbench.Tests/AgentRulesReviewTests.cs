using Codalus.Workbench.Ai.Rules;

namespace Codalus.Workbench.Tests;

/// <summary>Which of a repository's rules go with a review of a change (M94).</summary>
public sealed class AgentRulesReviewTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("codalus-rules-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string path, string text)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    private async Task<string[]> For(params string[] changed) =>
        [.. (await AgentRulesReview.ForAsync(_root, changed.Select(c => Path.GetFullPath(Path.Combine(_root, c))), TestContext.Current.CancellationToken)).Select(i => i.Label.Replace('\\', '/'))];

    [Fact]
    public async Task The_rules_of_the_folders_that_hold_a_changed_file_go_with_it()
    {
        Write("AGENTS.md", "Use file-scoped namespaces.\n");
        Write("src/Web/AGENTS.md", "Validate every input.\n");
        Write("src/WebTools/AGENTS.md", "Not for the site.\n");
        Write("CLAUDE.md", "The same for one agent.\n");

        Assert.Equal(["AGENTS.md", "src/Web/AGENTS.md"], await For("src/Web/Login.cs"));
        Assert.Equal(["AGENTS.md"], await For("docs/readme.txt"));
    }

    [Fact]
    public async Task Without_an_AGENTS_file_one_other_agents_rules_are_read_and_a_pointer_alone_is_none()
    {
        Assert.Empty(await For("a.cs"));

        Write("CLAUDE.md", "@AGENTS.md\n");
        Assert.Empty(await For("a.cs"));

        Write(".github/copilot-instructions.md", "Write tests.\n");
        Assert.Equal([".github/copilot-instructions.md"], await For("a.cs"));

        Write("CLAUDE.md", "@AGENTS.md\nNo regions.\n");
        Assert.Equal(["CLAUDE.md"], await For("a.cs"));
    }

    [Fact]
    public async Task A_long_rules_file_is_cut()
    {
        Write("AGENTS.md", new string('x', AgentRulesReview.MaxCharacters + 5));

        Assert.Equal(AgentRulesReview.MaxCharacters, Assert.Single(await AgentRulesReview.ForAsync(_root, [Path.Combine(_root, "a.cs")], TestContext.Current.CancellationToken)).Content.Length);
    }
}
