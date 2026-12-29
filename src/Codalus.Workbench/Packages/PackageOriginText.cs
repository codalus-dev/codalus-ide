using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Packages;

/// <summary>How a transitive package's origins read in Solution Explorer and the NuGet Package Manager.</summary>
public static class PackageOriginText
{
    /// <summary>The names, or the first and how many more past two; null when nothing the project references brings it in.</summary>
    public static string? Short(IReadOnlyList<PackageOrigin> origins) => origins switch
    {
        [] => null,
        [var one] => one.Name,
        [var one, var two] => $"{one.Name}, {two.Name}",
        [var first, ..] => Localizer.Format("packageOrigins.andMore", "{0} and {1} more", first.Name, origins.Count - 1),
    };

    /// <summary>Every origin after "from"; null when there's none.</summary>
    public static string? From(IReadOnlyList<PackageOrigin> origins) =>
        origins.Count == 0 ? null : Localizer.Format("packageOrigins.from", "from {0}", string.Join(", ", origins.Select(o => o.Name)));

    /// <summary>The package, its version and everything that brings it in.</summary>
    public static string Full(TransitivePackageOrigins package) =>
        string.Join('\n', new[] { $"{package.Name} {package.Version}", From(package.Origins) }.OfType<string>());
}
