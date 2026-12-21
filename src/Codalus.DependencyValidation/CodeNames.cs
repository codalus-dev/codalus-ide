using Microsoft.CodeAnalysis;

namespace Codalus.DependencyValidation;

/// <summary>A type's names as a layer diagram's links write them.</summary>
public static class CodeNames
{
    /// <summary>The namespace's full name, empty for the global namespace.</summary>
    /// <remarks>Built by hand: <c>ToDisplayString</c> writes each language's own form (Visual Basic's <c>Global.</c>).</remarks>
    public static string Namespace(INamespaceSymbol? ns) =>
        ns is null || ns.IsGlobalNamespace ? string.Empty
        : ns.ContainingNamespace is { IsGlobalNamespace: false } outer ? Namespace(outer) + "." + ns.Name
        : ns.Name;

    /// <summary>The type's name in its namespace: metadata names, nested types after a <c>+</c> (<c>Order+Line</c>, <c>Box`1</c>).</summary>
    public static string Type(INamedTypeSymbol type) =>
        type.ContainingType is { } outer ? Type(outer) + "+" + type.MetadataName : type.MetadataName;

    /// <summary>The type's full name for messages: <c>App.Core.Orders.Order</c>.</summary>
    public static string Display(INamedTypeSymbol type)
    {
        var name = type.ContainingType is { } outer ? Display(outer) + "." + type.Name : type.Name;
        var ns = type.ContainingType is null ? Namespace(type.ContainingNamespace) : string.Empty;
        return ns.Length == 0 ? name : ns + "." + name;
    }

    /// <summary>The outermost named type of a symbol (a member's, a local function's, a lambda's).</summary>
    public static INamedTypeSymbol? TypeOf(ISymbol? symbol)
    {
        while (symbol is not null and not INamedTypeSymbol)
        {
            symbol = symbol.ContainingSymbol;
        }

        return symbol as INamedTypeSymbol;
    }
}
