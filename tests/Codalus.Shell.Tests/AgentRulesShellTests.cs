using System.Text.Json;
using Avalonia.Headless.XUnit;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Projects;

namespace Codalus.Shell.Tests;

/// <summary>
/// M93 in the shell: the Agent Rules node, the problems of rules files as they're edited, a first <c>AGENTS.md</c> from
/// the solution, the imports other agents need, and <c>get_project_rules</c>.
/// </summary>
public sealed class AgentRulesShellTests
{
    private static async Task<string> OpenAsync(ShellFixture f, Action<string>? prepare = null)
    {
        var solution = f.CopyFixture();
        var folder = Path.GetDirectoryName(solution)!;
        Directory.CreateDirectory(Path.Combine(folder, ".git")); // the repository's root
        prepare?.Invoke(folder);
        await f.Shell.Workbench.Settings.SetAsync(ShellHost.RestoreOnOpenSetting, false, Codalus.Workbench.Settings.SettingScope.User, TestContext.Current.CancellationToken);
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(solution);
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Progress is { Completed: true } && f.Shell.AgentRulesRoot is not null, 60);
        return folder;
    }

    private static string[] Rows(ShellFixture f) =>
        [.. f.Shell.Explorer.Rows.Where(r => r.Node.Kind is ExplorerNodeKind.AgentRules or ExplorerNodeKind.AgentRule).Select(r => r.Node.Name)];

    private static string[] Problems(ShellFixture f, string path) => [.. f.Shell.Languages.Diagnostics.For(path).Select(d => $"{d.Code} {d.Range.Start.Line + 1}")];

    [AvaloniaFact]
    public async Task The_node_lists_the_rules_files_and_their_problems_follow_the_text()
    {
        await using var f = ShellFixture.Create();
        var folder = await OpenAsync(f, folder => File.WriteAllText(Path.Combine(folder, "CLAUDE.md"), "See [this](gone.md).\n"));
        var claude = Path.Combine(folder, "CLAUDE.md");
        await ShellFixture.PumpUntil(() => Rows(f).Length > 0 && Problems(f, claude).Length > 0);
        Assert.Equal(["Agent Rules"], Rows(f)); // closed, after the solution
        Assert.Equal(["AGR001 1"], Problems(f, claude));

        f.Shell.Explorer.Toggle(f.Shell.Explorer.Rows.Single(r => r.Id == SolutionTree.AgentRulesId));
        await ShellFixture.PumpUntil(() => Rows(f).Length == 2);
        var row = f.Shell.Explorer.Rows.Single(r => r.Node.Kind == ExplorerNodeKind.AgentRule);
        Assert.Equal("CLAUDE.md", row.Node.Name);
        Assert.Equal(Controls.FileIcons.ForFile("CLAUDE.md"), row.Icon); // as anywhere else, not a plain file's
        await f.Shell.Explorer.ActivateAsync(row);
        Assert.Equal(claude, f.Shell.ActiveEditor?.Model.Path);

        // As edited, before it's saved.
        f.Shell.ActiveEditor!.Model.Text.Text = "Fine.\n\n@none.md\n";
        await ShellFixture.PumpUntil(() => Problems(f, claude) is ["AGR002 3"], describe: () => string.Join(", ", Problems(f, claude)));

        // Another program's new file, seen by the watcher.
        File.WriteAllText(Path.Combine(folder, "src", "GEMINI.md"), "Theirs.\n");
        await ShellFixture.PumpUntil(() => Rows(f).Contains("src/GEMINI.md"));

        // Off: none.
        await f.Shell.Workbench.Settings.SetAsync(ShellHost.CheckAgentRulesSetting, false, Codalus.Workbench.Settings.SettingScope.User, TestContext.Current.CancellationToken);
        await ShellFixture.PumpUntil(() => Problems(f, claude).Length == 0);
    }

    [AvaloniaFact]
    public async Task Generate_writes_the_solutions_rules_to_check_and_offers_the_import_claude_needs()
    {
        await using var f = ShellFixture.Create();
        var folder = await OpenAsync(f, folder => File.WriteAllText(Path.Combine(folder, "CLAUDE.md"), "Ours.\n"));
        var (agents, claude) = (Path.Combine(folder, "AGENTS.md"), Path.Combine(folder, "CLAUDE.md"));

        await f.ExecuteAsync("ai.rules.generate");
        var model = f.Shell.ActiveEditor!.Model;
        Assert.Equal(agents, model.Path);
        Assert.True(model.IsModified); // closing it asks
        Assert.False(File.Exists(agents));
        Assert.Contains("dotnet build " + Path.GetFileName(f.Shell.Solutions.Solution!.Path), model.Text.Text, StringComparison.Ordinal);
        foreach (var project in f.Shell.Solutions.Projects.Values)
        {
            // QA: a console app with launch profiles was called a web app.
            Assert.Contains($": {project.Name}, {(project.OutputType == "Exe" ? "a program" : "a library")}", model.Text.Text, StringComparison.Ordinal);
        }

        // Checked as it's written, before its first save; the text without the mistake has none.
        model.Text.Insert(0, "Run the tests in `src/Nowhere/Tests.cs`.\n");
        await ShellFixture.PumpUntil(() => Problems(f, agents).Length == 1, describe: () => string.Join(", ", Problems(f, agents)));
        model.Text.UndoStack.Undo();
        await ShellFixture.PumpUntil(() => Problems(f, agents).Length == 0, describe: () => string.Join(", ", Problems(f, agents)));

        await f.RunAsync("file.save");
        await ShellFixture.PumpUntil(() => File.Exists(agents) && Problems(f, claude) is ["AGR005 1"], describe: () => string.Join(", ", Problems(f, claude)));
        Assert.Empty(Problems(f, agents)); // what it says is so
        await ShellFixture.PumpUntil(() => f.Shell.Workbench.Notifications.Items.Any(n => n.Actions.Contains("Import It")));
        f.Shell.Workbench.Notifications.Choose(f.Shell.Workbench.Notifications.Items.Single(n => n.Actions.Contains("Import It")), "Import It");
        await ShellFixture.PumpUntil(() => ShellFixture.ReadText(claude) == "@AGENTS.md\n\nOurs.\n");
        await ShellFixture.PumpUntil(() => Problems(f, claude).Length == 0);

        // Again: what's there is opened, never written over.
        File.WriteAllText(agents, "# Mine\n");
        await f.ExecuteAsync("ai.rules.generate");
        Assert.Equal(agents, f.Shell.ActiveEditor!.Model.Path);
        Assert.Equal("# Mine\n", File.ReadAllText(agents));
    }

    [AvaloniaFact]
    public async Task Import_with_nothing_to_import_offers_to_generate_it_and_takes_an_open_offer_away()
    {
        // QA: it said so in the status bar only, and an offer it had answered stayed open.
        await using var f = ShellFixture.Create();
        var folder = await OpenAsync(f);
        var notifications = f.Shell.Workbench.Notifications;
        f.Shell.Run("ai.rules.import");
        await ShellFixture.PumpUntil(() => notifications.Items.Any(n => n.Actions.Contains("Generate It")));
        notifications.Choose(notifications.Items.Single(n => n.Actions.Contains("Generate It")), "Generate It");
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Model is { IsModified: true } model && model.Path == Path.Combine(folder, "AGENTS.md"));

        File.WriteAllText(Path.Combine(folder, "GEMINI.md"), "Ours.\n");
        await f.RunAsync("file.save");
        await ShellFixture.PumpUntil(() => notifications.Items.Any(n => n.Actions.Contains("Import It")));
        await f.ExecuteAsync("ai.rules.import");
        Assert.DoesNotContain(notifications.Items, n => n.Actions.Contains("Import It"));
        Assert.Equal("@AGENTS.md\n\nOurs.\n", File.ReadAllText(Path.Combine(folder, "GEMINI.md")));
    }

    [AvaloniaFact]
    public async Task Agents_ask_for_the_rules_that_hold_for_a_file()
    {
        await using var f = ShellFixture.Create();
        var folder = await OpenAsync(f, folder =>
        {
            File.WriteAllText(Path.Combine(folder, "AGENTS.md"), "Root rules.\n");
            File.WriteAllText(Path.Combine(folder, "CLAUDE.local.md"), "Private.\n");
            File.WriteAllText(Path.Combine(folder, ".codalusignore"), "CLAUDE.local.md\n");
            Directory.CreateDirectory(Path.Combine(folder, "web"));
            File.WriteAllText(Path.Combine(folder, "web", "AGENTS.md"), "Web rules.\n");
        });
        async Task<string> Rules(string json) => (await f.Shell.IdeToolAsync("get_project_rules", JsonElement.Parse(json), "Claude", CancellationToken.None)).Text;

        var root = await Rules("{}");
        Assert.StartsWith("=== AGENTS.md", root, StringComparison.Ordinal);
        Assert.Contains("- web/AGENTS.md", root, StringComparison.Ordinal);
        Assert.DoesNotContain("Web rules.", root, StringComparison.Ordinal);
        Assert.DoesNotContain("local", root, StringComparison.Ordinal);

        var web = await Rules("""{"path":"web/site.css"}""");
        Assert.True(web.IndexOf("Root rules.", StringComparison.Ordinal) < web.IndexOf("Web rules.", StringComparison.Ordinal), web);
    }
}
