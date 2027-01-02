using System.Text.Json.Serialization;

namespace Codalus.Projects.Protocol;

/// <summary>
/// NuGet package management on the build host connection (ADR 0012, docs/project-protocol.md). Every request needs an
/// open, trusted solution; network access happens in the host. <c>offline</c> limits a request to local sources (folders
/// and the global packages folder).
/// </summary>
public static class PackageMethods
{
    public const string Search = "packages/search";
    public const string Details = "packages/details";
    public const string Installed = "packages/installed";
    public const string Status = "packages/status";
    public const string Install = "packages/install";
    public const string Uninstall = "packages/uninstall";
    public const string Sources = "packages/sources";
    public const string SetSources = "packages/setSources";
    public const string SignIn = "packages/signIn";

    /// <summary>Host → shell during <see cref="SignIn"/>: what the credential provider says (a device code to enter).</summary>
    public const string SignInMessage = "packages/signInMessage";

    /// <summary>Every package of the solution, transitive ones too, with what is known of each version (M82, ADR 0154).</summary>
    public const string Audit = "packages/audit";

    /// <summary>What would fix audited packages: which references change, to which versions (M82). Changes nothing.</summary>
    public const string PlanFixes = "packages/planFixes";

    /// <summary>A library's public API against a released version of its package, or a built assembly (M84, ADR 0155).</summary>
    public const string CompareApi = "packages/compareApi";

    public const string Tools = "tools/list";
    public const string ToolCommand = "tools/run";
}

// ------------------------------------------------------------------ search

/// <summary>
/// Searches every enabled source (or only <see cref="Source"/>, by name). Pages are per source: <see cref="Skip"/> and
/// <see cref="Take"/> apply to each, and results are merged by id (the highest version wins).
/// </summary>
public sealed record PackageSearchParams(string Query, bool Prerelease, int Skip, int Take, string? Source = null, bool Offline = false, bool Refresh = false);

/// <summary><see cref="Errors"/> lists sources that failed (unreachable, unauthorized); the others still answer.</summary>
public sealed record PackageSearchResult(PackageSummary[] Packages, bool HasMore, PackageSourceError[] Errors);

/// <summary>
/// A search hit. <see cref="VulnerabilitySeverity"/> is the highest advisory severity of <see cref="Version"/> (0 low,
/// 1 moderate, 2 high, 3 critical) or -1 when none is known. <see cref="Verified"/> (D39): nuget.org reserved the ID's
/// prefix for one of the package's owners (its search's <c>verified</c>), set only for a result from
/// https://api.nuget.org that can be nobody else's copy: nuget.org was searched by itself, or package source mapping maps
/// the ID to it alone. Another feed's <c>verified</c> (a mirror, an upstream, a private feed) never counts.
/// </summary>
public sealed record PackageSummary(
    string Id,
    string Version,
    string? Description,
    string? Authors,
    string? IconUrl,
    long? Downloads,
    bool Deprecated,
    int VulnerabilitySeverity,
    string Source,
    bool Verified = false);

public sealed record PackageSourceError(string Source, string Message);

// ------------------------------------------------------------------ sign-in

/// <summary>
/// Signs in to a source (by name) through NuGet's credential providers, interactively: a provider may show a device
/// code through <see cref="PackageMethods.SignInMessage"/>. Afterwards the source answers this session's requests.
/// </summary>
public sealed record PackageSignInParams(string Source);

public sealed record PackageSignInResult(bool SignedIn, string Message);

public sealed record PackageSignInMessage(string Source, string Message);

// ------------------------------------------------------------------ details

/// <summary>
/// Details of one version (<see cref="Version"/>, or the latest one), and every version for the picker. With
/// <see cref="TargetFrameworks"/> (a project's, M33), each version says whether it supports them, and without a
/// <see cref="Version"/> the details are of the newest version that does. <see cref="Verified"/> is what a search
/// already said (<see cref="PackageSummary.Verified"/> of the Browse row); null makes the host ask nuget.org itself
/// (one <c>packageid:</c> search beside the details), for <see cref="PackageDetails.Verified"/>.
/// </summary>
public sealed record PackageDetailsParams(string Id, bool Prerelease, string? Version = null, string? Source = null, bool Offline = false, string[]? TargetFrameworks = null, bool? Verified = null);

/// <summary>
/// One version's details. <see cref="Verified"/> (D39): <see cref="Source"/> is https://api.nuget.org, the details can be
/// nobody else's copy (as for <see cref="PackageSummary.Verified"/>) and nuget.org says the ID's prefix is reserved.
/// </summary>
public sealed record PackageDetails(
    string Id,
    string Version,
    PackageVersionInfo[] Versions,
    string? Title,
    string? Description,
    string? Authors,
    string? LicenseExpression,
    string? LicenseUrl,
    string? ProjectUrl,
    string? Readme,
    bool RequireLicenseAcceptance,
    string? Published,
    long? Downloads,
    string? Tags,
    PackageDependencyGroup[] DependencyGroups,
    PackageDeprecation? Deprecation,
    PackageVulnerability[] Vulnerabilities,
    string Source,
    bool Verified = false);

