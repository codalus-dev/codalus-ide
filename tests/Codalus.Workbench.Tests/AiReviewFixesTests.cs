using System.Globalization;
using System.Text.RegularExpressions;
using Codalus.Platform;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Commands;
using Codalus.Workbench.Plugins;
using Codalus.Workbench.Settings;

namespace Codalus.Workbench.Tests;

/// <summary>Fixing many comments of a review: each on the file with the fixes before it, found again after they moved it.</summary>
public sealed partial class AiReviewFixesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-ai-fixes-" + Guid.NewGuid().ToString("N"));
    private readonly WorkbenchServices _workbench;
    private readonly Fixer _fixer = new();
    private readonly AiService _ai;

    public AiReviewFixesTests()
    {
        Directory.CreateDirectory(_root);
        _workbench = new WorkbenchServices(AppPaths.Resolve(PlatformInfo.Current, _ => null, Path.Combine(_root, ".user")), PlatformInfo.Current, watchFiles: false);
        _workbench.Settings.Register(AiSettings.Descriptors(ContributionSource.Shell));
        _ai = new AiService(
            _workbench.Settings,
            new LanguageModelService(new PluginManager(_workbench, _ => Codalus.Rpc.ProcessLaunchInfo.FromPath("codalus-pluginhost"), "test", new Codalus.Rpc.SupervisionPolicy())),
            _workbench.Output, () => _root, () => true)
        {
            ExternalAnswerer = _fixer,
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

    private AiReviewComment Comment(int line, string text, string lineText) => new(Path.Combine(_root, "Calc.cs"), line, AiReviewSeverity.High, text, lineText);

    private async Task<AiReviewFixesResult> FixAsync(string text, params AiReviewComment[] comments)
    {
        var ct = TestContext.Current.CancellationToken;
        await _workbench.Settings.SetAsync(AiService.EnabledSetting, true, SettingScope.User, ct);
        return await AiReviewFixes.RunAsync(_ai, [new AiFileToFix(Path.Combine(_root, "Calc.cs"), "csharp", text, comments)], null, ct);
    }

    /// <summary>
    /// The lines of the comments below move as a fix adds lines, and one with the same text as another isn't taken for it;
    /// two comments on one line are both asked about; the file keeps its last line break.
    /// </summary>
    [Fact]
    public async Task Each_comment_is_asked_about_where_the_fixes_before_it_left_its_line()
    {
        _fixer.Change = (line, comment) => comment switch
        {
            "guard" => ["if (b == 0) return;", "// guarded", "// twice", line],
            "same" => [line.Replace("a - b", "a + b", StringComparison.Ordinal)],
            "also" => [line + " // also"],
            _ => [line],
        };
        var text = "one\nreturn a - b;\ntwo\nreturn a - b;\nthree\nreturn a - b;\n\n";
        AiReviewComment first = Comment(1, "guard", "one"), second = Comment(4, "same", "return a - b;"), third = Comment(4, "also", "return a - b;"),
            nothing = Comment(5, "nothing", "three"), gone = Comment(3, "guard", "it was here");
        var result = await FixAsync(text, nothing, third, gone, second, first);

        Assert.Null(result.Failure);
        var file = Assert.Single(result.Files);
        Assert.Equal("if (b == 0) return;\n// guarded\n// twice\none\nreturn a - b;\ntwo\nreturn a + b; // also\nthree\nreturn a - b;\n\n", file.Text);
        Assert.Equal([1, 7, 7, 8], _fixer.Asked);
        Assert.Equal([first, third, second], file.Fixed); // not the one AI changed nothing for, nor the one whose line is gone
    }

    [Fact]
    public async Task When_AI_stops_answering_what_was_fixed_until_then_is_kept()
    {
        _fixer.Change = (line, comment) => comment == "fails" ? throw new AiUnavailableException("The limit is reached.") : [line + "!"];
        var result = await FixAsync("one\ntwo\nthree\n", Comment(1, "ok", "one"), Comment(2, "fails", "two"), Comment(3, "ok", "three"));
        Assert.Equal("The limit is reached.", result.Failure?.Message);
        Assert.Equal("one!\ntwo\nthree\n", Assert.Single(result.Files).Text);
        Assert.Equal([1, 2], _fixer.Asked);
    }

    [Theory]
    [InlineData("a\nb\nc\n", "a\nX\nY\nc\n")]
    [InlineData("a\nb\nc", "a\nb")]
    [InlineData("a\nb\nc", "a\nb\nc\nd\n")]
    [InlineData("a", "")]
    [InlineData("", "a\n")]
    [InlineData("a\nb\nc\nd\n", "b\nc\nX\n")]
    public void The_edits_turn_one_text_into_the_other(string from, string to)
    {
        var lines = AiReviewFixes.Split(from).ToList();
        foreach (var (line, removed, added) in AiReviewFixes.Edits(AiReviewFixes.Split(from), AiReviewFixes.Split(to)).Reverse())
        {
            lines.RemoveRange(line, removed);
            lines.InsertRange(line, added);
        }

        Assert.Equal(to, string.Join('\n', lines));
    }

    /// <summary>Answers a fix's question: the numbered lines that came, with <see cref="Change"/> on the asked line.</summary>
    private sealed partial class Fixer : IAiExternalAnswerer
    {
        public Func<string, string, string[]> Change { get; set; } = (line, _) => [line];

        public List<int> Asked { get; } = [];

        public string? Agent => "stand-in";

        public Task<string> AnswerAsync(string agent, AiRoute route, string prompt, AiRequest? request, CancellationToken cancellationToken)
        {
            var question = Question().Match(prompt);
            var asked = int.Parse(question.Groups[1].Value, CultureInfo.InvariantCulture);
            Asked.Add(asked);
            var lines = Numbered().Matches(prompt).SelectMany(m =>
                int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) == asked ? Change(m.Groups[2].Value, question.Groups[2].Value) : [m.Groups[2].Value]).ToList();
            return Task.FromResult("```csharp\n" + string.Join('\n', lines) + "\n```");
        }

        [GeneratedRegex(@"Fix the review comment at line (\d+): (\w+)")]
        private static partial Regex Question();

        [GeneratedRegex(@"^(\d+) \| ?(.*)$", RegexOptions.Multiline)]
        private static partial Regex Numbered();
    }
}
