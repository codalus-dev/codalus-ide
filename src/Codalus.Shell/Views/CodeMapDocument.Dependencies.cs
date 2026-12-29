using System.Collections.ObjectModel;
using System.Windows.Input;
using Codalus.Rpc;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.CodeMaps;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Views;

/// <summary>A project whose reference to the selected node can be removed.</summary>
public sealed class RemovableReference(string label, ICommand command)
{
    public string Label { get; } = label;

    public ICommand Command { get; } = command;
}

/// <summary>
/// The dependency graph (M87): a code map of the solution's projects and packages instead of its code. It shows the
/// projects and the packages they reference; the packages those bring in on request; what leads to a node (Why Is This
/// Here) or to the names that match a filter. It saves as DGML like any map, and a saved one is read again from the
/// solution when it changes what it shows.
/// </summary>
public sealed partial class CodeMapDocument
{
    /// <summary>The DGML attributes that say a file is a dependency graph, and what it showed.</summary>
    private const string DependencyAttribute = "DependencyGraph";
    private const string TransitiveAttribute = "TransitivePackages";

    private static readonly TimeSpan s_filterDelay = TimeSpan.FromMilliseconds(300);

    private readonly IDependencyGraphHost? _dependencies;
    private DependencyGraph? _graph;
    private DependencyGraphOptions _options = new();
    private string _filter = string.Empty;
    private int _filterVersion;
    private string? _pathsTo;
    private string? _note;

    /// <summary>Whether this map is of projects and packages: its toolbar and menu are theirs.</summary>
    public bool IsDependencyGraph { get; private set; }

    public bool IsCodeGraph => !IsDependencyGraph;

    public string RefreshTip => IsDependencyGraph
        ? Localizer.Get("dependencyGraph.refreshTip", "Read the solution's projects and packages again")
        : Localizer.Get("codeMap.askForTheMapSDependencies", "Ask for the map's dependencies again");

    /// <summary>Whether packages that only other packages ask for show.</summary>
    public bool ShowTransitive
    {
        get => _options.Transitive;
        set
        {
            if (_options.Transitive != value)
            {
                _options = _options with { Transitive = value };
                OnPropertyChanged();
                Redraw();
            }
        }
    }

