using Codalus.Projects.Host.Packages;
using Codalus.Projects.Protocol;
using Microsoft.Build.Exceptions;

namespace Codalus.Projects.Host;

/// <summary>The dependency audit (M82, ADR 0154): the solution's restored graphs, then what the sources say of them.</summary>
internal sealed partial class SolutionSession
{
    public async Task<PackageAuditResult> AuditPackagesAsync(PackageAuditParams parameters, CancellationToken cancellationToken)
    {
        RequireTrusted("Package management");
        return await NuGet.AuditAsync(await PackageGraphsAsync(cancellationToken).ConfigureAwait(false), parameters, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PackageFixPlan> PlanPackageFixesAsync(PackageFixParams parameters, CancellationToken cancellationToken)
    {
        RequireTrusted("Package management");
        return await NuGet.PlanFixesAsync(await PackageGraphsAsync(cancellationToken).ConfigureAwait(false), parameters, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<PackageAudit.ProjectGraph>> PackageGraphsAsync(CancellationToken cancellationToken)
    {
        var paths = ProjectPaths.Where(p => _evaluated.TryGetValue(p, out var e) && e.Info.State == ProjectStates.Loaded).ToList();
        var projects = new PackageAudit.ProjectGraph?[paths.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, paths.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2), CancellationToken = cancellationToken },
            async (index, _) =>
            {
                try
                {
                    using var evaluation = EvaluateForPackages(paths[index]);
                    projects[index] = PackageAudit.Read(evaluation);
                }
                catch (InvalidProjectFileException ex)
                {
                    await _events.LogAsync("warning", $"Could not read the packages of {paths[index]}: {ex.Message}").ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
        return [.. projects.OfType<PackageAudit.ProjectGraph>()];
    }
}
