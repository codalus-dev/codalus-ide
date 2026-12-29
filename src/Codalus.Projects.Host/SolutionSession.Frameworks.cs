using Codalus.Projects.Protocol;

namespace Codalus.Projects.Host;

/// <summary>
/// The compiler inputs of the target frameworks the language service doesn't see (#943): the Solution Explorer lists every
/// framework's analyzers, and asks for a framework's inputs when its analyzers are expanded.
/// </summary>
internal sealed partial class SolutionSession
{
    /// <summary>The design-time build of one framework (null: the project's only one, not named) of a loaded project.</summary>
    private static DesignTimeBuilder.Request DesignTimeRequest(string path, EvaluatedProject project, string configuration, string platform, string? framework) =>
        new(path, configuration, platform, framework)
        {
            WinUI = project.Info.UsesWinUI,
            FrameworkLabel = project.Info.IsNonSdkStyle ? project.Info.TargetFrameworks.FirstOrDefault() : null,
            IgnoreMissingImports = project.Info.CannotBuildReason is not null,
        };

    /// <summary>
    /// The compiler inputs of one framework of a project: from the design-time build cache, which keeps an entry for each
    /// framework, else from a design-time build of it, which waits for the batch or the build that runs.
    /// </summary>
    public async Task<CompilerInputsInfo> FrameworkInputsAsync(FrameworkInputsParams parameters, CancellationToken cancellationToken)
    {
        if (!Trusted)
        {
            throw new InvalidOperationException("Design-time builds run only in trusted solutions.");
        }

        var path = System.IO.Path.GetFullPath(parameters.Path);
        if (!_evaluated.TryGetValue(path, out var project) || project.Info.State != ProjectStates.Loaded)
        {
            throw new InvalidOperationException($"{System.IO.Path.GetFileName(path)} isn't loaded.");
        }

        if (project.Info.TargetFrameworks.FirstOrDefault(f => f.Equals(parameters.TargetFramework, StringComparison.OrdinalIgnoreCase)) is not { } framework)
        {
            throw new InvalidOperationException($"'{parameters.TargetFramework}' is not a target framework of {System.IO.Path.GetFileName(path)}.");
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        return await Task.Run(() => BuildFrameworkInputsAsync(path, project, project.PerFramework ? framework : null, cancellation.Token), cancellation.Token).ConfigureAwait(false);
    }

    private async Task<CompilerInputsInfo> BuildFrameworkInputsAsync(string path, EvaluatedProject project, string? framework, CancellationToken cancellationToken)
    {
        var properties = SolutionProperties();
        var (configuration, platform) = ProjectConfiguration(path);
        var directory = project.IntermediateDirectory;
        var entry = DesignTimeCache.Entry(configuration, platform, framework);
        var key = directory is null ? null : DesignTimeKey(path, framework, properties);
        if (key is not null && DesignTimeCache.TryRead(directory, entry, key, SolutionDirectory) is { } hit)
        {
            return hit;
        }

        CompilerInputsInfo? built = null;
        await _designTime.BuildAsync([DesignTimeRequest(path, project, configuration, platform, framework)], properties, inputs =>
        {
            built = inputs;
            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (built is null)
        {
            throw new OperationCanceledException("The design-time build was cancelled.");
        }

        if (key is not null)
        {
            DesignTimeCache.Write(directory, entry, key, built);
        }

        return ExplorerFiles.WithMissingAnalyzers(built);
    }
}
