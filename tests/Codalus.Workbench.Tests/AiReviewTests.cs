using Codalus.Platform;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Commands;
using Codalus.Workbench.Plugins;
using Codalus.Workbench.Settings;

namespace Codalus.Workbench.Tests;

/// <summary>The AI review of a change (M94, ADR 0157): what is sent, in how many requests, and how an answer becomes comments.</summary>
public sealed class AiReviewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-ai-review-" + Guid.NewGuid().ToString("N"));
    private readonly WorkbenchServices _workbench;
    private readonly Answers _answers = new();
    private readonly AiService _ai;
    private bool _trusted = true;

    public AiReviewTests()
    {
        Directory.CreateDirectory(_root);
        _workbench = new WorkbenchServices(AppPaths.Resolve(PlatformInfo.Current, _ => null, Path.Combine(_root, ".user")), PlatformInfo.Current, watchFiles: false);
        _workbench.Settings.Register(AiSettings.Descriptors(ContributionSource.Shell));
        _ai = new AiService(
            _workbench.Settings,
            new LanguageModelService(new PluginManager(_workbench, _ => Codalus.Rpc.ProcessLaunchInfo.FromPath("codalus-pluginhost"), "test", new Codalus.Rpc.SupervisionPolicy())),
            _workbench.Output, () => _root, () => _trusted)
        {
            ExternalAnswerer = _answers,
        };
    }

    public void Dispose()
    {
        _workbench.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private const string Diff =
        """
        diff --git a/src/Orders.cs b/src/Orders.cs
        index 1..2 100644
        --- a/src/Orders.cs
        +++ b/src/Orders.cs
        @@ -10,4 +10,5 @@ class Orders
             var total = 0;
        -    foreach (var line in lines)
        +    for (var i = 0; i <= lines.Count; i++)
        +    {
                 total += line.Price;
             return total;
        diff --git a/secret keys.env b/secret keys.env
        --- a/secret keys.env
        +++ b/secret keys.env
        @@ -1 +1 @@
        -KEY=before
        +KEY=after
        diff --git a/logo.png b/logo.png
        Binary files a/logo.png and b/logo.png differ

        """;

    private string PathOf(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    [Fact]
    public async Task The_numbered_change_goes_with_its_evidence_and_rules_and_the_answer_becomes_comments()
    {
        var ct = TestContext.Current.CancellationToken;
        await _workbench.Settings.SetAsync(AiService.EnabledSetting, true, SettingScope.User, ct);
        File.WriteAllText(PathOf(".codalusignore"), "*.env\n");
        _answers.Next.Enqueue(
            """
            Here is the review:
            ```json
            [
              {"path": "src/Orders.cs", "line": 11, "severity": "high", "comment": "`<=` reads past the end: use `<`. {CS0103}"},
              {"path": "b/src/Orders.cs", "line": 900, "severity": "nit", "comment": "Name it."},
              {"path": "Orders.cs", "severity": "odd", "comment": "No line."},
              {"path": "src/Other.cs", "line": 1, "severity": "high", "comment": "Not sent."},
              {"path": "src/Orders.cs", "line": 12, "comment": "cut o
            """);
        var result = await AiReview.RunAsync(_ai, new AiReviewRequest(_root, Diff)
        {
            Evidence =
            [
                new AiContextItem(AiContextKind.Diagnostics, "src/Orders.cs", "13: error CS0103: The name 'line' does not exist") { Path = PathOf("src/Orders.cs") },
                new AiContextItem(AiContextKind.Diagnostics, "src/Untouched.cs", "1: warning CS0168") { Path = PathOf("src/Untouched.cs") },
            ],
            Rules = [new AiContextItem(AiContextKind.Rules, "AGENTS.md", "Prefer foreach.")],
        }, null, ct);

        var prompt = Assert.Single(_answers.Prompts);
        Assert.Contains("   10   |     var total = 0;\n      - |     foreach (var line in lines)\n   11 + |     for (var i = 0; i <= lines.Count; i++)\n   12 + |     {\n   13   |         total += line.Price;", prompt, StringComparison.Ordinal);
        Assert.Contains("CS0103", prompt, StringComparison.Ordinal);
        Assert.Contains("Prefer foreach.", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("CS0168", prompt, StringComparison.Ordinal); // not a changed file
        Assert.DoesNotContain("KEY=", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("secret keys", prompt, StringComparison.Ordinal);

        // A line that wasn't sent is the nearest one that was, no line the first change; an unknown file and a cut-off comment go.
        var orders = PathOf("src/Orders.cs");
        Assert.Equal(
            [
                new AiReviewComment(orders, 11, AiReviewSeverity.High, "`<=` reads past the end: use `<`. {CS0103}", "    for (var i = 0; i <= lines.Count; i++)"),
                new AiReviewComment(orders, 11, AiReviewSeverity.Medium, "No line.", "    for (var i = 0; i <= lines.Count; i++)"),
                new AiReviewComment(orders, 14, AiReviewSeverity.Low, "Name it.", "    return total;"),
            ],
            result.Comments);
        Assert.Equal(["src/Orders.cs"], result.Reviewed);
        Assert.Equal([new AiReviewSkipped("secret keys.env", AiReviewSkip.Excluded), new AiReviewSkipped("logo.png", AiReviewSkip.NoText)], result.Skipped);
    }

    [Fact]
    public void A_comment_follows_its_line_as_the_file_is_edited_and_goes_with_it()
    {
        var comment = new AiReviewComment("a.cs", 2, AiReviewSeverity.High, "Wrong.", "    b();");
        Assert.Equal(2, comment.FindIn(["a();", "    b();\r", "c();"]));
        Assert.Equal(4, comment.FindIn(["    // new", "a();", "x();", "    b();", "    b();"]));
        Assert.Equal(1, comment.FindIn(["    b();"]));
        Assert.Null(comment.FindIn(["a();", "    b(1);"]));
        Assert.Null(comment.FindIn([]));
        Assert.Equal(1, (comment with { Line = 1, LineText = "" }).FindIn([]));
    }

    [Fact]
    public async Task Nothing_found_is_a_review_and_an_answer_that_isnt_one_says_so()
    {
        var ct = TestContext.Current.CancellationToken;
        await _workbench.Settings.SetAsync(AiService.EnabledSetting, true, SettingScope.User, ct);
        _answers.Next.Enqueue("```json\n[ ]\n```");
        Assert.Empty((await AiReview.RunAsync(_ai, new AiReviewRequest(_root, Diff), null, ct)).Comments);

        // Some models wrap the list.
        _answers.Next.Enqueue("""{"comments": [{"path": "src/Orders.cs", "line": "11-12", "severity": "HIGH", "comment": "Wrong."}]}""");
        var wrapped = Assert.Single((await AiReview.RunAsync(_ai, new AiReviewRequest(_root, Diff), null, ct)).Comments);
        Assert.Equal((11, AiReviewSeverity.High), (wrapped.Line, wrapped.Severity));

        _answers.Next.Enqueue("The change looks good to me!");
        await Assert.ThrowsAsync<AiUnavailableException>(() => AiReview.RunAsync(_ai, new AiReviewRequest(_root, Diff), null, ct));

        // Nothing leaves an untrusted folder, and nothing is asked when there's nothing to read.
        var asked = _answers.Prompts.Count;
        _trusted = false;
        await Assert.ThrowsAsync<AiUnavailableException>(() => AiReview.RunAsync(_ai, new AiReviewRequest(_root, Diff), null, ct));
        _trusted = true;
        Assert.Empty((await AiReview.RunAsync(_ai, new AiReviewRequest(_root, ""), null, ct)).Reviewed);
        Assert.Equal(asked, _answers.Prompts.Count);
    }

    [Fact]
    public async Task A_large_change_goes_in_several_requests_and_what_is_past_the_most_is_named()
    {
        var ct = TestContext.Current.CancellationToken;
        await _workbench.Settings.SetAsync(AiService.EnabledSetting, true, SettingScope.User, ct);
        await _workbench.Settings.SetAsync(AiService.MaxContextSetting, 8_000, SettingScope.User, ct);

        // One file too large for a request, cut between lines; then more files than the requests hold.
        static string File(string name, int lines) => $"diff --git a/{name} b/{name}\n--- a/{name}\n+++ b/{name}\n@@ -0,0 +1,{lines} @@\n" + string.Concat(Enumerable.Range(1, lines).Select(i => $"+{name} {i} {new string('x', 60)}\n"));
        var diff = File("large.cs", 100) + string.Concat(Enumerable.Range(1, 12).Select(i => File($"f{i}.cs", 30)));
        for (var i = 0; i < AiReview.MaxRequests; i++)
        {
            _answers.Next.Enqueue(i == 1 ? """[{"path": "large.cs", "line": 60, "severity": "low", "comment": "Here."}]""" : "[]");
        }

        var progress = new List<(int, int)>();
        var result = await AiReview.RunAsync(_ai, new AiReviewRequest(_root, diff), new Direct(progress.Add), ct);
        Assert.Equal(AiReview.MaxRequests, _answers.Prompts.Count);
        Assert.Equal((1, AiReview.MaxRequests), progress[0]);
        Assert.Equal((AiReview.MaxRequests, AiReview.MaxRequests), progress[^1]);
        var all = string.Concat(_answers.Prompts);
        Assert.All(Enumerable.Range(1, 100), i => Assert.Contains($"{i,5} + | large.cs {i} x", all, StringComparison.Ordinal));
        Assert.Equal(60, Assert.Single(result.Comments).Line);
        Assert.NotEmpty(result.Skipped);
        Assert.All(result.Skipped, s => Assert.Equal(AiReviewSkip.TooLarge, s.Why));
        Assert.Equal(13, result.Reviewed.Count + result.Skipped.Count);
    }

    private sealed class Direct(Action<(int, int)> report) : IProgress<(int Request, int Of)>
    {
        public void Report((int Request, int Of) value) => report(value);
    }

    /// <summary>AI Chat's agent, answering what it's told to.</summary>
    private sealed class Answers : IAiExternalAnswerer
    {
        public Queue<string> Next { get; } = new();

        public List<string> Prompts { get; } = [];

        public string? Agent => "stand-in";

        public Task<string> AnswerAsync(string agent, AiRoute route, string prompt, AiRequest? request, CancellationToken cancellationToken)
        {
            Prompts.Add(prompt);
            return Task.FromResult(Next.Dequeue());
        }
    }
}
