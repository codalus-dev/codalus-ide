using System.Collections.Concurrent;
using System.Collections.Immutable;
using Codalus.DependencyValidation;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Features;

/// <summary>
/// <c>codalus/layerValidation</c> (M78b, ADR 0142): a layer diagram's Validate and Generate Dependencies. Validate runs
/// the Codalus.DependencyValidation analyzer, the one users add to their projects, over every C# and Visual Basic
/// project with the diagram as its additional file, so the IDE finds what <c>dotnet build</c> would, whether or not the
/// projects have the package. Generate Dependencies counts the uses between layers with the analyzer's own walk.
/// </summary>
internal static class LayerValidationFeature
{
    private static readonly string[] s_skipped = [Rules.NoDiagram.Id, Rules.UnmappedType.Id];

    public static async Task<LayerValidationResult> RunAsync(Solution solution, LayerValidationParams p, CancellationToken cancellationToken)
    {
        LayerDiagram diagram;
        try
        {
            diagram = LayerDiagram.Parse(p.Diagram);
        }
        catch (FormatException ex)
        {
            return new LayerValidationResult([], [], ex.Message);
        }

        var file = new DiagramText(p.Path, p.Diagram);
        var violations = new List<LayerViolation>();
        var counts = new ConcurrentDictionary<(string From, string To), int>();
        var map = new LayerMap(diagram);
        foreach (var project in solution.Projects.Where(pr => pr.Language is LanguageNames.CSharp or LanguageNames.VisualBasic))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not { } compilation)
            {
                continue;
            }

            DiagnosticAnalyzer analyzer = p.Mode == LayerValidationParams.Dependencies ? new LayerDependencyCollector(map, (from, to) => counts.AddOrUpdate((from.Id, to.Id), 1, (_, count) => count + 1)) : new DependencyValidationAnalyzer();
            var options = new CompilationWithAnalyzersOptions(new AnalyzerOptions([file]), null, concurrentAnalysis: true, logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: false);
            var diagnostics = await compilation.WithAnalyzers([analyzer], options).GetAnalyzerDiagnosticsAsync(cancellationToken).ConfigureAwait(false);
            foreach (var diagnostic in diagnostics.Where(d => d.Id.StartsWith("DV", StringComparison.Ordinal) && !s_skipped.Contains(d.Id)))
            {
                var inSource = diagnostic.Location.IsInSource;
                var span = diagnostic.Location.GetLineSpan();
                violations.Add(new LayerViolation(
                    diagnostic.Id,
                    diagnostic.GetMessage(System.Globalization.CultureInfo.CurrentCulture),
                    inSource ? DocumentUris.FromPath(span.Path) : null,
                    inSource ? Positions.ToRange(span.Span) : null,
                    Split(diagnostic.Properties, DependencyValidationAnalyzer.FromLayers),
                    Split(diagnostic.Properties, DependencyValidationAnalyzer.ToLayers)));
            }
        }

        return new LayerValidationResult(
            [.. violations.DistinctBy(v => (v.Rule, v.Message, v.Uri, v.Range?.Start.Line, v.Range?.Start.Character))],
            [.. counts.OrderBy(c => c.Key.From, StringComparer.Ordinal).ThenBy(c => c.Key.To, StringComparer.Ordinal).Select(c => new LayerDependencyCount(c.Key.From, c.Key.To, c.Value))],
            null);
    }

    private static string[] Split(ImmutableDictionary<string, string?> properties, string key) =>
        properties.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value) ? value.Split(';') : [];

    private sealed class DiagramText(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }
}
