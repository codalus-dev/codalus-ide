using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Codalus.DependencyValidation;

/// <summary>
/// The uses code in one layer makes of code in another (a layer and the layers holding it count as one), for the IDE's
/// Generate Dependencies. Not a compiler's analyzer (no <see cref="DiagnosticAnalyzerAttribute"/>): the IDE runs it on
/// its own compilations and it reports nothing.
/// </summary>
[SuppressMessage("MicrosoftCodeAnalysisCorrectness", "RS1001:Missing diagnostic analyzer attribute", Justification = "Run by the IDE on its compilations, never loaded by a compiler.")]
public sealed class LayerDependencyCollector(LayerMap map, Action<Layer, Layer> use) : DiagnosticAnalyzer
{
    // The driver runs no analyzer whose rules are all off: this one has one, never reported.
    private static readonly DiagnosticDescriptor s_none = new("DV0000", "Layer dependencies", "Layer dependencies", "Architecture", DiagnosticSeverity.Hidden, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(s_none);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var layers = new ConcurrentDictionary<INamedTypeSymbol, IReadOnlyList<Layer>>(SymbolEqualityComparer.Default);
            IReadOnlyList<Layer> Of(INamedTypeSymbol type) =>
                layers.GetOrAdd(type, t => map.LayersOf(t.ContainingAssembly?.Name ?? string.Empty, CodeNames.Namespace(t.ContainingNamespace), CodeNames.Type(t)));

            DependencyWalker.Register(start, dependency =>
            {
                foreach (var from in Of(dependency.Source))
                {
                    foreach (var to in Of(dependency.Target))
                    {
                        if (from != to && !map.SelfAndAncestors(from).Contains(to) && !map.SelfAndAncestors(to).Contains(from))
                        {
                            use(from, to);
                        }
                    }
                }
            });
        });
    }
}
