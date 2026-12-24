using Codalus.Projects.Protocol;

namespace Codalus.Workbench.Packages;

/// <summary>What is wrong with an audited package; a package can have several.</summary>
[Flags]
public enum AuditFindings
{
    None = 0,

    /// <summary>A known vulnerability affects the version.</summary>
    Vulnerable = 1,

    /// <summary>Its authors deprecated the version.</summary>
    Deprecated = 2,

    /// <summary>A project asks for it, and a newer version supports the frameworks that use it.</summary>
    Outdated = 4,

    /// <summary>Projects use different versions of it.</summary>
    Inconsistent = 8,

    /// <summary>Its licence isn't one of the allowed ones, or isn't known.</summary>
    License = 16,
}

/// <summary>
/// One version of a package in the audit. <see cref="IsDirect"/>: a project asks for it itself. <see cref="BroughtBy"/>:
/// for the projects that don't, the packages they ask for that bring it in, as <c>id/version</c>.
/// </summary>
public sealed record AuditEntry(AuditedPackage Package, AuditFindings Findings, bool IsDirect, IReadOnlyList<string> BroughtBy)
{
    /// <summary>The worst known vulnerability's severity (0 low to 3 critical), or -1.</summary>
    public int Severity => Package.Vulnerabilities.Length == 0 ? -1 : Package.Vulnerabilities.Max(v => v.Severity);

    /// <summary>The projects that use it, by path.</summary>
    public IReadOnlyList<string> Projects { get; } = [.. Package.Uses.Select(u => u.Project).Distinct(StringComparer.OrdinalIgnoreCase)];
}

/// <summary>The dependency audit's findings (M82, ADR 0154), from what the build host read and the solution's licence rules.</summary>
public sealed class DependencyAudit
{
    private DependencyAudit(PackageAuditResult result, LicenseRules? licenses, IReadOnlyList<AuditEntry> entries) => (Result, Licenses, Entries) = (result, licenses, entries);

    public PackageAuditResult Result { get; }

    /// <summary>The solution's licence rules; null: licences aren't checked.</summary>
    public LicenseRules? Licenses { get; }

    /// <summary>Every package, worst first: by severity, then those with other findings, then by name and version.</summary>
    public IReadOnlyList<AuditEntry> Entries { get; }

    /// <param name="result">The build host's answer.</param>
    /// <param name="licenses">The licences allowed; null when the solution has no such rule.</param>
    public static DependencyAudit Create(PackageAuditResult result, LicenseRules? licenses = null)
    {
        var broughtBy = BroughtBy(result.Packages);
        var inconsistent = result.Packages.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entries = result.Packages.Select(package =>
        {
            // The SDK chooses the versions of the packages it adds, and a package that comes with another one follows that
            // one's versions: neither is outdated in a way a reference could change.
            var asked = package.Uses.Any(u => u.Kind is InstalledPackageKinds.Direct or InstalledPackageKinds.Global);
            var findings = AuditFindings.None;
            findings |= package.Vulnerabilities.Length > 0 ? AuditFindings.Vulnerable : 0;
            findings |= package.Deprecation is not null ? AuditFindings.Deprecated : 0;
            findings |= asked && package.Latest is { } latest && !latest.Equals(package.Version, StringComparison.OrdinalIgnoreCase) ? AuditFindings.Outdated : 0;
            findings |= inconsistent.Contains(package.Id) ? AuditFindings.Inconsistent : 0;
            findings |= licenses?.Allows(package) == false ? AuditFindings.License : 0;
            return new AuditEntry(package, findings, package.Uses.Any(u => u.Kind != PackageUse.Transitive), broughtBy.GetValueOrDefault(Key(package)) ?? []);
        });
        return new DependencyAudit(
            result,
            licenses,
            [.. entries
                .OrderByDescending(e => e.Severity)
                .ThenByDescending(e => e.Findings.HasFlag(AuditFindings.Deprecated))
                .ThenByDescending(e => e.Findings != AuditFindings.None)
                .ThenBy(e => e.Package.Id, StringComparer.OrdinalIgnoreCase)]);
    }

    public int Count(AuditFindings finding) => Entries.Count(e => e.Findings.HasFlag(finding));

    public static string Key(AuditedPackage package) => $"{package.Id}/{package.Version}";

    /// <summary>
    /// For each package, the ones a project asks for that lead to it where the project doesn't ask for it itself. Each
    /// project's framework is a graph of its own: the same package can come in by different ways.
    /// </summary>
    private static Dictionary<string, List<string>> BroughtBy(IReadOnlyList<AuditedPackage> packages)
    {
        var graphs = packages
            .SelectMany(p => p.Uses.Select(u => (Use: u, Package: p)))
            .GroupBy(p => (p.Use.Project, p.Use.Framework));
        var result = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var graph in graphs)
        {
            var members = graph.DistinctBy(p => Key(p.Package), StringComparer.OrdinalIgnoreCase).ToDictionary(p => Key(p.Package), StringComparer.OrdinalIgnoreCase);
            foreach (var (_, top) in members.Values.Where(p => p.Use.Kind != PackageUse.Transitive))
            {
                var topKey = Key(top);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { topKey };
                var stack = new Stack<string>([topKey]);
                while (stack.TryPop(out var key))
                {
                    foreach (var dependency in members[key].Package.Dependencies.Where(d => members.ContainsKey(d) && seen.Add(d)))
                    {
                        stack.Push(dependency);
                        if (members[dependency].Use.Kind == PackageUse.Transitive)
                        {
                            if (!result.TryGetValue(dependency, out var tops))
                            {
                                result[dependency] = tops = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                            }

                            tops.Add(topKey);
                        }
                    }
                }
            }
        }

        return result.ToDictionary(r => r.Key, r => r.Value.ToList(), StringComparer.OrdinalIgnoreCase);
    }
}