/// <summary>
/// A version for the version picker, newest first. <see cref="Compatible"/> says whether it supports every framework of
/// <see cref="PackageDetailsParams.TargetFrameworks"/>, from its dependency groups (null: not asked, or the package
/// lists no frameworks).
/// </summary>
public sealed record PackageVersionInfo(string Version, long? Downloads, bool Deprecated, int VulnerabilitySeverity, bool? Compatible = null);

/// <summary>Dependencies for one target framework (short folder name, e.g. <c>net8.0</c>; <c>any</c> for none).</summary>
public sealed record PackageDependencyGroup(string TargetFramework, PackageDependency[] Dependencies);

public sealed record PackageDependency(string Id, string Range);

/// <summary><see cref="Reasons"/>: <c>Legacy</c>, <c>CriticalBugs</c>, <c>Other</c>.</summary>
public sealed record PackageDeprecation(string[] Reasons, string? Message, string? AlternateId, string? AlternateRange);

public sealed record PackageVulnerability(int Severity, string AdvisoryUrl);

// ------------------------------------------------------------------ installed packages

/// <summary>The packages of one project, or (<see cref="Project"/> null) of every loaded project.</summary>
public sealed record InstalledPackagesParams(string? Project);

public sealed record InstalledPackagesResult(ProjectPackages[] Projects);

/// <summary>
/// A project's packages, from its evaluation and its assets file. <see cref="CentralPackagesFile"/> is the
/// <c>Directory.Packages.props</c> in use when the project manages versions centrally.
/// </summary>
public sealed record ProjectPackages(
    string Project,
    string Name,
    string[] TargetFrameworks,
    bool CentralPackageManagement,
    string? CentralPackagesFile,
    bool Restored,
    InstalledPackage[] Packages,
    TransitivePackage[] Transitive);

public static class InstalledPackageKinds
{
    /// <summary>A <c>PackageReference</c> the user can edit (in the project or an imported file of the repository).</summary>
    public const string Direct = "direct";

    /// <summary>A <c>GlobalPackageReference</c> from <c>Directory.Packages.props</c>.</summary>
    public const string Global = "global";

    /// <summary>Added by the SDK (<c>IsImplicitlyDefined</c>).</summary>
    public const string Implicit = "implicit";
}

/// <summary>
/// A top-level package. <see cref="Requested"/> is the version or range asked for (from the item, its
/// <c>VersionOverride</c>, or the central <c>PackageVersion</c>); <see cref="Resolved"/> the restored version.
/// <see cref="Frameworks"/> lists the target frameworks that reference it (all of them when not conditional).
/// <see cref="DefinedIn"/> is the file that declares it.
/// </summary>
public sealed record InstalledPackage(
    string Id,
    string? Requested,
    string? Resolved,
    string[] Frameworks,
    string Kind,
    string? VersionOverride,
    string? CentralVersion,
    string? DefinedIn);

public sealed record TransitivePackage(string Id, string Resolved, string[] Frameworks);

// ------------------------------------------------------------------ status (updates, badges)

/// <summary>The latest version of each package, and what is known about <see cref="PackageStatusQuery.Version"/>.</summary>
public sealed record PackageStatusParams(PackageStatusQuery[] Packages, bool Prerelease, bool Offline = false, bool Refresh = false);

/// <summary>
/// <see cref="Ranges"/> are the version ranges the projects ask for (<c>[1.7.0]</c>, <c>[1.0, 2.0)</c>), as they wrote them:
/// the answer says what each one lets the package become.
/// </summary>
public sealed record PackageStatusQuery(string Id, string? Version, string[]? Ranges = null);

public sealed record PackageStatusResult(PackageStatus[] Packages, PackageSourceError[] Errors);

/// <summary>
/// <see cref="Latest"/> is null when no source has the package. <see cref="Ranges"/> has the asked-for ranges that don't let
/// every newer version in.
/// </summary>
public sealed record PackageStatus(string Id, string? Latest, bool Deprecated, int VulnerabilitySeverity, string? IconUrl, PackageRangeStatus[]? Ranges = null)
{
    /// <summary>The newest version a project that asks for <paramref name="requested"/> can be updated to.</summary>
    public string? LatestFor(string? requested) =>
        Ranges?.FirstOrDefault(r => r.Range == requested?.Trim()) is { } range ? range.Latest : Latest;
}

