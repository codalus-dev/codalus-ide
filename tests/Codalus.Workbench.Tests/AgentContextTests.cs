using Codalus.Workbench.Ai;
using Codalus.Workbench.Ai.Ide;

namespace Codalus.Workbench.Tests;

/// <summary>Send to Agent's contexts (M90): a reference for an agent with the IDE's tools, the text for one without.</summary>
public sealed class AgentContextTests
{
    [Fact]
    public void An_agent_with_the_tools_gets_a_reference_and_reads_the_details()
    {
        var contexts = new AgentContexts();
        var context = contexts.Add(AgentContextKind.TestFailure, "CalculatorTests.Adds", "Expected: 4\r\nActual: 5\r\n");
        var prompt = AgentContexts.Prompt(context, ideTools: true, multiline: true);
        Assert.Equal("Find out why this fails, and fix it: CalculatorTests.Adds (details: the IDE's tool get_context, id ctx-1) ", prompt);
        Assert.Equal("CalculatorTests.Adds\n\nExpected: 4\nActual: 5", contexts.Describe(" CTX-1 "));
    }

    [Fact]
    public void An_agent_without_them_gets_the_text_in_one_line_when_a_line_break_would_send_it()
    {
        var context = new AgentContexts().Add(AgentContextKind.Diagnostic, "CS0103 in Program.cs", "Program.cs:3\n\n  The name 'x' does not exist");
        Assert.Equal("Fix this problem: CS0103 in Program.cs\n\nProgram.cs:3\n\n  The name 'x' does not exist\n", AgentContexts.Prompt(context, ideTools: false, multiline: true));
        var line = AgentContexts.Prompt(context, ideTools: false, multiline: false);
        Assert.Equal("Fix this problem: CS0103 in Program.cs: Program.cs:3 | The name 'x' does not exist ", line);
    }

    [Fact]
    public void Secrets_are_replaced_in_the_title_and_the_text()
    {
        var contexts = new AgentContexts();
        var context = contexts.Add(AgentContextKind.Output, "password=hunter2hunter2", "Server=db;Password=hunter2hunter2;");
        Assert.DoesNotContain("hunter2", contexts.Describe(context.Id), StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Placeholder, context.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", AgentContexts.Prompt(context, ideTools: false, multiline: true), StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_text_keeps_its_start_and_its_end_and_no_half_characters()
    {
        var contexts = new AgentContexts();
        var context = contexts.Add(AgentContextKind.Output, "Output", "first " + string.Concat(Enumerable.Repeat("😀", 50_000)) + " last");
        Assert.InRange(context.Text.Length, AgentContexts.MaxLength - 10, AgentContexts.MaxLength + 60);
        Assert.StartsWith("first ", context.Text, StringComparison.Ordinal);
        Assert.EndsWith(" last", context.Text, StringComparison.Ordinal);
        Assert.Contains("characters left out", context.Text, StringComparison.Ordinal);
        Assert.DoesNotContain('\uFFFD', System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(context.Text)));
        Assert.InRange(AgentContexts.Prompt(context, ideTools: false, multiline: true).Length, 0, AgentContexts.MaxTypedLength + 200);
    }

    [Fact]
    public void Only_the_newest_are_kept_and_an_unknown_id_names_them()
    {
        var contexts = new AgentContexts();
        Assert.Contains("sent nothing", contexts.Describe("ctx-1"), StringComparison.Ordinal);
        for (var i = 1; i <= AgentContexts.Capacity + 1; i++)
        {
            contexts.Add(AgentContextKind.Request, "GET /" + i, "slow");
        }

        Assert.StartsWith("There is no context 'ctx-1'. The newest: ctx-51 (GET /51); ctx-50", contexts.Describe("ctx-1"), StringComparison.Ordinal);
        contexts.Clear();
        Assert.Contains("sent nothing", contexts.Describe("ctx-51"), StringComparison.Ordinal);
        Assert.Equal("ctx-52", contexts.Add(AgentContextKind.Request, "GET /", "slow").Id); // an old reference never names a new problem
    }

    [Fact]
    public void Each_kind_asks_its_own_question()
    {
        var questions = Enum.GetValues<AgentContextKind>().Select(AgentContexts.Question).ToList();
        Assert.Equal(questions.Count, questions.Distinct().Count());
        Assert.All(questions, q => Assert.EndsWith(":", q, StringComparison.Ordinal));
    }
}
