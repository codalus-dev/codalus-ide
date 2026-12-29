namespace Codalus.Projects.Host;

/// <summary>
/// Which target framework of a referenced project fits a framework that uses it, by the names alone, as NuGet picks it for
/// the frameworks projects use: .NET, .NET Core, .NET Standard and .NET Framework, with their platforms. A name of another
/// kind (a portable or a custom framework) fits only itself.
/// </summary>
internal static class TargetFrameworkMatch
{
    private enum Family
    {
        Other,
        Core,
        Standard,
        Framework,
    }

    private sealed record Moniker(string Name, Family Family, Version Version, string Platform, Version? PlatformVersion);

    private static readonly Version s_zero = new(0, 0);

    /// <summary>Whether a project for <paramref name="framework"/> can use one for <paramref name="candidate"/>.</summary>
    public static bool IsCompatible(string framework, string candidate) => IsCompatible(Parse(framework), Parse(candidate));

    /// <summary>The one of <paramref name="candidates"/> that a project for <paramref name="framework"/> gets, or null when none fits.</summary>
    public static string? Nearest(string framework, IReadOnlyList<string> candidates)
    {
        var user = Parse(framework);
        return candidates.Select(Parse).Where(c => IsCompatible(user, c))
            .OrderByDescending(c => c.Family == user.Family)
            .ThenByDescending(c => c.Version)
            .ThenByDescending(c => c.Platform.Length > 0)
            .ThenByDescending(c => c.PlatformVersion ?? s_zero)
            .FirstOrDefault()?.Name;
    }

    /// <summary>
    /// The framework to open a project for that projects open for <paramref name="users"/> reference: the one most of them can
    /// use, then the one most of them get, then the first in the project's own order (which also stands without users).
    /// </summary>
    public static string ForUsers(IReadOnlyList<string> frameworks, IReadOnlyCollection<string> users)
    {
        if (frameworks.Count == 1 || users.Count == 0)
        {
            return frameworks[0];
        }

        var nearest = users.Select(u => Nearest(u, frameworks)).ToList();
        return frameworks
            .OrderByDescending(f => users.Count(u => IsCompatible(u, f)))
            .ThenByDescending(f => nearest.Count(n => string.Equals(n, f, StringComparison.OrdinalIgnoreCase)))
            .First(); // (a stable order: the first of equals)
    }

    private static bool IsCompatible(Moniker user, Moniker candidate)
    {
        if (string.Equals(user.Name, candidate.Name, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return (user.Family, candidate.Family) switch
        {
            (Family.Core, Family.Core) => candidate.Version <= user.Version
                && (candidate.Platform.Length == 0
                    || (candidate.Platform.Equals(user.Platform, StringComparison.OrdinalIgnoreCase)
                        && (candidate.PlatformVersion is null || user.PlatformVersion is null || candidate.PlatformVersion <= user.PlatformVersion))),
            (Family.Standard, Family.Standard) or (Family.Framework, Family.Framework) => candidate.Version <= user.Version,
            (Family.Core, Family.Standard) => candidate.Version <= (user.Version.Major >= 3 ? new Version(2, 1) : user.Version.Major == 2 ? new Version(2, 0) : new Version(1, 6)),
            (Family.Framework, Family.Standard) => candidate.Version <= StandardOf(user.Version),
            _ => false,
        };
    }

    /// <summary>The .NET Standard version a .NET Framework version implements.</summary>
    private static Version StandardOf(Version framework) =>
        framework >= new Version(4, 6, 1) ? new Version(2, 0)
        : framework >= new Version(4, 6) ? new Version(1, 3)
        : framework >= new Version(4, 5, 1) ? new Version(1, 2)
        : framework >= new Version(4, 5) ? new Version(1, 1)
        : s_zero;

    private static Moniker Parse(string name)
    {
        var dash = name.IndexOf('-', StringComparison.Ordinal);
        var framework = dash < 0 ? name : name[..dash];
        var platform = dash < 0 ? string.Empty : name[(dash + 1)..];
        var letters = platform.TakeWhile(c => !char.IsAsciiDigit(c)).Count();
        var platformVersion = letters < platform.Length ? VersionOf(platform[letters..]) : null;
        platform = platform[..letters];
        foreach (var (prefix, family) in new[] { ("netcoreapp", Family.Core), ("netstandard", Family.Standard), ("net", Family.Framework) })
        {
            if (!framework.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || VersionOf(framework[prefix.Length..]) is not { } version)
            {
                continue;
            }

            // net5.0 and later are .NET; net48, net472 and net4.7.2 are .NET Framework.
            return new Moniker(name, family == Family.Framework && version.Major >= 5 ? Family.Core : family, version, platform, platformVersion);
        }

        return new Moniker(name, Family.Other, s_zero, platform, platformVersion);
    }

    /// <summary>The version of <c>10.0</c> or, without dots, of <c>472</c> (a digit for each part); null for anything else.</summary>
    private static Version? VersionOf(string text)
    {
        if (text.Length == 0 || !text.All(c => char.IsAsciiDigit(c) || c == '.'))
        {
            return null;
        }

        var parts = text.Contains('.', StringComparison.Ordinal) ? text.Split('.') : [.. text.Select(c => c.ToString())];
        return Version.TryParse(string.Join('.', parts.Length == 1 ? [parts[0], "0"] : parts), out var version) ? version : null;
    }
}
