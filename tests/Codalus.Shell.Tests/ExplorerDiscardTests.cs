using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>
/// Discard Changes… in Solution Explorer's Git ▸ (#1016): offered on a tracked file with changes that aren't staged, it
/// asks as Git Changes does, with Cancel the default, and takes the file back to its staged version, in the editor too. On
/// a plain folder made into a repository, so no build or language host starts.
/// </summary>
public sealed class ExplorerDiscardTests
{
    private static void Git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)}: {error.GetAwaiter().GetResult()}");
    }

    /// <summary>A folder in a repository, with every kind of file: committed, changed, staged, both, new and in a folder.</summary>
    private static async Task<string> OpenAsync(ShellFixture f)
    {
        var folder = Path.Combine(f.UserData, "App");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        Git(folder, "init", "-q", "-b", "main");
        Git(folder, "config", "user.name", "Ada Tester");
        Git(folder, "config", "user.email", "ada@example.com");
        Git(folder, "config", "commit.gpgsign", "false");
        Git(folder, "config", "core.autocrlf", "false");
        foreach (var name in new[] { "both.txt", "changed.txt", "same.txt", "staged.txt", "sub/inner.txt" })
        {
            File.WriteAllText(Path.Combine(folder, name), "committed\n");
        }

        Git(folder, "add", ".");
        Git(folder, "commit", "-q", "-m", "initial");
        File.WriteAllText(Path.Combine(folder, "both.txt"), "staged\n");
        File.WriteAllText(Path.Combine(folder, "staged.txt"), "staged\n");
        Git(folder, "add", ".");
        File.WriteAllText(Path.Combine(folder, "both.txt"), "staged\nand not\n");
        File.WriteAllText(Path.Combine(folder, "changed.txt"), "changed\n");
        File.WriteAllText(Path.Combine(folder, "sub", "inner.txt"), "changed\n");
        File.WriteAllText(Path.Combine(folder, "new.txt"), "new\n");

        f.Shell.Trust.Trust(folder);
        await f.Shell.OpenFolderAsync(folder);
        await ShellFixture.PumpUntil(() => f.Shell.Git.Status is { Files.Count: 5 } && f.Shell.Explorer.Rows.Any(r => r.Node.Name == "same.txt"));
        f.Shell.Layout.ShowToolWindow(SolutionExplorerViewModel.ToolWindowId, focus: true);
        ShellFixture.Pump();
        return folder;
    }

    private static void Select(ShellFixture f, string name)
    {
        f.Shell.Explorer.Selected = f.Shell.Explorer.Rows.Single(r => r.Node.Name == name);
        f.Shell.Workbench.Context.Set("focusedView", SolutionExplorerViewModel.ToolWindowId);
    }

    private static bool Offered(ShellFixture f) =>
        f.Shell.Workbench.Menus.GetItems(SolutionExplorerView.GitMenuLocation).Any(i => i is { Command: "git.discard", Title: "Discard Changes…" });

    [AvaloniaFact]
    public async Task It_is_offered_on_a_tracked_file_with_changes_that_are_not_staged()
    {
        await using var f = ShellFixture.Create();
        var folder = await OpenAsync(f);
        foreach (var (name, offered) in new[] { ("changed.txt", true), ("both.txt", true), ("same.txt", false), ("staged.txt", false), ("new.txt", false), ("sub", false) })
        {
            Select(f, name);
            Assert.True(Offered(f) == offered, name);
        }

        // It follows the status while the selection stays: git changed the file, then it was staged.
        Select(f, "same.txt");
        File.WriteAllText(Path.Combine(folder, "same.txt"), "changed\n");
        await f.Shell.Git.RefreshAsync();
        await ShellFixture.PumpUntil(() => Offered(f));
        Git(folder, "add", "same.txt");
        await f.Shell.Git.RefreshAsync();
        await ShellFixture.PumpUntil(() => !Offered(f));

        // A key bound to it says so on a file with nothing to discard, and asks nothing.
        f.Shell.RunFromKey("git.discard", []);
        await ShellFixture.PumpUntil(() => f.Shell.StatusBar.Message?.Contains("is not available right now", StringComparison.Ordinal) == true);
        Assert.False(f.Shell.Dialogs.IsOpen);

        // Nor on the selected file while the keyboard is elsewhere.
        Select(f, "changed.txt");
        f.Shell.StatusBar.ClearMessage();
        f.Shell.Workbench.Context.Set("focusedView", "textFile");
        f.Shell.RunFromKey("git.discard", []);
        await ShellFixture.PumpUntil(() => f.Shell.StatusBar.Message?.Contains("is not available right now", StringComparison.Ordinal) == true);
        Assert.False(f.Shell.Dialogs.IsOpen);
    }

    [AvaloniaFact]
    public async Task It_asks_then_takes_the_file_back_to_its_staged_version()
    {
        await using var f = ShellFixture.Create();
        var folder = await OpenAsync(f);
        var file = Path.Combine(folder, "both.txt");
        var document = await f.Shell.OpenFileAsync(file);
        Select(f, "both.txt");

        // Cancel, the default, changes nothing.
        f.Shell.Run("git.discard");
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        Assert.Equal("Discard changes to both.txt?", f.Shell.Dialogs.Title);
        Assert.Equal("The changes to both.txt that are not staged will be lost. This can't be undone.", f.Shell.Dialogs.Message);
        Assert.Empty(f.Shell.Dialogs.Details);
        var cancel = f.Shell.Dialogs.Buttons.Single(b => b.IsDefault);
        Assert.Equal("Cancel", cancel.Label);
        cancel.Command.Execute(null);
        await ShellFixture.PumpUntil(() => !f.Shell.Dialogs.IsOpen);
        Assert.Equal("staged\nand not\n", File.ReadAllText(file));

        // Discarded: the staged change stays, and the open editor shows the file as it is now.
        // (Closing the question gave the focus back to the editor, which had it before the selection was made here.)
        Select(f, "both.txt");
        f.Shell.Run("git.discard");
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        f.Shell.Dialogs.Buttons.Single(b => b.Label == "Discard").Command.Execute(null);
        await ShellFixture.PumpUntil(() => document!.Model.Text.Text == "staged\n" && !Offered(f), 10,
            () => $"text {document!.Model.Text.Text}, offered {Offered(f)}, status {string.Join(", ", f.Shell.Git.Status!.Files.Select(s => $"{s.RelativePath} {s.Index}{s.WorkTree}"))}, {f.Shell.StatusBar.Message}");
        Assert.Equal("staged\n", File.ReadAllText(file));
        Assert.Contains(f.Shell.Git.Status!.Files, s => s is { RelativePath: "both.txt", Index: 'M', WorkTree: '.' });
        Assert.Equal("changed\n", File.ReadAllText(Path.Combine(folder, "changed.txt")));
    }

    [AvaloniaFact]
    public async Task Unsaved_edits_go_too_and_the_question_says_so()
    {
        await using var f = ShellFixture.Create();
        var folder = await OpenAsync(f);
        var file = Path.Combine(folder, "changed.txt");
        var document = await f.Shell.OpenFileAsync(file);
        document!.Model.Text.Insert(0, "typed ");
        Assert.True(document.Model.IsModified);
        Select(f, "changed.txt");

        f.Shell.Run("git.discard");
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        Assert.Equal("changed.txt also has unsaved edits, and they will be lost too.", Assert.Single(f.Shell.Dialogs.Details).Text);
        f.Shell.Dialogs.Buttons.Single(b => b.Label == "Discard").Command.Execute(null);
        await ShellFixture.PumpUntil(() => document.Model.Text.Text == "committed\n");
        Assert.False(document.Model.IsModified);
        Assert.Equal("committed\n", File.ReadAllText(file));
    }
}
