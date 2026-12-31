using Codalus.Projects.Protocol;
using Codalus.Workbench.Projects;

namespace Codalus.Workbench.Packages;

/// <summary>
/// NuGet packages and .NET tools of the open solution, through the build host (ADR 0012). Feeds are only contacted
/// from the host. <see cref="PackagesChanged"/> fires after an install or uninstall and after every restore, so
/// package views refresh.
/// </summary>
public sealed class PackageService
{
    public const string OfflineSetting = "nuget.offline";

    private static readonly TimeSpan s_networkTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan s_auditTimeout = TimeSpan.FromMinutes(10); // hundreds of packages, each asked of the feeds
    private static readonly TimeSpan s_toolTimeout = TimeSpan.FromMinutes(5);

    private readonly SolutionService _solutions;

    public PackageService(SolutionService solutions)
    {
        _solutions = solutions;
        solutions.RestoreStateChanged += (_, e) =>
        {
            if (e.State != "running")
            {
                PackagesChanged?.Invoke(this, EventArgs.Empty);
            }
        };

        // A project re-evaluated after an edit: what an earlier read saw (mid-evaluation) may be stale; only when its
        // packages or its restore changed, once for a burst (PackageChanges).
        var changes = new PackageChanges(() => PackagesChanged?.Invoke(this, EventArgs.Empty));
        solutions.ProjectChanged += (_, project) => changes.Observe(project);
        solutions.SolutionChanged += (_, _) => changes.Clear();
    }

    /// <summary>Only local sources (folders, the global packages folder) are used.</summary>
    public bool Offline { get; set; }

    /// <summary>Installed packages may have changed (an edit, or a restore finished). Raised on any thread.</summary>
    public event EventHandler? PackagesChanged;

    /// <summary>Package sources or mappings were saved.</summary>
    public event EventHandler? SourcesChanged;

    private static PackageJsonContext Json => PackageJsonContext.Default;

    public Task<PackageSearchResult> SearchAsync(string query, bool prerelease, int skip, int take, string? source, CancellationToken cancellationToken, bool refresh = false) =>
        _solutions.RequestAsync(PackageMethods.Search, new PackageSearchParams(query, prerelease, skip, take, source, Offline, refresh), Json.PackageSearchParams, Json.PackageSearchResult, cancellationToken, s_networkTimeout);

    /// <param name="targetFrameworks">A project's frameworks: each version says whether it supports them (M33).</param>
    /// <param name="verified">
    /// What a search said of the package's verified owner (a Browse row's <see cref="PackageSummary.Verified"/>, D39); null
    /// makes the host ask nuget.org for <see cref="PackageDetails.Verified"/>.
    /// </param>
    public Task<PackageDetails> DetailsAsync(string id, bool prerelease, string? version, string? source, CancellationToken cancellationToken, IReadOnlyList<string>? targetFrameworks = null, bool? verified = null) =>
        _solutions.RequestAsync(
            PackageMethods.Details,
            new PackageDetailsParams(id, prerelease, version, source, Offline, targetFrameworks is { Count: > 0 } ? [.. targetFrameworks] : null, verified),
            Json.PackageDetailsParams,
            Json.PackageDetails,
            cancellationToken,
            s_networkTimeout);

    public Task<PackageStatusResult> StatusAsync(IReadOnlyList<PackageStatusQuery> packages, bool prerelease, CancellationToken cancellationToken, bool refresh = false) =>
        _solutions.RequestAsync(PackageMethods.Status, new PackageStatusParams([.. packages], prerelease, Offline, refresh), Json.PackageStatusParams, Json.PackageStatusResult, cancellationToken, s_networkTimeout);

    /// <summary>Every restored package of the solution with its vulnerabilities, deprecation, newer versions and licence (M82).</summary>
    public Task<PackageAuditResult> AuditAsync(bool prerelease, CancellationToken cancellationToken, bool refresh = false) =>
        _solutions.RequestAsync(PackageMethods.Audit, new PackageAuditParams(prerelease, Offline, refresh), Json.PackageAuditParams, Json.PackageAuditResult, cancellationToken, s_auditTimeout);

    /// <summary>What would move audited packages to a safe or their latest version, for a preview; changes nothing (M82).</summary>
    public Task<PackageFixPlan> PlanFixesAsync(IReadOnlyList<PackageFixRequest> packages, bool prerelease, bool pinTransitive, CancellationToken cancellationToken) =>
        _solutions.RequestAsync(PackageMethods.PlanFixes, new PackageFixParams([.. packages], prerelease, pinTransitive, Offline), Json.PackageFixParams, Json.PackageFixPlan, cancellationToken, s_auditTimeout);

