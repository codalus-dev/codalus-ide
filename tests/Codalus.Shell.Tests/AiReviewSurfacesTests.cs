using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Codalus.Shell.Editor;
using Codalus.Workbench.Git;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Tests;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Tests;

/// <summary>
/// M94: the AI review of a change before it's committed (ADR 0157), against <see cref="MockModelServers"/>: its window, its
/// comments in the diffs, Fix and Dismiss, the review of every commit, and a branch comparison's.
/// </summary>
public sealed class AiReviewSurfacesTests
{
    private const string Before = "class Calc\n{\n    int Add(int a, int b)\n    {\n        return a + b;\n    }\n}\n";
    private const string After = "class Calc\n{\n    int Add(int a, int b)\n    {\n        return a - b;\n    }\n}\n";

    private const string OneComment = """[{"path": "Calc.txt", "line": 5, "severity": "high", "comment": "Add subtracts: use + here."}]""";

    private sealed class Reviewed : IAsyncDisposable
    {
        public required ShellFixture F { get; init; }

        public required MockHttpServer Server { get; init; }

        public required string Folder { get; init; }

        public string Calc => Path.Combine(Folder, "Calc.txt");

        /// <summary>What a review answers.</summary>
        public string Reply { get; set; } = OneComment;

        /// <summary>Holds the answers with fixes while it isn't set.</summary>
        public ManualResetEventSlim Fixes { get; } = new(initialState: true);

        public int Reviews => Server.Requests.Count(r => r.Body.Contains("You review a change", StringComparison.Ordinal));

        public AiReviewViewModel Review => F.Shell.Layout.Documents.OfType<AiReviewDocument>().Single().ViewModel;

        public string Commits => Git(Folder, "log", "--format=%s");

        public async ValueTask DisposeAsync()
        {
            Fixes.Set();
            await F.DisposeAsync();
            await Server.DisposeAsync();
        }
    }

