namespace Codalus.Projects.Host;

/// <summary>
/// The restore of a build for one target framework (a .NET MAUI app's Windows target, a publish, an archive). The
/// framework can't be a global property there: a restore hands its global properties to every project it reaches, so a
/// referenced library was restored for the app's framework instead of its own and the build then failed with NETSDK1005
/// (#920). Leaving it out, as <c>dotnet build -f</c> does, restores the app for all its frameworks, which needs the
/// workloads of those that aren't built (NETSDK1147). So a targets file, imported by multi-targeted projects only,
/// narrows those that have the framework to it, and every other project is restored for its own frameworks.
/// </summary>
internal static class FrameworkRestore
{
    private const string TargetFramework = "TargetFramework";

    /// <summary>The property the targets file reads the built framework from.</summary>
    private const string FrameworkProperty = "CodalusRestoreTargetFramework";

    /// <summary>The property a multi-targeted project's outer evaluation imports a file from (Microsoft.Common.CrossTargeting.targets).</summary>
    private const string CustomAfterCrossTargeting = "CustomAfterMicrosoftCommonCrossTargetingTargets";

    private const string TargetsText = """
        <Project>
          <!-- Written by Codalus IDE's build host: a build for one framework restores a multi-targeted project for that framework, when it has it. -->
          <PropertyGroup Condition="'$(CodalusRestoreTargetFramework)' != ''">
            <_CodalusRestoreFrameworks>;$([System.Text.RegularExpressions.Regex]::Replace('$(TargetFrameworks)', '\s', ''));</_CodalusRestoreFrameworks>
            <TargetFrameworks Condition="$(_CodalusRestoreFrameworks.Contains(';$(CodalusRestoreTargetFramework);'))">$(CodalusRestoreTargetFramework)</TargetFrameworks>
          </PropertyGroup>
        </Project>
        """;

    private static readonly Lock s_writeGate = new();

    /// <summary>The global properties to restore with, for a build with <paramref name="build"/>.</summary>
    public static Dictionary<string, string> Properties(IReadOnlyDictionary<string, string> build)
    {
        var restore = new Dictionary<string, string>(build, StringComparer.OrdinalIgnoreCase);
        // Without the targets file, the projects are restored for all their frameworks, as dotnet build -f does.
        if (restore.Remove(TargetFramework, out var framework) && framework.Length > 0 && WriteTargets() is { } targets)
        {
            restore[FrameworkProperty] = framework;
            restore[CustomAfterCrossTargeting] = targets;
        }

        return restore;
    }

    private static string? WriteTargets()
    {
        var directory = Path.Combine(Path.GetTempPath(), "codalus-buildhost");
        var path = Path.Combine(directory, "Codalus.FrameworkRestore.targets");
        lock (s_writeGate)
        {
            try
            {
                if (!File.Exists(path) || File.ReadAllText(path) != TargetsText)
                {
                    Directory.CreateDirectory(directory);
                    File.WriteAllText(path, TargetsText);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return path;
    }
}
