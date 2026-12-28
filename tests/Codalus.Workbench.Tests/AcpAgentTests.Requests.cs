using Codalus.Workbench.Ai;

namespace Codalus.Workbench.Tests;

/// <summary>
/// The AI actions' requests as the AI Requests window shows them (ADR 0162): the prompt word for word, the answer with
/// what the agent thought and asked for, and how it ended. Suggestions while typing and the log's rules stay as they were.
/// </summary>
public sealed partial class AcpAgentTests
{
    [Fact]
    public async Task An_actions_request_keeps_its_prompt_and_everything_the_agent_said()
    {
        await PickAgentForFeaturesAsync("ACP_FAKE_TEXT_TOOL=1;ACP_FAKE_TEXT_REPLY=Add the greeting");
        var changes = 0;
        _ai.Requests.Changed += (_, _) => Interlocked.Increment(ref changes);
        var secret = "password=" + "hunter2hunter2";
        await _ai.AskAsync("commit message", AiActions.CommitMessagePrompt, "Write it.", [new AiContextItem(AiContextKind.Changes, "changes", "+ hello\n+ " + secret)], Ct);

        var request = Assert.Single(_ai.Requests.Items);
        Assert.Equal(("commit message", "stand-in", AiRequestState.Done), (request.Feature, request.Answerer, request.State));
        Assert.NotNull(request.EndedAt);

        // The prompt is what the agent got, after the redaction.
        var sent = PromptText(Assert.Single(PromptsTo("sess_text_1")));
        Assert.Equal(sent, Assert.Single(request.Messages).Content);
        Assert.Contains("+ hello", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", sent, StringComparison.Ordinal);

        Assert.Equal([AiReplyPartKind.Refused, AiReplyPartKind.Thought, AiReplyPartKind.Text], request.Reply.Select(p => p.Kind));
        Assert.Equal(["git diff --cached", "Thinking.", "Add the greeting"], request.Reply.Select(p => p.Text));
        Assert.True(changes > 3, $"{changes} changes");

        // The request log still names things only.
        Assert.DoesNotContain("+ hello", AiLog, StringComparison.Ordinal);
        Assert.DoesNotContain("Thinking.", AiLog, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_suggestion_while_typing_is_not_listed()
    {
        await PickAgentForFeaturesAsync("ACP_FAKE_TEXT_REPLY=return 42");
        var completions = new AiCompletions(_ai, _workbench.Settings);
        Assert.Equal("return 42", await completions.CompleteAsync(new AiCompletionRequest(Path.Combine(_root, "src", "A.cs"), "csharp", "int X() => ", ";"), Ct));
        Assert.Empty(_ai.Requests.Items);
    }

    [Fact]
    public async Task A_failed_and_a_cancelled_request_say_so()
    {
        await PickAgentForFeaturesAsync("ACP_FAKE_TEXT_EMPTY=1");
        await Assert.ThrowsAsync<AiUnavailableException>(() => _ai.AskAsync("fix", AiActions.FixPrompt, "the code", [], Ct));
        var failed = Assert.Single(_ai.Requests.Items);
        Assert.Equal(AiRequestState.Failed, failed.State);
        Assert.Contains("ended its turn without an answer", failed.Error, StringComparison.Ordinal);

        _ai.Requests.Clear();
        Assert.Empty(_ai.Requests.Items);
    }

    [Fact]
    public async Task A_cancelled_request_ends_as_stopped()
    {
        await PickAgentForFeaturesAsync("ACP_FAKE_TEXT_SLOW=1");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var asked = _ai.AskAsync("review", AiReview.Prompt, "the diff", [], cancel.Token);
        await WaitUntilAsync(() => PromptsTo("sess_text_1").Count == 1);
        Assert.Equal(AiRequestState.Running, Assert.Single(_ai.Requests.Items).State);
        _ai.Requests.Clear(); // one that still runs stays
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        Assert.Equal(AiRequestState.Stopped, Assert.Single(_ai.Requests.Items).State);
    }

    [Fact]
    public void The_oldest_requests_go_first()
    {
        var requests = new AiRequests();
        for (var i = 0; i < AiRequests.MaxRequests + 5; i++)
        {
            requests.Start("fix", "openai", "m", [new("user", i.ToString(System.Globalization.CultureInfo.InvariantCulture), null, null, false)], AiPreparedContext.None);
        }

        Assert.Equal(AiRequests.MaxRequests, requests.Items.Count);
        Assert.Equal("5", requests.Items[0].Messages[0].Content);

        requests.Start("fix", "openai", "m", [new("user", new string('x', (int)AiRequests.MaxCharacters + 1), null, null, false)], AiPreparedContext.None);
        Assert.Single(requests.Items); // the newest stays, however large
    }
}
