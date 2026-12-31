using System.Globalization;
using System.Text;
using System.Text.Json;
using Codalus.Debugging;
using Codalus.Workbench.Debugging;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai.Cli;
using Codalus.Workbench.Ai.Ide;
using Codalus.Workbench.Diagnostics;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Output;
using Codalus.Workbench.Testing;

namespace Codalus.Shell;

/// <summary>
/// Send to Agent (M90, ADR 0159): the problem a window shows, typed into AI Console's prompt for the user to edit and
/// send. The IDE keeps the details, redacted and without the files the AI boundary excludes; an agent with the IDE's tools
/// gets a reference it resolves with <c>get_context</c>, one without them the text. Without an agent that has a CLI, AI
/// Chat's box gets the text.
/// </summary>
public sealed partial class ShellHost
{
    /// <summary>The exception helper, which isn't a window of its own: the exception the debugger stopped on.</summary>
    internal const string ExceptionHelperView = "exceptionHelper";

    /// <summary>A profiling report: a document, whose view asks for itself.</summary>
    internal const string ProfilingReportView = "profilingReport";

    private const int MaxSentResults = 500, SentOutputLines = 200, SentCodeRadius = 5;

    /// <summary>What was sent to agents in this workspace.</summary>
    internal AgentContexts SentContexts { get; } = new();

    private string? _sentContextsRoot;

    /// <summary>Whether Send to Agent has somewhere to send: an agent with a CLI, or AI Chat.</summary>
    public bool CanSendToAgent => AiConsoleAgents.Count > 0 || Ai.IsEnabled;

    bool Editor.IEditorServices.CanSendToAgent => CanSendToAgent;

    void Editor.IEditorServices.SendExceptionToAgent() => _ = SendToAgentAsync(ExceptionHelperView);

    /// <summary>Whether a test among these keys failed: Send to Agent has something to say about them.</summary>
    internal bool HasFailedTests(IReadOnlyList<string> keys) => Tests.Read(roots => FailedTests(roots, keys).Any());

    /// <summary>The failed tests of these keys: a class's or a project's key stands for all of its tests, as when they are run.</summary>
    private static IEnumerable<TestNode> FailedTests(IEnumerable<TestNode> roots, IReadOnlyList<string> keys)
    {
        var selected = new HashSet<string>(keys, StringComparer.Ordinal);
        return roots.SelectMany(n => n.SelfAndDescendants()).Where(n => selected.Contains(n.Key)).SelectMany(n => n.Leaves()).Distinct()
            .Where(l => l.Result is { } r && r.Outcome.IsFailure());
    }

    private void InitializeSendToAgent()
    {
        SendToAgentActions.CanSend = () => CanSendToAgent;
        SendToAgentActions.Send = SendToAgentAsync;
        UpdateSendToAgent();
    }

    /// <summary>AI went on or off, an agent was connected or removed, or another folder was opened (which forgets what was sent).</summary>
    private void UpdateSendToAgent()
    {
        Workbench.Context.Set("canSendToAgent", CanSendToAgent);
        AiUi.Current.CanSendToAgent = CanSendToAgent;
        var root = Ai.WorkspaceRoot;
        if (!string.Equals(root, _sentContextsRoot, StringComparison.Ordinal))
        {
            _sentContextsRoot = root;
            SentContexts.Clear();
        }
    }

    /// <summary>
    /// Sends what <paramref name="view"/> (a window's id) shows or has selected; null: the pane that has the focus, or had
    /// it before a menu took it. In an editor that is the exception or the place the debugger stopped at, else the problem
    /// on the caret's line.
    /// </summary>
    public Task SendToAgentAsync(string? view) => SendToAgentAsync(view, null);

