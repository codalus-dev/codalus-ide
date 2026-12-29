using Avalonia.VisualTree;
using Codalus.Shell.Editor;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Ai.History;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// M92's smoke step (ADR 0160): a session of two turns, played by the step, is kept in Agent History, linked to the commit
/// that has its changes, and opened from blame. No agent, no model.
/// </summary>
internal sealed partial class SmokeTest
{
    private async Task AgentHistoryStepAsync()
    {
        const string source = "smoke-history";
        const string Prompt = "Greet an empty name politely, instead of leaving a gap";
        var before = await File.ReadAllTextAsync(Greeter).ConfigureAwait(true);
        var path = Path.GetRelativePath(_folder, Greeter).Replace('\\', '/');
        var committed = false;
        CodeEditorDocument? editor = null;
        AgentHistory? history = null;
        try
        {
            await WaitAsync(() => shell.CurrentAgentHistory is not null, () => $"sessions are kept in the workspace ({shell.AgentHistoryWhyNot ?? "no workspace"})").ConfigureAwait(true);
            history = shell.CurrentAgentHistory!;
            history.Begin(source, "Claude", "Claude", null, "Which project greets people?");
            history.Step(source, AgentStepKind.Read, Greeter);
            await history.KeepAsync(history.Take(source)!, [], sinceStart: false, CancellationToken.None).ConfigureAwait(true);

            history.Begin(source, "Claude", "Claude", null, Prompt);
            history.Step(source, AgentStepKind.Read, Greeter);
            history.Step(source, AgentStepKind.Edit, Greeter);
            history.Step(source, AgentStepKind.Run, "dotnet test");
            var end = before.LastIndexOf('}');
            var after = before[..end] + """

                    /// <summary>What to call somebody who gave no name.</summary>
                    public static string NameOrFriend(string? name) =>
                        string.IsNullOrWhiteSpace(name) ? "friend" : name.Trim();

                """.ReplaceLineEndings(before.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n") + before[end..];
            await File.WriteAllTextAsync(Greeter, after).ConfigureAwait(true);
            var (old, now) = (System.Text.Encoding.UTF8.GetBytes(before), System.Text.Encoding.UTF8.GetBytes(after));
            await history.KeepAsync(history.Take(source)!, [new AgentChangedFile(path, 'M', _ => Task.FromResult<(byte[]?, byte[]?)>((old, now)))], sinceStart: false, CancellationToken.None).ConfigureAwait(true);

            Git("commit", "-q", "-m", "Greet people who give no name", "--", path);
            committed = true;
            await WaitAsync(() => history.Sessions.Any(s => history.CommitsOf(s).Count == 1), "the commit made outside the IDE is linked to the session", 60).ConfigureAwait(true);

            await OpenAsync(Greeter).ConfigureAwait(true);
            editor = shell.ActiveEditor!;
            await WaitAsync(() => editor.Model.Text.Text.Contains("NameOrFriend", StringComparison.Ordinal), "the editor has the agent's change").ConfigureAwait(true);
            await shell.Workbench.Commands.ExecuteAsync("git.toggleBlame", [], CancellationToken.None).ConfigureAwait(true);
            await WaitAsync(() => editor.Controller?.Blame is { Agents.Count: > 0 }, "blame marks the agent's lines", 30).ConfigureAwait(true);
            Check(editor.Controller!.Blame!.Click(editor.Controller.Blame.Agents.Keys.Min()), "a line the agent wrote can be clicked");
            await WaitAsync(() => shell.AgentHistory.SelectedRow is { Kind: AgentHistoryRowKind.Prompt, Turn.Prompt: Prompt } && window.GetVisualDescendants().OfType<AgentHistoryView>().Any(v => v.IsEffectivelyVisible), () => $"the click opens the prompt that wrote the line ({shell.AgentHistory.SelectedRow?.Label})").ConfigureAwait(true);
            shell.AgentHistory.Toggle(shell.AgentHistory.Rows.Last(r => r.Kind == AgentHistoryRowKind.Steps));
            Check(shell.AgentHistory.Rows.Any(r => r.Kind == AgentHistoryRowKind.Commit), "the commit is in the list");
            await SettleAsync().ConfigureAwait(true);
            await WebsiteScreenshotAsync("smoke-test-agent-history.png", AgentHistoryViewModel.ToolWindowId, 0.45, wide: true).ConfigureAwait(true);

            shell.AgentHistory.SelectedRow = shell.AgentHistory.Rows.Single(r => r.Kind == AgentHistoryRowKind.File);
            await shell.AgentHistory.OpenAsync().ConfigureAwait(true);
            await WaitAsync(() => shell.Layout.ActiveDocument is DiffDocument { ViewModel.IsLoading: false }, "the file opens as a diff of what the prompt changed").ConfigureAwait(true);
        }
        finally
        {
            // As it was for the steps after this one, whether it passed or not.
            if (editor?.Controller?.Blame is not null)
            {
                shell.Layout.OpenDocument(editor);
                await shell.Workbench.Commands.ExecuteAsync("git.toggleBlame", [], CancellationToken.None).ConfigureAwait(true);
            }

            if (committed)
            {
                Git("reset", "-q", "--soft", "HEAD~1");
                Git("reset", "-q", "--", path);
            }

            await File.WriteAllTextAsync(Greeter, before).ConfigureAwait(true);
            if (history is not null)
            {
                await history.DeleteAsync(history.Sessions, CancellationToken.None).ConfigureAwait(true);
            }

            shell.Layout.CloseDocuments([.. shell.Layout.Documents.OfType<DiffDocument>()]);
            shell.Layout.CloseToolWindow(AgentHistoryViewModel.ToolWindowId);
        }
    }
}
