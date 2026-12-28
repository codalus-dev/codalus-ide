using System.Text.Json;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// <c>ai.review</c> (M94, ADR 0157): in the shipped app, the change in the solution's repository is reviewed by a mock
/// model, and its comment shows in the list and in the diff; AI Requests (ADR 0162) shows what was asked and answered.
/// The file is put back at the end.
/// </summary>
internal sealed partial class SmokeTest
{
    private async Task AiReviewStepAsync()
    {
        const string Path = "src/Greetings/Greeter.cs", Added = "// a smoke test's change";
        await using var server = Tests.MockModelServers.OpenAI(request =>
        {
            // The line as the review numbers it: "   12 + | // a smoke test's change".
            var body = request.Body.Replace("\\u002B", "+", StringComparison.Ordinal).Replace("\\u0027", "'", StringComparison.Ordinal);
            var at = body.IndexOf(" + | " + Added, StringComparison.Ordinal);
            var line = at < 0 ? "0" : new string([.. body[..at].Reverse().TakeWhile(char.IsAsciiDigit).Reverse()]);
            return $$"""[{"path": "{{Path}}", "line": {{line}}, "severity": "medium", "comment": "A leftover from trying things out: remove it."}]""";
        });
        var settings = shell.Workbench.Settings;
        var before = await File.ReadAllTextAsync(Greeter).ConfigureAwait(true);
        try
        {
            await settings.SetAsync("ai.openai.endpoint", server.BaseUrl + "/v1", SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(AiService.EnabledSetting, true, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(AiService.ProviderSetting, "openai", SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(AiService.ModelSetting, "gpt-test", SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await shell.Secrets.StoreAsync("codalus.openai", "apiKey:openai", Tests.MockModelServers.Key, CancellationToken.None).ConfigureAwait(true);
            await File.WriteAllTextAsync(Greeter, before.TrimEnd() + "\n" + Added + "\n").ConfigureAwait(true);
            await shell.Git.RefreshAsync().ConfigureAwait(true);
            await WaitAsync(() => shell.GitChanges.HasStaged || shell.GitChanges.Changes.Any(c => c.Status.Path.EndsWith("Greeter.cs", StringComparison.Ordinal)), "Git Changes lists the change", 30).ConfigureAwait(true);
            Check(!shell.GitChanges.HasStaged, "nothing is staged, so all the changes are reviewed");

            await shell.Workbench.Commands.ExecuteAsync("ai.reviewChanges", [], CancellationToken.None).ConfigureAwait(true);
            var review = shell.Layout.ActiveDocument as AiReviewDocument ?? throw new SmokeFailure("Review Changes with AI opened no review.");
            await WaitAsync(() => !review.ViewModel.IsRunning, "the review ends", 60).ConfigureAwait(true);
            Check(review.ViewModel.Comments.Count == 1, $"the comment is listed ({review.ViewModel.Error ?? review.ViewModel.EmptyText})");
            Check(review.ViewModel.Comments[0].Comment.Line == before.TrimEnd().Split('\n').Length + 1, $"it's on the added line, not on {review.ViewModel.Comments[0].Location}");
            await WaitAsync(() => window.GetVisualDescendants().OfType<AiReviewView>().Any(v => v.IsEffectivelyVisible), "the AI Review tab shows").ConfigureAwait(true);
            await RenderedAsync().ConfigureAwait(true);
            Screenshot("smoke-test-ai-review.png");

            await shell.Workbench.Commands.ExecuteAsync("ai.requests.show", [], CancellationToken.None).ConfigureAwait(true);
            await WaitAsync(() => window.GetVisualDescendants().OfType<AiRequestsView>().Any(v => v.IsEffectivelyVisible), "the AI Requests window shows").ConfigureAwait(true);
            await WaitAsync(() => shell.AiRequests.Selected is { Request.State: AiRequestState.Done }, "AI Requests lists the review").ConfigureAwait(true);
            Check(shell.AiRequests.Text.Text.Contains(Added, StringComparison.Ordinal), "its prompt holds the change");
            shell.AiRequests.Part = 1;
            Check(shell.AiRequests.Text.Text.Contains("A leftover from trying things out", StringComparison.Ordinal), "and its reply the model's comment");
            shell.AiRequests.Part = 0;
            await RenderedAsync().ConfigureAwait(true);
            Screenshot("smoke-test-ai-requests.png");

            var comment = review.ViewModel.Comments[0];
            review.ViewModel.OpenCommand.Execute(comment);
            // The file's diff may be open from an earlier step (git.changes): it shows at once, and then loads the change.
            await WaitAsync(() => shell.Layout.ActiveDocument is DiffDocument { View: not null, ViewModel.IsLoaded: true } shown && shown.ViewModel.RowOfNewLine(comment.Comment.Line) is not null, "the comment opens its diff, with its line", 30).ConfigureAwait(true);
            var diff = (DiffDocument)shell.Layout.ActiveDocument!;
            var row = diff.ViewModel.RowOfNewLine(comment.Comment.Line)!.Value;
            await WaitAsync(() => diff.View!.CommentRowsAbove(Workbench.Git.DiffPaneSide.New, row + 1).Count == 1, "the comment shows above its line in the diff").ConfigureAwait(true);
            shell.Layout.ShowToolWindow(GitChangesViewModel.ToolWindowId, focus: false);
            await Task.Delay(1000).ConfigureAwait(true); // the pane's colors come from the C# language service
            await RenderedAsync().ConfigureAwait(true);
            Screenshot("smoke-test-ai-review-diff.png"); // not WebsiteScreenshotAsync: closing the review takes its comments away

            review.ViewModel.DismissCommand.Execute(comment);
            Check(review.ViewModel.Comments.Count == 0 && review.ViewModel.IsEmpty, "a dismissed comment leaves the list");
            await WaitAsync(() => diff.View!.CommentRowsAbove(Workbench.Git.DiffPaneSide.New, row + 1).Count == 0, "and the diff").ConfigureAwait(true);
            shell.Layout.CloseDocument(diff);
            shell.Layout.CloseDocument(review);
        }
        finally
        {
            await File.WriteAllTextAsync(Greeter, before).ConfigureAwait(true);
            await shell.Git.RefreshAsync().ConfigureAwait(true);
            await settings.SetAsync(AiService.EnabledSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await settings.SetAsync(AiService.ProviderSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            await shell.Secrets.DeleteAsync("codalus.openai", "apiKey:openai", CancellationToken.None).ConfigureAwait(true); // as the AI Chat step
        }
    }
}
