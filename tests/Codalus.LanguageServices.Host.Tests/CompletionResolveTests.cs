using System.Globalization;
using Codalus.LanguageServices.Host.Features;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// A completion item's description can wait on something outside its cancellation: the first one from a referenced
/// assembly reads its whole documentation file. A request handler runs on the connection's dispatch loop until it first
/// yields, so a resolve must yield before that work, or every later message (signature help, the resolve's own
/// cancellation) waits with it (Windows CI, run 52025177716).
/// </summary>
public sealed class CompletionResolveTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    /// <summary>A documentation file whose reading doesn't end until <see cref="Release"/>.</summary>
    private sealed class SlowDocumentation : DocumentationProvider
    {
        public ManualResetEventSlim Release { get; } = new();

        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override string? GetDocumentationForSymbol(string documentationMemberID, CultureInfo preferredCulture, CancellationToken cancellationToken = default)
        {
            Reading.TrySetResult();
            Release.Wait(s_timeout, CancellationToken.None);
            return "<summary>Read at last.</summary>";
        }

        public override bool Equals(object? obj) => ReferenceEquals(this, obj);

        public override int GetHashCode() => 0;
    }

    [Fact]
    public async Task Resolving_an_item_whose_documentation_is_slow_to_read_returns_to_the_caller_at_once()
    {
        var token = TestContext.Current.CancellationToken;
        var core = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        using var image = new MemoryStream();
        Assert.True(CSharpCompilation.Create("Shapes", [CSharpSyntaxTree.ParseText("public static class Shapes { public static void Describe() { } }", cancellationToken: token)],
            [core], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(image, cancellationToken: token).Success);

        var documentation = new SlowDocumentation();
        using var workspace = new AdhocWorkspace();
        const string Code = "class C { void M() { Shapes. } }";
        var document = workspace.CurrentSolution.AddProject("App", "App", LanguageNames.CSharp)
            .AddMetadataReference(core)
            .AddMetadataReference(MetadataReference.CreateFromImage(image.ToArray(), documentation: documentation))
            .AddDocument("C.cs", SourceText.From(Code));
        var completion = new CompletionFeature();
        var list = await completion.CompleteAsync(document, Code.IndexOf('.', StringComparison.Ordinal) + 1, null, token);
        var item = Assert.Single(list.Items, i => i.Label == "Describe");

        // On a thread of its own, as the dispatch loop calls it: what's awaited first is the call's return.
        var call = Task.Factory.StartNew(() => completion.ResolveAsync(item, token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await documentation.Reading.Task.WaitAsync(s_timeout, token);
            var resolved = await call.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.False(resolved.IsCompleted);
        }
        finally
        {
            documentation.Release.Set();
        }

        Assert.Contains("Read at last.", (await await call).Documentation?.Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolving_an_item_whose_summary_is_slow_to_read_returns_to_the_caller_at_once()
    {
        // A XAML or Razor item: its summary is read without Roslyn's completion service.
        var token = TestContext.Current.CancellationToken;
        using var release = new ManualResetEventSlim();
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var symbol = CSharpCompilation.Create("Empty").GlobalNamespace;
        var completion = new CompletionFeature();
        var item = Assert.Single(completion.SummarizeOnResolve([(new Protocol.CompletionItem("Button"), symbol)], (_, _) =>
        {
            reading.TrySetResult();
            release.Wait(s_timeout, CancellationToken.None);
            return "A button.";
        }));

        var call = Task.Factory.StartNew(() => completion.ResolveAsync(item, token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await reading.Task.WaitAsync(s_timeout, token);
            var resolved = await call.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.False(resolved.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        Assert.Equal("A button.", (await await call).Documentation?.Value);
    }
}
