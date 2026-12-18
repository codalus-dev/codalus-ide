using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Codalus.Analyzers;

/// <summary>What M75b's rules know of the UI: Avalonia's objects, the code that runs on the UI thread, and the ways onto it.</summary>
internal static class UiCode
{
    /// <summary>Whether <paramref name="type"/> is an Avalonia object (a control, a window, a visual) or derives from one.</summary>
    public static bool IsAvaloniaObject(ITypeSymbol? type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (Scope.Is(current, "AvaloniaObject", "Avalonia"))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="symbol"/> is declared by Avalonia itself (any <c>Avalonia</c> namespace).</summary>
    public static bool IsAvaloniaMember(ISymbol symbol) =>
        symbol.ContainingType?.ContainingNamespace?.ToDisplayString() is { } ns && (ns == "Avalonia" || ns.StartsWith("Avalonia.", StringComparison.Ordinal));

    /// <summary>
    /// Whether <paramref name="type"/>'s code runs on the UI thread: a view or a control (an Avalonia object), a view model
    /// (its name ends with <c>ViewModel</c>), or the shell's <c>ShellHost</c>; or a type nested in one.
    /// </summary>
    public static bool IsUiType(INamedTypeSymbol? type) =>
        Scope.IsInside(type, t => IsAvaloniaObject(t) || t.Name.EndsWith("ViewModel", StringComparison.Ordinal) || Scope.Is(t, "ShellHost", "Codalus.Shell"));

    /// <summary>
    /// Whether <paramref name="operation"/> is inside a function that runs elsewhere: one handed to <c>Task.Run</c>,
    /// <c>Task.Factory.StartNew</c>, the thread pool or a new thread (CDL0002), or onto the UI thread through <c>Ui.Post</c>,
    /// <c>Ui.RunAsync</c> or the dispatcher (CDL0003), as <paramref name="hands"/> says.
    /// </summary>
    public static bool IsInsideHandedFunction(IOperation operation, Func<IOperation, bool> hands)
    {
        for (var current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current is IAnonymousFunctionOperation or ILocalFunctionOperation)
            {
                var owner = current.Parent;
                while (owner is IDelegateCreationOperation or IConversionOperation)
                {
                    owner = owner.Parent;
                }

                if (owner is IArgumentOperation { Parent: { } call } && hands(call))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// A call that runs its function off the UI thread, or after the task it continues has finished (<c>ContinueWith</c>:
    /// the antecedent's <c>Result</c> is there).
    /// </summary>
    public static bool RunsElsewhere(IOperation call) => call switch
    {
        IInvocationOperation { TargetMethod: var method } =>
            (method.Name is "ContinueWith" && method.ContainingType is { Name: "Task" } continued && continued.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks")
            || (method.Name is "Run" or "StartNew" && method.ContainingType is { Name: "Task" or "TaskFactory" } task && task.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks")
            || (method.Name is "QueueUserWorkItem" or "UnsafeQueueUserWorkItem" && Scope.Is(method.ContainingType, "ThreadPool", "System.Threading")),
        IObjectCreationOperation { Type: var type } => Scope.Is(type, "Thread", "System.Threading"),
        _ => false,
    };

    /// <summary>A call that runs its function on the UI thread.</summary>
    public static bool RunsOnUiThread(IOperation call) => call is IInvocationOperation { TargetMethod: var method }
        && ((method.Name is "Post" or "RunAsync" or "Invoke" && method.ContainingType is { Name: "Ui" })
            || (method.Name is "Post" or "InvokeAsync" or "Invoke" && Scope.Is(method.ContainingType, "Dispatcher", "Avalonia.Threading")));
}
