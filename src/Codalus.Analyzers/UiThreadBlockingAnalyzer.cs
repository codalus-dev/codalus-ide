using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Codalus.Analyzers;

/// <summary>
/// CDL0002, in src/: code that runs on the UI thread (views, controls, view models, <c>ShellHost</c>; see
/// <see cref="UiCode.IsUiType"/>) waiting: a task's <c>Result</c>, <c>Wait</c>, <c>WaitAll</c>, <c>WaitAny</c>,
/// <c>GetAwaiter().GetResult()</c>, <c>Thread.Sleep</c>; and an <c>async void</c> method that isn't an event handler or an
/// override. A function handed to <c>Task.Run</c>, the thread pool or a thread doesn't run there; a task the method
/// already awaited, or checked for completion, has its result.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UiThreadBlockingAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rules.UiThreadBlocking);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeWait, OperationKind.PropertyReference, OperationKind.Invocation);
        context.RegisterSymbolAction(AnalyzeAsyncVoid, SymbolKind.Method);
    }

    private static void AnalyzeWait(OperationAnalysisContext context)
    {
        var operation = context.Operation;
        if (Scope.IsTests(context.Options, operation.Syntax.SyntaxTree) || !UiCode.IsUiType(context.ContainingSymbol.ContainingType ?? context.ContainingSymbol as INamedTypeSymbol))
        {
            return;
        }

        string? what = null;
        IOperation? task = null;
        switch (operation)
        {
            case IPropertyReferenceOperation { Property: { Name: "Result" } property } reference when IsTask(property.ContainingType):
                what = property.ContainingType.Name + ".Result";
                task = reference.Instance;
                break;
            case IInvocationOperation { TargetMethod: { Name: "Wait" } method } invocation when IsTask(method.ContainingType) && !method.IsStatic:
                what = "Task.Wait";
                task = invocation.Instance;
                break;
            case IInvocationOperation { TargetMethod: { Name: "WaitAll" or "WaitAny", IsStatic: true } method } when IsTask(method.ContainingType):
                what = "Task." + method.Name;
                break;
            case IInvocationOperation { TargetMethod: { Name: "GetResult" } method, Instance: IInvocationOperation { TargetMethod.Name: "GetAwaiter" } awaiter }
                when method.ContainingType.Name.EndsWith("Awaiter", System.StringComparison.Ordinal) && method.ContainingType.ContainingNamespace?.ToDisplayString() == "System.Runtime.CompilerServices":
                what = "GetAwaiter().GetResult()";
                task = awaiter.Instance;
                break;
            case IInvocationOperation { TargetMethod: { Name: "Sleep", IsStatic: true } method } when Scope.Is(method.ContainingType, "Thread", "System.Threading"):
                what = "Thread.Sleep";
                break;
        }

        if (what is null || UiCode.IsInsideHandedFunction(operation, UiCode.RunsElsewhere) || (task is not null && Finished(task, operation)))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rules.UiThreadBlocking, operation.Syntax.GetLocation(), what));
    }

    private static void AnalyzeAsyncVoid(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (!method.IsAsync || !method.ReturnsVoid || method.IsOverride || method.Locations.Length == 0 || method.Locations[0].SourceTree is not { } tree
            || Scope.IsTests(context.Options, tree) || !UiCode.IsUiType(method.ContainingType) || IsEventHandler(method))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rules.UiThreadBlocking, method.Locations[0], "async void " + method.Name));
    }

    /// <summary>A handler's shape: (an <c>object</c> sender, its arguments), as <c>EventHandler</c> and <c>EventHandler&lt;T&gt;</c> have it.</summary>
    private static bool IsEventHandler(IMethodSymbol method) =>
        method.Parameters.Length == 2 && method.Parameters[0].Type.SpecialType == SpecialType.System_Object;

    private static bool IsTask(INamedTypeSymbol? type) =>
        type is { Name: "Task" or "ValueTask" } && type.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks";

    /// <summary>
    /// Whether the task <paramref name="task"/> reads (a local, a parameter or a field) was awaited before, or checked for
    /// completion, in the same method: its result is there and reading it doesn't wait.
    /// </summary>
    private static bool Finished(IOperation task, IOperation use)
    {
        while (task is IConversionOperation conversion)
        {
            task = conversion.Operand;
        }

        // task is Task<T> { Result: … }: the pattern's input.
        if (task is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.PatternInput })
        {
            for (var parent = task.Parent; parent is not null; parent = parent.Parent)
            {
                if (parent is IIsPatternOperation pattern)
                {
                    task = pattern.Value;
                    while (task is IConversionOperation inner)
                    {
                        task = inner.Operand;
                    }

                    break;
                }
            }
        }

        var symbol = task switch
        {
            ILocalReferenceOperation local => (ISymbol)local.Local,
            IParameterReferenceOperation parameter => parameter.Parameter,
            IFieldReferenceOperation field => field.Field,
            IPropertyReferenceOperation property => property.Property,
            _ => null,
        };
        if (symbol is null)
        {
            return false;
        }

        var body = use.Syntax.FirstAncestorOrSelf<SyntaxNode>(n => n is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax or AnonymousFunctionExpressionSyntax);
        if (body is null)
        {
            return false;
        }

        foreach (var node in body.DescendantNodes())
        {
            switch (node)
            {
                case AwaitExpressionSyntax awaited when awaited.SpanStart < use.Syntax.SpanStart && Mentions(awaited.Expression, symbol.Name):
                    return true;
                case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "IsCompleted" or "IsCompletedSuccessfully" or "IsFaulted" or "IsCanceled" or "Status" } access
                    when Mentions(access.Expression, symbol.Name):
                    return true;
            }
        }

        return false;
    }

    private static bool Mentions(SyntaxNode node, string name) =>
        node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(identifier => identifier.Identifier.ValueText == name);
}