    private static string Git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)}: {error.GetAwaiter().GetResult()}");
        return output;
    }

    /// <summary>A repository with one file, committed on main and edited since, open with AI on.</summary>
    private static async Task<Reviewed> SetUpAsync()
    {
        Reviewed? made = null;
        var server = MockModelServers.OpenAI(request =>
        {
            if (request.Body.Contains("You review a change", StringComparison.Ordinal))
            {
                return made!.Reply;
            }

            made!.Fixes.Wait(TimeSpan.FromSeconds(60));
            return "```\n        return a + b;\n```";
        });
        var f = ShellFixture.Create(builtInPlugins: ShellFixture.PluginBin("Codalus.Plugins.OpenAI"));
        var settings = f.Shell.Workbench.Settings;
        await settings.SetAsync("ai.openai.endpoint", server.BaseUrl + "/v1", SettingScope.User, CancellationToken.None);
        await settings.SetAsync(AiService.EnabledSetting, true, SettingScope.User, CancellationToken.None);
        await settings.SetAsync(AiService.ProviderSetting, "openai", SettingScope.User, CancellationToken.None);
        await settings.SetAsync(AiService.ModelSetting, "gpt-test", SettingScope.User, CancellationToken.None);
        await f.Shell.Secrets.StoreAsync("codalus.openai", "apiKey:openai", MockModelServers.Key, CancellationToken.None);

        var folder = Directory.CreateDirectory(Path.Combine(f.UserData, "repo")).FullName;
        made = new Reviewed { F = f, Server = server, Folder = folder };
        Git(folder, "init", "-q", "-b", "main");
        Git(folder, "config", "user.name", "Ada Tester");
        Git(folder, "config", "user.email", "ada@example.com");
        Git(folder, "config", "commit.gpgsign", "false");
        Git(folder, "config", "core.autocrlf", "false");
        File.WriteAllText(made.Calc, Before);
        Git(folder, "add", ".");
        Git(folder, "commit", "-q", "-m", "initial");
        File.WriteAllText(made.Calc, After);
        f.Shell.Trust.Trust(folder);
        await f.Shell.OpenFolderAsync(folder);
        await ShellFixture.PumpUntil(() => f.Shell.GitChanges.Changes.Count == 1);
        return made;
    }

    [AvaloniaFact]
    public async Task Review_Changes_lists_comments_that_show_in_the_diff_and_are_fixed_or_dismissed()
    {
        await using var r = await SetUpAsync();
        await r.F.Shell.ReviewChangesWithAiAsync();

        var comment = Assert.Single(r.Review.Comments);
        Assert.Equal(("High", "Calc.txt:5", "Add subtracts: use + here."), (comment.Severity, comment.Location, comment.Text));
        Assert.Equal("1 comment. AI can be wrong: check each one.", r.Review.Summary);
        await ShellFixture.PumpUntil(() => r.F.Window.GetVisualDescendants().OfType<AiReviewView>().Any(v => v.IsEffectivelyVisible));
        var view = r.F.Window.GetVisualDescendants().OfType<AiReviewView>().Single();
        var item = Assert.Single(view.GetVisualDescendants().OfType<ListBoxItem>());
        await ShellFixture.PumpUntil(() => item.IsFocused); // the keyboard is on the first comment

        // Opening it shows the diff at its line, the comment above it on the new side and a blank row opposite.
        r.Review.OpenCommand.Execute(comment);
        await ShellFixture.PumpUntil(() => r.F.Shell.Layout.ActiveDocument is DiffDocument { View: not null, ViewModel.IsLoaded: true });
        var diff = (DiffDocument)r.F.Shell.Layout.ActiveDocument!;
        var row = diff.ViewModel.RowOfNewLine(5)!.Value + 1;
        await ShellFixture.PumpUntil(() => diff.View!.CommentRowsAbove(DiffPaneSide.New, row).Count == 1);
        Assert.Equal(["◆ High: Add subtracts: use + here."], diff.View!.CommentRowsAbove(DiffPaneSide.New, row));
        Assert.Equal([""], diff.View.CommentRowsAbove(DiffPaneSide.Old, row));
        Assert.Empty(diff.View.CommentRowsAbove(DiffPaneSide.New, row + 1));

        // Fix with AI opens the file and shows the fix to apply; applied, the comment is done.
        r.Review.FixCommand.Execute(comment);
        await ShellFixture.PumpUntil(() => r.F.Shell.Dialogs.IsOpen && r.F.Shell.Dialogs.HasDetails, 30);
        ShellFixture.Pump();
        r.F.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); // Apply, not a line in the editor
        await ShellFixture.PumpUntil(() => r.Review.Comments.Count == 0, describe: () => $"dialog open: {r.F.Shell.Dialogs.IsOpen}, focus: {r.F.Window.FocusManager?.GetFocusedElement()}, text: {r.F.Shell.ActiveEditor?.Model.Text.Text}");
        Assert.Equal(r.Calc, r.F.Shell.ActiveEditor?.Model.Path);
        Assert.Contains("return a + b;", r.F.Shell.ActiveEditor!.Model.Text.Text, StringComparison.Ordinal);
        Assert.Equal("Every comment is fixed or dismissed.", r.Review.EmptyText);

        // Its diff shows it no more once it's looked at again.
        r.F.Shell.Layout.OpenDocument(diff, focus: true);
        await ShellFixture.PumpUntil(() => diff.View.CommentRowsAbove(DiffPaneSide.New, row).Count == 0);
    }

    /// <summary>
    /// While AI writes a fix, the editor it opened, the comment and the status bar say so, and Cancel stops it: there was
    /// a message in the status bar for five seconds, and then the fix's dialog out of nowhere.
    /// </summary>
    [AvaloniaFact]
    public async Task While_AI_writes_a_fix_the_editor_the_comment_and_the_status_bar_say_so_and_Cancel_stops_it()
    {
        await using var r = await SetUpAsync();
        await r.F.Shell.ReviewChangesWithAiAsync();
        var comment = Assert.Single(r.Review.Comments);
        r.Fixes.Reset();
        r.Review.FixCommand.Execute(comment);
        await ShellFixture.PumpUntil(() => r.F.Shell.ActiveEditor?.View is { WorkBar.IsEffectivelyVisible: true }, 30);
        var editor = r.F.Shell.ActiveEditor!;
        var bar = editor.View!.WorkBar;
        Assert.Contains("Asking AI for a fix…", bar.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Assert.True(bar.GetVisualDescendants().OfType<ProgressBar>().Single() is { IsIndeterminate: true, Bounds.Width: > 100 });
        Assert.True(comment.IsFixing);
        Assert.False(r.Review.FixCommand.CanExecute(comment)); // one at a time
        await ShellFixture.PumpUntil(() => r.F.Shell.StatusBar is { HasProgress: true, CanCancelProgress: true, DisplayMessage: "Asking AI for a fix…" });

        var cancel = bar.GetVisualDescendants().OfType<Button>().Single();
        cancel.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await ShellFixture.PumpUntil(() => !comment.IsFixing && !bar.IsVisible && !r.F.Shell.StatusBar.HasProgress);
        Assert.Equal("The fix was cancelled.", r.F.Shell.StatusBar.DisplayMessage);
        Assert.False(r.F.Shell.Dialogs.IsOpen);
        Assert.Equal(After, editor.Model.Text.Text);
        Assert.Same(comment, Assert.Single(r.Review.Comments)); // still there, to ask again
        Assert.True(r.Review.FixCommand.CanExecute(comment));

        // Closing the file stops it too.
        r.Review.FixCommand.Execute(comment);
        await ShellFixture.PumpUntil(() => bar.IsVisible);
        r.F.Shell.Layout.CloseDocument(editor);
        await ShellFixture.PumpUntil(() => !comment.IsFixing && !r.F.Shell.StatusBar.HasProgress);
        Assert.False(r.F.Shell.Dialogs.IsOpen);
    }

    /// <summary>
    /// The file can be edited while AI writes: the fix goes where its lines are now, and isn't shown when they changed (it
    /// showed over other lines, and Apply said that the file changed).
    /// </summary>
    [AvaloniaFact]
    public async Task A_fix_follows_edits_made_while_it_was_written()
    {
        await using var r = await SetUpAsync();
        var padding = string.Concat(Enumerable.Range(1, 30).Select(i => $"// line {i}\n"));
        File.WriteAllText(r.Calc, padding + After);
        await r.F.Shell.Git.RefreshAsync(TestContext.Current.CancellationToken);
        r.Reply = OneComment.Replace("5", "35", StringComparison.Ordinal);
        await r.F.Shell.ReviewChangesWithAiAsync();
        var comment = Assert.Single(r.Review.Comments);

        async Task<CodeDocument> FixWhileAsync(Action<CodeDocument> edit)
        {
            r.Fixes.Reset();
            r.Review.FixCommand.Execute(comment);
            await ShellFixture.PumpUntil(() => r.F.Shell.ActiveEditor?.Model.Work is not null, 30);
            var model = r.F.Shell.ActiveEditor!.Model;
            edit(model);
            r.Fixes.Set();
            return model;
        }

        var model = await FixWhileAsync(m => m.Text.Insert(m.Text.GetLineByNumber(35).Offset, "// new\n"));
        await ShellFixture.PumpUntil(() => !comment.IsFixing);
        Assert.False(r.F.Shell.Dialogs.IsOpen);
        Assert.Contains(r.F.Shell.Workbench.Notifications.Items, n => n.Message.StartsWith("The code to fix was edited", StringComparison.Ordinal));
        model.Text.UndoStack.Undo();

        await FixWhileAsync(m => m.Text.Insert(0, "// first\n"));
        await ShellFixture.PumpUntil(() => r.F.Shell.Dialogs.IsOpen && r.F.Shell.Dialogs.HasDetails, 30);
        r.F.Shell.Dialogs.Accept();
        await ShellFixture.PumpUntil(() => r.Review.Comments.Count == 0);
        Assert.StartsWith("// first\n// line 1\n", model.Text.Text, StringComparison.Ordinal);
        Assert.Contains("// line 22\n        return a + b;", model.Text.Text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task With_the_setting_on_a_commit_is_reviewed_first_and_waits_for_its_comments()
    {
        await using var r = await SetUpAsync();
        var changes = r.F.Shell.GitChanges;
        changes.Message = "Subtract";
        await r.F.Shell.Workbench.Settings.SetAsync(AiSettings.ReviewBeforeCommitSetting, true, SettingScope.User, CancellationToken.None);

        // The comments are shown, and Commit Anyway isn't the default.
        var commit = changes.CommitAsync(all: true);
        await ShellFixture.PumpUntil(() => r.F.Shell.Dialogs.IsOpen, 30);
        Assert.False(changes.CanCommit);
        Assert.Equal("Commit with comments left?", r.F.Shell.Dialogs.Title);
        Assert.IsType<AiReviewDocument>(r.F.Shell.Layout.ActiveDocument);
        r.F.Shell.Dialogs.Accept();
        Assert.False(await commit);
        Assert.Equal("initial\n", r.Commits);
        Assert.Equal("Subtract", changes.Message);
        Assert.True(changes.CanCommit);

        // Dismissed, the same change is committed without another review.
        r.Review.DismissCommand.Execute(r.Review.Comments[0]);
        Assert.True(await changes.CommitAsync(all: true));
        Assert.Equal("Subtract\ninitial\n", r.Commits);
        Assert.Equal(1, r.Reviews);
    }

    [AvaloniaFact]
    public async Task A_commit_with_nothing_to_fix_goes_through_and_one_whose_review_fails_asks()
    {
        await using var r = await SetUpAsync();
        var changes = r.F.Shell.GitChanges;
        await r.F.Shell.Workbench.Settings.SetAsync(AiSettings.ReviewBeforeCommitSetting, true, SettingScope.User, CancellationToken.None);

        r.Reply = "I can't.";
        changes.Message = "First";
        var commit = changes.CommitAsync(all: true);
        await ShellFixture.PumpUntil(() => r.F.Shell.Dialogs.IsOpen, 30);
        Assert.Equal("Commit without a review?", r.F.Shell.Dialogs.Title);
        r.F.Shell.Dialogs.Cancel();
        Assert.False(await commit);

        r.Reply = "[]";
        Assert.True(await changes.CommitAsync(all: true));
        Assert.Equal("First\ninitial\n", r.Commits);
        Assert.Equal("The review found nothing to fix in 1 file.", r.Review.EmptyText);

        // Off, or with AI off, a commit asks no one.
        await r.F.Shell.Workbench.Settings.SetAsync(AiService.EnabledSetting, false, SettingScope.User, CancellationToken.None);
        File.WriteAllText(r.Calc, Before);
        await r.F.Shell.Git.RefreshAsync(TestContext.Current.CancellationToken);
        changes.Message = "Second";
        var reviews = r.Reviews;
        Assert.True(await changes.CommitAsync(all: true));
        Assert.Equal(reviews, r.Reviews);
    }

    /// <summary>Found by M94's QA: Ctrl+Enter in the message, which the user guide promises commits, added a line.</summary>
    [AvaloniaFact]
    public async Task Ctrl_Enter_in_the_message_commits()
    {
        await using var r = await SetUpAsync();
        r.F.Shell.Layout.ShowToolWindow(GitChangesViewModel.ToolWindowId);
        await ShellFixture.PumpUntil(() => r.F.Window.GetVisualDescendants().OfType<GitChangesView>().Any(v => v.IsEffectivelyVisible));
        var message = r.F.Window.GetVisualDescendants().OfType<GitChangesView>().First(v => v.IsEffectivelyVisible).FindControl<TextBox>("Message")!;
        r.F.Shell.GitChanges.Message = "Subtract";
        message.Focus();
        ShellFixture.Pump();

        r.F.Window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);

        await ShellFixture.PumpUntil(() => r.F.Shell.GitChanges.Message.Length == 0);
        Assert.Equal("Subtract\ninitial\n", r.Commits);
    }

    [AvaloniaFact]
    public async Task A_branch_comparison_is_reviewed_and_its_comments_open_its_diff()
    {
        await using var r = await SetUpAsync();
        Git(r.Folder, "switch", "-q", "-c", "feature");
        Git(r.Folder, "commit", "-qam", "Subtract");
        await r.F.Shell.Git.RefreshAsync(TestContext.Current.CancellationToken);
        await r.F.Shell.CompareBranchCommandAsync([System.Text.Json.JsonSerializer.SerializeToElement("refs/heads/main")]);
        await ShellFixture.PumpUntil(() => r.F.Shell.Layout.ActiveDocument is GitCompareDocument);
        var compare = ((GitCompareDocument)r.F.Shell.Layout.ActiveDocument!).ViewModel;
        await ShellFixture.PumpUntil(() => compare.HasFiles);

        await compare.Review!();

        var comment = Assert.Single(r.Review.Comments);
        Assert.False(r.Review.CanFix); // committed text
        Assert.False(r.Review.FixCommand.CanExecute(comment));
        r.Review.OpenCommand.Execute(comment);
        await ShellFixture.PumpUntil(() => r.F.Shell.Layout.ActiveDocument is DiffDocument { View: not null, ViewModel.IsLoaded: true });
        var diff = (DiffDocument)r.F.Shell.Layout.ActiveDocument!;
        var row = diff.ViewModel.RowOfNewLine(5)!.Value + 1;
        await ShellFixture.PumpUntil(() => diff.View!.CommentRowsAbove(DiffPaneSide.New, row).Count == 1);
    }
}