    /// <summary><inheritdoc cref="SendToAgentAsync(string?)"/> <paramref name="path"/>: the conflicted file of Git Changes' menu.</summary>
    internal async Task SendToAgentAsync(string? view, string? path)
    {
        if (!CanSendToAgent)
        {
            ShowAiConsoleOrChat(); // says how to connect one
            return;
        }

        var root = Ai.WorkspaceRoot;
        var cancellationToken = _lifetime.Token;
        (AgentContextKind Kind, string Title, string Text)? problem;
        try
        {
            problem = (view ?? Workbench.Context.GetValue("focusedView") as string ?? LastFocusedView) switch
            {
                ErrorListViewModel.ToolWindowId => ErrorList.SelectedRow is { } row ? await DiagnosticContextAsync(row, root, cancellationToken).ConfigureAwait(true) : null,
                TestExplorerViewModel.ToolWindowId => TestContext(TestExplorer.SelectedKeys, root),
                ExceptionHelperView => await StopContextAsync(root, cancellationToken).ConfigureAwait(true),
                CallStackViewModel.ToolWindowId => await StopContextAsync(root, cancellationToken, callStack: true).ConfigureAwait(true),
                RequestsViewModel.ToolWindowId => RequestContext(root),
                FindResultsViewModel.ToolWindowId => await FindResultsContextAsync(root, cancellationToken).ConfigureAwait(true),
                BuiltIns.OutputWindow => OutputContext(),
                GitChangesViewModel.ToolWindowId => await ConflictContextAsync(path, root, cancellationToken).ConfigureAwait(true),
                _ => Layout.ActiveDocument is SolutionManagementDocument { ViewModel: ProfilingReportViewModel report }
                    ? await ProfileContextAsync(report, root, cancellationToken).ConfigureAwait(true)
                    : await StopContextAsync(root, cancellationToken).ConfigureAwait(true) ?? await CaretDiagnosticContextAsync(root, cancellationToken).ConfigureAwait(true),
            };
        }
        catch (IdeToolException ex)
        {
            ShowMessage(ex.Message);
            return;
        }
        catch (OperationCanceledException)
        {
            return; // the IDE is closing
        }

        if (problem is not { } found)
        {
            ShowMessage(Localizer.Get("msg.sendToAgent.nothing", "Nothing to send: select a problem, a failed test, a request or a merge conflict first."));
            return;
        }

        var context = SentContexts.Add(found.Kind, found.Title, found.Text);
        if (AiConsoleAgents.Count == 0)
        {
            AskAi(AgentContexts.Prompt(context, ideTools: false, multiline: true));
            return;
        }

        if (await ConsoleForPromptAsync().ConfigureAwait(true) is { Session: { } session } tab)
        {
            // A line break sends the prompt where the CLI doesn't take a paste as one.
            var bracketed = session.Terminal.BracketedPaste;
            session.Write(Codalus.Terminal.TerminalInput.Paste(AgentContexts.Prompt(context, tab.IdeTools, bracketed), bracketed));
        }
    }

    // ------------------------------------------------------------------ what each window sends

    private async Task<(AgentContextKind, string, string)?> DiagnosticContextAsync(ErrorListRow row, string? root, CancellationToken cancellationToken)
    {
        var severity = row.Icon switch { "error" => "error", "warning" => "warning", _ => "message" };
        return await DiagnosticContextAsync(severity, row.Code, row.Description, row.Path, row.Line, row.Project, root, cancellationToken).ConfigureAwait(true);
    }

    private async Task<(AgentContextKind, string, string)?> CaretDiagnosticContextAsync(string? root, CancellationToken cancellationToken)
    {
        if (ActiveEditor?.Controller is not { } controller)
        {
            return null;
        }

        var line = controller.Editor.TextArea.Caret.Line;
        return Languages.Diagnostics.For(controller.Model.Path).Where(d => d.Range.Start.Line == line - 1).OrderBy(d => d.Severity).FirstOrDefault() is { } diagnostic
            ? await DiagnosticContextAsync(diagnostic.Severity switch { 1 => "error", 2 => "warning", _ => "message" }, diagnostic.Code ?? "", diagnostic.Message, controller.Model.Path, line, "", root, cancellationToken).ConfigureAwait(true)
            : null;
    }

    private async Task<(AgentContextKind, string, string)?> DiagnosticContextAsync(string severity, string code, string message, string path, int line, string project, string? root, CancellationToken cancellationToken)
    {
        var name = code.Length > 0 ? severity + " " + code : severity;
        var text = new StringBuilder().Append(name).Append(": ").AppendLine(message);
        if (project.Length > 0)
        {
            text.Append("Project: ").AppendLine(project);
        }

        if (path.Length == 0)
        {
            return (AgentContextKind.Diagnostic, name + ": " + message, text.ToString());
        }

        if (await Ai.Exclusions.ExclusionReasonAsync(path, root, cancellationToken).ConfigureAwait(true) is { } reason)
        {
            throw new IdeToolException(Localizer.Format("msg.sendToAgent.excluded", "{0} isn't sent to an agent: {1}", Path.GetFileName(path), reason));
        }

        var where = SentPath(path, root) + ":" + line.ToString(CultureInfo.InvariantCulture);
        text.Append("At: ").AppendLine(where);
        if (IsInWorkspace(path, root) && (OpenTextOf(path) is not null || File.Exists(path)))
        {
            var lines = await LinesAroundAsync(path, line, SentCodeRadius).ConfigureAwait(true);
            text.AppendLine().AppendLine("The code there:");
            var number = lines.StartLine;
            foreach (var codeLine in lines.Content.Split('\n'))
            {
                text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{(number == line ? ">" : " ")} {number,5}  {codeLine}"));
                number++;
            }
        }

        return (AgentContextKind.Diagnostic, name + " at " + where + ": " + message, text.ToString());
    }

