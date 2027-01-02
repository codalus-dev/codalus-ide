using System.Collections.Concurrent;
using Codalus.Projects.Protocol;
using NuGet.Configuration;
using NuGet.Frameworks;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Protocol.Model;
using NuGet.Versioning;
using NuGetSourceMapping = NuGet.Configuration.PackageSourceMapping;

namespace Codalus.Projects.Host.Packages;

/// <summary>
/// The dependency audit's questions to the sources (M82, ADR 0154). Known vulnerabilities come from where restore's own
/// audit reads them: the <c>auditSources</c> of the <c>NuGet.Config</c>, else every package source, by their vulnerability
/// database; and from each package's own metadata, as the package manager's badges do.
/// </summary>
internal sealed partial class NuGetClient
{
    public async Task<PackageAuditResult> AuditAsync(IReadOnlyList<PackageAudit.ProjectGraph> projects, PackageAuditParams parameters, CancellationToken cancellationToken)
    {
        var settings = LoadSettings();
        var folders = projects.SelectMany(p => p.PackageFolders).Append(SettingsUtility.GetGlobalPackagesFolder(settings)).Distinct(StringComparer.Ordinal).ToArray();
        using var cache = Cache(parameters.Refresh);
        var feed = new AuditFeed(this, settings, parameters.Offline, cache);
        await feed.LoadAdvisoriesAsync(cancellationToken).ConfigureAwait(false);

        var packages = projects.SelectMany(p => p.Packages).GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var results = new AuditedPackage[packages.Count][];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, packages.Count),
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
            async (index, token) =>
            {
                var id = packages[index].Key;
                var known = feed.Advisories(id);
                var published = await feed.PublishedAsync(id, token).ConfigureAwait(false);
                var versions = packages[index].GroupBy(p => NuGetVersion.Parse(p.Version)).OrderBy(g => g.Key);
                var audited = new List<AuditedPackage>();
                foreach (var version in versions)
                {
                    audited.Add(await DescribeAsync(id, version.Key, [.. version], published, known, folders, parameters.Prerelease).ConfigureAwait(false));
                }

                results[index] = [.. audited];
            }).ConfigureAwait(false);

        return new PackageAuditResult(
            [.. results.SelectMany(r => r)],
            [.. projects.Select(p => p.Project).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)],
            feed.AdvisorySources,
            feed.Errors);
    }

    private static async Task<AuditedPackage> DescribeAsync(
        string id,
        NuGetVersion version,
        IReadOnlyList<PackageAudit.GraphPackage> uses,
        IReadOnlyDictionary<NuGetVersion, IPackageSearchMetadata> published,
        List<PackageVulnerabilityInfo> known,
        IReadOnlyList<string> folders,
        bool prerelease)
    {
        var frameworks = FrameworkCompatibility.Parse([.. uses.Select(u => u.Use.Framework).Distinct(StringComparer.OrdinalIgnoreCase)]);
        var current = published.GetValueOrDefault(version);
        var vulnerabilities = Vulnerabilities(version, current, known);

        var newer = Newer(version, published, frameworks, prerelease);
        var safe = vulnerabilities.Length == 0 ? null : newer.FirstOrDefault(p => Vulnerabilities(p.Key, p.Value, known).Length == 0).Key;
        // A pinned version isn't outdated: the newest one is what the projects that ask for the package let it become (#1033).
        var asked = uses.Select(u => u.Use).Where(u => u.Kind is InstalledPackageKinds.Direct or InstalledPackageKinds.Global).ToList();
        var latest = newer.LastOrDefault(p => asked.Count == 0 || asked.Any(u => PackageRanges.Allows(u.Requested, p.Key))).Key ?? version;
        var deprecation = current is null ? null : await SafeDeprecationAsync(current).ConfigureAwait(false);
        var facts = PackageAudit.ReadFacts(folders, id, version.ToNormalizedString());
        return new AuditedPackage(
            uses[0].Id,
            version.ToNormalizedString(),
            [.. uses.Select(u => u.Use).Distinct()],
            latest.ToNormalizedString(),
            safe?.ToNormalizedString(),
            vulnerabilities,
            deprecation is null ? null : Wire(deprecation),
            facts?.License ?? new PackageLicense(
                current?.LicenseMetadata is { Type: NuGet.Packaging.LicenseType.Expression } expression ? expression.License : null,
                current?.LicenseMetadata is { Type: NuGet.Packaging.LicenseType.File } file ? file.License : null,
                current?.LicenseMetadata is null ? WebUrl(current?.LicenseUrl) : null),
            facts?.Authors ?? NullIfEmpty(current?.Authors),
            facts?.Description ?? NullIfEmpty(current?.Description),
            facts?.ProjectUrl ?? WebUrl(current?.ProjectUrl),
            facts?.RepositoryUrl,
            facts?.Sha512,
            [.. uses.SelectMany(u => u.Dependencies).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>
    /// The versions this one could become, lowest first: listed, for the frameworks that use it, and no prerelease unless
    /// it is one already or they were asked for.
    /// </summary>
    private static List<KeyValuePair<NuGetVersion, IPackageSearchMetadata>> Newer(
        NuGetVersion version, IReadOnlyDictionary<NuGetVersion, IPackageSearchMetadata> published, IReadOnlyList<NuGetFramework> frameworks, bool prerelease) =>
        [.. published
            .Where(p => p.Key > version && (prerelease || version.IsPrerelease || !p.Key.IsPrerelease)
                        && (frameworks.Count == 0 || FrameworkCompatibility.Supports(p.Value.DependencySets.Select(s => s.TargetFramework), frameworks) != false))
            .OrderBy(p => p.Key)];

    /// <summary>What the database and the package's own metadata say of a version, worst first, each advisory once.</summary>
    private static PackageVulnerability[] Vulnerabilities(NuGetVersion version, IPackageSearchMetadata? metadata, List<PackageVulnerabilityInfo> known) =>
        [.. known.Where(k => k.Versions.Satisfies(version)).Select(k => new PackageVulnerability((int)k.Severity, k.Url.AbsoluteUri))
            .Concat((metadata?.Vulnerabilities ?? []).Select(v => new PackageVulnerability(v.Severity, v.AdvisoryUrl.AbsoluteUri)))
            .GroupBy(v => v.AdvisoryUrl, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.MaxBy(v => v.Severity)!)
            .OrderByDescending(v => v.Severity).ThenBy(v => v.AdvisoryUrl, StringComparer.Ordinal)];

    /// <summary>The listed versions of a package in the sources restore may take it from, prereleases included.</summary>
    private async Task<IReadOnlyDictionary<NuGetVersion, IPackageSearchMetadata>> PublishedAsync(
        string id, IReadOnlyList<PackageSource> sources, NuGetSourceMapping mapping, SourceCacheContext cache, ConcurrentDictionary<string, string> errors, CancellationToken cancellationToken)
    {
        var published = new Dictionary<NuGetVersion, IPackageSearchMetadata>();
        var allowed = AllowedSources(mapping, sources, id);
        foreach (var source in sources.Where(s => allowed.Contains(s.Name, StringComparer.OrdinalIgnoreCase)))
        {
            try
            {
                if (await Repository(source).GetResourceAsync<PackageMetadataResource>(cancellationToken).ConfigureAwait(false) is not { } resource)
                {
                    continue;
                }

                foreach (var metadata in await resource.GetMetadataAsync(id, includePrerelease: true, includeUnlisted: false, cache, _logger, cancellationToken).ConfigureAwait(false))
                {
                    // The same version in two sources: the copy that says something of its health wins.
                    if (!published.TryGetValue(metadata.Identity.Version, out var other) || (other.Vulnerabilities?.Any() != true && metadata.Vulnerabilities?.Any() == true))
                    {
                        published[metadata.Identity.Version] = metadata;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.TryAdd(source.Name, Describe(ex));
            }
        }

        return published;
    }

    /// <summary>The known vulnerabilities by package id, and the names of the sources that publish them.</summary>
    private async Task<(IReadOnlyDictionary<string, List<PackageVulnerabilityInfo>> Advisories, string[] Sources)> AdvisoriesAsync(
        ISettings settings, IReadOnlyList<PackageSource> sources, bool offline, SourceCacheContext cache, ConcurrentDictionary<string, string> errors, CancellationToken cancellationToken)
    {
        var advisories = new Dictionary<string, List<PackageVulnerabilityInfo>>(StringComparer.OrdinalIgnoreCase);
        var answered = new List<string>();
        foreach (var source in offline ? [] : AuditSources(settings) is { Count: > 0 } audit ? audit : sources.Where(s => !s.IsLocal))
        {
            try
            {
                if (await Repository(source).GetResourceAsync<IVulnerabilityInfoResource>(cancellationToken).ConfigureAwait(false) is not { } resource)
                {
                    continue;
                }

                var result = await resource.GetVulnerabilityInfoAsync(cache, _logger, cancellationToken).ConfigureAwait(false);
                if (result.Exceptions is { } failed)
                {
                    errors.TryAdd(source.Name, Describe(failed.InnerExceptions.Count == 1 ? failed.InnerExceptions[0] : failed));
                }

                if (result.KnownVulnerabilities is not { } pages)
                {
                    continue;
                }

                answered.Add(source.Name);
                foreach (var (id, known) in pages.SelectMany(p => p))
                {
                    if (!advisories.TryGetValue(id, out var list))
                    {
                        advisories[id] = list = [];
                    }

                    list.AddRange(known);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.TryAdd(source.Name, Describe(ex));
            }
        }

        return (advisories, [.. answered]);
    }

    /// <summary>
    /// The <c>auditSources</c> of the <c>NuGet.Config</c>, which restore's audit asks in place of the package sources. Read
    /// from the section itself: NuGet's provider has no call for them in the version this compiles against.
    /// </summary>
    private static List<PackageSource> AuditSources(ISettings settings) =>
        [.. (settings.GetSection("auditSources")?.Items ?? []).OfType<AddItem>().Select(item => new PackageSource(item.Value, item.Key)
        {
            AllowInsecureConnections = item is SourceItem { AllowInsecureConnections: { } allow } && bool.TryParse(allow, out var insecure) && insecure,
        })];

    /// <summary>What one audit or plan learns from the sources: each package's versions are asked for once.</summary>
    private sealed class AuditFeed(NuGetClient client, ISettings settings, bool offline, SourceCacheContext cache)
    {
        private readonly IReadOnlyList<PackageSource> _sources = client.Sources(settings, null, offline);
        private readonly NuGetSourceMapping _mapping = NuGetSourceMapping.GetPackageSourceMapping(settings);
        private readonly ConcurrentDictionary<string, string> _errors = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyDictionary<NuGetVersion, IPackageSearchMetadata>>>> _published = new(StringComparer.OrdinalIgnoreCase);
        private IReadOnlyDictionary<string, List<PackageVulnerabilityInfo>> _advisories = new Dictionary<string, List<PackageVulnerabilityInfo>>();

        public string[] AdvisorySources { get; private set; } = [];

        public PackageSourceError[] Errors => [.. _errors.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase).Select(e => new PackageSourceError(e.Key, e.Value))];

        public async Task LoadAdvisoriesAsync(CancellationToken cancellationToken) =>
            (_advisories, AdvisorySources) = await client.AdvisoriesAsync(settings, _sources, offline, cache, _errors, cancellationToken).ConfigureAwait(false);

        public List<PackageVulnerabilityInfo> Advisories(string id) => _advisories.GetValueOrDefault(id) ?? [];

        public Task<IReadOnlyDictionary<NuGetVersion, IPackageSearchMetadata>> PublishedAsync(string id, CancellationToken cancellationToken) =>
            _published.GetOrAdd(id, key => new(() => client.PublishedAsync(key, _sources, _mapping, cache, _errors, cancellationToken))).Value;
    }

    private static PackageDeprecation Wire(PackageDeprecationMetadata deprecation) =>
        new(
            [.. deprecation.Reasons ?? []],
            NullIfEmpty(deprecation.Message),
            deprecation.AlternatePackage?.PackageId,
            deprecation.AlternatePackage?.Range?.PrettyPrint());
}
