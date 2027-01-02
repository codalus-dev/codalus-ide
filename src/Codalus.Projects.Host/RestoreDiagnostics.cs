using Codalus.Projects.Protocol;

namespace Codalus.Projects.Host;

/// <summary>
/// NuGet's errors and warnings of one build, each once and under its own project. The restore of a solution reports them
/// for the solution file, and each project's build reports them again from its assets file (once per target framework):
/// four vulnerable packages were eight warnings in the Error List, half of them in a "project" named as the solution.
/// </summary>
internal sealed class RestoreDiagnostics
{
    private readonly HashSet<(string Severity, string Code, string File, string Message)> _seen = [];

    /// <summary>The diagnostic to report, under its project; null for one of NuGet's that was reported before.</summary>
    public BuildDiagnosticInfo? Filter(BuildDiagnosticInfo diagnostic)
    {
        if (diagnostic is not { Code: ['N', 'U', >= '0' and <= '9', ..] code, File: { } file })
        {
            return diagnostic;
        }

        lock (_seen)
        {
            if (!_seen.Add((diagnostic.Severity, code, OperatingSystem.IsLinux() ? file : file.ToUpperInvariant(), diagnostic.Message)))
            {
                return null;
            }
        }

        return IsSolution(diagnostic.Project) && IsProject(file) ? diagnostic with { Project = file } : diagnostic;
    }

    private static bool IsSolution(string? path) =>
        Path.GetExtension(path)?.ToUpperInvariant() is ".SLN" or ".SLNX" or ".SLNF" or ".METAPROJ";

    private static bool IsProject(string path) => Path.GetExtension(path).EndsWith("proj", StringComparison.OrdinalIgnoreCase);
}
