using Codalus.Shell.Editor;
using System.Globalization;
using System.Text;
using AvaloniaEdit.Document;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Git;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Testing;

namespace Codalus.Shell;

/// <summary>
/// AI actions on existing surfaces (M28b, ADR 0062), each run only when the user asks: a commit message in Git Changes,
/// a pull request's title and description, Ask AI in the exception helper, a failing test, Fix with AI for the
/// diagnostic at the caret, tests for the selection, and a CPU profile's summary. Answers that fill a box or change code
/// come back whole (code through the preview); questions open in AI Chat, where what was sent is shown.
/// </summary>
public sealed partial class ShellHost
{
    bool Editor.IEditorServices.CanAskAi => Ai.IsEnabled;

    void Editor.IEditorServices.AskAiAboutException(string description) => _ = ExplainExceptionWithAiAsync(description);

    /// <summary>Tells the user AI is off or has no provider; true when it can be used (a provider, or AI Chat's agent, ADR 0097).</summary>
    private async Task<bool> EnsureAiAsync()
    {
        if (Ai.ExternalAgent is not null)
        {
            return true; // whether it may run here is checked when it is asked, and a refusal says why
        }

        switch (Ai.State)
        {
            case AiState.Off:
                ShowAiChat();
                return false;
            case AiState.NoProvider:
                await ChooseAiProviderAsync().ConfigureAwait(true);
                return Ai.State == AiState.Ready;
            default:
                return true;
        }
    }

    private void ReportAiFailure(Exception ex) =>
        Workbench.Notifications.Warning(ex is AiUnavailableException { NeedsConfiguration: true }
            ? Localizer.Format("msg.ai.failedConfigure", "{0} Configure the provider in Tools → AI.", ex.Message)
            : ex.Message);

    // ------------------------------------------------------------------ Git

    /// <summary>Writes the commit message for the staged changes into Git Changes' box.</summary>
    public async Task GenerateCommitMessageAsync()
    {
        if (GitChanges.IsWritingMessage || !await EnsureAiAsync().ConfigureAwait(true) || Git.Root is null)
        {
            return;
        }

        GitChanges.IsWritingMessage = true;
        try
        {
            // What Commit will commit: the staged changes when there are some, otherwise everything Commit All takes (new
            // files too). With all repositories shown (ADR 0085), every one's, each filtered against its own repository.
            var staged = GitChanges.HasStaged;
            var diffs = new List<(string Diff, string Root)>();
            foreach (var git in GitChanges.Services.Where(s => s.Root is not null))
            {
                var diff = await AiActions.CommitDiffAsync(git, git.Root!, staged, CancellationToken.None).ConfigureAwait(true);
                if (diff.Trim().Length > 0)
                {
                    diffs.Add((diff, git.Root!));
                }
            }

            if (diffs.Count == 0)
            {
                Workbench.Notifications.Info(Localizer.Get("msg.ai.nothingToDescribe", "There are no changes to commit, so there's nothing for a commit message to describe."));
                return;
            }

            var subjects = (await Git.LogAsync(new GitLogQuery(), 0, 10).ConfigureAwait(true)).Select(c => c.Subject).ToList();
            ShowMessage(staged
                ? Localizer.Get("msg.ai.writingCommitMessage", "Writing the commit message…")
                : Localizer.Get("msg.ai.writingCommitMessageAll", "Nothing is staged: writing the commit message for all the changes, as Commit All commits them…"));
            var message = await AiActions.CommitMessageAsync(Ai, diffs, subjects, CancellationToken.None, staged).ConfigureAwait(true);
            if (message.Length == 0)
            {
                // A blank answer leaves the box as it was and says so: an empty box looked like nothing had happened.
                Workbench.Notifications.Warning(Localizer.Get("msg.ai.noCommitMessage", "The AI answered with no commit message. Try again."));
                return;
            }

            GitChanges.Message = message;
        }
        catch (Exception ex) when (ex is AiUnavailableException or GitException)
        {
            ReportAiFailure(ex);
        }
        finally
        {
            GitChanges.IsWritingMessage = false;
        }
    }

