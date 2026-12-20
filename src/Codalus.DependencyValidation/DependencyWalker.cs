using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Codalus.DependencyValidation;

/// <summary>One use of a type by code in another: where, and what kind of use.</summary>
public readonly struct Dependency(INamedTypeSymbol source, INamedTypeSymbol target, Location location, Action<Diagnostic> report)
{
    /// <summary>Reports a diagnostic from the analyzer action that found this dependency.</summary>
    public Action<Diagnostic> Report { get; } = report;

    /// <summary>The type whose code uses <see cref="Target"/> (declared in the compilation).</summary>
    public INamedTypeSymbol Source { get; } = source;

    public INamedTypeSymbol Target { get; } = target;

    public Location Location { get; } = location;
}

/// <summary>
/// Finds the types code uses, in any language Roslyn has operations for (C# and Visual Basic): base types and
/// interfaces, attributes, member signatures, and in code calls, member uses, creations, <c>typeof</c>, casts, type tests
/// and declared locals, with each generic's type arguments and each array's element type.
/// </summary>
public static class DependencyWalker
{
    private static readonly ImmutableArray<OperationKind> s_operations = ImmutableArray.Create(
        OperationKind.Invocation,
        OperationKind.ObjectCreation,
        OperationKind.FieldReference,
        OperationKind.PropertyReference,
        OperationKind.EventReference,
        OperationKind.MethodReference,
        OperationKind.TypeOf,
        OperationKind.Conversion,
        OperationKind.IsType,
        OperationKind.DeclarationPattern,
        OperationKind.TypePattern,
        OperationKind.VariableDeclarator,
        OperationKind.ArrayCreation,
        OperationKind.DelegateCreation,
        OperationKind.SizeOf,
        OperationKind.DefaultValue,
        OperationKind.CatchClause);

    /// <summary>Calls <paramref name="report"/> for each dependency of the compilation's own code.</summary>
    public static void Register(CompilationStartAnalysisContext context, Action<Dependency> report)
    {
        context.RegisterSymbolAction(
            symbolContext => Symbol(symbolContext.Symbol, symbolContext.ReportDiagnostic, report),
            SymbolKind.NamedType,
            SymbolKind.Method,
            SymbolKind.Property,
            SymbolKind.Field,
            SymbolKind.Event);
        context.RegisterOperationAction(operationContext => Operation(operationContext.Operation, operationContext.ContainingSymbol, operationContext.ReportDiagnostic, report), s_operations);
    }

    private static void Symbol(ISymbol symbol, Action<Diagnostic> diagnostics, Action<Dependency> report)
    {
        if (symbol.IsImplicitlyDeclared || CodeNames.TypeOf(symbol) is not { } source || symbol.Locations.IsEmpty || !symbol.Locations[0].IsInSource)
        {
            return;
        }

        var location = symbol.Locations[0];
        void Use(ITypeSymbol? type) => Types(type, source, location, diagnostics, report);

        foreach (var attribute in symbol.GetAttributes())
        {
            Use(attribute.AttributeClass);
        }

        switch (symbol)
        {
            case INamedTypeSymbol type:
                Use(type.BaseType);
                foreach (var face in type.Interfaces)
                {
                    Use(face);
                }

                foreach (var parameter in type.TypeParameters)
                {
                    foreach (var constraint in parameter.ConstraintTypes)
                    {
                        Use(constraint);
                    }
                }

                break;
            case IMethodSymbol method when method.MethodKind is not (MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.EventRaise):
                Use(method.ReturnType);
                foreach (var parameter in method.Parameters)
                {
                    Use(parameter.Type);
                }

                foreach (var parameter in method.TypeParameters)
                {
                    foreach (var constraint in parameter.ConstraintTypes)
                    {
                        Use(constraint);
                    }
                }

                break;
            case IPropertySymbol property:
                Use(property.Type);
                foreach (var parameter in property.Parameters)
                {
                    Use(parameter.Type);
                }

                break;
            case IFieldSymbol field:
                Use(field.Type);
                break;
            case IEventSymbol @event:
                Use(@event.Type);
                break;
        }
    }

    private static void Operation(IOperation operation, ISymbol containing, Action<Diagnostic> diagnostics, Action<Dependency> report)
    {
        if (CodeNames.TypeOf(containing) is not { } source)
        {
            return;
        }

        var location = operation.Syntax.GetLocation();
        void Use(ITypeSymbol? type) => Types(type, source, location, diagnostics, report);
        void Member(ISymbol? member)
        {
            if (member is null)
            {
                return;
            }

            Use(member.ContainingType);
            if (member is IMethodSymbol { IsGenericMethod: true } generic)
            {
                foreach (var argument in generic.TypeArguments)
                {
                    Use(argument);
                }
            }
        }

        switch (operation)
        {
            case IInvocationOperation invocation:
                Member(invocation.TargetMethod.ReducedFrom ?? invocation.TargetMethod);
                break;
            case IObjectCreationOperation creation:
                Use(creation.Type);
                break;
            case IMemberReferenceOperation reference:
                Member(reference.Member);
                break;
            case ITypeOfOperation typeOf:
                Use(typeOf.TypeOperand);
                break;
            case IConversionOperation { IsImplicit: false } conversion:
                Use(conversion.Type);
                break;
            case IIsTypeOperation isType:
                Use(isType.TypeOperand);
                break;
            case IDeclarationPatternOperation declaration:
                Use(declaration.MatchedType);
                break;
            case ITypePatternOperation typePattern:
                Use(typePattern.MatchedType);
                break;
            case IVariableDeclaratorOperation declarator:
                Use(declarator.Symbol.Type);
                break;
            case IArrayCreationOperation array:
                Use(array.Type);
                break;
            case IDelegateCreationOperation @delegate:
                Use(@delegate.Type);
                break;
            case ISizeOfOperation sizeOf:
                Use(sizeOf.TypeOperand);
                break;
            case IDefaultValueOperation { IsImplicit: false } @default:
                Use(@default.Type);
                break;
            case ICatchClauseOperation @catch:
                Use(@catch.ExceptionType);
                break;
        }
    }

    // A type and the types it's made of: a generic's arguments, an array's elements, a pointer's target.
    private static void Types(ITypeSymbol? type, INamedTypeSymbol source, Location location, Action<Diagnostic> diagnostics, Action<Dependency> report)
    {
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        Walk(type);

        void Walk(ITypeSymbol? current)
        {
            if (current is null || !seen.Add(current))
            {
                return;
            }

            switch (current)
            {
                case IArrayTypeSymbol array:
                    Walk(array.ElementType);
                    break;
                case IPointerTypeSymbol pointer:
                    Walk(pointer.PointedAtType);
                    break;
                case INamedTypeSymbol named:
                    foreach (var argument in named.TypeArguments)
                    {
                        Walk(argument);
                    }

                    var definition = named.OriginalDefinition;
                    if (definition.TypeKind != TypeKind.Error && !SymbolEqualityComparer.Default.Equals(definition, source.OriginalDefinition))
                    {
                        report(new Dependency(source, definition, location, diagnostics));
                    }

                    break;
            }
        }
    }
}
