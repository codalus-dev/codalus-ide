using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Codalus.Analyzers;

/// <summary>
/// Where a project is: <c>src</c> (every rule) or <c>tests</c> (CDL0001 and CDL0008), from the build property
/// <c>CodalusArchitectureScope</c> that Directory.Build.props sets; without it (an editor that doesn't pass build
/// properties), from the file's path.
/// </summary>
internal static class Scope
{
    public static bool IsTests(AnalyzerOptions options, SyntaxTree tree)
    {
        if (options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue("build_property.CodalusArchitectureScope", out var scope) && scope.Length > 0)
        {
            return scope == "tests";
        }

        var path = tree.FilePath.Replace('\\', '/');
        return path.Contains("/tests/");
    }

    public static bool Property(AnalyzerOptions options, string name) =>
        options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue("build_property." + name, out var value)
        && string.Equals(value, "true", System.StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="type"/> is <paramref name="name"/> in one of <paramref name="namespaces"/>.</summary>
    public static bool Is(ITypeSymbol? type, string name, params string[] namespaces)
    {
        if (type is null || type.Name != name)
        {
            return false;
        }

        var ns = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        foreach (var candidate in namespaces)
        {
            if (ns == candidate)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="symbol"/> is inside <paramref name="type"/> (or a type nested in it).</summary>
    public static bool IsInside(ISymbol? symbol, System.Func<INamedTypeSymbol, bool> type)
    {
        for (var containing = symbol as INamedTypeSymbol ?? symbol?.ContainingType; containing is not null; containing = containing.ContainingType)
        {
            if (type(containing))
            {
                return true;
            }
        }

        return false;
    }
}