    /// <summary>Writes a pull request's title and description from the commits and diff between its branches.</summary>
    private async Task WritePullRequestWithAiAsync(CreatePullRequestViewModel form, string remote)
    {
        if (!await EnsureAiAsync().ConfigureAwait(true) || Git.Root is not { } root || form.Target is not { } target)
        {
            return;
        }

        try
        {
            var range = $"{remote}/{target}...{form.SourceBranch}";
            var commits = (await Git.LogAsync(new GitLogQuery { Revision = $"{remote}/{target}..{form.SourceBranch}" }, 0, 100).ConfigureAwait(true)).Select(c => c.Subject).ToList();
            var (_, diff, _) = await Git.RunAsync(root, ["diff", "--no-ext-diff", "-M", range], CancellationToken.None, readOnly: true).ConfigureAwait(true);
            ShowMessage(Localizer.Get("msg.ai.writingDescription", "Writing the title and description…"));
            var (title, description) = await AiActions.PullRequestAsync(Ai, commits, diff, root, CancellationToken.None).ConfigureAwait(true);
            if (title.Length > 0)
            {
                form.Title = title;
            }

            form.Description = description;
        }
        catch (Exception ex) when (ex is AiUnavailableException or GitException)
        {
            ReportAiFailure(ex);
        }
    }

    // ------------------------------------------------------------------ debugging and testing

    /// <summary>The exception helper's Ask AI: the exception with its stack, and the code around the current statement.</summary>
    public async Task ExplainExceptionWithAiAsync(string description)
    {
        if (!await EnsureAiAsync().ConfigureAwait(true))
        {
            return;
        }

        var items = new List<AiContextItem> { new(AiContextKind.Debugger, Localizer.Get("msg.ai.exception", "the exception"), description) };
        var top = Debugger.SelectedFrame ?? (Debugger.Frames.Count > 0 ? Debugger.Frames[0] : null);
        if (top is { Source.Path: { } path } frame && File.Exists(path))
        {
            items.Add(await LinesAroundAsync(path, frame.Line).ConfigureAwait(true));
        }

        if (Debugger.Frames.Count > 0)
        {
            var stack = string.Join('\n', Debugger.Frames.Take(30).Select(f => f.Source?.Path is { } p ? $"{f.Name} ({Path.GetFileName(p)}:{f.Line.ToString(CultureInfo.InvariantCulture)})" : f.Name));
            items.Add(new AiContextItem(AiContextKind.Debugger, Localizer.Get("msg.ai.callStack", "the call stack"), stack));
        }

        await AiChat.AskAsync(AiActions.ExplainExceptionQuestion, items).ConfigureAwait(true);
    }

    /// <summary>Asks AI Chat why the Test Explorer's selected test fails: its result, and its test file.</summary>
    public async Task ExplainTestWithAiAsync()
    {
        if (!await EnsureAiAsync().ConfigureAwait(true))
        {
            return;
        }

        if (TestExplorer.Selected?.Group.Node is not { } selected || Tests.Find(selected.Key) is not { IsLeaf: true, Result: { } result } node)
        {
            ShowMessage(Localizer.Get("msg.ai.selectATestWithAResult", "Select a test that has run in the Test Explorer first."));
            return;
        }

        var text = new StringBuilder().AppendLine(node.FullLabel).AppendLine(TestExplorerViewModel.OutcomeText(result.Outcome));
        foreach (var message in result.Messages)
        {
            text.AppendLine(message.Message);
            if (message.Expected is { } expected)
            {
                text.Append("Expected: ").AppendLine(expected);
            }

            if (message.Actual is { } actual)
            {
                text.Append("Actual: ").AppendLine(actual);
            }

            if (message.StackTrace is { } stack)
            {
                text.AppendLine(stack);
            }
        }

        if (result.Output.Length > 0)
        {
            text.AppendLine().AppendLine(result.Output.Length > 4000 ? result.Output[^4000..] : result.Output);
        }

        var items = new List<AiContextItem> { new(AiContextKind.TestResult, node.Label, text.ToString()) };
        if (node.Uri is { } uri && DocumentUris.ToPath(uri) is { } path && File.Exists(path))
        {
            items.Add(new AiContextItem(AiContextKind.CurrentFile, Path.GetFileName(path), OpenTextOf(path) ?? await File.ReadAllTextAsync(path).ConfigureAwait(true)) { Path = path, Language = Languages.LanguageIdOf(path) });
        }

        await AiChat.AskAsync(AiActions.ExplainTestQuestion, items).ConfigureAwait(true);
    }

    // ------------------------------------------------------------------ the editor

