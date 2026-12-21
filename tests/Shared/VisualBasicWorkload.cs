using System.Reflection;
using System.Runtime.CompilerServices;

namespace Codalus.Tests;

/// <summary>
/// Roslyn's Visual Basic for the C# language host the tests start from <c>src/</c>: the Visual Basic workload's folder
/// (ADR 0140), <c>Codalus.LanguageServices.VisualBasic</c>'s output, which the host isn't next to there. A test that
/// wants the host without it starts the host with <c>CODALUS_LSHOST_VB</c> naming a folder that isn't there.
/// </summary>
internal static class VisualBasicWorkload
{
    public const string EnvironmentVariable = "CODALUS_LSHOST_VB";

    /// <summary>The workload's folder in this build.</summary>
    public static string Folder { get; } = Path.Combine(
        Metadata("CodalusRepoRoot"), "src", "Codalus.LanguageServices.VisualBasic", "bin", Metadata("CodalusConfiguration"), RepoBuild.TargetFramework);

    [ModuleInitializer]
    internal static void Initialize()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(EnvironmentVariable)))
        {
            Environment.SetEnvironmentVariable(EnvironmentVariable, Folder);
        }
    }

    private static string Metadata(string key) =>
        typeof(VisualBasicWorkload).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;
}
