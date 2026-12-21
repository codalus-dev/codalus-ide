using Codalus.LanguageServices.Protocol;
using Codalus.Rpc;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// samples/VisualBasic (three VB projects and a C# library) in a language host without the Visual Basic workload
/// (ADR 0140): <c>CODALUS_LSHOST_VB</c> names a folder that isn't there, and the host isn't next to <c>lshost-vb/</c>.
/// </summary>
public sealed class WithoutVisualBasicFixture : LanguageFixture
{
    protected override (string Sample, string Solution, int Projects) Sample => ("VisualBasic", "VisualBasic.slnx", 4);

    protected override ProcessLaunchInfo? Launch() => base.Launch()! with
    {
        Environment = new Dictionary<string, string> { [Codalus.Tests.VisualBasicWorkload.EnvironmentVariable] = Path.Combine(Path.GetTempPath(), "codalus-no-vb-" + Guid.NewGuid().ToString("N")) },
    };

    // The C# library only: the Visual Basic projects aren't loaded.
    protected override int? HostProjects => 1;
}

/// <summary>
/// The C# language host without Visual Basic's Roslyn (the Visual Basic workload, ADR 0140): C# works as before, and the
/// Visual Basic projects and files get nothing rather than an error. Each C# feature whose code also handles Visual
/// Basic runs here, as a method that named a Visual Basic type failed for C# too once it was JIT-compiled.
/// </summary>
public sealed class VisualBasicWorkloadTests(WithoutVisualBasicFixture f) : IClassFixture<WithoutVisualBasicFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Formatter => f.File("CsLibrary", "PriceFormatter.cs");

    private string Program => f.File("VbConsole", "Program.vb");

    private static string Uri(string path) => DocumentUris.FromPath(path);

    [Fact]
    public async Task The_visual_basic_projects_are_left_out_and_say_why()
    {
        Assert.Equal(1, f.Languages.Status("csharp")?.Projects);
        await LanguageFixture.WaitUntilAsync(
            () => f.Log.ToList().Any(l => l.Contains("VbConsole.vbproj: not loaded, Visual Basic isn't here", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(30),
            () => string.Join('\n', f.Log.TakeLast(20)));
    }

    [Fact]
    public async Task Csharp_completion_hover_and_signature_help_work()
    {
        await f.OpenAsync(Formatter);
        await f.EditAsync(Formatter, "=> $\"{name}: ", "=> Currency.Replace(\"a\", \"b\") + $\"{name}: ");
        try
        {
            var completion = await f.Client.CompletionAsync(Uri(Formatter), f.At(Formatter, "Currency.Replace", "Currency.".Length), new CompletionContext(CompletionTriggerKind.Invoked, null), Ct);
            Assert.Contains(completion.Items, i => i.Label == "Replace");

            // In a string and in a comment: the checks that also know Visual Basic's tokens.
            await f.Client.CompletionAsync(Uri(Formatter), f.At(Formatter, "\"0.00\"", 2), new CompletionContext(CompletionTriggerKind.Invoked, null), Ct);
            await f.Client.CompletionAsync(Uri(Formatter), f.At(Formatter, "Formats prices", 3), new CompletionContext(CompletionTriggerKind.Invoked, null), Ct);

            var hover = await f.Client.HoverAsync(Uri(Formatter), f.At(Formatter, "Currency.Replace", 2), Ct);
            Assert.Contains("Currency", hover?.Contents.Value, StringComparison.Ordinal);

            var help = await f.Client.SignatureHelpAsync(Uri(Formatter), f.At(Formatter, "Replace(\"a\"", "Replace(".Length), null, Ct);
            Assert.NotNull(help);
            Assert.NotEmpty(help.Signatures);
        }
        finally
        {
            await f.EditAsync(Formatter, "=> Currency.Replace(\"a\", \"b\") + $\"{name}: ", "=> $\"{name}: ");
        }
    }

    [Fact]
    public async Task Csharp_symbols_tests_and_class_diagrams_work_and_a_vb_file_gets_nothing()
    {
        await f.OpenAsync(Formatter);
        var symbols = await f.Client.DocumentSymbolsAsync(Uri(Formatter), Ct);
        Assert.Contains(symbols, s => s.Name == "CsLibrary" && s.Children!.Any(c => c.Name == "PriceFormatter"));

        var candidates = await f.Client.TestCandidatesAsync([Uri(Formatter)], Ct);
        Assert.NotNull(candidates);

        var diagram = await f.Client.ClassDiagramAsync(new ClassDiagramParams(ClassDiagramParams.Types, ["CsLibrary.PriceFormatter"]), Ct);
        Assert.Contains(diagram!.Types, t => t.Name.EndsWith("PriceFormatter", StringComparison.Ordinal));

        // A .vb file: no outline from its syntax, and no error.
        await f.OpenAsync(Program);
        Assert.Empty(await f.Client.DocumentSymbolsAsync(Uri(Program), Ct));
        Assert.True(f.Client.IsRunning);
    }
}
