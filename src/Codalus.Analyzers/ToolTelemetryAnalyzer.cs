using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Codalus.Analyzers;

/// <summary>
/// CDL0009, in src/: a process start (<c>ProcessStartInfo</c>, <c>ProcessLaunchInfo</c>, <c>ProcessLaunchInfo.FromPath</c>,
/// <c>PtyStartInfo</c>) in a file that applies none of the tools' telemetry opt-outs: <c>ToolTelemetry</c>,
/// <c>ProcessLaunchInfo.Host</c> or <c>ToolTelemetryOptOut</c> (M59, ADR 0098). A start of the user's own program or
/// tool says why with <c>[SuppressMessage]</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ToolTelemetryAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rules.ToolTelemetry);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSemanticModelAction(Analyze);
    }

    private static void Analyze(SemanticModelAnalysisContext context)
    {
        var model = context.SemanticModel;
        var tree = model.SyntaxTree;
        if (Scope.IsTests(context.Options, tree))
        {
            return;
        }

        var starts = new List<(SyntaxNode Node, string What)>();
        var optedOut = false;
        foreach (var node in tree.GetRoot(context.CancellationToken).DescendantNodes())
        {
            switch (node)
            {
                case BaseObjectCreationExpressionSyntax creation when model.GetSymbolInfo(creation, context.CancellationToken).Symbol is IMethodSymbol constructor:
                    if (Scope.Is(constructor.ContainingType, "ProcessStartInfo", "System.Diagnostics")
                        || Scope.Is(constructor.ContainingType, "ProcessLaunchInfo", "Codalus.Rpc")
                        || Scope.Is(constructor.ContainingType, "PtyStartInfo", "Codalus.Platform.Pty"))
                    {
                        starts.Add((creation, constructor.ContainingType.Name));
                    }

                    break;
                case InvocationExpressionSyntax invocation when model.GetSymbolInfo(invocation, context.CancellationToken).Symbol is IMethodSymbol method:
                    if (Scope.Is(method.ContainingType, "ProcessLaunchInfo", "Codalus.Rpc"))
                    {
                        if (method.Name == "FromPath")
                        {
                            starts.Add((invocation, "ProcessLaunchInfo.FromPath"));
                        }
                        else if (method.Name == "Host")
                        {
                            optedOut = true;
                        }
                    }
                    else if (Scope.Is(method.ContainingType, "ToolTelemetry", "Codalus.Platform", "Codalus.Platform.Internal"))
                    {
                        optedOut = true;
                    }

                    break;
                case IdentifierNameSyntax identifier when identifier.Identifier.ValueText is "ToolTelemetry" or "ToolTelemetryOptOut":
                    optedOut = true;
                    break;
            }
        }

        if (optedOut)
        {
            return;
        }

        foreach (var (node, what) in starts)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rules.ToolTelemetry, node.GetLocation(), what));
        }
    }
}
