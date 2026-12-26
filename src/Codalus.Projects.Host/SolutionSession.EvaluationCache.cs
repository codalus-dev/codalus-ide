using System.Diagnostics;
using Codalus.Projects.Protocol;
using Microsoft.Build.Evaluation.Context;

namespace Codalus.Projects.Host;

/// <summary>
/// A solution opened again shows its projects as they were evaluated last, then evaluates them (ADR 0147,
/// <see cref="EvaluationCache"/>).
/// </summary>
internal sealed partial class SolutionSession
{
    /// <summary>
    /// The projects shown from the evaluation cache whose check hasn't ended: a design-time batch gives them what the
    /// design-time build cache has and builds nothing (locked on itself, with <see cref="_givenAsKept"/>).
    /// </summary>
    private readonly HashSet<string> _keptDesignTime = new(s_pathComparer);

    /// <summary>Those of <see cref="_keptDesignTime"/> whose compiler inputs came from the design-time build cache meanwhile.</summary>
    private readonly HashSet<string> _givenAsKept = new(s_pathComparer);

    private bool _evaluationCacheUnwritable;

    private string EvaluationCacheIdentity => EvaluationCache.Identity(SdkPath);

    private string EvaluationCacheDirectory(SolutionConfigurationInfo active) => EvaluationCache.Directory(SolutionStateLayout.Directory(Path, IsFolder), active.Name);

    /// <summary>
    /// Shows <paramref name="projects"/> as the evaluation cache kept them, under <see cref="_evaluationLock"/>, before
    /// they are evaluated: each project whose entry stands (<see cref="EvaluationCache.TryRead"/>) is reported as
    /// evaluated. True when that is every project (those that need no MSBuild, unloaded or read from their XML, are read
    /// here): the solution is then loaded as far as the shell is concerned, the design-time build cache gives the compiler
    /// inputs it has for them, and the evaluation that follows is the check, whose progress says so and which reports and
    /// builds only what differs. With fewer, the projects it has are shown and the load goes on as without a cache.
    /// </summary>
    private async Task<bool> ShowKeptEvaluationsAsync(IReadOnlyList<string> projects, CancellationToken cancellationToken)
    {
        lock (_keptDesignTime)
        {
            _keptDesignTime.Clear();
            _givenAsKept.Clear();
        }

        if (!EvaluationCache.Enabled || projects.Count == 0)
        {
            return false;
        }

        var active = Active;
        var directory = EvaluationCacheDirectory(active);
        if (!Directory.Exists(directory))
        {
            return false;
        }

        var started = Stopwatch.GetTimestamp();
        var identity = EvaluationCacheIdentity;
        var stamps = new StampMemo();
        var solutionProjects = SolutionProjectsByPath();
        var context = EvaluationContext.Create(EvaluationContext.SharingPolicy.Shared);
        var kept = new EvaluatedProject?[projects.Count];
        var misses = new string?[projects.Count];
        Parallel.For(0, projects.Count, new ParallelOptions { MaxDegreeOfParallelism = EvaluationsAtATime, CancellationToken = cancellationToken }, i =>
        {
            var project = projects[i];
            var (configuration, platform) = ProjectConfiguration(project, solutionProjects, active);
            if (IsUnloaded(project))
            {
                kept[i] = new EvaluatedProject(UnloadedInfo(project), []);
            }
            else if (IsReadFromXml(project) || !File.Exists(project))
            {
                kept[i] = _evaluator.Evaluate(project, configuration, platform, context); // no MSBuild: read here, or missing
            }
            else if (EvaluationCache.TryRead(directory, identity, project, configuration, platform, stamps, out misses[i]) is { } entry)
            {
                kept[i] = new EvaluatedProject(entry.Info!, entry.Imports!, entry.AssetsFile)
                {
                    AssetsStamp = entry.AssetsStamp,
                    Fingerprint = entry.Fingerprint,
                    Stamps = entry.Stamps!,
                    IntermediateDirectory = entry.IntermediateDirectory,
                    NetFrameworkRestore = entry.NetFrameworkRestore,
                    PerFramework = entry.PerFramework,
                };
            }
        });

        var shown = 0;
        for (var i = 0; i < projects.Count; i++)
        {
            if (kept[i] is not { } project)
            {
                continue;
            }

            shown++;
            var before = _evaluated.GetValueOrDefault(projects[i]);
            _evaluated[projects[i]] = project;
            if (before is null || !SameInfo(before.Info, project.Info))
            {
                await _events.ProjectEvaluatedAsync(project.Info).ConfigureAwait(false);
            }
        }

        // (Also when none stands, with why: a solution closed between its restore and the evaluation that follows it kept
        // entries from before the restore, and said nothing about it on the next open: Linux CI, run 51372673268.)
        if (shown > 0)
        {
            _watcher?.SetImports(_evaluated.Values.SelectMany(e => e.Imports));
        }

        var all = shown == projects.Count;
        var why = all ? string.Empty
            : ": " + string.Join("; ", Enumerable.Range(0, projects.Count).Where(i => kept[i] is null).Take(5).Select(i => $"{System.IO.Path.GetFileName(projects[i])}: {misses[i]}"))
                   + (projects.Count - shown > 5 ? $"; and {projects.Count - shown - 5} more" : string.Empty);
        await _events.LogAsync("info", $"Showing {shown} of {projects.Count} project(s) as evaluated in the last session, in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms ({active.Name})"
                                       + (all ? "; checking them now." : why + ".")).ConfigureAwait(false);
        if (!all)
        {
            return false;
        }

        await _events.ProgressAsync(new EvaluationProgressParams(projects.Count, projects.Count, true) { Kept = true }).ConfigureAwait(false);
        lock (_keptDesignTime)
        {
            _keptDesignTime.UnionWith(projects);
        }

        ScheduleDesignTimeBuilds(projects);
        return true;
    }

