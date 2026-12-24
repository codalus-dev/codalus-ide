using Codalus.Projects.Protocol;
using Codalus.Workbench.Settings;

namespace Codalus.Workbench.Packages;

/// <summary>
/// Which licences a solution's packages may have (M82): the allowed ones, as SPDX identifiers, and the packages accepted
/// one by one, because their licence is a file or a page that somebody has to read. An accepted package is
/// <c>id/version</c>, so a new version whose licence changed is asked about again, or <c>id</c> for every version.
/// </summary>
public sealed record LicenseRules(IReadOnlyCollection<string> Allowed, IReadOnlyCollection<string> AcceptedPackages)
{
    /// <summary>Kept in the solution's settings, so that the team has one list.</summary>
    public const string AllowedSetting = "nuget.allowedLicenses";

    public const string AcceptedPackagesSetting = "nuget.acceptedLicensePackages";

    /// <summary>The solution's rules, or null when it lists no licence: then nothing is checked.</summary>
    public static LicenseRules? From(SettingsService settings) =>
        settings.GetStrings(AllowedSetting) is { Count: > 0 } allowed ? new LicenseRules(allowed, settings.GetStrings(AcceptedPackagesSetting)) : null;

    public bool Allows(AuditedPackage package) =>
        (package.License.Expression is { } expression && LicenseExpression.IsAllowed(expression, Allowed))
        || AcceptedPackages.Contains(package.Id, StringComparer.OrdinalIgnoreCase)
        || AcceptedPackages.Contains(DependencyAudit.Key(package), StringComparer.OrdinalIgnoreCase);
}