    /// <summary>Shows the projects and packages whose name has this, and what leads to them.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value ?? string.Empty))
            {
                _ = FilterSoonAsync();
            }
        }
    }

    /// <summary>What the paths shown lead to, or null when the whole graph shows.</summary>
    public string? PathsText
    {
        get => _pathsTo;
        private set
        {
            if (SetProperty(ref _pathsTo, value))
            {
                OnPropertyChanged(nameof(HasPaths));
            }
        }
    }

    public bool HasPaths => _pathsTo is not null;

    /// <summary>What the graph can't show yet (projects that aren't restored), or null.</summary>
    public string? Note
    {
        get => _note;
        private set
        {
            if (SetProperty(ref _note, value))
            {
                OnPropertyChanged(nameof(HasNote));
            }
        }
    }

    public bool HasNote => _note is not null;

    public ICommand WhyCommand { get; private set; } = null!;

    public ICommand ShowAllCommand { get; private set; } = null!;

    public ICommand OpenProjectFileCommand { get; private set; } = null!;

    public ICommand ShowInExplorerCommand { get; private set; } = null!;

    public ICommand ShowPackageCommand { get; private set; } = null!;

    /// <summary>The projects that reference the selected node themselves.</summary>
    public ObservableCollection<RemovableReference> RemovableReferences { get; } = [];

    public bool CanRemoveReference => RemovableReferences.Count > 0;

    private DependencyNode? SelectedDependency => _selectedId is null ? null : _graph?.Find(_selectedId);

    private void InitializeDependencies()
    {
        WhyCommand = new RelayCommand(() => ShowPathsTo(_selectedId), () => IsDependencyGraph && SelectedDependency is not null);
        ShowAllCommand = new RelayCommand(() => ShowPathsTo(null));
        OpenProjectFileCommand = new RelayCommand(() => _dependencies!.OpenProject(SelectedDependency!.Path!), () => SelectedDependency is { IsProject: true });
        ShowInExplorerCommand = new RelayCommand(() => _dependencies!.ShowInSolutionExplorer(SelectedDependency!.Path!), () => SelectedDependency is { IsProject: true });
        ShowPackageCommand = new RelayCommand(() => _dependencies!.ShowPackage(SelectedDependency!.Name), () => SelectedDependency is { IsProject: false });
    }

    /// <summary>Draws the open solution's projects and packages; <paramref name="pathsTo"/> only what leads to this one.</summary>
    public async Task ShowDependenciesAsync(string? pathsTo = null)
    {
        SetDependencyGraph(transitive: false);
        _options = _options with { PathsTo = pathsTo };
        if (ReadDependencies())
        {
            await DrawDependenciesAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Selects a node, if it shows.</summary>
    public void SelectNode(string id)
    {
        if (Map.Contains(id))
        {
            SelectedId = id;
            SelectionRequested?.Invoke(this, id);
        }
    }

    /// <summary>
    /// Every path from the projects to a package, selected: its <paramref name="version"/>, or another when the graph
    /// doesn't have that one.
    /// </summary>
    public void ShowPackage(string name, string? version)
    {
        if ((_graph?.Find(DependencyGraph.PackageId(name, version))
            ?? _graph?.Nodes.FirstOrDefault(n => !n.IsProject && n.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) is { } package)
        {
            ShowPathsTo(package.Id);
            SelectNode(package.Id);
        }
    }

    /// <summary>Every path from the projects to a node (Why Is This Here), in place of the filter's; null shows the whole graph again.</summary>
    public void ShowPathsTo(string? id)
    {
        if (!IsDependencyGraph || _options.PathsTo == id)
        {
            return;
        }

        _filterVersion++; // a filter still being typed doesn't take the paths' place
        SetProperty(ref _filter, string.Empty, nameof(Filter));
        _options = _options with { PathsTo = id, Filter = null };
        Redraw();
    }

    /// <summary>The solution's projects or packages changed: a graph that isn't saved follows them.</summary>
    public async Task DependenciesChangedAsync()
    {
        if (!IsDependencyGraph || Path is not null || IsModified || _dependencies?.Read() is not { } graph)
        {
            return;
        }

        if (_graph is { } old && Same(old, graph))
        {
            return;
        }

        _graph = graph;
        await DrawDependenciesAsync(fit: false).ConfigureAwait(true);
    }

    private static bool Same(DependencyGraph a, DependencyGraph b) =>
        a.NotRestored.SequenceEqual(b.NotRestored)
        && a.Nodes.Select(n => (n.Id, n.Direct)).SequenceEqual(b.Nodes.Select(n => (n.Id, n.Direct)))
        && a.Edges.Select(e => (e.Source, e.Target, e.Category)).SequenceEqual(b.Edges.Select(e => (e.Source, e.Target, e.Category)));

    private void SetDependencyGraph(bool transitive)
    {
        IsDependencyGraph = true;
        _options = _options with { Transitive = transitive };
        foreach (var property in new[] { nameof(IsDependencyGraph), nameof(IsCodeGraph), nameof(RefreshTip), nameof(ShowTransitive), nameof(EmptyText) })
        {
            OnPropertyChanged(property);
        }
    }

    /// <summary>A dependency graph read from its file: drawn as it was saved, its commands ready when its solution is open.</summary>
    private void LoadDependencies(DgmlGraph file)
    {
        if (file.Attributes.ContainsKey(DependencyAttribute))
        {
            _graph = _dependencies?.Read();
            SetDependencyGraph(string.Equals(file.Attributes.GetValueOrDefault(TransitiveAttribute), "True", StringComparison.OrdinalIgnoreCase));
        }
    }

    private bool ReadDependencies()
    {
        _graph = _dependencies?.Read();
        Error = _graph is null ? Localizer.Get("dependencyGraph.noSolution", "Open the solution to read its projects and packages.") : null;
        return _graph is not null;
    }

    private void Redraw()
    {
        // A graph opened from its file reads the solution the first time it has to show something else.
        if (_graph is null && !ReadDependencies())
        {
            return;
        }

        if (Path is not null)
        {
            IsModified = true;
        }

        _ = DrawDependenciesAsync();
    }

    private async Task FilterSoonAsync()
    {
        var version = ++_filterVersion;
        await Task.Delay(s_filterDelay).ConfigureAwait(true);
        if (version == _filterVersion)
        {
            _options = _options with { Filter = _filter, PathsTo = null };
            Redraw();
        }
    }

    private async Task DrawDependenciesAsync(bool fit = true)
    {
        if (_graph is not { } graph)
        {
            return;
        }

        if (_options.PathsTo is { } gone && graph.Find(gone) is null)
        {
            // What the paths led to left the solution.
            _options = _options with { PathsTo = null };
        }

        var (nodes, edges) = graph.Select(_options);
        var map = new CodeMap { Source = DependencyFile() };
        map.Add(nodes.Select(NodeOf));
        map.AddLinks(edges.Select(e => new MapLink(e.Source, [e.Target], e.Category, 1)));
        map.HiddenCategories.UnionWith(Map.HiddenCategories);
        Map = map;
        PathsText = _options.PathsTo is { } id && graph.Find(id) is { } target
            ? Localizer.Format("dependencyGraph.pathsTo", "Every path to {0}", LabelOf(target))
            : null;
        Note = graph.NotRestored.Count == 0
            ? null
            : Localizer.Format("dependencyGraph.notRestored", "Not restored, so what their packages bring in isn't shown: {0}", string.Join(", ", graph.NotRestored));
        if (_selectedId is not null && !map.Contains(_selectedId))
        {
            SelectedId = null;
        }

        SelectionChanged();
        OnPropertyChanged(nameof(IsMapEmpty));
        OnPropertyChanged(nameof(EmptyText));
        await RelayoutAsync(unpin: true, fit).ConfigureAwait(true);
    }

    /// <summary>What the saved file says besides its nodes: that it's a dependency graph, and its categories with colors, which the classic IDE draws.</summary>
    private DgmlGraph DependencyFile()
    {
        var file = new DgmlGraph();
        file.Attributes[DependencyAttribute] = "True";
        file.Attributes[TransitiveAttribute] = _options.Transitive ? "True" : "False";
        foreach (var (category, attribute, color) in new[]
        {
            (DependencyGraph.ProjectCategory, "Background", "#FF388A34"),
            (DependencyGraph.PackageCategory, "Background", "#FF005DBA"),
            (DependencyGraph.TransitiveCategory, "Background", "#FF6E6E6E"),
            (DependencyGraph.ProjectReference, "Stroke", "#FF388A34"),
            (DependencyGraph.PackageReference, "Stroke", "#FF005DBA"),
            (DependencyGraph.PackageDependency, "Stroke", "#FF6E6E6E"),
            (DependencyGraph.CyclicReference, "Stroke", "#FFC50B17"),
        })
        {
            file.Categories.Add(new DgmlCategory(category) { Label = Controls.GraphCanvas.CategoryLabel(category), Attributes = { [attribute] = color } });
        }

        return file;
    }

    private static string LabelOf(DependencyNode node) => node.Version is { } version ? $"{node.Name} {version}" : node.Name;

    private static MapNode NodeOf(DependencyNode node)
    {
        var category = node.IsProject ? DependencyGraph.ProjectCategory : node.Direct ? DependencyGraph.PackageCategory : DependencyGraph.TransitiveCategory;
        var result = new MapNode(node.Id, LabelOf(node), category);
        if (node.Frameworks.Count > 0)
        {
            result.Attributes["TargetFrameworks"] = string.Join(", ", node.Frameworks);
        }

        if (node.OtherVersions.Count > 0)
        {
            result.Attributes["OtherVersions"] = string.Join(", ", node.OtherVersions);
        }

        if (node.InCycle)
        {
            result.Attributes["Cycle"] = "True";
        }

        return result;
    }

    /// <summary>A project's icon as Solution Explorer shows it; by its file's kind when the solution isn't open.</summary>
    private string ProjectIconOf(MapNode node) =>
        Controls.FileIcons.ForProject(_graph?.Find(node.Id)?.Path ?? node.Id, _graph?.Find(node.Id)?.Project);

    /// <summary>A project's or package's tooltip; null for a node of the code.</summary>
    private static string? TipOf(MapNode node)
    {
        if (node.Category is not (DependencyGraph.ProjectCategory or DependencyGraph.PackageCategory or DependencyGraph.TransitiveCategory))
        {
            return null;
        }

        var lines = new List<string> { node.Label };
        if (node.Attributes.TryGetValue("TargetFrameworks", out var frameworks))
        {
            lines.Add(Localizer.Format("dependencyGraph.frameworksTip", "Target frameworks: {0}", frameworks));
        }

        if (node.Category == DependencyGraph.TransitiveCategory)
        {
            lines.Add(Localizer.Get("dependencyGraph.transitiveTip", "Brought in by other packages; no project references it."));
        }

        if (node.Attributes.TryGetValue("OtherVersions", out var versions))
        {
            lines.Add(Localizer.Format("dependencyGraph.versionsTip", "Other versions in the solution: {0}", versions));
        }

        if (node.Attributes.ContainsKey("Cycle"))
        {
            lines.Add(Localizer.Get("dependencyGraph.cycleTip", "It references itself through other projects, so it can't build."));
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The selection's commands: which projects reference it, what it can open.</summary>
    private void SelectionChanged()
    {
        if (!IsDependencyGraph)
        {
            return;
        }

        RemovableReferences.Clear();
        if (_graph is { } graph && SelectedDependency is { } target)
        {
            foreach (var project in graph.Edges.Where(e => e.Target == target.Id).Select(e => graph.Find(e.Source)).OfType<DependencyNode>().Where(n => n.IsProject).Distinct())
            {
                RemovableReferences.Add(new RemovableReference(project.Name, new RelayCommand(() => _ = RemoveReferenceAsync(project, target))));
            }
        }

        OnPropertyChanged(nameof(CanRemoveReference));
        foreach (var command in new[] { WhyCommand, OpenProjectFileCommand, ShowInExplorerCommand, ShowPackageCommand })
        {
            ((RelayCommand)command).RaiseCanExecuteChanged();
        }
    }

    internal async Task RemoveReferenceAsync(DependencyNode project, DependencyNode target)
    {
        try
        {
            if (!await _dependencies!.RemoveReferenceAsync(project, target, CancellationToken.None).ConfigureAwait(true))
            {
                return;
            }

            Error = null;
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or JsonRpcConnectionLostException or InvalidOperationException or IOException or OperationCanceledException)
        {
            Error = Localizer.Format("dependencyGraph.removeFailed", "The reference to {0} couldn't be removed from {1}: {2}", target.Name, project.Name, ex.Message);
        }
    }
}