    /// <summary>
    /// Keeps the evaluations of <paramref name="different"/> (those of <paramref name="evaluated"/> that aren't as they
    /// were before: new, changed, or no longer loading) for the next session, under <see cref="_evaluationLock"/>. After an
    /// evaluation of every project, the entries of projects the solution no longer has go. They are kept for
    /// <paramref name="active"/>, the configuration they were evaluated with, which a switch may have replaced since.
    /// </summary>
    private void KeepEvaluations(IReadOnlyList<string> evaluated, IReadOnlyCollection<string> different, SolutionConfigurationInfo active)
    {
        if (!EvaluationCache.Enabled || _evaluationCacheUnwritable || (different.Count == 0 && evaluated.Count == 0))
        {
            return;
        }

        string directory;
        try
        {
            SolutionStateLayout.EnsureDirectory(Path, IsFolder);
            directory = EvaluationCacheDirectory(active);
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _evaluationCacheUnwritable = true;
            _ = _events.LogAsync("info", $"The projects' evaluations aren't kept for the next session: {ex.Message}");
            return;
        }

        var identity = EvaluationCacheIdentity;
        var solutionProjects = SolutionProjectsByPath();
        var failed = 0;
        Parallel.ForEach(different, new ParallelOptions { MaxDegreeOfParallelism = EvaluationsAtATime }, project =>
        {
            if (!_evaluated.TryGetValue(project, out var evaluation))
            {
                return;
            }

            // Kept: a loaded project, read from the files as they are (an import MSBuild had read before it changed on
            // disk isn't what the next session finds there).
            var (configuration, platform) = ProjectConfiguration(project, solutionProjects, active);
            var written = evaluation.Info.State == ProjectStates.Loaded && evaluation.Fingerprint is not null && evaluation.StaleImports.Count == 0 && evaluation.Stamps.Count > 0
                ? EvaluationCache.Write(directory, new EvaluationCacheEntry(EvaluationCache.Schema, identity, configuration, platform, evaluation.Info, [.. evaluation.Imports],
                    evaluation.AssetsFile, evaluation.AssetsStamp, evaluation.Fingerprint, evaluation.IntermediateDirectory, evaluation.NetFrameworkRestore, evaluation.PerFramework,
                    [.. evaluation.Stamps]))
                : EvaluationCache.Delete(directory, project);
            if (!written)
            {
                Interlocked.Increment(ref failed);
            }
        });
        if (failed > 0)
        {
            _ = _events.LogAsync("info", $"The evaluations of {failed} project(s) couldn't be written to {directory}.");
        }

        if (evaluated.Count >= _info.Projects.Length)
        {
            EvaluationCache.Prune(directory, ProjectPaths);
        }
    }
}
