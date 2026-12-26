namespace Codalus.Projects.Protocol;

/// <summary>
/// Compares a library's public API with a released version of its package, or with a built assembly (M84, ADR 0155).
/// Builds the project first, in <see cref="Configuration"/> (the solution's active one by default).
/// Without <see cref="BaselineVersion"/> and <see cref="BaselineAssembly"/>, the baseline is the one the project names
/// (<c>PackageValidationBaselineVersion</c>), else the latest stable version on its package sources.
/// </summary>
public sealed record ApiComparisonParams(string Project, string? BaselineVersion = null, string? BaselineAssembly = null, string? Configuration = null, bool Offline = false);

/// <summary>
/// What changed in each of the project's frameworks. With an <see cref="Error"/>
/// (<see cref="ApiComparisonErrors"/>) nothing was compared, and <see cref="Baseline"/> is what was looked for. <see cref="DroppedFrameworks"/> are the baseline's that no framework of the project serves
/// any more. <see cref="Output"/> is the build's, when it failed. <see cref="SuppressionFile"/> is where the project's accepted
/// changes are, or would be (package validation reads it after <c>dotnet pack</c>).
/// </summary>
public sealed record ApiComparisonResult(ApiBaseline Baseline, ApiFrameworkComparison[] Frameworks, string[] DroppedFrameworks, string? Error, string? Output = null, string? SuppressionFile = null);

/// <summary>What the project was compared with: a package version (<see cref="FromProject"/> when the project names it) or an assembly.</summary>
public sealed record ApiBaseline(string PackageId, string? Version, string? Assembly, bool FromProject);

/// <summary>
/// One framework of the project against the baseline's assembly it is compatible with, both by path.
/// <see cref="BaselinePackagePath"/> and <see cref="PackagePath"/> are the assemblies' in their packages
/// (<c>lib/net10.0/Contoso.dll</c>), as suppressions name them.
/// </summary>
public sealed record ApiFrameworkComparison(string Framework, string? BaselineFramework, string? BaselineAssembly, string? Assembly, ApiChange[] Changes, string? BaselinePackagePath = null, string? PackagePath = null);

/// <summary>
/// A type or member that differs. <see cref="Rule"/> is the SDK's diagnostic (<c>CP0002</c>), <see cref="Target"/> the
/// documentation id of the symbol (<c>M:Contoso.Order.Ship(System.String)</c>), <see cref="Kind"/> one of
/// <see cref="Added"/>, <see cref="Removed"/> and <see cref="Changed"/>.
/// </summary>
public sealed record ApiChange(string Rule, string Target, string Kind, bool Breaking)
{
    public const string Added = "added";
    public const string Removed = "removed";
    public const string Changed = "changed";
}

/// <summary>Why there's no comparison (<see cref="ApiComparisonResult.Error"/>).</summary>
public static class ApiComparisonErrors
{
    /// <summary>No source has a stable version of the package.</summary>
    public const string NotPublished = "notPublished";

    /// <summary>The version asked for isn't on any source.</summary>
    public const string VersionNotFound = "versionNotFound";

    /// <summary>The baseline package has no assembly that a framework of the project can be compared with.</summary>
    public const string NoAssembly = "noAssembly";

    public const string BuildFailed = "buildFailed";

    /// <summary>The solution's SDK has no API comparison (it came with .NET 8).</summary>
    public const string SdkTooOld = "sdkTooOld";
}
