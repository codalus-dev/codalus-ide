using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Codalus.Analyzers;

/// <summary>CDL0001: <c>Process.Kill(true)</c> outside <c>ProcessTree</c>, in src/ and tests/.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProcessTreeKillAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rules.ProcessTreeKill);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(Analyze, OperationKind.Invocation);
    }

    private static void Analyze(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        if (method.Name != "Kill" || method.Parameters.Length != 1 || method.Parameters[0].Type.SpecialType != SpecialType.System_Boolean
            || !Scope.Is(method.ContainingType, "Process", "System.Diagnostics"))
        {
            return;
        }

        // Kill(false) ends the process alone; a value that may be true counts as true.
        if (invocation.Arguments[0].Value.ConstantValue is { HasValue: true, Value: false })
        {
            return;
        }

        if (Scope.IsInside(context.ContainingSymbol, t => Scope.Is(t, "ProcessTree", "Codalus.Platform", "Codalus.Platform.Internal")))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rules.ProcessTreeKill, invocation.Syntax.GetLocation()));
    }
}