    /// <summary>Fix with AI: the diagnostic at the caret (or the first on its line), fixed through the preview.</summary>
    public async Task FixDiagnosticWithAiAsync()
    {
        if (!await EnsureAiAsync().ConfigureAwait(true) || ActiveEditor?.Controller is not { } controller)
        {
            return;
        }

        var caret = controller.Editor.CaretOffset;
        var line = controller.Model.Text.GetLineByOffset(caret);
        var here = controller.Markers.At(caret);
        var diagnostic = (here.Count > 0 ? here[0] : null)
            ?? Languages.Diagnostics.For(controller.Model.Path).Where(d => d.Range.Start.Line == line.LineNumber - 1).OrderBy(d => d.Severity).FirstOrDefault();
        if (diagnostic is null)
        {
            ShowMessage(Localizer.Get("msg.ai.noDiagnosticHere", "There's no error or warning at the caret."));
            return;
        }

        await FixWithAiAsync(controller.Model, diagnostic.Range.Start.Line + 1, diagnostic.Code ?? string.Empty, diagnostic.Message,
            Localizer.Format("msg.ai.fixing", "Asking AI to fix {0}…", diagnostic.Code ?? diagnostic.Message), Localizer.Format("msg.ai.fixTitle", "Fix {0} with AI?", diagnostic.Code ?? diagnostic.Message)).ConfigureAwait(true);
    }