    private (AgentContextKind, string, string)? TestContext(IReadOnlyList<string> keys, string? root)
    {
        var failed = Tests.Read(roots => FailedTests(roots, keys)
            .Select(l => (l.Key, Name: l.FullLabel, l.Uri, l.Result!.Output)).ToList());
        if (failed.Count == 0)
        {
            return null;
        }

        var text = new StringBuilder(TestResultsText(failedOnly: true, since: null, root, [.. failed.Select(f => f.Key)]));
        if (failed.Count == 1)
        {
            var (_, _, uri, output) = failed[0];
            if (uri is not null && DocumentUris.ToPath(uri) is { } file)
            {
                text.AppendLine().Append("Test file: ").AppendLine(SentPath(file, root));
            }

            if (output.Length > 0)
            {
                text.AppendLine().AppendLine("Output:").AppendLine(output);
            }
        }

        return (AgentContextKind.TestFailure, failed.Count == 1 ? "the test " + failed[0].Name : string.Create(CultureInfo.InvariantCulture, $"{failed.Count} failing tests, {failed[0].Name} first"), text.ToString());
    }

    /// <summary>
    /// Where the debugger stopped: the exception, unless the Call Stack asks or there is none, the stack and the top
    /// frame's variables, as they are now (the program may go on before the agent asks).
    /// </summary>
    private async Task<(AgentContextKind, string, string)?> StopContextAsync(string? root, CancellationToken cancellationToken, bool callStack = false)
    {
        if (Debugger.State != DebugState.Stopped || Debugger.CurrentStop is not { } stop)
        {
            return null;
        }

        var exception = stop.Exception is { } thrown ? (thrown.Details?.FullTypeName ?? thrown.ExceptionId) + ": " + (thrown.Details?.Message ?? thrown.Description) : null;
        var frame = Debugger.SelectedFrame ?? (Debugger.Frames.Count > 0 ? Debugger.Frames[0] : null);
        var where = frame?.Source?.Path is { } path ? string.Create(CultureInfo.InvariantCulture, $"{frame.Name} ({SentPath(path, root)}:{frame.Line})") : frame?.Name ?? "native code";
        var text = new StringBuilder(await DebugStateTextAsync(root).ConfigureAwait(true));
        var index = frame is null ? -1 : Debugger.Frames.ToList().FindIndex(f => f.Id == frame.Id);
        if (index >= 0)
        {
            try
            {
                text.AppendLine().AppendLine(string.Create(CultureInfo.InvariantCulture, $"Variables of #{index} {frame!.Name}:"));
                text.AppendLine(await VariablesTextAsync(index, null, cancellationToken).ConfigureAwait(true));
            }
            catch (Exception ex) when (ex is DapException or IdeToolException or InvalidOperationException or IOException)
            {
                text.AppendLine("(not readable: " + ex.Message + ")"); // the stack is worth sending without them
            }
        }

        return exception is not null && !callStack
            ? (AgentContextKind.Exception, exception, text.ToString())
            : (AgentContextKind.CallStack, "stopped in " + where, text.ToString());
    }

    private (AgentContextKind, string, string)? RequestContext(string? root)
    {
        if (Requests.Selected is not { } row)
        {
            return null;
        }

        var text = new StringBuilder(RequestMarks.Describe(row.Request, RequestThresholdsSetting(), commands: true));
        if (row.Endpoint is { } endpoint && DocumentUris.ToPath(endpoint.Location.Uri) is { } file)
        {
            text.AppendLine().Append("Handled by ").Append(endpoint.Route).Append(" at ").Append(SentPath(file, root)).Append(':')
                .AppendLine((endpoint.Location.Range.Start.Line + 1).ToString(CultureInfo.InvariantCulture));
        }

        return (AgentContextKind.Request, $"{row.Method} {row.Path} ({row.Status}, {row.Duration})", text.ToString());
    }

