using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Codalus.Analyzers;

/// <summary>CDL0008: <c>fork</c>, <c>vfork</c> and <c>forkpty</c> imported through DllImport or LibraryImport, in src/ and tests/.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ForkAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> s_forks = ImmutableHashSet.Create("fork", "vfork", "forkpty", "__fork", "_Fork");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rules.Fork);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(Analyze, SymbolKind.Method);
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (NativeImports.Of(method) is { } import && s_forks.Contains(import.EntryPoint))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rules.Fork, method.Locations[0], import.EntryPoint));
        }
    }
}

/// <summary>A method's native import: <c>[DllImport]</c> (the compiler's data) or <c>[LibraryImport]</c> (its attribute).</summary>
internal static class NativeImports
{
    public static (string Library, string EntryPoint)? Of(IMethodSymbol method)
    {
        // A partial method's two parts are two symbols: the declaration (where LibraryImport is) speaks for both.
        if (method.PartialDefinitionPart is not null)
        {
            return null;
        }

        if (method.GetDllImportData() is { } data)
        {
            return (data.ModuleName ?? string.Empty, data.EntryPointName ?? method.Name);
        }

        foreach (var attribute in method.GetAttributes())
        {
            if (attribute.AttributeClass is { Name: "LibraryImportAttribute" } type && type.ContainingNamespace?.ToDisplayString() == "System.Runtime.InteropServices")
            {
                var library = attribute.ConstructorArguments.Length > 0 ? attribute.ConstructorArguments[0].Value as string ?? string.Empty : string.Empty;
                var entryPoint = method.Name;
                foreach (var named in attribute.NamedArguments)
                {
                    if (named.Key == "EntryPoint" && named.Value.Value is string given)
                    {
                        entryPoint = given;
                    }
                }

                return (library, entryPoint);
            }
        }

        return null;
    }
}
