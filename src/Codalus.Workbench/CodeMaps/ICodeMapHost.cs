namespace Codalus.Workbench.CodeMaps;

/// <summary>A language host's answer to a code map request: nodes (with their ancestors) and their dependencies.</summary>
public sealed record CodeMapAnswer(IReadOnlyList<MapNode> Nodes, IReadOnlyList<MapLink> Links);

/// <summary>A place in source to show on a code map: a file and a 0-based position.</summary>
public sealed record CodeMapPosition(string Uri, int Line, int Character);

/// <summary>
/// What a code map asks the C# language host (M78a, ADR 0142): the solution's assemblies, a node's children, the
/// symbols at positions, a node's related items, and a layout. Null answers: no language host is running.
/// </summary>
public interface ICodeMapHost
{
    /// <summary>
    /// <paramref name="request"/>: <c>solution</c>, <c>expand</c> (<paramref name="nodeId"/>), <c>symbols</c>
    /// (<paramref name="positions"/>) or <c>related</c> (<paramref name="nodeId"/>, <paramref name="relation"/>).
    /// </summary>
    Task<CodeMapAnswer?> RequestAsync(string request, string? nodeId, string? relation, IReadOnlyList<CodeMapPosition>? positions, CancellationToken cancellationToken);

    Task<LayoutResult?> LayoutAsync(LayoutRequest request, CancellationToken cancellationToken);

    /// <summary>Opens a node's declaration.</summary>
    void OpenDeclaration(MapNode node);
}
