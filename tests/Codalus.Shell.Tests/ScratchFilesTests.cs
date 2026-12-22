using Avalonia.Headless.XUnit;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Projects;
using Codalus.Workbench.Scratches;

namespace Codalus.Shell.Tests;

/// <summary>
/// M85's scratch files in the shell: New Scratch File opens one, Solution Explorer shows them under Scratches with no
/// solution open, renames follow the tab and refuse a taken name, and Delete asks, then closes the tab.
/// </summary>
public sealed class ScratchFilesTests
{
    [AvaloniaFact]
    public async Task A_new_scratch_shows_under_Scratches_with_no_solution_open_and_opens_in_the_editor()
    {
        await using var f = ShellFixture.Create();
        var explorer = f.Shell.Explorer;
        Assert.False(explorer.HasScratches);
        Assert.False(explorer.ShowsTree);

        await f.Shell.NewScratchFileAsync("plaintext");

        var path = Path.Combine(f.Shell.Scratches.Folder, "scratch.txt");
        Assert.Equal(path, f.Shell.ActiveEditor?.Model.Path);
        Assert.True(f.Shell.IsScratch(path));
        Assert.True(f.Shell.Workbench.Context.GetValue("activeDocumentIsScratch") is true);

        // The node opens for the new scratch (it was closed before there was one), below the "No solution" message.
        await ShellFixture.PumpUntil(() => explorer.Rows.Any(r => r.Id == "scratch:" + path));
        Assert.True(explorer.HasScratches);
        Assert.True(explorer.ShowsTree);
        Assert.False(explorer.HasSolution);
        var root = Assert.Single(explorer.Rows, r => r.Id == SolutionTree.ScratchesId);
        Assert.True(root.IsExpanded);
        Assert.Equal(0, root.Depth);
        Assert.Equal(1, explorer.Rows.Single(r => r.Id == "scratch:" + path).Depth);
    }

    [AvaloniaFact]
    public async Task Start_Without_Debugging_and_the_scratch_commands_need_a_scratch_not_a_solution()
    {
        // QA: Ctrl+F5 did nothing on a C# scratch with no solution open, its enablement asked for a solution.
        await using var f = ShellFixture.Create();
        var commands = f.Shell.Workbench.Commands;
        Assert.False(commands.IsEnabled("run.startWithoutDebugging"));
        Assert.False(commands.IsEnabled("scratches.run"));
        Assert.True(commands.IsEnabled("scratches.new"));

        await f.Shell.NewScratchFileAsync("plaintext");

        Assert.True(commands.IsEnabled("run.startWithoutDebugging"));
        Assert.True(commands.IsEnabled("scratches.run"));
        Assert.True(commands.IsEnabled("scratches.debug"));
        Assert.False(commands.IsEnabled("scratches.copyToProject")); // no project to copy it to
    }

    [AvaloniaFact]
    public async Task With_a_solution_open_Scratches_comes_after_it_and_opens_for_a_new_scratch()
    {
        // QA found the node closed with a solution open (it opens by itself only when there's no solution): the new
        // scratch was in the editor, not in the tree.
        await using var f = ShellFixture.Create();
        var solution = f.CopyFixture();
        await f.Shell.Workbench.Settings.SetAsync(ShellHost.RestoreOnOpenSetting, false, Codalus.Workbench.Settings.SettingScope.User, TestContext.Current.CancellationToken);
        f.Shell.Trust.Trust(Path.GetDirectoryName(Path.GetDirectoryName(solution))!);
        await f.Shell.OpenSolutionAsync(solution);
        var explorer = f.Shell.Explorer;
        await ShellFixture.PumpUntil(() => explorer.HasSolution && explorer.Rows.Count > 1);

        await f.Shell.NewScratchFileAsync("plaintext");

        var path = Path.Combine(f.Shell.Scratches.Folder, "scratch.txt");
        await ShellFixture.PumpUntil(() => explorer.Rows.Any(r => r.Id == "scratch:" + path), describe: () => string.Join(", ", explorer.Rows.Select(r => r.Id)));
        var rows = explorer.Rows.ToList();
        var root = rows.FindIndex(r => r.Id == SolutionTree.ScratchesId);
        Assert.Equal(0, rows[root].Depth);
        Assert.True(rows[root].IsExpanded);
        Assert.Equal(rows.Count - 2, root); // last, after the solution's rows
        Assert.Equal("scratch:" + path, rows[^1].Id);
    }

