using System.Collections.Immutable;
using Codalus.DependencyValidation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Microsoft.CodeAnalysis.VisualBasic;

namespace Codalus.DependencyValidation.Tests;

/// <summary>The analyzer over one project's sources, in C# or Visual Basic, with layer diagrams as additional files.</summary>
internal static class Run
{
    private static readonly ImmutableArray<MetadataReference> s_references =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(path) is "mscorlib.dll" or "netstandard.dll" or "Microsoft.VisualBasic.Core.dll")
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)),
    ];

    public static Compilation CSharp(string assembly, string source, params MetadataReference[] references) =>
        Checked(CSharpCompilation.Create(
            assembly,
            [CSharpSyntaxTree.ParseText(source, path: "/repo/" + assembly + "/Code.cs")],
            [.. s_references, .. references],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));

    public static Compilation VisualBasic(string assembly, string source, params MetadataReference[] references) =>
        Checked(VisualBasicCompilation.Create(
            assembly,
            [VisualBasicSyntaxTree.ParseText(source, path: "/repo/" + assembly + "/Code.vb")],
            [.. s_references, .. references],
            new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));

    /// <summary>What the analyzer reports, as <c>id line: message</c> (1-based lines), in order.</summary>
    public static async Task<IReadOnlyList<string>> AnalyzeAsync(Compilation compilation, params (string Name, string Text)[] diagrams)
    {
        var files = diagrams.Select(d => (AdditionalText)new Text("/repo/" + d.Name, d.Text)).ToImmutableArray();
        var options = new CompilationWithAnalyzersOptions(new AnalyzerOptions(files), null, concurrentAnalysis: true, logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: false);
        var analyzer = new DependencyValidationAnalyzer();
        var diagnostics = await compilation.WithAnalyzers([analyzer], options).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        return [.. diagnostics
            .OrderBy(d => d.Location.GetLineSpan().StartLinePosition.Line).ThenBy(d => d.Id)
            .Select(d => $"{d.Id} {d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}")];
    }

    /// <summary>The compilation as a reference, for a project that uses another.</summary>
    public static MetadataReference Reference(Compilation compilation) => compilation.ToMetadataReference();

    private static Compilation Checked(Compilation compilation)
    {
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "The test's source doesn't compile: " + string.Join("; ", errors));
        return compilation;
    }

    private sealed class Text(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }
}
