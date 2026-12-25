using Codalus.LanguageServices.Protocol;
using Codalus.Workbench.Languages;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// samples/LanguageFeatures with <c>EnforceCodeStyleInBuild</c>: the projects reference the SDK's code-style analyzers,
/// which report the IDE's own rules a second time.
/// </summary>
public sealed class CodeStyleLanguageFixture : LanguageFixture
{
    protected override void Prepare() =>
        System.IO.File.WriteAllText(File("Directory.Build.props"),
            "<Project>\n  <PropertyGroup>\n    <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>\n  </PropertyGroup>\n</Project>\n");
}

/// <summary>Fix All (#829): a listed fix applied to every occurrence in its member, type, document, project or solution.</summary>
public sealed class FixAllTests(CodeStyleLanguageFixture fixture) : IClassFixture<CodeStyleLanguageFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Uri(string path) => DocumentUris.FromPath(path);

    private static string Apply(string text, IEnumerable<Protocol.TextEdit> edits) => LanguageServiceTests.Apply(text, edits);

    [Fact]
    public async Task Fix_all_applies_a_fix_in_each_scope_and_checks_files_too_large_for_live_analysis()
    {
        // The projects enforce code style in build, so both the SDK's code-style analyzer and the IDE's report each
        // occurrence: Fix All fixed the same member twice and failed, at random, in Roslyn's syntax editor.
        // "Make member readonly" (IDE0251) in two structs of one file, a large file of the same project and a file of
        // another, multi-targeted project (each file once). The large file is over the live analysis's IDE analyzer limit:
        // Fix All checks it anyway. The structs go into the projects' own files (a new file is in Miscellaneous Files
        // until the project reloads); closing them gives the files back as they are on disk.
        var counter = fixture.File("src", "App", "Values.cs");
        var large = fixture.File("src", "App", "Json.cs");
        var meter = fixture.File("src", "Lib", "Conditional.cs");
        async Task AppendAsync(string path, string prefix, string suffix)
        {
            var text = await fixture.OpenAsync(path);
            await fixture.EditAsync(path, text, prefix + text + suffix);
        }

        await AppendAsync(counter, string.Empty,
            "\ninternal struct Counter\n{\n    private int _value;\n\n    public int First() => _value + 1;\n\n    public int Second() => _value + 2;\n}\n\n" +
            "internal struct Other\n{\n    private int _value;\n\n    public int Third() => _value + 3;\n}\n");
        await AppendAsync(large, string.Concat(Enumerable.Repeat("// padding\n", DiagnosticsService.IdeAnalyzerLineLimit)),
            "\ninternal struct Gauge\n{\n    private int _value;\n\n    public int Gauged() => _value;\n}\n");
        await AppendAsync(meter, string.Empty, "\ninternal struct Meter\n{\n    private int _value;\n\n    public int Metered() => _value;\n}\n");
        try
        {
            var at = fixture.At(counter, "Second()", 1);
            var started = System.Diagnostics.Stopwatch.StartNew();
            Protocol.CodeAction? makeReadonly;
            Protocol.CodeAction[] actions;
            while (true)
            {
                actions = await fixture.Client.CodeActionsAsync(Uri(counter), new Protocol.Range(at, at), [], Ct);
                makeReadonly = actions.FirstOrDefault(a => a.Kind == CodeActionKind.QuickFix && a.Title.Contains("readonly", StringComparison.Ordinal));
                if (makeReadonly is not null || started.Elapsed > TimeSpan.FromSeconds(60))
                {
                    break;
                }

                await Task.Delay(250, Ct);
            }

            Assert.True(makeReadonly is not null, string.Join(", ", actions.Select(a => a.Title)));
            var scopes = await fixture.Client.FixAllScopesAsync(makeReadonly, Ct);
            Assert.Equal([FixAllScopes.ContainingMember, FixAllScopes.ContainingType, FixAllScopes.Document, FixAllScopes.Project, FixAllScopes.Solution], scopes);

            // Configuring a severity is not a fix: no scopes.
            var configure = actions.First(a => a.Kind == CodeActionKind.Configure);
            Assert.Empty(await fixture.Client.FixAllScopesAsync(configure, Ct));

            async Task<Dictionary<string, string>> FixAllAsync(string scope)
            {
                // The first report is slow to handle, so the answer arrives with the others still waiting behind it.
                var reports = new List<WorkDoneProgress>();
                var edit = await fixture.Client.FixAllAsync(makeReadonly, scope, new Progress(reports, scope == FixAllScopes.Project ? TimeSpan.FromSeconds(1.5) : TimeSpan.Zero), Ct);
                Assert.NotNull(edit);
                if (scope is FixAllScopes.Project or FixAllScopes.Solution)
                {
                    // Every file checked was reported before the answer, the last as done: the answer overtook the
                    // reports on a loaded runner, and those after it were dropped (Linux CI, run 51692323237).
                    Assert.Contains(reports, r => r.Done == r.Total && r.Total > 1);
                }

                return edit.DocumentChanges.ToDictionary(c => DocumentUris.ToPath(c.TextDocument.Uri)!, c => Apply(fixture.Text(DocumentUris.ToPath(c.TextDocument.Uri)!).Text, c.Edits));
            }

            static string[] Readonly(Dictionary<string, string> changed) =>
                [.. s_members.Where(m => changed.Values.Any(t => t.Contains($"public readonly int {m}()", StringComparison.Ordinal)))];

            Assert.Equal(["Second"], Readonly(await FixAllAsync(FixAllScopes.ContainingMember)));
            Assert.Equal(["First", "Second"], Readonly(await FixAllAsync(FixAllScopes.ContainingType)));
            var document = await FixAllAsync(FixAllScopes.Document);
            Assert.Equal(["First", "Second", "Third"], Readonly(document));
            Assert.Equal([counter], document.Keys);
            Assert.Equal(["First", "Second", "Third", "Gauged"], Readonly(await FixAllAsync(FixAllScopes.Project)));
            var solution = await FixAllAsync(FixAllScopes.Solution);
            Assert.Equal(["First", "Second", "Third", "Gauged", "Metered"], Readonly(solution));
            Assert.Equal(1, solution[meter].Split("public readonly int Metered()").Length - 1); // one edit, not one per target
        }
        finally
        {
            foreach (var path in new[] { counter, large, meter })
            {
                await fixture.Languages.CloseAsync(path);
            }
        }
    }

    /// <summary>
    /// Fix All writes with the editor's indentation where no <c>.editorconfig</c> says, as one fix does (#830): Roslyn
    /// formats what a fix changes with its own four spaces. Its lines end as the file's do: Roslyn writes the OS's
    /// (CRLF on Windows) where no <c>.editorconfig</c> sets <c>end_of_line</c> (Windows nightly 50696418829), so a file in
    /// CRLF is the case Linux and macOS have.
    /// </summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task Fix_all_indents_as_the_editor_without_an_editorconfig(string nl)
    {
        var folder = Path.Combine(Path.GetDirectoryName(fixture.Fixture)!, "FixAllNoEditorConfig" + (nl == "\n" ? "Lf" : "Crlf"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "Tabbed.cs");
        await File.WriteAllTextAsync(path, $"internal static class Tabbed{nl}{{{nl}\tpublic static int One() => 1;{nl}{nl}\tpublic static int Two() => 2;{nl}}}{nl}", Ct);
        await fixture.OpenAsync(path);
        try
        {
            var at = fixture.At(path, "One()", 1);
            var tabs = new FormattingOptions(4, false);
            var started = System.Diagnostics.Stopwatch.StartNew();
            Protocol.CodeAction? blockBody;
            Protocol.CodeAction[] actions;
            while (true)
            {
                actions = await fixture.Client.CodeActionsAsync(Uri(path), new Protocol.Range(at, at), [], tabs, Ct);
                blockBody = actions.FirstOrDefault(a => a.Kind == CodeActionKind.QuickFix && a.Title.Contains("block body", StringComparison.Ordinal));
                if (blockBody is not null || started.Elapsed > TimeSpan.FromSeconds(60))
                {
                    break;
                }

                await Task.Delay(250, Ct);
            }

            Assert.True(blockBody is not null, string.Join(", ", actions.Select(a => a.Title)));
            var edit = await fixture.Client.FixAllAsync(blockBody, FixAllScopes.Document, null, Ct);
            Assert.NotNull(edit);
            var fixedText = Apply(fixture.Text(path).Text, Assert.Single(edit.DocumentChanges).Edits);
            Assert.Contains($"\tpublic static int One(){nl}\t{{{nl}\t\treturn 1;{nl}\t}}{nl}", fixedText, StringComparison.Ordinal);
            Assert.Contains($"\tpublic static int Two(){nl}\t{{{nl}\t\treturn 2;{nl}\t}}{nl}", fixedText, StringComparison.Ordinal);
            Assert.Equal(fixedText.Split('\n').Length, fixedText.Split(nl).Length); // every line break is the file's
            Assert.Equal(fixedText.Split('\r').Length, nl == "\n" ? 1 : fixedText.Split(nl).Length);
        }
        finally
        {
            await fixture.Languages.CloseAsync(path);
            File.Delete(path);
        }
    }

    private static readonly string[] s_members = ["First", "Second", "Third", "Gauged", "Metered"];

    /// <summary>Reports as they come, not posted to a synchronization context as <see cref="Progress{T}"/> does.</summary>
    private sealed class Progress(List<WorkDoneProgress> reports, TimeSpan first) : IProgress<WorkDoneProgress>
    {
        public void Report(WorkDoneProgress value)
        {
            if (value.Done == 0)
            {
                Thread.Sleep(first);
            }

            lock (reports)
            {
                reports.Add(value);
            }
        }
    }
}
