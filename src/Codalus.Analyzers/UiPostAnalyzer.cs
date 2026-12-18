using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Codalus.Analyzers;

/// <summary>
/// CDL0003, in src/: a handler of a <c>Codalus.Workbench</c> event (raised on any thread) that touches an Avalonia object,
/// one of Avalonia's own members on a control, a window or a visual, outside a function handed to <c>Ui.Post</c>,
/// <c>Ui.RunAsync</c> or the dispatcher. The handler is a lambda subscribed with <c>+=</c>, or a method of the same
/// assembly; what it calls isn't followed.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UiPostAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rules.UiPost);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            // Method handlers are subscribed in one place and written in another: both are gathered, then matched.
            var handlers = new ConcurrentDictionary<IMethodSymbol, string>(SymbolEqualityComparer.Default);
            var touches = new ConcurrentDictionary<IMethodSymbol, ConcurrentBag<(Location Location, string What)>>(SymbolEqualityComparer.Default);
            start.RegisterOperationAction(subscription => Subscribe(subscription, handlers), OperationKind.EventAssignment);
            start.RegisterOperationBlockStartAction(block =>
            {
                if (block.OwningSymbol is not IMethodSymbol method || Scope.IsTests(block.Options, block.OperationBlocks[0].Syntax.SyntaxTree))
                {
                    return;
                }

                block.RegisterOperationAction(
                    touch =>
                    {
                        if (Touch(touch.Operation) is { } what && !InsideFunction(touch.Operation))
                        {
                            touches.GetOrAdd(method, _ => new ConcurrentBag<(Location, string)>()).Add((touch.Operation.Syntax.GetLocation(), what));
                        }
                    },
                    OperationKind.PropertyReference, OperationKind.Invocation, OperationKind.EventReference);
            });
            start.RegisterCompilationEndAction(end =>
            {
                foreach (var pair in handlers)
                {
                    if (touches.TryGetValue(pair.Key, out var found))
                    {
                        foreach (var (location, what) in found)
                        {
                            end.ReportDiagnostic(Diagnostic.Create(Rules.UiPost, location, what, pair.Value));
                        }
                    }
                }
            });
        });
    }

    private static void Subscribe(OperationAnalysisContext context, ConcurrentDictionary<IMethodSymbol, string> handlers)
    {
        var assignment = (IEventAssignmentOperation)context.Operation;
        if (!assignment.Adds || assignment.EventReference is not IEventReferenceOperation { Event: var raised } || !FromWorkbench(raised)
            || Scope.IsTests(context.Options, assignment.Syntax.SyntaxTree))
        {
            return;
        }

        var handler = assignment.HandlerValue;
        while (handler is IConversionOperation or IDelegateCreationOperation)
        {
            handler = handler is IConversionOperation conversion ? conversion.Operand : ((IDelegateCreationOperation)handler).Target;
        }

        var name = raised.ContainingType.Name + "." + raised.Name;
        switch (handler)
        {
            case IAnonymousFunctionOperation function:
                foreach (var touch in Touches(function.Body))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Rules.UiPost, touch.Syntax.GetLocation(), Touch(touch), name));
                }

                break;
            case IMethodReferenceOperation { Method: var method } when method.Locations.Length > 0 && method.Locations[0].IsInSource:
                handlers.TryAdd(method.OriginalDefinition, name);
                break;
        }
    }

    /// <summary>The touches of Avalonia objects in <paramref name="body"/> that no inner function hands to the UI thread.</summary>
    private static IEnumerable<IOperation> Touches(IOperation body)
    {
        foreach (var operation in body.DescendantsAndSelf())
        {
            if (Touch(operation) is not null && !InsideFunction(operation, body))
            {
                yield return operation;
            }
        }
    }

    /// <summary>Whether <paramref name="operation"/> is in a function nested in <paramref name="body"/> (or in the method's own body).</summary>
    private static bool InsideFunction(IOperation operation, IOperation? body = null)
    {
        for (var current = operation.Parent; current is not null && current != body; current = current.Parent)
        {
            if (current is IAnonymousFunctionOperation or ILocalFunctionOperation)
            {
                // A function nested in the handler runs when it's called: handed to Ui.Post it's on the UI thread; kept
                // for later it isn't the handler's code. Either way the handler itself doesn't touch the object here.
                return true;
            }
        }

        return false;
    }

    /// <summary>What <paramref name="operation"/> touches of an Avalonia object, or null.</summary>
    private static string? Touch(IOperation operation)
    {
        var (member, instance) = operation switch
        {
            IPropertyReferenceOperation property => ((ISymbol)property.Property, property.Instance),
            IInvocationOperation invocation => (invocation.TargetMethod, invocation.Instance),
            IEventReferenceOperation reference => (reference.Event, reference.Instance),
            _ => (null, null),
        };
        if (member is null || member.IsStatic || instance is null || !UiCode.IsAvaloniaMember(member) || !UiCode.IsAvaloniaObject(instance.Type))
        {
            return null;
        }

        // Thread-safe by design: the dispatcher and asking it for access.
        if (member.Name is "Dispatcher" or "CheckAccess" or "VerifyAccess")
        {
            return null;
        }

        return member.ContainingType.Name + "." + member.Name;
    }

    private static bool FromWorkbench(IEventSymbol raised) =>
        raised.ContainingType?.ContainingNamespace?.ToDisplayString() is { } ns && (ns == "Codalus.Workbench" || ns.StartsWith("Codalus.Workbench.", System.StringComparison.Ordinal));
}
