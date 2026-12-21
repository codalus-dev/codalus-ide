using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.DependencyValidation;

/// <summary>
/// Checks a project's code against the layer diagrams it lists as <c>AdditionalFiles</c> (<c>*.layerdiagram</c>): each
/// use of code in another layer that the diagram has no dependency for (DV0001), the layers' namespace rules (DV1001 to
/// DV1003), links to code the project no longer declares (DV3001), and a project with the package and no diagram (DV2001).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
public sealed class DependencyValidationAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The extension of the files read.</summary>
    public const string Extension = ".layerdiagram";

    private static readonly char[] s_dot = ['.'];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
        Rules.InvalidDependency,
        Rules.InvalidNamespace,
        Rules.UnreferenceableNamespace,
        Rules.DisallowedNamespace,
        Rules.NoDiagram,
        Rules.UnmappedType,
        Rules.MissingLink,
        Rules.InternalError);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(Start);
    }

    private static void Start(CompilationStartAnalysisContext context)
    {
        var files = context.Options.AdditionalFiles.Where(f => f.Path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)).ToList();
        if (files.Count == 0)
        {
            context.RegisterCompilationEndAction(end => end.ReportDiagnostic(Diagnostic.Create(Rules.NoDiagram, Location.None)));
            return;
        }

        var maps = new List<(LayerMap Map, string Name)>();
        foreach (var file in files)
        {
            var name = Path.GetFileName(file.Path);
            try
            {
                var text = file.GetText(context.CancellationToken)?.ToString() ?? throw new FormatException("The file can't be read.");
                maps.Add((new LayerMap(LayerDiagram.Parse(text)), name));
            }
            catch (FormatException ex)
            {
                var message = ex.Message;
                context.RegisterCompilationEndAction(end => end.ReportDiagnostic(Diagnostic.Create(Rules.InternalError, FileLocation(file), name, message)));
            }
        }

        if (maps.Count == 0)
        {
            return;
        }

        var assembly = context.Compilation.AssemblyName ?? string.Empty;
        var layers = new ConcurrentDictionary<(int, INamedTypeSymbol), IReadOnlyList<Layer>>(new KeyComparer());
        IReadOnlyList<Layer> LayersOf(int index, INamedTypeSymbol type) =>
            layers.GetOrAdd((index, type), key => maps[key.Item1].Map.LayersOf(key.Item2.ContainingAssembly?.Name ?? string.Empty, CodeNames.Namespace(key.Item2.ContainingNamespace), CodeNames.Type(key.Item2)));

        // One report per line, target and diagram: a call and the member access in it are one use, and so are
        // `var db = new Database()`'s variable and its creation (QA, M78b: the line was listed twice).
        var reported = new ConcurrentDictionary<((string, int), ISymbol, int), byte>(new ReportComparer());
        static (string, int) Line(Location location)
        {
            var span = location.GetLineSpan();
            return (span.Path ?? string.Empty, span.StartLinePosition.Line);
        }

        DependencyWalker.Register(context, dependency =>
        {
            for (var i = 0; i < maps.Count; i++)
            {
                var (map, name) = maps[i];
                var from = LayersOf(i, dependency.Source);
                if (from.Count == 0)
                {
                    continue;
                }

                var to = LayersOf(i, dependency.Target);
                if (!map.Allows(from, to) && reported.TryAdd((Line(dependency.Location), dependency.Target, i), 0))
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    ReportDependency(dependency, Rules.InvalidDependency, Layers(from, to), CodeNames.Display(dependency.Source), Names(from), CodeNames.Display(dependency.Target), Names(to), name);
                }

                var targetNamespace = CodeNames.Namespace(dependency.Target.ContainingNamespace);
                if (from.SelectMany(l => map.Rules(l, r => r.ForbiddenNamespaceDependencies)).Any(n => LayerMap.Holds(n, targetNamespace))
                    && reported.TryAdd((Line(dependency.Location), dependency.Target.ContainingNamespace, i), 0))
                {
                    ReportDependency(dependency, Rules.UnreferenceableNamespace, Layers(from, to), CodeNames.Display(dependency.Source), Names(from), CodeNames.Display(dependency.Target), targetNamespace);
                }
            }

            void ReportDependency(Dependency d, DiagnosticDescriptor rule, ImmutableDictionary<string, string?> layers, params object[] arguments) =>
                d.Report(Diagnostic.Create(rule, d.Location, layers, arguments));
        });

        // The namespace rules, on each type declared here.
        context.RegisterSymbolAction(
            symbolContext =>
            {
                var type = (INamedTypeSymbol)symbolContext.Symbol;
                if (type.IsImplicitlyDeclared || type.Locations.IsEmpty || !type.Locations[0].IsInSource)
                {
                    return;
                }

                var ns = CodeNames.Namespace(type.ContainingNamespace);
                for (var i = 0; i < maps.Count; i++)
                {
                    var (map, name) = maps[i];
                    var of = LayersOf(i, type);
                    if (of.Count == 0)
                    {
                        if (type.ContainingType is null)
                        {
                            symbolContext.ReportDiagnostic(Diagnostic.Create(Rules.UnmappedType, type.Locations[0], CodeNames.Display(type), name));
                        }

                        continue;
                    }

                    foreach (var layer in of)
                    {
                        var required = map.Rules(layer, r => r.RequiredNamespaces).ToList();
                        if (required.Count > 0 && !required.Any(n => n == ns))
                        {
                            symbolContext.ReportDiagnostic(Diagnostic.Create(Rules.InvalidNamespace, type.Locations[0], Layers([layer], []), CodeNames.Display(type), layer.Name, string.Join("; ", required), ns));
                        }

                        if (map.Rules(layer, r => r.ForbiddenNamespaces).Any(n => n == ns))
                        {
                            symbolContext.ReportDiagnostic(Diagnostic.Create(Rules.DisallowedNamespace, type.Locations[0], Layers([layer], []), CodeNames.Display(type), layer.Name, ns));
                        }
                    }
                }
            },
            SymbolKind.NamedType);

        // Links to this project's code that no longer name anything in it.
        context.RegisterCompilationEndAction(end =>
        {
            for (var i = 0; i < maps.Count; i++)
            {
                foreach (var (layer, artifact) in maps[i].Map.Links)
                {
                    if (!string.Equals(artifact.Assembly, assembly, StringComparison.OrdinalIgnoreCase) || Exists(end.Compilation, artifact))
                    {
                        continue;
                    }

                    var file = files.First(f => Path.GetFileName(f.Path) == maps[i].Name);
                    end.ReportDiagnostic(Diagnostic.Create(Rules.MissingLink, FileLocation(file), Layers([layer], []), layer.Name, artifact.Kind == ArtifactKind.Type ? artifact.FullTypeName : artifact.Namespace, assembly));
                }
            }
        });
    }

    /// <summary>The diagnostic's property with the ids of the layers of the code that uses (<c>from</c>) and is used (<c>to</c>), <c>;</c>-separated.</summary>
    public const string FromLayers = "from";

    public const string ToLayers = "to";

    private static ImmutableDictionary<string, string?> Layers(IReadOnlyList<Layer> from, IReadOnlyList<Layer> to) =>
        ImmutableDictionary<string, string?>.Empty
            .Add(FromLayers, string.Join(";", from.Select(l => l.Id)))
            .Add(ToLayers, string.Join(";", to.Select(l => l.Id)));

    private static string Names(IReadOnlyList<Layer> layers) => layers.Count == 0 ? "no layer" : string.Join(", ", layers.Select(l => l.Name));

    private static bool Exists(Compilation compilation, ArtifactId artifact)
    {
        switch (artifact.Kind)
        {
            case ArtifactKind.Type:
                return compilation.Assembly.GetTypeByMetadataName(artifact.FullTypeName!) is not null;
            case ArtifactKind.Namespace:
                var ns = compilation.Assembly.GlobalNamespace;
                foreach (var part in artifact.Namespace!.Split(s_dot, StringSplitOptions.RemoveEmptyEntries))
                {
                    ns = ns.GetNamespaceMembers().FirstOrDefault(n => n.Name == part);
                    if (ns is null)
                    {
                        return false;
                    }
                }

                return true;
            default:
                return true;
        }
    }

    private static Location FileLocation(AdditionalText file) =>
        Location.Create(file.Path, new TextSpan(0, 0), new LinePositionSpan(LinePosition.Zero, LinePosition.Zero));

    private sealed class KeyComparer : IEqualityComparer<(int, INamedTypeSymbol)>
    {
        public bool Equals((int, INamedTypeSymbol) x, (int, INamedTypeSymbol) y) => x.Item1 == y.Item1 && SymbolEqualityComparer.Default.Equals(x.Item2, y.Item2);

        public int GetHashCode((int, INamedTypeSymbol) obj) => (obj.Item1 * 397) ^ SymbolEqualityComparer.Default.GetHashCode(obj.Item2);
    }

    private sealed class ReportComparer : IEqualityComparer<((string, int), ISymbol, int)>
    {
        public bool Equals(((string, int), ISymbol, int) x, ((string, int), ISymbol, int) y) =>
            x.Item1.Equals(y.Item1) && x.Item3 == y.Item3 && SymbolEqualityComparer.Default.Equals(x.Item2, y.Item2);

        public int GetHashCode(((string, int), ISymbol, int) obj) => (obj.Item1.GetHashCode() * 397) ^ SymbolEqualityComparer.Default.GetHashCode(obj.Item2) ^ obj.Item3;
    }
}