/// <summary>A range with an upper end, and the newest version in it (null: none).</summary>
public sealed record PackageRangeStatus(string Range, string? Latest);

// ------------------------------------------------------------------ audit (M82)

/// <summary><see cref="Refresh"/> asks the sources again instead of NuGet's HTTP cache.</summary>
public sealed record PackageAuditParams(bool Prerelease, bool Offline = false, bool Refresh = false);

/// <summary>
/// The solution's restored packages, one entry per id and version, and its loaded projects.
/// <see cref="AdvisorySources"/> names the sources that publish known vulnerabilities and answered; when it is empty,
/// a package without vulnerabilities is one nobody was asked about.
/// </summary>
public sealed record PackageAuditResult(AuditedPackage[] Packages, AuditedProject[] Projects, string[] AdvisorySources, PackageSourceError[] Errors);

/// <summary>
/// A project that isn't <see cref="Restored"/> has no packages in the audit: its graph isn't known. Neither has one with
/// <see cref="PackagesConfig"/>, whose restore writes no graph. <see cref="Missing"/> has the packages it asks for that its
/// restore didn't get (no source has them, or they were added since), so neither they nor what they bring in are here.
/// </summary>
public sealed record AuditedProject(string Project, string Name, bool Restored, bool CentralPackageManagement, string? CentralPackagesFile, bool PackagesConfig = false)
{
    public string[] Missing { get; init; } = [];
}

/// <summary>
/// One version of a package. <see cref="Latest"/> is the newest version that supports the frameworks that use it, and
/// <see cref="SafeVersion"/> the lowest newer one without a known vulnerability (null when this one has none, or there is
/// no such version). <see cref="Dependencies"/> are the packages it brings in, as <c>id/version</c>.
/// <see cref="Sha512"/> is the package file's hash in hexadecimal, as the bill of materials writes it.
/// </summary>
public sealed record AuditedPackage(
    string Id,
    string Version,
    PackageUse[] Uses,
    string? Latest,
    string? SafeVersion,
    PackageVulnerability[] Vulnerabilities,
    PackageDeprecation? Deprecation,
    PackageLicense License,
    string? Authors,
    string? Description,
    string? ProjectUrl,
    string? RepositoryUrl,
    string? Sha512,
    string[] Dependencies);

/// <summary>
/// A project's use of a package in one target framework. <see cref="Kind"/> is one of
/// <see cref="InstalledPackageKinds"/> or <see cref="Transitive"/>.
/// </summary>
public sealed record PackageUse(string Project, string Framework, string Kind, string? Requested)
{
    public const string Transitive = "transitive";
}

/// <summary>An SPDX expression, the path of a file in the package, or only a link; all null when the package names no licence.</summary>
public sealed record PackageLicense(string? Expression, string? File, string? Url);

/// <summary>
/// Asks what would move each package to its safe or its latest version. With <see cref="PinTransitive"/> a package that
/// another one brings in is always asked for directly; without it, the package that brings it in is updated when one of
/// its versions does the job.
/// </summary>
public sealed record PackageFixParams(PackageFixRequest[] Packages, bool Prerelease, bool PinTransitive = false, bool Offline = false);

/// <summary>One audited version, in every project that uses it or only in <see cref="Projects"/>.</summary>
public sealed record PackageFixRequest(string Id, string Version, bool Latest, string[]? Projects = null);

/// <summary><see cref="Fixes"/> has one entry per package and kind of change, by id.</summary>
public sealed record PackageFixPlan(PackageFix[] Fixes, PackageFixBlock[] Blocked, PackageSourceError[] Errors);

/// <summary>
/// One change: <see cref="Id"/> to <see cref="To"/> in each project. <see cref="Resolves"/> lists the requested packages
/// it moves, as <c>id/version</c>.
/// </summary>
public sealed record PackageFix(string Id, string To, string Kind, PackageFixProject[] Projects, string[] Resolves);

/// <summary><see cref="From"/> is the version restored now; <see cref="File"/> the file the version is written to.</summary>
public sealed record PackageFixProject(string Project, string From, string File);

public static class PackageFixKinds
{
    /// <summary>A reference that's there gets a new version.</summary>
    public const string Update = "update";

    /// <summary>A package that others bring in gets a reference of its own.</summary>
    public const string Pin = "pin";
}

/// <summary>A requested package that no change of a reference moves, and why.</summary>
public sealed record PackageFixBlock(string Id, string Version, string Reason);

public static class PackageFixBlocks
{
    /// <summary>No newer version is safe and supports the projects' frameworks.</summary>
    public const string NoVersion = "noVersion";

    /// <summary>The SDK adds the package, at the version it chooses.</summary>
    public const string Sdk = "sdk";

