using System.Collections.Immutable;
using Codalus.Godot;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

// The rules for analyzers that compilers load: this one runs in the language host only (with Workspaces, on the host's
// .NET), never in a build, as GodotAnalyzer.
#pragma warning disable RS1036, RS1038, RS1041

namespace Codalus.LanguageServices.Host.Godot;

/// <summary>
/// Hides the advice that would break a scene's signal connection (ADR 0121): on a method a scene connects a signal to (a
/// <c>[connection]</c> whose target node has the method's class as its script), "can be static" (<c>CA1822</c>), "remove
/// unused parameter" (<c>IDE0060</c>) and "private member is unused" (<c>IDE0051</c>). Godot calls the method by its name,
/// on the node, with the signal's arguments, so a method Generate Method had just added drew all three. Among the IDE's
/// analyzers (<see cref="Features.ProviderCatalog.IdeAnalyzers"/>), and beside a project's own where those run alone.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class GodotSuppressor(GodotGames games) : DiagnosticSuppressor
{
    private const string Justification = "A scene connects a signal to this method: Godot calls it by name, on the node, with the signal's arguments.";

    private static readonly SuppressionDescriptor s_static = new("GODOTSPR0001", "CA1822", Justification);
    private static readonly SuppressionDescriptor s_unusedParameter = new("GODOTSPR0002", "IDE0060", Justification);
    private static readonly SuppressionDescriptor s_unusedMember = new("GODOTSPR0003", "IDE0051", Justification);

    public GodotSuppressor()
        : this(GodotGames.Shared)
    {
    }

    public static GodotSuppressor Instance { get; } = new();

    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions { get; } = [s_static, s_unusedParameter, s_unusedMember];

    public override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        if (context.Compilation.GetTypeByMetadataName("Godot.Node") is not { } node)
        {
            return;
        }

        context.Options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue("build_property.GodotProjectDir", out var configured);
        foreach (var diagnostic in context.ReportedDiagnostics)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var descriptor = SupportedSuppressions.FirstOrDefault(s => s.SuppressedDiagnosticId == diagnostic.Id);
            if (descriptor is null || diagnostic.Location.SourceTree is not { } tree
                || tree.GetRoot(context.CancellationToken).FindNode(diagnostic.Location.SourceSpan).AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault() is not { } declaration
                || context.GetSemanticModel(tree).GetDeclaredSymbol(declaration, context.CancellationToken) is not IMethodSymbol method
                || !method.ContainingType.InheritsFromOrEquals(node)
                || games.RootOf(configured, tree.FilePath) is not { } root || games.Project(root) is not { } project)
            {
                continue;
            }

            if (IsConnected(project, tree.FilePath, method, context.CancellationToken))
            {
                context.ReportSuppression(Suppression.Create(descriptor, diagnostic));
            }
        }
    }

    /// <summary>
    /// Whether a scene of the game connects a signal to <paramref name="method"/> on a node whose script is the method's
    /// file, the class named as the file (as Godot finds a script's class, and GODOT0006 checks).
    /// </summary>
    private static bool IsConnected(GodotProject project, string file, IMethodSymbol method, CancellationToken cancellationToken)
    {
        if (project.ToResPath(file) is not { } script || !string.Equals(Path.GetFileNameWithoutExtension(file), method.ContainingType.Name, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var scene in project.Scenes)
        {
            if (project.TextResource(scene) is not { Connections.Length: > 0 } resource || project.SceneTree(scene).Root is not { } sceneRoot)
            {
                continue;
            }

            foreach (var connection in resource.Connections)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.Equals(connection.Method, method.Name, StringComparison.Ordinal)
                    && sceneRoot.Resolve(GodotNodePath.Parse(connection.To)) is { Result: GodotNodeLookupResult.Found, Node: { } target }
                    && string.Equals(target.Script, script, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
