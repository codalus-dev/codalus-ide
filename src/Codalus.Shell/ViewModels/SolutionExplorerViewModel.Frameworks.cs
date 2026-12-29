using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Workbench.Projects;

namespace Codalus.Shell.ViewModels;

/// <summary>
/// The analyzers of a multi-targeted project's other target frameworks than the one the language service sees (#943). Each
/// takes a design-time build of its own, so it's asked for when its Analyzers node is expanded, and again, while that's
/// shown, once the project's inputs changed. What was there stays until the new one comes.
/// </summary>
public sealed partial class SolutionExplorerViewModel
{
    private sealed class FrameworkState
    {
        public CompilerInputsInfo? Inputs { get; set; }

        /// <summary>To be asked for (again) when it's shown.</summary>
        public bool Outdated { get; set; } = true;

        public bool Loading { get; set; }
    }

    private readonly Dictionary<string, Dictionary<string, FrameworkState>> _frameworks = new(SolutionService.PathComparer);

    // What of them the tree is built from: a project's list is another instance only when it changed, for the tree's cache.
    private readonly Dictionary<string, IReadOnlyList<CompilerInputsInfo>> _frameworkInputs = new(SolutionService.PathComparer);

    /// <summary>The Analyzers group of a framework the language service doesn't see.</summary>
    private static bool IsOtherFrameworksAnalyzers(ExplorerNode node) =>
        node is { Kind: ExplorerNodeKind.DependencyGroup, ProjectPath: not null, OtherFramework: not null };

    private CompilerInputsInfo? FrameworkInputs(string project, string framework) =>
        _frameworks.GetValueOrDefault(project)?.GetValueOrDefault(framework)?.Inputs;

    /// <summary>The group as it is when its analyzers are known, else with a "Loading…" row, asked for when it's expanded.</summary>
    private ExplorerNode WithFrameworkAnalyzers(ExplorerNode node)
    {
        if (_expanded.Contains(node.Id) && NeedsFramework(node))
        {
            _ = LoadFrameworkAsync(node.ProjectPath!, node.OtherFramework!);
        }

        return FrameworkInputs(node.ProjectPath!, node.OtherFramework!) is null ? node with { Children = LoadingRow(node, "|analyzers-loading") } : node;
    }

    /// <summary>Whether the group's inputs were never asked for, or are to be asked for again.</summary>
    private bool NeedsFramework(ExplorerNode group) =>
        _frameworks.GetValueOrDefault(group.ProjectPath!)?.GetValueOrDefault(group.OtherFramework!) is null or { Outdated: true, Loading: false };

    private async Task LoadFrameworkAsync(string project, string framework)
    {
        if (!_frameworks.TryGetValue(project, out var states))
        {
            _frameworks[project] = states = new Dictionary<string, FrameworkState>(StringComparer.OrdinalIgnoreCase);
        }

        if (!states.TryGetValue(framework, out var state))
        {
            states[framework] = state = new FrameworkState();
        }

        if (state.Loading)
        {
            return;
        }

        (state.Loading, state.Outdated) = (true, false);
        CompilerInputsInfo? inputs = null;
        try
        {
            inputs = await _shell.Solutions.FrameworkInputsAsync(project, framework, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or InvalidOperationException or System.Text.Json.JsonException)
        {
            inputs = new CompilerInputsInfo(project, framework, "C#", CompilerInputStates.Failed, ex.Message, [], [], null, null);
        }
        catch (Exception ex) when (ex is IOException or JsonRpcConnectionLostException or OperationCanceledException)
        {
            // The build host went away: once it's back, the project's inputs come again, and this is asked for then.
        }
        finally
        {
            state.Loading = false;
        }

        if (!ReferenceEquals(_frameworks.GetValueOrDefault(project)?.GetValueOrDefault(framework), state))
        {
            return; // the solution closed, or the framework became the active one
        }

        if (inputs is not null)
        {
            state.Inputs = inputs;
            _frameworkInputs[project] = [.. states.Values.Select(s => s.Inputs).OfType<CompilerInputsInfo>()];
            _generated.Remove(GeneratedKey(project, framework));
        }

        QueueRefresh();
    }

    /// <summary>
    /// A project's design-time build ran again (its files, packages, configuration or framework changed): its other
    /// frameworks' inputs are asked for again when shown, and those of the framework it's for now aren't another's.
    /// </summary>
    private void OnFrameworkInputsOutdated(CompilerInputsInfo inputs)
    {
        if (!_frameworks.TryGetValue(inputs.Path, out var states))
        {
            return;
        }

        if (states.Remove(inputs.TargetFramework))
        {
            _generated.Remove(GeneratedKey(inputs.Path, inputs.TargetFramework));
            _frameworkInputs[inputs.Path] = [.. states.Values.Select(s => s.Inputs).OfType<CompilerInputsInfo>()];
        }

        foreach (var state in states.Values)
        {
            state.Outdated = true;
        }

        QueueRefresh();
    }

    /// <summary>A build ended: it may have made the analyzers that were missing (a generator of the solution), or restored what failed.</summary>
    private void RefreshFrameworksAfterBuild()
    {
        var any = false;
        foreach (var state in _frameworks.Values.SelectMany(s => s.Values).Where(s => s.Inputs is { State: CompilerInputStates.Failed } or { MissingAnalyzers.Length: > 0 }))
        {
            any = state.Outdated = true;
        }

        if (any)
        {
            QueueRefresh();
        }
    }

    /// <summary>Forgets every project's frameworks but those of <paramref name="kept"/> (null: of all).</summary>
    private void ForgetFrameworks(HashSet<string>? kept)
    {
        foreach (var gone in _frameworks.Keys.Where(p => kept?.Contains(p) != true).ToList())
        {
            _frameworks.Remove(gone);
            _frameworkInputs.Remove(gone);
        }
    }
}
