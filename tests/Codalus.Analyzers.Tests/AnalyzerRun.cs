using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Codalus.Analyzers.Tests;

/// <summary>
/// One analyzer over one file, compiled against this runtime's assemblies, with the build properties Directory.Build.props
/// gives the compiler (<c>CodalusArchitectureScope</c>, <c>IsAotCompatible</c>, <c>PublishAot</c>).
/// </summary>
internal static class AnalyzerRun
{
    private static readonly ImmutableArray<MetadataReference> s_references =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(path) is "mscorlib.dll" or "netstandard.dll")
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)),
    ];

    /// <summary>The ids of what <paramref name="analyzer"/> reports in <paramref name="source"/>, with their lines (1-based).</summary>
    public static async Task<IReadOnlyList<(string Id, int Line)>> RunAsync(DiagnosticAnalyzer analyzer, string source, string scope = "src", params (string Name, string Value)[] properties)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview), path: scope is "tests" or "" ? "/repo/tests/App.Tests/File.cs" : "/repo/src/App.Core/File.cs");
        var compilation = CSharpCompilation.Create(
            "App.Core",
            [tree],
            s_references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "The test's source doesn't compile: " + string.Join("; ", errors));

        var globals = properties.ToDictionary(p => "build_property." + p.Name, p => p.Value);
        globals["build_property.CodalusArchitectureScope"] = scope;
        var options = new AnalyzerOptions([], new Options(globals));
        var diagnostics = await compilation.WithAnalyzers([analyzer], options).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        return [.. diagnostics.Select(d => (d.Id, d.Location.GetLineSpan().StartLinePosition.Line + 1)).OrderBy(d => d.Item2)];
    }

    private sealed class Options(Dictionary<string, string> globals) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Values(globals);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Values.Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Values.Empty;
    }

    private sealed class Values(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public static readonly Values Empty = new([]);

        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }
}