    /// <summary>It comes with a referenced project that isn't among the requested ones.</summary>
    public const string ProjectReference = "projectReference";
}

// ------------------------------------------------------------------ edits

/// <summary>
/// Installs or updates <see cref="Id"/> at <see cref="Version"/> in each target project (all its frameworks, or only
/// <see cref="PackageEditTarget.Framework"/>). Under Central Package Management the version goes into the central
/// <c>PackageVersion</c>, or with <see cref="VersionOverride"/> into the project's <c>VersionOverride</c>. A restore
/// of the edited projects follows when <see cref="Restore"/> is true.
/// </summary>
public sealed record PackageInstallParams(PackageEditTarget[] Projects, string Id, string Version, bool VersionOverride = false, bool Restore = true, bool DevelopmentDependency = false);

public sealed record PackageEditTarget(string Project, string? Framework = null);

/// <summary>Removes the package's references from each project (and, under CPM, its central version once no project uses it).</summary>
public sealed record PackageUninstallParams(string[] Projects, string Id, bool Restore = true);

/// <summary>The project and props files that changed.</summary>
public sealed record PackageEditResult(string[] UpdatedFiles);

// ------------------------------------------------------------------ sources

/// <summary>
/// The effective package sources (in priority order), package source mapping, the config files they come from (most
/// specific first) and the global packages folder.
/// </summary>
public sealed record PackageSourcesResult(PackageSourceInfo[] Sources, PackageSourceMapping[] Mappings, string[] ConfigFiles, string GlobalPackagesFolder);

/// <summary><see cref="ConfigFile"/> is the file that defines the source; machine-wide sources are read-only.</summary>
public sealed record PackageSourceInfo(string Name, string Url, bool Enabled, bool IsMachineWide = false, string? ConfigFile = null);

public sealed record PackageSourceMapping(string Source, string[] Patterns);

/// <summary>Replaces the sources and mappings (NuGet writes each to the config file that defines it; new ones go to the first writable file).</summary>
public sealed record SetPackageSourcesParams(PackageSourceInfo[] Sources, PackageSourceMapping[] Mappings);

// ------------------------------------------------------------------ .NET tools

/// <summary>Local tools from the nearest <c>.config/dotnet-tools.json</c> (null when there is none) and global tools.</summary>
public sealed record ToolsResult(string? Manifest, DotnetToolInfo[] Local, DotnetToolInfo[] Global);

public sealed record DotnetToolInfo(string Id, string Version, string[] Commands);

public static class ToolActions
{
    public const string Install = "install";
    public const string Update = "update";
    public const string Uninstall = "uninstall";
    public const string Restore = "restore";

    /// <summary>Creates the manifest (<c>dotnet new tool-manifest</c>).</summary>
    public const string CreateManifest = "createManifest";
}

/// <summary>Runs <c>dotnet tool &lt;action&gt;</c> (local tools in the solution folder, or global ones).</summary>
public sealed record ToolCommandParams(string Action, string? Id = null, string? Version = null, bool Global = false);

public sealed record ToolCommandResult(bool Succeeded, string Output);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(EmptyParams))]
[JsonSerializable(typeof(PackageSearchParams))]
[JsonSerializable(typeof(PackageSearchResult))]
[JsonSerializable(typeof(PackageDetailsParams))]
[JsonSerializable(typeof(PackageDetails))]
[JsonSerializable(typeof(InstalledPackagesParams))]
[JsonSerializable(typeof(InstalledPackagesResult))]
[JsonSerializable(typeof(PackageStatusParams))]
[JsonSerializable(typeof(PackageStatusResult))]
[JsonSerializable(typeof(PackageAuditParams))]
[JsonSerializable(typeof(PackageAuditResult))]
[JsonSerializable(typeof(PackageFixParams))]
[JsonSerializable(typeof(PackageFixPlan))]
[JsonSerializable(typeof(ApiComparisonParams))]
[JsonSerializable(typeof(ApiComparisonResult))]
[JsonSerializable(typeof(PackageInstallParams))]
[JsonSerializable(typeof(PackageUninstallParams))]
[JsonSerializable(typeof(PackageEditResult))]
[JsonSerializable(typeof(PackageSourcesResult))]
[JsonSerializable(typeof(SetPackageSourcesParams))]
[JsonSerializable(typeof(EmptyResult))]
[JsonSerializable(typeof(ToolsResult))]
[JsonSerializable(typeof(ToolCommandParams))]
[JsonSerializable(typeof(ToolCommandResult))]
[JsonSerializable(typeof(PackageSignInParams))]
[JsonSerializable(typeof(PackageSignInResult))]
[JsonSerializable(typeof(PackageSignInMessage))]
public sealed partial class PackageJsonContext : JsonSerializerContext;
