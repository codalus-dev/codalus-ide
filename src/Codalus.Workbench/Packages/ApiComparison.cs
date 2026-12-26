using System.Xml.Linq;
using Codalus.Projects.Protocol;

namespace Codalus.Workbench.Packages;

/// <summary>A difference between a library's public API and its baseline's, once for all the frameworks that have it.</summary>
/// <param name="Reason">Why a breaking change is accepted ("" without a reason); null when it isn't, in every framework that has it.</param>
public sealed record ApiDifference(ApiChange Change, IReadOnlyList<ApiFrameworkComparison> Frameworks, string? Reason)
{
    public bool IsAccepted => Change.Breaking && Reason is not null;

    /// <summary>A change that <c>dotnet pack</c> would stop at.</summary>
    public bool IsBreaking => Change.Breaking && Reason is null;

    /// <summary>The symbol's documentation id. A rule about an attribute names it after the symbol (<c>T:Order:[T:SerializableAttribute]</c>).</summary>
    public string SymbolId => Change.Target.IndexOf(":[", StringComparison.Ordinal) is > 0 and var at ? Change.Target[..at] : Change.Target;
}

/// <summary>The differences a comparison found, with the project's accepted ones marked (M84, ADR 0155).</summary>
public static class ApiComparison
{
    public static IReadOnlyList<ApiDifference> Differences(ApiComparisonResult result, XDocument? suppressions) =>
    [
        .. result.Frameworks.SelectMany(f => f.Changes.Select(c => (Change: c, Framework: f)))
            .GroupBy(c => c.Change)
            .Select(g =>
            {
                var reasons = g.Select(c => ApiSuppressions.Reason(suppressions, c.Change, c.Framework)).ToList();
                return new ApiDifference(g.Key, [.. g.Select(c => c.Framework)], reasons.Contains(null) ? null : reasons.MaxBy(r => r!.Length));
            }),
    ];
}
