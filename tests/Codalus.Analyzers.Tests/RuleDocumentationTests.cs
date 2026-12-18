using System.Reflection;
using Microsoft.CodeAnalysis;

namespace Codalus.Analyzers.Tests;

/// <summary>Each rule has the section of CONTRIBUTING.md its help link opens, and a line in the release tracking file.</summary>
public sealed class RuleDocumentationTests
{
    private static readonly string s_root = typeof(RuleDocumentationTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "CodalusRepoRoot").Value!;

    public static TheoryData<string> Ids() => [.. Descriptors().Select(d => d.Id)];

    [Theory]
    [MemberData(nameof(Ids))]
    public void A_rule_has_its_section_and_its_release_line(string id)
    {
        var rule = Descriptors().Single(d => d.Id == id);
        Assert.Equal($"https://github.com/codalus-dev/codalus-ide/blob/develop/CONTRIBUTING.md#{id.ToLowerInvariant()}", rule.HelpLinkUri);
        var contributing = File.ReadAllLines(Path.Combine(s_root, "CONTRIBUTING.md"));
        Assert.Contains(contributing, line => line.StartsWith($"### {id}", StringComparison.Ordinal) && line.Trim() == $"### {id}");
        var releases = File.ReadAllText(Path.Combine(s_root, "src", "Codalus.Analyzers", "AnalyzerReleases.Unshipped.md"))
            + File.ReadAllText(Path.Combine(s_root, "src", "Codalus.Analyzers", "AnalyzerReleases.Shipped.md"));
        Assert.Contains($"{id} | Codalus.Architecture | Warning |", releases, StringComparison.Ordinal);
    }

    private static IEnumerable<DiagnosticDescriptor> Descriptors() =>
        typeof(ProcessTreeKillAnalyzer).Assembly.GetType("Codalus.Analyzers.Rules")!
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (DiagnosticDescriptor)field.GetValue(null)!);
}
