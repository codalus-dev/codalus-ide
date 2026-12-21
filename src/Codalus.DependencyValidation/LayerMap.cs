using System;
using System.Collections.Generic;
using System.Linq;

namespace Codalus.DependencyValidation;

/// <summary>
/// Which layers code belongs to, and which dependencies between layers a diagram allows. A type belongs to the layers of
/// its most specific link: the type itself (or a type it's nested in), else the namespace that holds it most closely (a
/// namespace's link holds the namespaces in it too), else its assembly. A layer holds its nested layers' code as well.
/// </summary>
public sealed class LayerMap
{
    private readonly Dictionary<string, Layer> _parents = new(StringComparer.Ordinal);
    private readonly List<(Layer Layer, ArtifactId Artifact)> _links = [];
    private readonly HashSet<(string From, string To)> _allowed = [];

    public LayerMap(LayerDiagram diagram)
    {
        Diagram = diagram;
        foreach (var layer in diagram.AllLayers)
        {
            foreach (var child in layer.Children)
            {
                _parents[child.Id] = layer;
            }

            foreach (var reference in layer.References)
            {
                if (reference.Artifact is { Kind: not ArtifactKind.Other } artifact)
                {
                    _links.Add((layer, artifact));
                }
            }

            foreach (var dependency in layer.Dependencies)
            {
                _allowed.Add((layer.Id, dependency.Target));
                if (dependency.Bidirectional)
                {
                    _allowed.Add((dependency.Target, layer.Id));
                }
            }
        }
    }

    public LayerDiagram Diagram { get; }

    /// <summary>Every link validation understands, with its layer.</summary>
    public IReadOnlyList<(Layer Layer, ArtifactId Artifact)> Links => _links;

    /// <summary>The layers a type belongs to directly (not their parents); empty when no link holds it.</summary>
    /// <param name="ns">Its namespace's full name, empty for the global namespace.</param>
    /// <param name="type">Its name in the namespace, nested types after a <c>+</c>.</param>
    public IReadOnlyList<Layer> LayersOf(string assembly, string ns, string type)
    {
        // The type, or the closest type that holds it.
        for (var name = type; name.Length > 0; name = Outer(name))
        {
            var exact = _links.Where(l => l.Artifact.Kind == ArtifactKind.Type && l.Artifact.Namespace == ns && l.Artifact.Type == name && SameAssembly(l.Artifact, assembly)).Select(l => l.Layer).Distinct().ToList();
            if (exact.Count > 0)
            {
                return exact;
            }
        }

        // The closest namespace.
        var best = -1;
        var layers = new List<Layer>();
        foreach (var (layer, artifact) in _links)
        {
            if (artifact.Kind != ArtifactKind.Namespace || !SameAssembly(artifact, assembly) || !Holds(artifact.Namespace!, ns))
            {
                continue;
            }

            var depth = artifact.Namespace!.Length;
            if (depth > best)
            {
                best = depth;
                layers.Clear();
            }

            if (depth == best && !layers.Contains(layer))
            {
                layers.Add(layer);
            }
        }

        if (layers.Count > 0)
        {
            return layers;
        }

        return [.. _links.Where(l => l.Artifact.Kind == ArtifactKind.Assembly && string.Equals(l.Artifact.Assembly, assembly, StringComparison.OrdinalIgnoreCase)).Select(l => l.Layer).Distinct()];

        static string Outer(string name)
        {
            var plus = name.LastIndexOf('+');
            return plus < 0 ? string.Empty : name.Substring(0, plus);
        }
    }

    /// <summary>The layer and the layers that hold it, innermost first.</summary>
    public IEnumerable<Layer> SelfAndAncestors(Layer layer)
    {
        for (var current = layer; current is not null; current = _parents.TryGetValue(current.Id, out var parent) ? parent : null)
        {
            yield return current;
        }
    }

    /// <summary>
    /// Whether code in <paramref name="from"/> may use code in <paramref name="to"/>: the same layer, one holding the other,
    /// or a dependency drawn from the one (or a layer holding it) to the other (or a layer holding it).
    /// </summary>
    public bool Allows(Layer from, Layer to)
    {
        if (from == to)
        {
            return true;
        }

        var fromChain = SelfAndAncestors(from).ToList();
        var toChain = SelfAndAncestors(to).ToList();
        if (fromChain.Contains(to) || toChain.Contains(from))
        {
            return true;
        }

        return fromChain.Any(f => toChain.Any(t => _allowed.Contains((f.Id, t.Id))));
    }

    /// <summary>Whether any of the source's layers may use any of the target's (code in no layer is never checked).</summary>
    public bool Allows(IReadOnlyList<Layer> from, IReadOnlyList<Layer> to) =>
        from.Count == 0 || to.Count == 0 || from.Any(f => to.Any(t => Allows(f, t)));

    /// <summary>The namespace rules that apply to a layer's code: its own and those of the layers holding it.</summary>
    public IEnumerable<string> Rules(Layer layer, Func<Layer, IEnumerable<string>> rule) => SelfAndAncestors(layer).SelectMany(rule);

    /// <summary>Whether <paramref name="outer"/> is <paramref name="ns"/> or a namespace holding it.</summary>
    public static bool Holds(string outer, string ns) =>
        outer.Length == 0 || ns == outer || ns.StartsWith(outer + ".", StringComparison.Ordinal);

    private static bool SameAssembly(ArtifactId artifact, string assembly) =>
        artifact.Assembly is null || string.Equals(artifact.Assembly, assembly, StringComparison.OrdinalIgnoreCase);
}
