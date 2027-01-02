using Codalus.Projects.Protocol;
using NuGet.Frameworks;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;

namespace Codalus.Projects.Host.Packages;

/// <summary>
/// What would fix an audited package (M82, ADR 0154): a new version of the reference that's there; for a package that
/// others bring in, the lowest version of one of those that brings in a safe one, else a reference of its own.
/// It estimates what NuGet would resolve from the packages' dependency ranges; the restore after the edit decides, and the
/// audit after that shows it.
/// </summary>
internal sealed partial class NuGetClient
{
    /// <summary>The packages looked at below one candidate, so a huge graph can't stall the plan.</summary>
    private const int MaxWalkedPackages = 400;

    private sealed record Change(string Id, NuGetVersion From, NuGetVersion To, string Kind, AuditedProject Project, string Resolves);

    public async Task<PackageFixPlan> PlanFixesAsync(IReadOnlyList<PackageAudit.ProjectGraph> projects, PackageFixParams parameters, CancellationToken cancellationToken)
    {
        using var cache = Cache(refresh: false);
        var feed = new AuditFeed(this, LoadSettings(), parameters.Offline, cache);
        await feed.LoadAdvisoriesAsync(cancellationToken).ConfigureAwait(false);
        var changes = new List<Change>();
        var blocked = new List<PackageFixBlock>();
        foreach (var request in parameters.Packages)
        {
            var version = NuGetVersion.Parse(request.Version);
            var before = changes.Count;
            string? reason = null;
            var fixedHere = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Referenced projects first: what they ask for reaches the projects that reference them, which then need no
            // change of their own.
            foreach (var project in projects
                .Where(p => request.Projects is null || request.Projects.Contains(p.Project.Project, StringComparer.OrdinalIgnoreCase))
                .OrderBy(p => p.References.Count))
            {
                var uses = project.Packages.Where(p => p.Id.Equals(request.Id, StringComparison.OrdinalIgnoreCase) && NuGetVersion.Parse(p.Version) == version).ToList();
                if (uses.Count == 0 || (uses.All(u => u.Use.Kind == PackageUse.Transitive) && project.References.Overlaps(fixedHere)))
                {
                    continue;
                }

                var planned = changes.Count;
                reason = await PlanAsync(feed, project, uses, version, request, parameters, changes, cancellationToken).ConfigureAwait(false) ?? reason;
                if (changes.Count > planned && project.Name is { } name)
                {
                    fixedHere.Add(name);
                }
            }

            // A project that gets the package through another project is fixed with that one.
            if (changes.Count == before && reason is not null)
            {
                blocked.Add(new PackageFixBlock(request.Id, request.Version, reason));
            }
        }

        // Two requests can want the same package at different versions, and projects should agree on one: the highest does
        // for all of them.
        var highest = changes.GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Max(c => c.To)!, StringComparer.OrdinalIgnoreCase);
        return new PackageFixPlan(
            [.. changes.GroupBy(c => (Id: c.Id.ToLowerInvariant(), c.Kind)).OrderBy(g => g.Key.Id, StringComparer.Ordinal).ThenBy(g => g.Key.Kind, StringComparer.Ordinal)
                .Select(g => new PackageFix(
                    g.First().Id,
                    highest[g.Key.Id].ToNormalizedString(),
                    g.Key.Kind,
                    [.. g.GroupBy(c => c.Project.Project, StringComparer.OrdinalIgnoreCase)
                        .Select(p => new PackageFixProject(p.Key, p.Min(c => c.From)!.ToNormalizedString(), p.First().Project.CentralPackagesFile ?? p.Key))
                        .OrderBy(p => p.Project, StringComparer.OrdinalIgnoreCase)],
                    [.. g.Select(c => c.Resolves).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)]))],
            [.. blocked],
            feed.Errors);
    }

    /// <summary>Adds one project's change, or says why there is none.</summary>
    private static async Task<string?> PlanAsync(
        AuditFeed feed, PackageAudit.ProjectGraph project, List<PackageAudit.GraphPackage> uses, NuGetVersion version, PackageFixRequest request, PackageFixParams parameters, List<Change> changes, CancellationToken cancellationToken)
    {
        var id = uses[0].Id;
        var resolves = $"{id}/{version.ToNormalizedString()}";
        var direct = uses.FirstOrDefault(u => u.Use.Kind != PackageUse.Transitive);
        if (direct?.Use.Kind == InstalledPackageKinds.Implicit)
        {
            return PackageFixBlocks.Sdk;
        }

        var known = feed.Advisories(id);
        var published = await feed.PublishedAsync(id, cancellationToken).ConfigureAwait(false);
        var newer = Newer(version, published, FrameworkCompatibility.Parse(uses.Select(u => u.Use.Framework).Distinct(StringComparer.OrdinalIgnoreCase)), parameters.Prerelease);
        bool Safe(NuGetVersion candidate) => Vulnerabilities(candidate, published.GetValueOrDefault(candidate), known).Length == 0;
        var target = request.Latest ? newer.LastOrDefault(p => direct is null || PackageRanges.Allows(direct.Use.Requested, p.Key)).Key : newer.FirstOrDefault(p => Safe(p.Key)).Key;
        if (direct is not null)
        {
            if (target is null)
            {
                return PackageFixBlocks.NoVersion;
            }

            changes.Add(new Change(id, version, target, PackageFixKinds.Update, project.Project, resolves));
            return null;
        }

        var parents = Parents(project, uses);
        if (parents.Count == 0)
        {
            return PackageFixBlocks.ProjectReference;
        }

        if (!parameters.PinTransitive)
        {
            Change? best = null;
            foreach (var parent in parents.Where(p => p.Use.Kind != InstalledPackageKinds.Implicit))
            {
                bool Fixes(NuGetVersion? brought) => brought is null
                    ? parents.Count == 1 // it no longer brings the package in, and nothing else does
                    : brought > version && (request.Latest ? target is not null && brought >= target : Safe(brought));
                var from = NuGetVersion.Parse(parent.Version);
                if (await LowestThatFixesAsync(feed, parent, from, id, Fixes, parameters.Prerelease, cancellationToken).ConfigureAwait(false) is { } to
                    && (best is null || to.Major - from.Major < best.To.Major - best.From.Major))
                {
                    best = new Change(parent.Id, from, to, PackageFixKinds.Update, project.Project, resolves);
                }
            }

            if (best is not null)
            {
                changes.Add(best);
                return null;
            }
        }

        if (target is null)
        {
            return PackageFixBlocks.NoVersion;
        }

        changes.Add(new Change(id, version, target, PackageFixKinds.Pin, project.Project, resolves));
        return null;
    }

    /// <summary>The packages the project itself asks for that bring in the used one, in each framework that has it.</summary>
    private static List<PackageAudit.GraphPackage> Parents(PackageAudit.ProjectGraph project, List<PackageAudit.GraphPackage> uses)
    {
        var parents = new List<PackageAudit.GraphPackage>();
        foreach (var use in uses)
        {
            var framework = project.Packages.Where(p => p.Use.Framework == use.Use.Framework).ToList();
            var bringing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { $"{use.Id}/{use.Version}" };
            for (var count = 0; count != bringing.Count;)
            {
                count = bringing.Count;
                bringing.UnionWith(framework.Where(p => p.Dependencies.Any(bringing.Contains)).Select(p => $"{p.Id}/{p.Version}"));
            }

            parents.AddRange(framework.Where(p => p.Use.Kind != PackageUse.Transitive && bringing.Contains($"{p.Id}/{p.Version}")));
        }

        return [.. parents.DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)];
    }

    private static async Task<NuGetVersion?> LowestThatFixesAsync(
        AuditFeed feed, PackageAudit.GraphPackage parent, NuGetVersion from, string id, Func<NuGetVersion?, bool> fixes, bool prerelease, CancellationToken cancellationToken)
    {
        var published = await feed.PublishedAsync(parent.Id, cancellationToken).ConfigureAwait(false);
        var frameworks = FrameworkCompatibility.Parse([parent.Use.Framework]);
        if (frameworks is not [var framework])
        {
            return null;
        }

        var known = feed.Advisories(parent.Id);
        var candidates = Newer(from, published, frameworks, prerelease).Where(p => Vulnerabilities(p.Key, p.Value, known).Length == 0).Select(p => p.Key).ToList();

        // When the newest version doesn't do it, an older one hardly will: most packages have none that does, and this
        // answers with one walk.
        if (candidates.Count == 0 || !fixes(await BroughtInAsync(feed, parent.Id, candidates[^1], id, framework, cancellationToken).ConfigureAwait(false)))
        {
            return null;
        }

        foreach (var candidate in candidates)
        {
            if (fixes(await BroughtInAsync(feed, parent.Id, candidate, id, framework, cancellationToken).ConfigureAwait(false)))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// The version of <paramref name="id"/> a package brings in: NuGet takes the lowest published version each range
    /// allows, and the highest of those when several packages ask. Null when it doesn't bring it in.
    /// </summary>
    private static async Task<NuGetVersion?> BroughtInAsync(AuditFeed feed, string package, NuGetVersion version, string id, NuGetFramework framework, CancellationToken cancellationToken)
    {
        NuGetVersion? brought = null;
        var seen = new Dictionary<string, NuGetVersion>(StringComparer.OrdinalIgnoreCase) { [package] = version };
        var queue = new Queue<(string Id, NuGetVersion Version)>([(package, version)]);
        for (var walked = 0; queue.TryDequeue(out var next) && walked < MaxWalkedPackages; walked++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var published = await feed.PublishedAsync(next.Id, cancellationToken).ConfigureAwait(false);
            if (published.GetValueOrDefault(next.Version) is not { } metadata)
            {
                continue; // unlisted, or in no source: what it brings in isn't known
            }

            foreach (var dependency in Nearest(metadata, framework)?.Packages ?? [])
            {
                var versions = await feed.PublishedAsync(dependency.Id, cancellationToken).ConfigureAwait(false);
                if ((versions.Keys.Where(dependency.VersionRange.Satisfies).Min() ?? dependency.VersionRange.MinVersion) is not { } resolved)
                {
                    continue;
                }

                if (dependency.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                {
                    brought = brought is null || resolved > brought ? resolved : brought;
                }
                else if (!seen.TryGetValue(dependency.Id, out var known) || resolved > known)
                {
                    seen[dependency.Id] = resolved;
                    queue.Enqueue((dependency.Id, resolved));
                }
            }
        }

        return brought;
    }

    private static NuGet.Packaging.PackageDependencyGroup? Nearest(IPackageSearchMetadata metadata, NuGetFramework framework) =>
        NuGetFrameworkUtility.GetNearest(metadata.DependencySets, framework, g => g.TargetFramework);
}