    /// <summary>
    /// Asks AI to fix what <paramref name="message"/> says about a one-based line of an open document, and shows the fix to
    /// apply; true when it was applied. While it asks, <paramref name="asking"/> shows over the editor and in the status bar,
    /// both with Cancel; <paramref name="title"/> is over the fix.
    /// </summary>
    private async Task<bool> FixWithAiAsync(CodeDocument model, int line, string code, string message, string asking, string title)
    {
        if (model.Work is not null)
        {
            return false; // the bar over the editor says what it waits for
        }

        // Where the lines that are sent are, however the rest of the file is edited meanwhile.
        var text = model.Text.Text;
        var (first, last) = AiActions.FixRegion(text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'), line);
        var start = model.Text.CreateAnchor(model.Text.GetLineByNumber(first).Offset);
        start.MovementType = AnchorMovementType.AfterInsertion;
        var end = model.Text.CreateAnchor(model.Text.GetLineByNumber(last).EndOffset);
        end.MovementType = AnchorMovementType.BeforeInsertion;
        var sent = text[start.Offset..end.Offset];

        AiFix? fix;
        using (var cancel = new CancellationTokenSource())
        {
            var task = Workbench.Progress.Begin(asking.TrimEnd('…'), "AI", cancel.Cancel);
            model.Work = new EditorWork(asking, task.Cancel);
            try
            {
                fix = await AiActions.FixAsync(Ai, model.Path, model.LanguageId, text, line, code, message, cancel.Token).ConfigureAwait(true);
                cancel.Token.ThrowIfCancellationRequested(); // the answer came as Cancel was clicked
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                ShowMessage(Localizer.Get("msg.ai.fixCancelled", "The fix was cancelled."));
                return false;
            }
            catch (AiUnavailableException ex)
            {
                ReportAiFailure(ex);
                return false;
            }
            finally
            {
                model.Work = null;
                task.End();
            }
        }

        if (fix is null)
        {
            ShowMessage(Localizer.Get("msg.ai.noFix", "No fix came back (or the file is excluded from AI)."));
            return false;
        }

        if (start.IsDeleted || end.IsDeleted || start.Column != 1 || end.Offset != model.Text.GetLineByOffset(end.Offset).EndOffset
            || start.Offset > end.Offset || model.Text.GetText(start.Offset, end.Offset - start.Offset) != sent)
        {
            Workbench.Notifications.Info(Localizer.Get("msg.ai.fixOutOfDate", "The code to fix was edited while AI wrote the fix, so the fix doesn't match it anymore. Ask for it again."));
            return false;
        }

        var newText = text.Contains("\r\n", StringComparison.Ordinal) ? fix.NewText.Replace("\n", "\r\n", StringComparison.Ordinal) : fix.NewText;
        var edit = new WorkspaceEdit([new TextDocumentEdit(new OptionalVersionedTextDocumentIdentifier(DocumentUris.FromPath(model.Path), model.Version),
            [new TextEdit(new Codalus.LanguageServices.Protocol.Range(model.PositionAt(start.Offset), model.PositionAt(end.Offset)), newText)])]);
        return await PreviewAndApplyAsync(title, edit).ConfigureAwait(true);
    }

    /// <summary>The Error List's Fix with AI (M51): opens the row's file at the diagnostic, then fixes it as Fix with AI does.</summary>
    public async Task FixErrorWithAiAsync(ErrorListRow row)
    {
        if (row.Path.Length == 0)
        {
            ShowMessage(Localizer.Get("msg.ai.noFileToFix", "This error isn't in a file, so there's nothing to fix in place: Explain with AI asks about it."));
            return;
        }

        // The editor's view (and its caret at the error) comes after the document opens.
        if (await OpenFileAsync(row.Path, preview: false, row.Position).ConfigureAwait(true) is { } document)
        {
            await document.ControllerAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(true);
        }

        await FixDiagnosticWithAiAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Ask AI About the Value (Locals, Autos, Watch, QuickWatch and data tips, M51): the value with its type and expression,
    /// the code around the current statement, and the call stack, in AI Chat.
    /// </summary>
    public async Task AskAiAboutValueAsync(VariableNode node)
    {
        if (!await EnsureAiAsync().ConfigureAwait(true))
        {
            return;
        }

        var value = new StringBuilder().Append(node.EvaluateName ?? node.Name);
        if (node.Type is { Length: > 0 } type)
        {
            value.Append(" (").Append(type).Append(')');
        }

        value.Append(" = ").Append(node.Value);
        var items = new List<AiContextItem> { new(AiContextKind.Debugger, Localizer.Format("msg.ai.value", "the value of {0}", node.EvaluateName ?? node.Name), value.ToString()) };
        var top = Debugger.SelectedFrame ?? (Debugger.Frames.Count > 0 ? Debugger.Frames[0] : null);
        if (top is { Source.Path: { } path } frame && File.Exists(path))
        {
            items.Add(await LinesAroundAsync(path, frame.Line).ConfigureAwait(true));
        }

        if (Debugger.Frames.Count > 0)
        {
            var stack = string.Join('\n', Debugger.Frames.Take(30).Select(f => f.Source?.Path is { } p ? $"{f.Name} ({Path.GetFileName(p)}:{f.Line.ToString(CultureInfo.InvariantCulture)})" : f.Name));
            items.Add(new AiContextItem(AiContextKind.Debugger, Localizer.Get("msg.ai.callStack", "the call stack"), stack));
        }

        await AiChat.AskAsync(AiActions.ExplainValueQuestion, items).ConfigureAwait(true);
    }

    /// <summary>Generate Tests with AI: tests for the selection (or the current file) in AI Chat, with the solution's test framework.</summary>
    public async Task GenerateTestsWithAiAsync()
    {
        if (!await EnsureAiAsync().ConfigureAwait(true))
        {
            return;
        }

        var framework = TestFrameworks.Detect(Solutions.Projects.Values.Where(p => p.IsTestProject).Select(p => p.Path));
        var (items, anchor) = GatherAiContext(new AiContextChoice(Selection: true, CurrentFile: ActiveEditor?.Controller?.Editor.SelectionLength is null or 0, OpenFiles: false, Errors: false, BuildOutput: false, Solution: true));
        await AiChat.AskAsync(AiActions.GenerateTestsQuestion.Replace("{0}", framework, StringComparison.Ordinal), items, anchor).ConfigureAwait(true);
    }

    /// <summary>The CPU report's summary and top functions in AI Chat.</summary>
    private async Task SummarizeProfileWithAiAsync(ProfilingReportViewModel report)
    {
        if (!await EnsureAiAsync().ConfigureAwait(true))
        {
            return;
        }

        var text = new StringBuilder();
        text.Append(report.Title).AppendLine();
        if (report.Summary is { Length: > 0 } summary)
        {
            text.AppendLine(summary);
        }

        text.AppendLine().AppendLine("Function | Self | Total | Module");
        foreach (var function in report.Functions.Take(40))
        {
            text.Append(function.Name).Append(" | ").Append(function.Exclusive).Append(" | ").Append(function.Inclusive).Append(" | ").AppendLine(function.Module);
        }

        await AiChat.AskAsync(AiActions.SummarizeProfileQuestion, [new AiContextItem(AiContextKind.Profile, report.Title, text.ToString())]).ConfigureAwait(true);
    }

    /// <summary>The lines around <paramref name="line"/> (1-based) of a file, as a selection item.</summary>
    private async Task<AiContextItem> LinesAroundAsync(string path, int line, int radius = 15)
    {
        var text = OpenTextOf(path) ?? await File.ReadAllTextAsync(path).ConfigureAwait(true);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var start = Math.Max(1, line - radius);
        var end = Math.Min(lines.Length, line + radius);
        return new AiContextItem(AiContextKind.Selection, Path.GetFileName(path), string.Join('\n', lines[(start - 1)..end])) { Path = path, StartLine = start, Language = Languages.LanguageIdOf(path) };
    }
}
