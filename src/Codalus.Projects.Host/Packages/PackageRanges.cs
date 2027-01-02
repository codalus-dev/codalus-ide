using NuGet.Versioning;

namespace Codalus.Projects.Host.Packages;

/// <summary>
/// Version ranges with an upper end: a project that asks for <c>[1.7.0]</c> or <c>[1.0, 2.0)</c> doesn't want what's above
/// it (#1033). <c>1.7.0</c> and <c>1.*</c> have none, so they hold nothing back.
/// </summary>
internal static class PackageRanges
{
    /// <summary>The range <paramref name="requested"/> is, when it has an upper end.</summary>
    public static VersionRange? Capped(string? requested) =>
        VersionRange.TryParse(requested ?? string.Empty, out var range) && range.HasUpperBound ? range : null;

    public static bool Allows(string? requested, NuGetVersion version) => Capped(requested)?.Satisfies(version) != false;

    /// <summary>
    /// What to write for <paramref name="version"/> in place of <paramref name="requested"/>: a pinned version stays pinned,
    /// at the new one, and a range that has the new version keeps its upper end. Otherwise the version itself.
    /// </summary>
    public static string Replace(string? requested, string version)
    {
        if (!NuGetVersion.TryParse(version, out var parsed) || Capped(requested) is not { IsFloating: false } range)
        {
            return version;
        }

        if (range.HasLowerBound && range.MinVersion == range.MaxVersion)
        {
            return $"[{version}]";
        }

        return range.Satisfies(parsed) ? $"[{version}{requested![requested!.IndexOf(',', StringComparison.Ordinal)..].TrimEnd()}" : version;
    }
}
