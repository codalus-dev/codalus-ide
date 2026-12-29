using Codalus.Projects.Protocol;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.CodeMaps;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Projects;

namespace Codalus.Shell;

/// <summary>
/// View Dependency Graph (M87): the solution's projects and packages as a code map, from what the IDE has loaded of
/// each project (its references and its restore); see <see cref="CodeMapDocument"/>.
/// </summary>
public sealed partial class ShellHost
{
    private DependencyGraphHost? _dependencyGraphHost;

    private DependencyGraphHost Dependencies
    {
        get
        {
            if (_dependencyGraphHost is null)
            {
                _dependencyGraphHost = new DependencyGraphHost(this);
                // Once their changes settle: a load or a restore reports each project.
                var follow = Debouncer(() => _ = FollowDependenciesAsync(), TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(3));
                Solutions.ProjectChanged += (_, _) => follow.Request();
                Solutions.SolutionChanged += (_, _) => follow.Request();
            }

            return _dependencyGraphHost;
        }
    }

    /// <summary>Opens the graph, or the one that's open already; a project (from its menu) is selected in it.</summary>
    public async Task ViewDependencyGraphAsync(string? project)
    {
        if (!RequireTrustedSolution(Localizer.Get("msg.packages.dependencyGraphFeature", "the dependency graph")))
        {
            return;
        }

        if (project is null && Explorer.Selected?.Node is { Kind: ExplorerNodeKind.Project, ProjectPath: { } selected }
            && LastFocusedView == SolutionExplorerViewModel.ToolWindowId)
        {
            project = selected;
        }

        var document = await OpenDependencyGraphAsync().ConfigureAwait(true);
        if (project is not null)
        {
            document.SelectNode(DependencyGraph.ProjectId(project, Solutions.Solution?.Directory));
        }
    }

    /// <summary>Opens the graph with every path to a package, in the version that a project has.</summary>
    public async Task ShowPackageInDependencyGraphAsync(string project, string package)
    {
        if (!RequireTrustedSolution(Localizer.Get("msg.packages.dependencyGraphFeature", "the dependency graph")))
        {
            return;
        }

        var version = Solutions.Projects.GetValueOrDefault(project)?.Packages.FirstOrDefault(p => p.Name.Equals(package, StringComparison.OrdinalIgnoreCase))?.Version;
        (await OpenDependencyGraphAsync().ConfigureAwait(true)).ShowPackage(package, version);
    }

    /// <summary>Opens the graph with every path to the package that is selected in Solution Explorer.</summary>
    public Task ShowSelectedPackageInDependencyGraphAsync() =>
        Explorer.Selected?.Node is { ProjectPath: { } project } node && SolutionExplorerViewModel.IsPackage(node)
            ? ShowPackageInDependencyGraphAsync(project, node.Name)
            : Task.CompletedTask;

    private async Task<CodeMapDocument> OpenDependencyGraphAsync()
    {
        var document = Layout.Documents.OfType<CodeMapDocument>().FirstOrDefault(d => d is { IsDependencyGraph: true, IsUntitled: true });
        if (document is null)
        {
            document = NewCodeMap(null, Localizer.Get("dependencyGraph.untitled", "Dependencies.dgml"));
            Layout.OpenDocument(document, focus: true);
            await document.ShowDependenciesAsync().ConfigureAwait(true);
        }
        else
        {
            Layout.OpenDocument(document, focus: true);
        }

        return document;
    }

    /// <summary>Open graphs read the solution's projects again.</summary>
    private async Task FollowDependenciesAsync()
    {
        foreach (var document in Layout.Documents.OfType<CodeMapDocument>().ToList())
        {
            await document.DependenciesChangedAsync().ConfigureAwait(true);
        }
    }

    private sealed class DependencyGraphHost(ShellHost shell) : IDependencyGraphHost
    {
        public DependencyGraph? Read() => shell.Solutions.Solution is { } solution
            ? DependencyGraph.Build(shell.Solutions.Projects.Values.Where(p => p.State == ProjectStates.Loaded), solution.Directory)
            : null;

        public void OpenProject(string path) => _ = shell.OpenFileAsync(path);

        public void ShowInSolutionExplorer(string path)
        {
            shell.Layout.ShowToolWindow(SolutionExplorerViewModel.ToolWindowId);
            shell.Explorer.Reveal("p:" + path);
        }

        public void ShowPackage(string id)
        {
            if (shell.OpenPackageManager(null, solution: true) is { } packages)
            {
                packages.Tab = PackageTab.Installed;
                packages.Search = id;
            }
        }

        public async Task<bool> RemoveReferenceAsync(DependencyNode project, DependencyNode target, CancellationToken cancellationToken)
        {
            if (!await shell.Dialogs.ConfirmAsync(
                Localizer.Get("dependencyGraph.removeReference", "Remove Reference"),
                Localizer.Format("dependencyGraph.removeReferenceQuestion", "Remove the reference to {0} from {1}?", target.Name, project.Name),
                Localizer.Get("dependencyGraph.remove", "Remove"),
                danger: true).ConfigureAwait(true))
            {
                return false;
            }

            if (target.IsProject)
            {
                await shell.ProjectManagement.RemoveReferenceAsync(project.Path!, ReferenceEditKinds.Project, target.Path!, cancellationToken).ConfigureAwait(true);
            }
            else
            {
                await shell.Packages.UninstallAsync([project.Path!], target.Name, cancellationToken).ConfigureAwait(true);
            }

            return true;
        }
    }
}
