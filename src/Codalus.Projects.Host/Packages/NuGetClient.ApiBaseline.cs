using System.Collections.Concurrent;
using NuGet.Configuration;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Versioning;
using NuGetSourceMapping = NuGet.Configuration.PackageSourceMapping;

namespace Codalus.Projects.Host.Packages;

/// <summary>The released package a library's public API is compared with (M84, ADR 0155), from the solution's own sources.</summary>
internal sealed partial class NuGetClient
{
    private static readonly string[] s_assemblyFolders = ["ref", "lib"];

    /// <summary>The newest stable version that the sources list, or null.</summary>
    public async Task<string?> LatestStableAsync(string id, bool offline, CancellationToken cancellationToken)
    {
        var settings = LoadSettings();
        using var cache = Cache(refresh: false);
        var published = await PublishedAsync(id, Sources(settings, null, offline), NuGetSourceMapping.GetPackageSourceMapping(settings), cache, new ConcurrentDictionary<string, string>(), cancellationToken).ConfigureAwait(false);
        return published.Keys.Where(v => !v.IsPrerelease).Max()?.ToNormalizedString();
    }

    /// <summary>
    /// The folder of a package version in the global packages folder, where the SDK's package validation looks for its
    /// baseline too; it's downloaded when it isn't there. Null when no source has it.
    /// </summary>
    public async Task<string?> PackageFolderAsync(string id, string version, bool offline, CancellationToken cancellationToken)
    {
        if (!NuGetVersion.TryParse(version, out var parsed))
        {
            return null;
        }

        var folder = new VersionFolderPathResolver(GlobalPackagesFolder()).GetInstallPath(id, parsed);
        if (!IsExtracted(folder) && !offline)
        {
            await InstallAsync([new Install(id, parsed.ToNormalizedString(), null)], _ => Task.CompletedTask, cancellationToken).ConfigureAwait(false);
        }

        return IsExtracted(folder) ? folder : null;
    }

    /// <summary>The mark NuGet writes last, so a folder without it is an extraction under way.</summary>
    private static bool IsExtracted(string folder) => File.Exists(Path.Combine(folder, ".nupkg.metadata"));

    /// <summary>
    /// The assembly of the package a project framework is compared with: what a project of that framework would compile
    /// against (<c>ref</c> before <c>lib</c>), with its framework's folder name. Null when it has none.
    /// </summary>
    public static (string Framework, string Path)? BaselineAssembly(string packageFolder, string framework, string assemblyName)
    {
        foreach (var kind in s_assemblyFolders)
        {
            var candidates = BaselineFrameworks(packageFolder, kind, assemblyName);
            if (candidates.Count > 0 && new FrameworkReducer().GetNearest(NuGetFramework.Parse(framework), candidates.Keys) is { } nearest)
            {
                var folder = candidates[nearest];
                return (Path.GetFileName(folder), Path.Combine(folder, assemblyName + ".dll"));
            }
        }

        return null;
    }

    /// <summary>The package's frameworks that none of the project's serves: who uses the package from them can't update.</summary>
    public static string[] DroppedFrameworks(string packageFolder, IReadOnlyList<string> projectFrameworks, string assemblyName)
    {
        var supported = projectFrameworks.Select(NuGetFramework.Parse).ToList();
        return [.. s_assemblyFolders
            .SelectMany(kind => BaselineFrameworks(packageFolder, kind, assemblyName))
            .Where(f => !supported.Any(s => DefaultCompatibilityProvider.Instance.IsCompatible(f.Key, s)))
            .Select(f => Path.GetFileName(f.Value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The folder <c>dotnet pack</c> puts a framework's assembly in: <c>net10.0-windows</c> goes into <c>net10.0-windows7.0</c>.</summary>
    public static string PackageFramework(string framework, string platformVersion)
    {
        var parsed = NuGetFramework.Parse(framework);
        return parsed.HasPlatform && parsed.PlatformVersion == new Version(0, 0, 0, 0) && platformVersion.Length > 0
            ? NuGetFramework.Parse(framework + platformVersion).GetShortFolderName()
            : parsed.GetShortFolderName();
    }

    private static Dictionary<NuGetFramework, string> BaselineFrameworks(string packageFolder, string kind, string assemblyName)
    {
        var result = new Dictionary<NuGetFramework, string>();
        var root = Path.Combine(packageFolder, kind);
        foreach (var folder in Directory.Exists(root) ? Directory.EnumerateDirectories(root) : [])
        {
            if (NuGetFramework.ParseFolder(Path.GetFileName(folder)) is { IsUnsupported: false } framework && File.Exists(Path.Combine(folder, assemblyName + ".dll")))
            {
                result.TryAdd(framework, folder);
            }
        }

        return result;
    }
}
