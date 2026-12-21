namespace Codalus.Workbench.CodeMaps;

/// <summary>Code that breaks a layer diagram's rules: the rule (<c>DV0001</c>…), what it says, where, and the layers it's between.</summary>
public sealed record LayerViolationItem(string Rule, string Message, string? Uri, int Line, int Character, IReadOnlyList<string> FromLayers, IReadOnlyList<string> ToLayers);

/// <summary>How many uses there are from one layer's code to another's (Generate Dependencies).</summary>
public sealed record LayerDependencyItem(string From, string To, int Count);

/// <summary>The C# language host's answer: what breaks the diagram, or the dependencies the code has; <see cref="Error"/> when the diagram can't be read.</summary>
public sealed record LayerValidationAnswer(IReadOnlyList<LayerViolationItem> Violations, IReadOnlyList<LayerDependencyItem> Dependencies, string? Error);

/// <summary>What <see cref="ILayerDiagramHost.ValidateAsync"/> runs: the rules, or the dependencies between the layers' code.</summary>
public static class LayerValidationModes
{
    public const string Validate = "validate";
    public const string Dependencies = "dependencies";
}

/// <summary>
/// What a layer diagram asks the C# language host (M78b, ADR 0142): Validate and Generate Dependencies run the
/// <c>Codalus.DependencyValidation</c> analyzer over the solution's code (<c>codalus/layerValidation</c>); the layout is
/// MSAGL's, as a code map's. Null answers: no language host is running.
/// </summary>
public interface ILayerDiagramHost
{
    /// <summary><paramref name="mode"/>: <c>validate</c> or <c>dependencies</c>.</summary>
    Task<LayerValidationAnswer?> ValidateAsync(string diagram, string path, string mode, CancellationToken cancellationToken);

    Task<LayoutResult?> LayoutAsync(LayoutRequest request, CancellationToken cancellationToken);

    /// <summary>Opens the code at a place a violation names.</summary>
    void Open(string uri, int line, int character);
}
