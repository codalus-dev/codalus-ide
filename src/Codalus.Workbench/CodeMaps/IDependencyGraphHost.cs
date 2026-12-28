namespace Codalus.Workbench.CodeMaps;

/// <summary>What a dependency graph document (M87) asks of the IDE: the open solution's graph, and what its nodes open.</summary>
public interface IDependencyGraphHost
{
    /// <summary>The loaded projects' graph, or null when no solution is open.</summary>
    DependencyGraph? Read();

    void OpenProject(string path);

    void ShowInSolutionExplorer(string path);

    /// <summary>Shows a package in the solution's package manager.</summary>
    void ShowPackage(string id);

    /// <summary>Takes a reference out of a project after asking; false when the user said no.</summary>
    Task<bool> RemoveReferenceAsync(DependencyNode project, DependencyNode target, CancellationToken cancellationToken);
}