    /// <summary>The results the page shows (its filter applied), without those in files the AI boundary excludes.</summary>
    private async Task<(AgentContextKind, string, string)?> FindResultsContextAsync(string? root, CancellationToken cancellationToken)
    {
        var page = FindResults.CurrentPage;
        var matches = page.ShownMatches;
        var text = new StringBuilder();
        var (sent, hidden) = (0, 0);
        foreach (var file in matches.GroupBy(m => m.Path, StringComparer.Ordinal))
        {
            if (await IsExcludedAsync(file.Key, root, cancellationToken).ConfigureAwait(true))
            {
                hidden += file.Count();
                continue;
            }

            foreach (var match in file.Take(MaxSentResults - sent))
            {
                text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{SentPath(match.Path, root)}:{match.Line}: {match.Text.Trim()}"));
                sent++;
            }
        }

        if (sent == 0)
        {
            return hidden == 0 ? null : throw new IdeToolException(Localizer.Get("msg.sendToAgent.allExcluded", "Every result is in a file that's excluded from AI, so none was sent."));
        }

        if (matches.Count > sent)
        {
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"… {matches.Count - sent} more not listed{(hidden > 0 ? $", {hidden} of them in files excluded from AI" : "")}."));
        }

        return (AgentContextKind.FindResults, string.Create(CultureInfo.InvariantCulture, $"{page.Title} ({matches.Count} results)"), text.ToString());
    }

    /// <summary>The Output window's selected text, or its channel's last lines.</summary>
    private (AgentContextKind, string, string)? OutputContext()
    {
        if (Output.Selected is not { } channel)
        {
            return null;
        }

        var text = Output.SelectedText?.Invoke() is { Length: > 0 } selected ? selected : LastLines(channel.GetText());
        return string.IsNullOrWhiteSpace(text) ? null : (AgentContextKind.Output, channel.Name + " output", text);

        static string LastLines(string raw)
        {
            var plain = new StringBuilder();
            new AnsiDecoder().Decode(raw, isError: false, plain, []);
            var lines = plain.ToString().TrimEnd().Split('\n');
            return string.Join('\n', lines.Skip(Math.Max(0, lines.Length - SentOutputLines)));
        }
    }

    /// <summary>A conflicted file's three versions, or, without one, the list of the conflicts.</summary>
    private async Task<(AgentContextKind, string, string)?> ConflictContextAsync(string? path, string? root, CancellationToken cancellationToken)
    {
        if (root is null || Git.Root is null || (path is null && Git.Status?.Conflicts.Any() != true))
        {
            return null;
        }

        var arguments = new MemoryStream();
        using (var writer = new Utf8JsonWriter(arguments))
        {
            writer.WriteStartObject();
            if (path is not null)
            {
                writer.WriteString("path", path);
            }

            writer.WriteEndObject();
        }

        using var args = JsonDocument.Parse(arguments.ToArray());
        var scope = new GitToolScope(root, await Task.Run(() => Codalus.Platform.RealPath.Resolve(root), cancellationToken).ConfigureAwait(true));
        try
        {
            var text = await GitConflictsTextAsync(args.RootElement, scope, cancellationToken).ConfigureAwait(true);
            return (AgentContextKind.MergeConflict, path is null ? "the conflicts of " + Path.GetFileName(root) : SentPath(path, root), text);
        }
        catch (Codalus.Workbench.Git.GitException ex)
        {
            throw new IdeToolException(ex.Message);
        }
    }

    private async Task<(AgentContextKind, string, string)?> ProfileContextAsync(ProfilingReportViewModel report, string? root, CancellationToken cancellationToken)
    {
        if (report.Trace is not { } trace)
        {
            return null;
        }

        StatusBar.ShowMessage(Localizer.Get("msg.sendToAgent.readingProfile", "Reading the profile for the agent…"));
        try
        {
            var text = await CpuSummaryTextAsync(trace, report.Session, 20, root, cancellationToken, report.Filter).ConfigureAwait(true);
            return (AgentContextKind.HotPath, "the CPU profile of " + report.Session.ProcessName, text);
        }
        finally
        {
            StatusBar.ClearMessage();
        }
    }

    /// <summary>A path as an agent gets it: relative to the workspace, or just the name of a file outside it.</summary>
    private static string SentPath(string path, string? root) => IsInWorkspace(path, root) ? Relative(path, root) : Path.GetFileName(path);
}