    /// <summary>
    /// A library's public API against a released version of its package, or a built assembly (M84). Builds the project,
    /// so it takes as long as that does; cancel it with the token.
    /// </summary>
    public Task<ApiComparisonResult> CompareApiAsync(string project, CancellationToken cancellationToken, string? version = null, string? assembly = null) =>
        _solutions.RequestAsync(PackageMethods.CompareApi, new ApiComparisonParams(project, version, assembly, Offline: Offline), Json.ApiComparisonParams, Json.ApiComparisonResult, cancellationToken, Timeout.InfiniteTimeSpan);

    /// <summary>Writes a plan's versions into the projects, or their <c>Directory.Packages.props</c>, and restores once. Returns the changed files.</summary>
    public async Task<IReadOnlyList<string>> ApplyFixesAsync(IReadOnlyList<PackageFix> fixes, CancellationToken cancellationToken)
    {
        var updated = new List<string>();
        try
        {
            foreach (var fix in fixes)
            {
                var edit = new PackageInstallParams([.. fix.Projects.Select(p => new PackageEditTarget(p.Project))], fix.Id, fix.To, Restore: false);
                updated.AddRange((await _solutions.RequestAsync(PackageMethods.Install, edit, Json.PackageInstallParams, Json.PackageEditResult, cancellationToken).ConfigureAwait(false)).UpdatedFiles);
            }
        }
        finally
        {
            // Also after a failure or a cancellation part of the way: the files that changed need their restore.
            if (updated.Count > 0)
            {
                PackagesChanged?.Invoke(this, EventArgs.Empty);
                await _solutions.RestoreAsync(null, CancellationToken.None).ConfigureAwait(false);
            }
        }

        return [.. updated.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Installed packages of one project, or of every loaded project when <paramref name="project"/> is null.</summary>
    public async Task<IReadOnlyList<ProjectPackages>> InstalledAsync(string? project, CancellationToken cancellationToken) =>
        (await _solutions.RequestAsync(PackageMethods.Installed, new InstalledPackagesParams(project), Json.InstalledPackagesParams, Json.InstalledPackagesResult, cancellationToken).ConfigureAwait(false)).Projects;

    /// <summary>Adds or updates a package reference in each project.</summary>
    public Task<IReadOnlyList<string>> InstallAsync(IReadOnlyList<PackageEditTarget> projects, string id, string version, bool versionOverride, CancellationToken cancellationToken) =>
        InstallAsync(projects, id, version, versionOverride, developmentDependency: false, cancellationToken);

    /// <summary>
    /// Adds or updates a package reference in each project. <paramref name="developmentDependency"/> gives a new reference
    /// <c>PrivateAssets="all"</c>, as <c>dotnet add package</c> does for an analyzer package.
    /// </summary>
    public async Task<IReadOnlyList<string>> InstallAsync(IReadOnlyList<PackageEditTarget> projects, string id, string version, bool versionOverride, bool developmentDependency, CancellationToken cancellationToken)
    {
        var result = await _solutions.RequestAsync(PackageMethods.Install, new PackageInstallParams([.. projects], id, version, versionOverride, DevelopmentDependency: developmentDependency), Json.PackageInstallParams, Json.PackageEditResult, cancellationToken).ConfigureAwait(false);
        PackagesChanged?.Invoke(this, EventArgs.Empty);
        return result.UpdatedFiles;
    }

    public async Task<IReadOnlyList<string>> UninstallAsync(IReadOnlyList<string> projects, string id, CancellationToken cancellationToken)
    {
        var result = await _solutions.RequestAsync(PackageMethods.Uninstall, new PackageUninstallParams([.. projects], id), Json.PackageUninstallParams, Json.PackageEditResult, cancellationToken).ConfigureAwait(false);
        PackagesChanged?.Invoke(this, EventArgs.Empty);
        return result.UpdatedFiles;
    }

    /// <summary>
    /// Signs in to a source through NuGet's credential providers, interactively (<see cref="SignInMessage"/> carries what
    /// they say, such as a device code). Waits up to 10 minutes for the user to finish in the browser.
    /// </summary>
    public async Task<PackageSignInResult> SignInAsync(string source, CancellationToken cancellationToken)
    {
        var result = await _solutions.RequestAsync(PackageMethods.SignIn, new PackageSignInParams(source), Json.PackageSignInParams, Json.PackageSignInResult, cancellationToken, TimeSpan.FromMinutes(10)).ConfigureAwait(false);
        if (result.SignedIn)
        {
            SourcesChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    /// <summary>A credential provider's message during <see cref="SignInAsync"/>. Raised on any thread.</summary>
    public event EventHandler<PackageSignInMessage>? SignInMessage
    {
        add => _solutions.PackageSignInMessage += value;
        remove => _solutions.PackageSignInMessage -= value;
    }

    /// <summary>Whether a source's error means it needs a sign-in (401, 403, or a provider asking for one).</summary>
    public static bool NeedsSignIn(string message) =>
        message.Contains("401", StringComparison.Ordinal) || message.Contains("403", StringComparison.Ordinal)
        || message.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase) || message.Contains("Forbidden", StringComparison.OrdinalIgnoreCase)
        || message.Contains("--interactive", StringComparison.Ordinal);

    public Task<PackageSourcesResult> SourcesAsync(CancellationToken cancellationToken) =>
        _solutions.RequestAsync(PackageMethods.Sources, new EmptyParams(), Json.EmptyParams, Json.PackageSourcesResult, cancellationToken);

    public async Task SetSourcesAsync(IReadOnlyList<PackageSourceInfo> sources, IReadOnlyList<PackageSourceMapping> mappings, CancellationToken cancellationToken)
    {
        await _solutions.RequestAsync(PackageMethods.SetSources, new SetPackageSourcesParams([.. sources], [.. mappings]), Json.SetPackageSourcesParams, Json.EmptyResult, cancellationToken).ConfigureAwait(false);
        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task<ToolsResult> ToolsAsync(CancellationToken cancellationToken) =>
        _solutions.RequestAsync(PackageMethods.Tools, new EmptyParams(), Json.EmptyParams, Json.ToolsResult, cancellationToken, s_toolTimeout);

    public Task<ToolCommandResult> RunToolCommandAsync(ToolCommandParams command, CancellationToken cancellationToken) =>
        _solutions.RequestAsync(PackageMethods.ToolCommand, command, Json.ToolCommandParams, Json.ToolCommandResult, cancellationToken, s_toolTimeout);
}

/// <summary>
/// The evaluations that change a project's packages (its package references or its restore), announced once for a burst:
/// once changes stop for 300 ms, and at least every 3 s while they keep coming. Every evaluation of a large solution's open
/// had each NuGet window read every project's packages again, 300 times for 300 projects (M56).
/// </summary>
internal sealed class PackageChanges(Action announce)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _keys = new(SolutionService.PathComparer);
    private readonly Lock _gate = new();
    private long _burstStarted; // the burst's first unannounced change (Stopwatch ticks), or 0 when none waits
    private long _lastChange;

    /// <summary>A project was evaluated: whether its packages changed, which announces them once the burst settles.</summary>
    public bool Observe(ProjectInfo project)
    {
        var key = project.Restored + "|" + string.Join(';', project.References.Where(r => r.Kind == ReferenceKinds.Package).Select(r => $"{r.Name}/{r.Version}/{r.TargetFramework}").Order(StringComparer.Ordinal)) + "|" + Graph(project);
        if (_keys.TryGetValue(project.Path, out var known) && known == key)
        {
            return false;
        }

        _keys[project.Path] = key;
        lock (_gate)
        {
            _lastChange = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_burstStarted != 0)
            {
                return true; // the burst's announcement is on its way
            }

            _burstStarted = _lastChange;
        }

        _ = AnnounceWhenQuietAsync();
        return true;
    }

    /// <summary>
    /// The restored graph as one number: a referenced project's packages change what this one gets, and from where, with
    /// its own references as they were.
    /// </summary>
    private static int Graph(ProjectInfo project)
    {
        var hash = new HashCode();
        foreach (var package in project.Packages)
        {
            hash.Add(package.TargetFramework, StringComparer.Ordinal);
            hash.Add(package.Name, StringComparer.Ordinal);
            hash.Add(package.Version, StringComparer.Ordinal);
            AddAll(package.Dependencies);
        }

        foreach (var referenced in project.ReferencedProjects)
        {
            hash.Add(referenced.TargetFramework, StringComparer.Ordinal);
            hash.Add(referenced.Path, StringComparer.Ordinal);
            AddAll(referenced.Dependencies);
        }

        return hash.ToHashCode();

        void AddAll(string[] names)
        {
            hash.Add(names.Length);
            foreach (var name in names)
            {
                hash.Add(name, StringComparer.Ordinal);
            }
        }
    }

    /// <summary>Forgets the projects (another solution): their first evaluations announce again.</summary>
    public void Clear() => _keys.Clear();

    private async Task AnnounceWhenQuietAsync()
    {
        while (true)
        {
            await Task.Delay(100).ConfigureAwait(false);
            lock (_gate)
            {
                if (System.Diagnostics.Stopwatch.GetElapsedTime(_lastChange) >= TimeSpan.FromMilliseconds(300)
                    || System.Diagnostics.Stopwatch.GetElapsedTime(_burstStarted) >= TimeSpan.FromSeconds(3))
                {
                    _burstStarted = 0;
                    break;
                }
            }
        }

        announce();
    }
}
