using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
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

        /// <summary>What a fix's question (the request's body) answers.</summary>
        public Func<string, string> Fix { get; set; } = _ => "```\n        return a + b;\n```";

        /// <summary>Holds the answers with fixes while it isn't set.</summary>
        public ManualResetEventSlim Fixes { get; } = new(initialState: true);

        /// <summary>Holds the reviews' answers while it isn't set.</summary>
        public ManualResetEventSlim Replies { get; } = new(initialState: true);

        public int Reviews => Server.Requests.Count(r => r.Body.Contains("You review a change", StringComparison.Ordinal));

        public AiReviewViewModel Review => F.Shell.Layout.Documents.OfType<AiReviewDocument>().Single().ViewModel;

        public string Commits => Git(Folder, "log", "--format=%s");

        public async ValueTask DisposeAsync()
        {
            Fixes.Set();
            Replies.Set();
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
                made!.Replies.Wait(TimeSpan.FromSeconds(60));
                return made.Reply;
            }

            made!.Fixes.Wait(TimeSpan.FromSeconds(60));
            return made.Fix(request.Body);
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

    private const string ThreeComments =
        """
        [{"path": "Calc.txt", "line": 5, "severity": "high", "comment": "Add subtracts: use + here."},
         {"path": "Calc.txt", "line": 1, "severity": "medium", "comment": "Leave it."},
         {"path": "Other.txt", "line": 5, "severity": "low", "comment": "Add subtracts here too."}]
        """;

    /// <summary>Calc.txt open and Other.txt not, both changed and reviewed with <see cref="ThreeComments"/>; a fix adds on the line it's asked about.</summary>
    private static async Task<(Reviewed R, string Other, AiReviewView View)> ReviewTwoFilesAsync()
    {
        var r = await SetUpAsync();
        var other = Path.Combine(r.Folder, "Other.txt");
        File.WriteAllText(other, After.Replace("\n", "\r\n", StringComparison.Ordinal));
        await r.F.Shell.Git.RefreshAsync(TestContext.Current.CancellationToken);
        await ShellFixture.PumpUntil(() => r.F.Shell.GitChanges.Changes.Count == 2);
        await r.F.Shell.OpenFileAsync(r.Calc);
        r.Reply = ThreeComments;
        r.Fix = body =>
        {
            using var json = JsonDocument.Parse(body);
            var sent = json.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            var asked = Regex.Match(sent, @"at line (\d+):").Groups[1].Value;
            return "```\n" + string.Join('\n', Regex.Matches(sent, @"^(\d+) \| ?(.*)$", RegexOptions.Multiline)
                .Select(m => m.Groups[1].Value == asked ? m.Groups[2].Value.Replace("a - b", "a + b", StringComparison.Ordinal) : m.Groups[2].Value)) + "\n```";
        };
        await r.F.Shell.ReviewChangesWithAiAsync();
        await ShellFixture.PumpUntil(() => r.F.Window.GetVisualDescendants().OfType<AiReviewView>().Any(v => v.IsEffectivelyVisible));
        return (r, other, r.F.Window.GetVisualDescendants().OfType<AiReviewView>().Single());
    }

    [Fact]
    public void A_comment_goes_along_with_its_line_when_a_fix_changes_the_file_above_it()
    {
        const string before = "one\ntwo\nthree\nfour\nfive\n";
        AiReviewCommentViewModel Comment(int line, string code) => new(new AiReviewComment("a.txt", line, AiReviewSeverity.Low, "Look.", code), "a.txt", false);

        var below = Comment(4, "four");
        var changed = new List<string?>();
        below.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        below.Follow(before, "zero\none\ntwo\nthree\nfour\nfive\n");
        Assert.Equal(("Line 5", "a.txt:5"), (below.Line, below.Location));
        Assert.Contains(nameof(below.Line), changed);
        below.Follow("zero\n" + before, "zero\nthree\nfour\nfive\n");
        Assert.Equal("Line 3", below.Line);

        var above = Comment(1, "one");
        above.Follow(before, "one\ntwo\nthree\nfour\nfive\nsix\n");
        Assert.Equal("Line 1", above.Line);

        var gone = Comment(4, "four"); // the fix changed the commented line itself
        gone.Follow(before, "one\ntwo\nthree\n4\n4b\nfive\n");
        Assert.Equal("Line 4", gone.Line);
    }

    [AvaloniaFact]
    public async Task Fix_All_shows_every_fix_in_one_window_and_applies_them_together()
    {
        var (r, other, view) = await ReviewTwoFilesAsync();
        await using var _ = r;
        Assert.Equal(3, r.Review.Comments.Count);
        var button = view.FindControl<Button>("FixManyButton")!;
        Assert.True(button is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Content: "Fix All" });

        r.Fixes.Reset();
        button.Command!.Execute(null);
        await ShellFixture.PumpUntil(() => r.Review.Comments.Count(c => c.IsFixing) == 2); // one of each file
        Assert.Equal("Asking AI for fixes: 0 of 3 comments done…", r.Review.Summary);
        Assert.True(view.FindControl<Button>("StopButton")!.IsEffectivelyVisible);
        Assert.False(button.IsEffectivelyVisible);
        Assert.False(r.Review.FixCommand.CanExecute(r.Review.Comments[0]));
        await ShellFixture.PumpUntil(() => r.F.Shell.StatusBar is { HasProgress: true, CanCancelProgress: true, DisplayMessage: "Asking AI for fixes…" });

        // The open file is edited meanwhile: the fix goes in beside the edit.
        var model = r.F.Shell.Editors.Single().Model;
        model.Text.Insert(model.Text.TextLength, "// after\n");
        r.Fixes.Set();
        await ShellFixture.PumpUntil(() => r.F.Shell.Dialogs.IsOpen && r.F.Shell.Dialogs.HasDetails, 30);
        Assert.Equal("Fix 2 comments with AI?", r.F.Shell.Dialogs.Title);
        var details = r.F.Shell.Dialogs.Details.Select(d => d.Text).ToList();
        Assert.Contains("1 comment has no fix here: it stays in the review.", details);
        Assert.Contains("1 of these files isn't open: it is changed on disk, where Undo can't take it back.", details);
        Assert.Contains(r.Calc, details);
        Assert.Contains(other, details);
        Assert.Equal(After.Replace("\n", "\r\n", StringComparison.Ordinal), File.ReadAllText(other)); // nothing yet

        r.F.Shell.Dialogs.Accept();
        await ShellFixture.PumpUntil(() => r.Review.Comments.Count == 1 && !r.Review.IsBusy);
        Assert.Equal("Leave it.", r.Review.Comments[0].Text);
        Assert.Equal(Before + "// after\n", model.Text.Text);
        Assert.True(model.IsModified);
        Assert.Equal(After, File.ReadAllText(r.Calc)); // the open one is the user's to save
        Assert.Equal(Before.Replace("\n", "\r\n", StringComparison.Ordinal), File.ReadAllText(other));
        Assert.Single(r.F.Shell.Editors); // the other file wasn't opened for it
    }

    [AvaloniaFact]
    public async Task Several_comments_are_selected_to_fix_or_dismiss_and_Stop_changes_nothing()
    {
        var (r, other, view) = await ReviewTwoFilesAsync();
        await using var _ = r;
        var list = view.FindControl<ListBox>("List")!;
        list.SelectedItems!.Clear();
        list.SelectedItems.Add(r.Review.Comments[2]);
        list.SelectedItems.Add(r.Review.Comments[0]);
        Assert.Equal([r.Review.Comments[0], r.Review.Comments[2]], r.Review.Selection);
        Assert.Equal("Fix Selected (2)", view.FindControl<Button>("FixManyButton")!.Content);
        Assert.Equal(["Fix Selected (2)", "Dismiss", "Copy"], view.Menu(r.Review).ItemsSource!.OfType<MenuItem>().Select(i => i.Header is string text ? text : ((Control)i.Header!).GetLogicalDescendants().OfType<TextBlock>().Last().Text));

        r.Fixes.Reset();
        view.FindControl<Button>("FixManyButton")!.Focus();
        r.Review.FixManyCommand.Execute(null);
        await ShellFixture.PumpUntil(() => r.Review.Comments.Count(c => c.IsFixing) == 2);
        await ShellFixture.PumpUntil(() => list.IsKeyboardFocusWithin); // the button is gone
        Assert.Equal("Asking AI for fixes: 0 of 2 comments done…", r.Review.Summary);
        r.Review.StopCommand.Execute(null);
        await ShellFixture.PumpUntil(() => !r.Review.IsBusy);
        Assert.Equal("The fixes were stopped: nothing was changed.", r.F.Shell.StatusBar.DisplayMessage);
        Assert.False(r.F.Shell.Dialogs.IsOpen);
        Assert.DoesNotContain(r.Review.Comments, c => c.IsFixing);
        Assert.Equal(After.Replace("\n", "\r\n", StringComparison.Ordinal), File.ReadAllText(other));
        Assert.Equal(2, r.Review.Selection.Count); // to ask again

        // Review Again came where Stop was: a double-click's second press there doesn't ask for new comments.
        var again = view.FindControl<Button>("ReviewButton")!;
        Press(again, clicks: 2);
        Assert.False(again.IsPressed);
        Press(again, clicks: 1);
        Assert.True(again.IsPressed);

        // Delete dismisses every selected comment; the button on a row, that one alone.
        list.ContainerFromIndex(0)!.Focus();
        r.F.Window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        Assert.Equal("Leave it.", Assert.Single(r.Review.Comments).Text);
        Assert.Equal("Fix All", r.Review.FixManyText);
    }

    private static void Press(Button button, int clicks) => button.RaiseEvent(new PointerPressedEventArgs(
        button, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true), button, default, 0,
        new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, clicks));

    /// <summary>The edits of a fixed file go on its text as it is now, in its line endings; none when both changed the same line.</summary>
    [Theory]
    [InlineData("a\r\nb\r\nc", "a\nb\nX\nY", "a\r\nb\r\nc", "a\r\nb\r\nX\r\nY")]
    [InlineData("a\nb\nc", "a\nb", "a\nb\nc", "a\nb")]
    [InlineData("a\nb\nc\n", "a\nB\nc\n", "new\na\nb\nc\n", "new\na\nB\nc\n")]
    [InlineData("a", "b", "a", "b")]
    [InlineData("a\nb\nc\n", "a\nB\nc\n", "a\nother\nc\n", null)]
    public void A_fixed_files_edits_apply_to_its_text_now(string asked, string @fixed, string now, string? expected)
    {
        var edits = ShellHost.ReviewFixEdits(new AiFixedFile(new AiFileToFix("a.cs", "csharp", asked, []), @fixed, []), now);
        Assert.Equal(expected, edits is null ? null : ShellHost.ApplyToText(now, edits));
    }

    [AvaloniaFact]
    public async Task A_failed_review_leads_to_its_request_and_a_stopped_one_is_no_failure()
    {
        await using var r = await SetUpAsync();
        await r.F.Shell.Secrets.StoreAsync("codalus.openai", "apiKey:openai", "a wrong key", CancellationToken.None);
        await r.F.Shell.ReviewChangesWithAiAsync();
        Assert.True(r.Review.HasError);
        Assert.False(r.Review.WasStopped);
        Assert.True(r.Review.HasFailedRequest);
        r.F.Shell.AiRequests.Part = 0;
        r.Review.ShowRequestCommand.Execute(null);
        await ShellFixture.PumpUntil(() => r.F.Window.GetVisualDescendants().OfType<AiRequestsView>().Any(v => v.IsEffectivelyVisible));
        Assert.Equal("Review with AI: Calc.txt", r.F.Shell.AiRequests.Selected!.Title);
        Assert.StartsWith("Failed\n", r.F.Shell.AiRequests.Text.Text, StringComparison.Ordinal);

        // Stopped: it says so, without the color of an error and with nothing to look into.
        r.Replies.Reset();
        await r.F.Shell.Secrets.StoreAsync("codalus.openai", "apiKey:openai", MockModelServers.Key, CancellationToken.None);
        var review = r.Review.ReviewAsync();
        await ShellFixture.PumpUntil(() => r.Reviews == 1);
        r.Review.StopCommand.Execute(null);
        Assert.False(await review);
        Assert.Equal("The review was stopped.", r.Review.Error);
        Assert.True(r.Review.WasStopped);
        Assert.False(r.Review.HasFailedRequest);
        var text = r.F.Window.GetVisualDescendants().OfType<AiReviewView>().Single().GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == r.Review.Error);
        Assert.DoesNotContain("error", text.Classes);
        Assert.Contains("muted", text.Classes);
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
