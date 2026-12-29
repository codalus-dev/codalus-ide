using Codalus.Projects.Protocol;

namespace Codalus.Projects.Host;

/// <summary>
/// The restore of a build for one target framework (a .NET MAUI app's Windows target, a publish, an archive). The
/// framework can't be a global property there: a restore hands its global properties to every project it reaches, so a
/// referenced library was restored for the app's framework instead of its own and the build then failed with NETSDK1005
/// (#920). Leaving it out, as <c>dotnet build -f</c> does, restores the app for all its frameworks, which needs the
/// workloads of those that aren't built (NETSDK1147). So a targets file, imported by multi-targeted projects only,
/// narrows those that have the framework to it, and every other project is restored for its own frameworks. A build also
/// keeps the frameworks a project was restored for before (<see cref="KeepsRestored"/>): the editor shows one of them,
/// often another than the one that runs (MAUI's first, Android), and without its packages every type of theirs was an
/// error after F5 (#962).
/// </summary>
internal static class FrameworkRestore
{
    private const string TargetFramework = "TargetFramework";

    /// <summary>The property the targets file reads the built framework from.</summary>
    private const string FrameworkProperty = "CodalusRestoreTargetFramework";

    /// <summary>The property that has the targets file keep the frameworks the project's assets file has.</summary>
    private const string KeepProperty = "CodalusRestoreKeepRestored";

    /// <summary>The property a multi-targeted project's outer evaluation imports a file from (Microsoft.Common.CrossTargeting.targets).</summary>
    private const string CustomAfterCrossTargeting = "CustomAfterMicrosoftCommonCrossTargetingTargets";

    private const string TargetsText = """
        <Project>
          <!-- Written by Codalus IDE's build host: a build for one framework restores a multi-targeted project for that framework, when it has it, and for those it was restored for before. -->
          <PropertyGroup Condition="'$(CodalusRestoreTargetFramework)' != ''">
            <_CodalusRestoreFrameworks>;$([System.Text.RegularExpressions.Regex]::Replace('$(TargetFrameworks)', '\s', ''));</_CodalusRestoreFrameworks>
          </PropertyGroup>
          <PropertyGroup Condition="'$(CodalusRestoreTargetFramework)' != '' and $(_CodalusRestoreFrameworks.Contains(';$(CodalusRestoreTargetFramework);'))">
            <_CodalusRestoreAssets>$(MSBuildProjectExtensionsPath)project.assets.json</_CodalusRestoreAssets>
            <!-- The frameworks NuGet wrote as the project names them: "originalTargetFrameworks":["net11.0","net11.0-android"] -->
            <_CodalusRestoredFrameworks Condition="'$(CodalusRestoreKeepRestored)' == 'true' and Exists('$(_CodalusRestoreAssets)')">$([System.Text.RegularExpressions.Regex]::Match($([System.IO.File]::ReadAllText('$(_CodalusRestoreAssets)')), '"originalTargetFrameworks":\s*\[[^\]]*\]').Value)</_CodalusRestoredFrameworks>
            <_CodalusRestoredFrameworks>$([System.Text.RegularExpressions.Regex]::Replace('$(_CodalusRestoredFrameworks)', '\s', ''))</_CodalusRestoredFrameworks>
            <!-- The project's list without the frameworks that aren't after the bar. -->
            <_CodalusRestoreFrameworks>$([System.Text.RegularExpressions.Regex]::Replace('$(_CodalusRestoreFrameworks)|"$(CodalusRestoreTargetFramework)"$(_CodalusRestoredFrameworks)', '(?i)(?&lt;=;)([^;|]+);(?!.*\|.*"\1")', ''))</_CodalusRestoreFrameworks>
            <!-- Unescaped: a function's result has its semicolons escaped, and the list would be one framework named "a;b", restored without its runtime identifiers. -->
            <TargetFrameworks>$([MSBuild]::Unescape($([System.Text.RegularExpressions.Regex]::Replace('$(_CodalusRestoreFrameworks)', '^;|;\|.*$', ''))))</TargetFrameworks>
          </PropertyGroup>
        </Project>
        """;

    private static readonly Lock s_writeGate = new();

    /// <summary>
    /// Whether the restore of <paramref name="target"/> with <paramref name="build"/> for one framework keeps the others the
    /// project was restored for. Not a publish's or an archive's: their runtime identifier and properties (Native AOT,
    /// self-contained) are for their framework, and the restore of another could fail with them.
    /// </summary>
    public static bool KeepsRestored(string target, IReadOnlyDictionary<string, string> build) =>
        target is BuildTargets.Build or BuildTargets.Rebuild && !build.ContainsKey("RuntimeIdentifier");

    /// <summary>Whether the restore of <paramref name="target"/> with <paramref name="build"/> can leave a project without a framework it had.</summary>
    public static bool DropsRestored(string target, IReadOnlyDictionary<string, string> build) =>
        target != BuildTargets.Clean && build.TryGetValue(TargetFramework, out var framework) && framework.Length > 0 && !KeepsRestored(target, build);

    /// <summary>The global properties to restore with, for a build of <paramref name="target"/> with <paramref name="build"/>.</summary>
    public static Dictionary<string, string> Properties(string target, IReadOnlyDictionary<string, string> build)
    {
        var restore = new Dictionary<string, string>(build, StringComparer.OrdinalIgnoreCase);
        // Without the targets file, the projects are restored for all their frameworks, as dotnet build -f does.
        if (restore.Remove(TargetFramework, out var framework) && framework.Length > 0 && WriteTargets() is { } targets)
        {
            restore[FrameworkProperty] = framework;
            restore[CustomAfterCrossTargeting] = targets;
            if (KeepsRestored(target, build))
            {
                restore[KeepProperty] = "true";
            }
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
