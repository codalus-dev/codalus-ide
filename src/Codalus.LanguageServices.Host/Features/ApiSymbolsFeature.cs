using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Location = Codalus.LanguageServices.Protocol.Location;

namespace Codalus.LanguageServices.Host.Features;

/// <summary>
/// The two sides of an API comparison's differences (M84, ADR 0155): how each symbol, named by its documentation id, is
/// declared in the released assembly and in the project's source.
/// </summary>
internal static class ApiSymbolsFeature
{
    public static async Task<ApiSymbolsResult> DescribeAsync(Project project, ApiSymbolsParams parameters, CancellationToken cancellationToken)
    {
        if (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not { } current)
        {
            return new ApiSymbolsResult([]);
        }

        var (released, assembly) = Released(current, parameters.Baseline);
        var symbols = new List<ApiSymbol>();
        foreach (var id in parameters.Ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var before = Find(released, assembly, id);
            var after = Find(current, current.Assembly, id);
            if ((after ?? before) is not { } symbol)
            {
                continue;
            }

            symbols.Add(new ApiSymbol(id, Name(symbol), symbol.ContainingType is { } type ? ObjectBrowserFeature.TypeName(type) : null, ObjectBrowserFeature.Kind(symbol))
            {
                Namespace = symbol.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : null,
                Released = before is null ? null : ObjectBrowserFeature.Declaration(before),
                Current = after is null ? null : ObjectBrowserFeature.Declaration(after),
            });
        }

        return new ApiSymbolsResult([.. symbols]);
    }

    /// <summary>The symbol's declaration in the released assembly, as a read-only document.</summary>
    public static async Task<Location?> LocateReleasedAsync(Project project, ApiSymbolsParams parameters, CancellationToken cancellationToken)
    {
        if (parameters.Ids is not [var id] || await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not { } current)
        {
            return null;
        }

        var (released, assembly) = Released(current, parameters.Baseline);
        return Find(released, assembly, id) is { } symbol ? MetadataFeature.Definition(parameters.Baseline, symbol) : null;
    }

    /// <summary>The released assembly, with the project's references to resolve the types it uses.</summary>
    private static (Compilation Compilation, IAssemblySymbol? Assembly) Released(Compilation current, string baseline)
    {
        var name = Path.GetFileNameWithoutExtension(baseline);
        var reference = MetadataReference.CreateFromFile(baseline);
        var compilation = CSharpCompilation.Create("codalus-api-baseline", references: current.References
            .Where(r => !string.Equals(current.GetAssemblyOrModuleSymbol(r)?.Name, name, StringComparison.OrdinalIgnoreCase))
            .Append(reference));
        return (compilation, compilation.GetAssemblyOrModuleSymbol(reference) as IAssemblySymbol);
    }

    private static ISymbol? Find(Compilation compilation, IAssemblySymbol? assembly, string id) =>
        DocumentationCommentId.GetSymbolsForDeclarationId(id, compilation).FirstOrDefault(s => SymbolEqualityComparer.Default.Equals(s.ContainingAssembly, assembly));

    /// <summary>A member with its parameters' types (<c>Ship(string, bool)</c>), so overloads can be told apart.</summary>
    private static string Name(ISymbol symbol) => symbol is INamedTypeSymbol type ? ObjectBrowserFeature.TypeName(type) : symbol.ToDisplayString(s_member);

    private static readonly SymbolDisplayFormat s_member = new(
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeParamsRefOut,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
}