    [AvaloniaFact]
    public async Task Rename_checks_the_name_and_the_tab_follows()
    {
        await using var f = ShellFixture.Create();
        await f.Shell.NewScratchFileAsync("plaintext");
        await f.Shell.NewScratchFileAsync("plaintext");
        var first = Path.Combine(f.Shell.Scratches.Folder, "scratch.txt");
        var second = Path.Combine(f.Shell.Scratches.Folder, "scratch_1.txt");

        Assert.Null(f.Shell.ValidateScratchName(second, "notes.txt"));
        Assert.Null(f.Shell.ValidateScratchName(second, "SCRATCH_1.txt")); // its own name, in another case
        Assert.NotNull(f.Shell.ValidateScratchName(second, "scratch.txt")); // taken
        Assert.NotNull(f.Shell.ValidateScratchName(second, "sub/notes.txt"));
        Assert.NotNull(f.Shell.ValidateScratchName(second, ".notes"));
        Assert.NotNull(f.Shell.ValidateScratchName(second, "Directory.Build.props"));
        Assert.NotNull(f.Shell.ValidateScratchName(second, " "));

        var renaming = f.Shell.RenameScratchAsync(second);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        Assert.Equal("scratch_1.txt", f.Shell.Dialogs.InputText);
        f.Shell.Dialogs.InputText = "notes.txt";
        f.Shell.Dialogs.Accept();
        await renaming;

        var renamed = Path.Combine(f.Shell.Scratches.Folder, "notes.txt");
        Assert.True(File.Exists(renamed));
        Assert.False(File.Exists(second));
        Assert.Contains(f.Shell.Editors, e => e.Model.Path == renamed);
        Assert.DoesNotContain(f.Shell.Editors, e => e.Model.Path == second);
        Assert.True(File.Exists(first));
    }

    [AvaloniaFact]
    public async Task Delete_asks_then_closes_the_tab_and_removes_the_file()
    {
        await using var f = ShellFixture.Create();
        await f.Shell.NewScratchFileAsync("plaintext");
        var path = Path.Combine(f.Shell.Scratches.Folder, "scratch.txt");

        // Cancel is the default: Enter keeps it.
        var keeping = f.Shell.DeleteScratchAsync(path);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        f.Shell.Dialogs.Accept();
        await keeping;
        Assert.True(File.Exists(path));

        var deleting = f.Shell.DeleteScratchAsync(path);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        f.Shell.Dialogs.Buttons.Single(b => b.Label == "Delete").Command.Execute(null);
        await deleting;

        Assert.False(File.Exists(path));
        Assert.DoesNotContain(f.Shell.Editors, e => e.Model.Path == path);
        await ShellFixture.PumpUntil(() => !f.Shell.Explorer.HasScratches);
        Assert.False(f.Shell.Explorer.ShowsTree);
    }

    [AvaloniaFact]
    public async Task A_file_that_isnt_in_the_scratches_folder_is_left_alone()
    {
        await using var f = ShellFixture.Create();
        var elsewhere = Path.Combine(f.UserData, "elsewhere.txt");
        await File.WriteAllTextAsync(elsewhere, "keep", TestContext.Current.CancellationToken);

        await f.Shell.DeleteScratchAsync(elsewhere); // no question, nothing deleted
        Assert.False(f.Shell.Dialogs.IsOpen);
        Assert.True(File.Exists(elsewhere));
    }

    [Fact]
    public void Only_the_directives_decide_a_C_sharp_scratch_project()
    {
        Assert.Equal("#!/usr/bin/env dotnet\n#:package Humanizer@2.14.1", ShellHost.Directives("#!/usr/bin/env dotnet\n#:package Humanizer@2.14.1\r\nConsole.WriteLine(1);\n"));
        Assert.Equal(string.Empty, ShellHost.Directives("Console.WriteLine(1);\n"));
        Assert.Equal("Console.WriteLine(\"Hello, World!\");\n", ShellHost.ScratchTemplate(ScratchKind.CSharp));
        Assert.Equal(string.Empty, ShellHost.ScratchTemplate(ScratchKind.Sql));
    }
}
