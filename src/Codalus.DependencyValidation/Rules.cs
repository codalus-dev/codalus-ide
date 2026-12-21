using Microsoft.CodeAnalysis;

namespace Codalus.DependencyValidation;

/// <summary>The rules, with the classic IDE's ids so existing suppressions and <c>.editorconfig</c> settings still apply.</summary>
public static class Rules
{
    private const string Category = "Architecture";
    private const string HelpLink = "https://codalus-dev.github.io/codalus-ide/docs/architecture/#dependency-validation";

    public static readonly DiagnosticDescriptor InvalidDependency = new(
        "DV0001",
        "Invalid dependency",
        "'{0}' ({1}) uses '{2}' ({3}), and the layer diagram '{4}' has no dependency from {1} to {3}",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Code in one layer uses code in another layer, and the layer diagram doesn't let the first depend on the second. Draw the dependency on the diagram if it's intended, or change the code.",
        helpLinkUri: HelpLink);

    public static readonly DiagnosticDescriptor InvalidNamespace = new(
        "DV1001",
        "Invalid namespace name",
        "'{0}' is in layer {1}, whose required namespaces ({2}) don't include its namespace '{3}'",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The layer's Required Namespaces says its code must be declared in one of the namespaces it lists.",
        helpLinkUri: HelpLink);

    public static readonly DiagnosticDescriptor UnreferenceableNamespace = new(
        "DV1002",
        "Dependency on unreferenceable namespace",
        "'{0}' ({1}) uses '{2}' in namespace '{3}', which layer {1} must not depend on",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The layer's Forbidden Namespace Dependencies lists namespaces its code must not use.",
        helpLinkUri: HelpLink);

    public static readonly DiagnosticDescriptor DisallowedNamespace = new(
        "DV1003",
        "Disallowed namespace name",
        "'{0}' is in layer {1}, and its namespace '{2}' is one the layer forbids",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The layer's Forbidden Namespaces lists namespaces its code must not be declared in.",
        helpLinkUri: HelpLink);

    public static readonly DiagnosticDescriptor NoDiagram = new(
        "DV2001",
        "Layer diagram presence",
        "The project references Codalus.DependencyValidation but has no layer diagram: add one as an AdditionalFiles item, or remove the package",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Dependency validation reads the layer diagrams a project lists as AdditionalFiles items (Architecture > Add Dependency Validation adds them).",
        helpLinkUri: HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor UnmappedType = new(
        "DV2002",
        "Unmapped types",
        "'{0}' is in no layer of the layer diagram '{1}'",
        Category,
        DiagnosticSeverity.Info,
        isEnabledByDefault: false,
        description: "A type no layer of the diagram links to, and so isn't checked. Off by default; turn it on to require every type to be in a layer.",
        helpLinkUri: HelpLink);

    public static readonly DiagnosticDescriptor MissingLink = new(
        "DV3001",
        "Missing link",
        "Layer {0} links to '{1}', which can't be found in '{2}'",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A layer links to a namespace or a type that this project doesn't declare (renamed or removed): link the layer to the code again.",
        helpLinkUri: HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor InternalError = new(
        "DV9001",
        "Architectural analysis found internal errors",
        "The layer diagram '{0}' couldn't be read: {1}",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Dependency validation couldn't read a layer diagram, so its rules weren't checked.",
        helpLinkUri: HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);
}
