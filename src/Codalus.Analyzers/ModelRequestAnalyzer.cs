using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Codalus.Analyzers;

/// <summary>
/// CDL0007: a request to a language model outside the code that may send one, in src/: the workbench's
/// <c>LanguageModelService.ChatAsync</c> outside <c>AiService</c>, and a plugin provider's
/// <c>LanguageModelProvider.ChatAsync</c> outside the plugin host's transport (<c>HostLanguageModelRegistry</c>). External agents
/// over ACP call their own provider (ADR 0079, 0095, 0097): their prompts aren't these calls.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ModelRequestAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rules.ModelRequest);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(Analyze, OperationKind.Invocation);
    }

    private static void Analyze(OperationAnalysisContext context)
    {
        var method = ((IInvocationOperation)context.Operation).TargetMethod;
        if (method.Name != "ChatAsync" || Scope.IsTests(context.Options, context.Operation.Syntax.SyntaxTree))
        {
            return;
        }

        bool allowed;
        if (Scope.Is(method.ContainingType, "LanguageModelService", "Codalus.Workbench.Ai"))
        {
            allowed = Scope.IsInside(context.ContainingSymbol, t => Scope.Is(t, "AiService", "Codalus.Workbench.Ai") || Scope.Is(t, "LanguageModelService", "Codalus.Workbench.Ai"));
        }
        else if (IsProvider(method.ContainingType))
        {
            allowed = Scope.IsInside(context.ContainingSymbol, t => Scope.Is(t, "HostLanguageModelRegistry", "Codalus.Plugins.Host.Proposed") || IsProvider(t));
        }
        else
        {
            return;
        }

        if (!allowed)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rules.ModelRequest, context.Operation.Syntax.GetLocation(), method.ContainingType.Name + "." + method.Name));
        }
    }

    private static bool IsProvider(INamedTypeSymbol? type)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (Scope.Is(type, "LanguageModelProvider", "Codalus.Plugins.Proposed"))
            {
                return true;
            }
        }

        return false;
    }
}
