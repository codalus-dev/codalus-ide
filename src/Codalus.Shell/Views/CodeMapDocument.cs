using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia;
using Codalus.Shell.Controls;
using Codalus.Shell.Docking;
using Codalus.Shell.Editor;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.CodeMaps;
using LayoutNode = Codalus.Workbench.CodeMaps.LayoutNode;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Views;

/// <summary>A link category in a code map's legend: shown or hidden.</summary>
public sealed class CodeMapLegendItem(string category, Action changed) : ObservableObject
{
    private bool _isVisible = true;

    public string Category { get; } = category;

    public string Label { get; } = GraphCanvas.CategoryLabel(category);

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (SetField(ref _isVisible, value))
            {
                changed();
            }
        }
    }
}

/// <summary>
/// A code map (M78a, ADR 0142): a <c>.dgml</c> document of a solution's assemblies, namespaces, types and members and
/// the dependencies between them, from the C# language host, laid out by it (MSAGL). Groups expand and collapse,
/// related items are added from a node, nodes open their code, and the map saves as DGML.
/// </summary>
public sealed partial class CodeMapDocument : ShellDocument, ISavableDocument
{
    private static int s_untitled;

    private readonly ICodeMapHost _host;
    private readonly Func<string, Task<string?>> _pickSavePath;
    private readonly List<GraphNodeVisual> _nodeVisuals = [];
    private readonly List<GraphLinkVisual> _linkVisuals = [];
    private int _layoutVersion;
    private TextFileFormat _format = TextFileFormat.Default;
    private string _direction = "TopToBottom";
    private string? _status;
    private string? _error;
    private string? _selectedId;
    private bool _busy;

    public CodeMapDocument(string? path, ICodeMapHost host, Func<string, Task<string?>> pickSavePath, IDependencyGraphHost? dependencies = null, string? title = null)
    {
        Path = path;
        _host = host;
        _dependencies = dependencies;
        _pickSavePath = pickSavePath;
        Id = path is null ? "dgml:untitled:" + Interlocked.Increment(ref s_untitled) : IdFor(path);
        Title = path is null ? title ?? Localizer.Format("codeMap.untitled", "CodeMap{0}.dgml", s_untitled) : System.IO.Path.GetFileName(path);
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync());
        RelayoutCommand = new RelayCommand(() => _ = RelayoutAsync(unpin: true, fit: true));
        ToggleDirectionCommand = new RelayCommand(() =>
        {
            Direction = _direction == "TopToBottom" ? "LeftToRight" : "TopToBottom";
            _ = RelayoutAsync(unpin: true, fit: true);
        });
        ExpandCommand = new RelayCommand(() => ToggleSelected(expand: true), () => Selected is { } node && Map.IsGroup(node) && !node.Expanded);
        CollapseCommand = new RelayCommand(() => ToggleSelected(expand: false), () => Selected is { } node && Map.IsGroup(node) && node.Expanded);
        GoToCodeCommand = new RelayCommand(() => Activate(_selectedId), () => Selected is { Uri: not null });
        RemoveCommand = new RelayCommand(() => Remove(_selectedId is null ? [] : [_selectedId]), () => Selected is not null);
        InitializeDependencies();
        RelatedCommand = new RelayCommand(relation => _ = AddRelatedAsync(_selectedId, relation as string ?? "calls"), relation => Selected is { External: false } node && CanRelate(node, relation as string ?? "calls"));
    }

    public override string Kind => "codeMap";

    public override string? FilePath => Path;

    public override string? TabIcon => "diagram";

    /// <summary>The file, or null until an untitled map is saved.</summary>
    public string? Path { get; private set; }

    /// <inheritdoc/>
    public bool IsUntitled => Path is null;

    public static string IdFor(string path) => "dgml:" + path;

    public static bool IsDgml(string path) => path.EndsWith(".dgml", StringComparison.OrdinalIgnoreCase);

    public CodeMap Map { get; private set; } = new();

    public IReadOnlyList<GraphNodeVisual> NodeVisuals => _nodeVisuals;

    public IReadOnlyList<GraphLinkVisual> LinkVisuals => _linkVisuals;

    /// <summary>The graph was laid out again: true when the view should zoom to fit it.</summary>
    public event EventHandler<bool>? LaidOut;

    /// <summary>An untitled map was saved for the first time, at this path.</summary>
    public event EventHandler<string>? SavedAs;

    public ObservableCollection<CodeMapLegendItem> Legend { get; } = [];

    /// <summary><c>TopToBottom</c> or <c>LeftToRight</c>.</summary>
    public string Direction
    {
        get => _direction;
        private set
        {
            if (SetProperty(ref _direction, value))
            {
                OnPropertyChanged(nameof(DirectionLabel));
            }
        }
    }

    public string DirectionLabel => _direction == "TopToBottom"
        ? Localizer.Get("codeMap.leftToRight", "Left to Right")
        : Localizer.Get("codeMap.topToBottom", "Top to Bottom");

    /// <summary>What's being done (expanding, laying out), or null.</summary>
    public string? Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => _status is not null;

    public string? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _error is not null;

    public bool IsBusy
    {
        get => _busy;
        private set => SetProperty(ref _busy, value);
    }

    /// <summary>Whether to say how to put something on the map.</summary>
    public bool IsMapEmpty => Map.IsEmpty && !_busy;

    public string EmptyText => IsDependencyGraph
        ? _graph is { Nodes.Count: > 0 }
            ? Localizer.Get("dependencyGraph.noMatch", "No project or package here has that in its name. Packages that others bring in are searched too when Transitive Packages is on.")
            : Localizer.Get("dependencyGraph.empty", "The solution has no loaded projects.")
        : Localizer.Get("codeMap.empty", "Nothing is on this map yet. Use Architecture > Generate Code Map for Solution, or Show on Code Map in the editor, Solution Explorer or Class View.");

    public MapNode? Selected => _selectedId is null ? null : Map.Find(_selectedId);

    public string? SelectedId
    {
        get => _selectedId;
        set
        {
            if (SetProperty(ref _selectedId, value))
            {
                foreach (var command in new[] { ExpandCommand, CollapseCommand, GoToCodeCommand, RemoveCommand, RelatedCommand })
                {
                    ((RelayCommand)command).RaiseCanExecuteChanged();
                }

                OnPropertyChanged(nameof(CanShowRelated));
                SelectionChanged();
            }
        }
    }

    /// <summary>Whether Show Related has anything to offer: a node of the solution's code is selected.</summary>
    public bool CanShowRelated => Selected is { External: false } node && s_relations.Any(r => CanRelate(node, r));

    private static readonly string[] s_relations = ["calls", "callers", "base", "derived", "references", "fields", "members", "containingType"];

    public ICommand RefreshCommand { get; }

    public ICommand RelayoutCommand { get; }

    public ICommand ToggleDirectionCommand { get; }

    public ICommand ExpandCommand { get; }

    public ICommand CollapseCommand { get; }

    public ICommand GoToCodeCommand { get; }

    public ICommand RemoveCommand { get; }

    /// <summary>Adds a related item kind to the map (its parameter: <c>calls</c>, <c>callers</c>, <c>base</c>, …).</summary>
    public ICommand RelatedCommand { get; }

    /// <summary>Reads the file and draws it, its saved positions kept; a code map's links are asked for again.</summary>
    public async Task LoadAsync()
    {
        if (Path is null)
        {
            return;
        }

        try
        {
            string text;
            (text, _format) = await TextFiles.ReadAsync(Path, CancellationToken.None).ConfigureAwait(true);
            var graph = DgmlGraph.Parse(text);
            Map = CodeMap.FromDgml(graph);
            LoadDependencies(graph);
            Direction = graph.Direction is "LeftToRight" or "RightToLeft" ? "LeftToRight" : "TopToBottom";
            Error = null;
            IsModified = false;
            OnPropertyChanged(nameof(IsMapEmpty));
            await RelayoutAsync(unpin: false, fit: true).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            Error = Localizer.Format("codeMap.couldNotRead", "This file couldn't be read as a code map: {0}", ex.Message);
        }
    }

    /// <summary>A new map of the solution's assemblies and the references between them.</summary>
    public async Task GenerateForSolutionAsync()
    {
        if (await RequestAsync("solution", null, null, null, Localizer.Get("codeMap.generating", "Generating the code map…")).ConfigureAwait(true) is not { } answer)
        {
            return;
        }

        Add(answer, replacingLinksOf: null);
        IsModified = true;
        await RelayoutAsync(unpin: true, fit: true).ConfigureAwait(true);
    }

    /// <summary>Show on Code Map: the symbols at these positions, in their assemblies, namespaces and types.</summary>
    public async Task ShowAsync(IReadOnlyList<CodeMapPosition> positions)
    {
        if (await RequestAsync("symbols", null, null, positions, Localizer.Get("codeMap.adding", "Adding to the code map…")).ConfigureAwait(true) is not { } answer)
        {
            return;
        }

        if (answer.Nodes.Count == 0)
        {
            Status = Localizer.Get("codeMap.nothingFound", "No type or member of C# or Visual Basic code was found there.");
            return;
        }

        // Their groups open, so they show.
        foreach (var node in answer.Nodes)
        {
            foreach (var ancestor in answer.Nodes.Where(n => n.Id == node.Parent))
            {
                ancestor.Expanded = true;
            }
        }

        Add(answer, replacingLinksOf: null);
        foreach (var node in answer.Nodes.Where(n => Map.Find(n.Id) is { } on && answer.Nodes.Any(c => c.Parent == on.Id)))
        {
            Map.Find(node.Id)!.Expanded = true;
        }

        IsModified = true;
        await RelayoutAsync(unpin: true, fit: true).ConfigureAwait(true);
        if (answer.Nodes.LastOrDefault(n => !answer.Nodes.Any(c => c.Parent == n.Id)) is { } shown)
        {
            SelectedId = shown.Id;
            SelectionRequested?.Invoke(this, shown.Id);
        }
    }

    /// <summary>The view should select this node (one just added).</summary>
    public event EventHandler<string>? SelectionRequested;

    /// <summary>Expands a group (its children asked for the first time) or collapses it.</summary>
    public async Task ToggleAsync(string id)
    {
        if (Map.Find(id) is not { } node || !Map.IsGroup(node))
        {
            return;
        }

        if (node.Expanded)
        {
            node.Expanded = false;
        }
        else
        {
            if (!Map.HasChildrenOnMap(id) && node.HasChildren)
            {
                if (await RequestAsync("expand", id, null, null, Localizer.Format("codeMap.expanding", "Expanding {0}…", node.Label)).ConfigureAwait(true) is not { } answer)
                {
                    return;
                }

                if (answer.Nodes.Count == 0)
                {
                    node.HasChildren = false;
                    Status = null;
                    await RelayoutAsync(unpin: false, fit: false).ConfigureAwait(true);
                    return;
                }

                foreach (var child in answer.Nodes.Where(n => n.Parent is null))
                {
                    child.Parent = id;
                }

                // The group's own links stand for its children's now.
                Add(answer, replacingLinksOf: new HashSet<string>(StringComparer.Ordinal) { id });
            }

            node.Expanded = true;
        }

        IsModified = true;
        await RelayoutAsync(unpin: true, fit: false).ConfigureAwait(true);
    }

    /// <summary>Adds a node's calls, callers, bases, derived types, references, fields or members.</summary>
    public async Task AddRelatedAsync(string? id, string relation)
    {
        if (id is null || Map.Find(id) is not { } node)
        {
            return;
        }

        if (await RequestAsync("related", id, relation, null, Localizer.Format("codeMap.addingRelated", "Adding what's related to {0}…", node.Label)).ConfigureAwait(true) is not { } answer)
        {
            return;
        }

        foreach (var added in answer.Nodes)
        {
            if (answer.Nodes.Any(c => c.Parent == added.Id))
            {
                added.Expanded = true;
            }
        }

        Add(answer, replacingLinksOf: null);
        foreach (var added in answer.Nodes.Select(n => Map.Find(n.Id)).OfType<MapNode>())
        {
            foreach (var ancestor in Map.Ancestors(added.Id))
            {
                ancestor.Expanded = true;
            }
        }

        if (answer.Nodes.Count == 0)
        {
            Status = Localizer.Get("codeMap.nothingRelated", "Nothing related of that kind was found.");
            return;
        }

        IsModified = true;
        await RelayoutAsync(unpin: true, fit: false).ConfigureAwait(true);
    }

    /// <summary>Asks for every visible node's links again (the code changed, or the map was just opened).</summary>
    public async Task RefreshAsync()
    {
        if (IsDependencyGraph)
        {
            if (ReadDependencies())
            {
                await DrawDependenciesAsync(fit: false).ConfigureAwait(true);
            }

            return;
        }

        // The Externals group is the map's own: the solution's answer has its assemblies.
        var parents = Map.VisibleNodes().Select(n => n.Parent == CodeMap.ExternalsId ? null : n.Parent).Distinct().ToList();
        var shown = Map.Nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var links = new List<MapLink>();
        var answered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parent in parents)
        {
            var answer = parent is null
                ? await RequestAsync("solution", null, null, null, Localizer.Get("codeMap.refreshing", "Refreshing the code map…")).ConfigureAwait(true)
                : await RequestAsync("expand", parent, null, null, Localizer.Get("codeMap.refreshing", "Refreshing the code map…")).ConfigureAwait(true);
            if (answer is null)
            {
                return;
            }

            // Only what's on the map: an expand answers for all of a group's children.
            foreach (var node in answer.Nodes.Where(n => shown.Contains(n.Id)))
            {
                answered.Add(node.Id);
                Map.Add([node]);
            }

            links.AddRange(answer.Links.Where(l => shown.Contains(l.Source)));
        }

        Map.AddLinks(links, answered);
        await RelayoutAsync(unpin: false, fit: false).ConfigureAwait(true);
    }

    public void Activate(string? id)
    {
        if (id is not null && Map.Find(id) is { } node)
        {
            if (IsDependencyGraph)
            {
                // A project's file, or a package in the package manager; with the solution closed there's neither.
                if (_graph is null && !ReadDependencies())
                {
                    return;
                }

                if (_graph!.Find(id) is { Path: { } path })
                {
                    _dependencies!.OpenProject(path);
                }
                else if (_graph.Find(id) is { } package)
                {
                    _dependencies!.ShowPackage(package.Name);
                }

                return;
            }

            if (node.Uri is null)
            {
                Status = Localizer.Format("codeMap.noSource", "{0} has no source to open.", node.Label);
                return;
            }

            _host.OpenDeclaration(node);
        }
    }

    public void Remove(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        foreach (var id in ids)
        {
            Map.Remove(id);
        }

        SelectedId = null;
        IsModified = true;
        OnPropertyChanged(nameof(IsMapEmpty));
        _ = RelayoutAsync(unpin: false, fit: false);
    }

    /// <summary>The user moved nodes: where they are now is kept, and saved.</summary>
    public void Moved(IReadOnlyList<string> ids)
    {
        foreach (var visual in _nodeVisuals.Where(v => ids.Contains(v.Id) || v.IsOpenGroup))
        {
            if (Map.Find(visual.Id) is { } node)
            {
                node.Bounds = new DgmlBounds(visual.Box.X, visual.Box.Y, visual.Box.Width, visual.Box.Height);
                node.Pinned = true;
            }
        }

        IsModified = true;
    }

    public async Task SaveAsync()
    {
        var path = Path ?? await _pickSavePath(Title).ConfigureAwait(true);
        if (path is null)
        {
            throw new OperationCanceledException();
        }

        await TextFiles.WriteAsync(path, Map.ToDgml(_direction).Save(), _format, CancellationToken.None).ConfigureAwait(true);
        if (Path is null)
        {
            Path = path;
            Id = IdFor(path);
            Title = System.IO.Path.GetFileName(path);
            OnPropertyChanged(nameof(FilePath));
            Error = null;
            IsModified = false;
            SavedAs?.Invoke(this, path);
            return;
        }

        Error = null;
        IsModified = false;
    }

    private void ToggleSelected(bool expand)
    {
        if (Selected is { } node && node.Expanded != expand)
        {
            _ = ToggleAsync(node.Id);
        }
    }

    private async Task<CodeMapAnswer?> RequestAsync(string request, string? nodeId, string? relation, IReadOnlyList<CodeMapPosition>? positions, string status)
    {
        IsBusy = true;
        Status = status;
        try
        {
            var answer = await _host.RequestAsync(request, nodeId, relation, positions, CancellationToken.None).ConfigureAwait(true);
            if (answer is null)
            {
                Error = Localizer.Get("codeMap.noHost", "Code maps need a solution with C# or Visual Basic projects open, and its language service running.");
                return null;
            }

            Error = null;
            return answer;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error = Localizer.Format("codeMap.failed", "The code map couldn't be updated: {0}", ex.Message);
            return null;
        }
        finally
        {
            IsBusy = false;
            Status = null;
            OnPropertyChanged(nameof(IsMapEmpty));
        }
    }

    private void Add(CodeMapAnswer answer, IReadOnlySet<string>? replacingLinksOf)
    {
        // External assemblies go in one group, collapsed, as the classic IDE's Externals.
        if (answer.Nodes.Any(n => n.External && n.Category == "Assembly" && n.Parent is null) && !Map.Contains(CodeMap.ExternalsId))
        {
            Map.Add([new MapNode(CodeMap.ExternalsId, Localizer.Get("codeMap.externals", "Externals"), "Externals")]);
        }

        foreach (var node in answer.Nodes.Where(n => n.External && n.Category == "Assembly" && n.Parent is null))
        {
            node.Parent = CodeMap.ExternalsId;
        }

        Map.Add(answer.Nodes);
        Map.AddLinks(answer.Links, replacingLinksOf);
        UpdateLegend();
        OnPropertyChanged(nameof(IsMapEmpty));
    }

    private void UpdateLegend()
    {
        // A category whose last link is gone leaves (a cycle that was broken), unless it's hidden: that choice stays, and can be undone.
        var categories = Map.LinkCategories().ToList();
        foreach (var gone in Legend.Where(l => l.IsVisible && !categories.Contains(l.Category)).ToList())
        {
            Legend.Remove(gone);
        }

        foreach (var category in categories.Where(c => Legend.All(l => l.Category != c)))
        {
            Legend.Add(new CodeMapLegendItem(category, () =>
            {
                Map.HiddenCategories.Clear();
                Map.HiddenCategories.UnionWith(Legend.Where(l => !l.IsVisible).Select(l => l.Category));
                _ = RelayoutAsync(unpin: false, fit: false);
            }));
        }
    }

    /// <summary>Lays out what shows: by the language host (MSAGL), or here when there's none; nodes the user placed stay when nothing else changed.</summary>
    public async Task RelayoutAsync(bool unpin, bool fit)
    {
        var version = ++_layoutVersion;
        UpdateLegend();
        var visible = Map.VisibleNodes().ToList();
        // One line a pair of nodes, as the classic IDE draws it: its categories counted in its tooltip, its color the
        // category with the most dependencies (the most specific on a tie).
        var links = Map.VisibleLinks()
            .GroupBy(l => (l.Source, l.Target))
            .Select(g => new
            {
                g.Key.Source,
                g.Key.Target,
                Categories = g.GroupBy(l => l.Category).Select(c => (Category: c.Key, Count: c.Sum(l => l.Count)))
                    .OrderByDescending(c => c.Count).ThenBy(c => CategoryRank(c.Category)).ToList(),
            })
            .ToList();
        var groups = visible.Where(n => n.Expanded && Map.Children(n.Id).Any()).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        if (unpin)
        {
            foreach (var node in Map.Nodes)
            {
                node.Pinned = false;
            }
        }

        var boxes = new Dictionary<string, DgmlBounds>(StringComparer.Ordinal);
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> routes = [];
        if (visible.Count > 0 && visible.All(n => n.Pinned && n.Bounds is not null))
        {
            foreach (var node in visible)
            {
                boxes[node.Id] = node.Bounds!.Value;
            }
        }
        else if (visible.Count > 0)
        {
            var request = new LayoutRequest(
                [.. visible.Select(n =>
                {
                    var size = GraphCanvas.Measure(n.Label, Map.IsGroup(n), groups.Contains(n.Id));
                    return new LayoutNode(n.Id, size.Width, size.Height, n.Parent);
                })],
                [.. links.Select(l => new LayoutLink(l.Source, l.Target))],
                _direction);
            IsBusy = true;
            Status = visible.Count > 200 ? Localizer.Format("codeMap.layingOut", "Laying out {0} nodes…", visible.Count) : Status;
            LayoutResult? result;
            try
            {
                result = await _host.LayoutAsync(request, CancellationToken.None).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                // The host's layout failed: the simple one still shows the map.
                Error = Localizer.Format("codeMap.layoutFailed", "The layout failed, so a simpler one is shown: {0}", ex.Message);
                result = null;
            }
            finally
            {
                IsBusy = false;
                Status = null;
            }

            // A newer layout (another expand, while this one ran) draws instead.
            if (version != _layoutVersion)
            {
                return;
            }

            result ??= SimpleGraphLayout.Layout(request);
            foreach (var (id, box) in result.Boxes)
            {
                boxes[id] = box;
            }

            routes = result.Routes;
        }

        foreach (var node in visible)
        {
            if (boxes.TryGetValue(node.Id, out var box))
            {
                node.Bounds = box;
            }
        }

        _nodeVisuals.Clear();
        foreach (var node in visible.Where(n => boxes.ContainsKey(n.Id)))
        {
            var box = boxes[node.Id];
            _nodeVisuals.Add(new GraphNodeVisual(node.Id, node.Label, node.Category == DependencyGraph.ProjectCategory ? ProjectIconOf(node) : IconOf(node), node.Category)
            {
                Box = new Rect(box.X, box.Y, box.Width, box.Height),
                IsOpenGroup = groups.Contains(node.Id),
                CanToggle = Map.IsGroup(node),
                External = node.External || node.Category == DependencyGraph.TransitiveCategory,
                Parent = node.Parent,
                Problem = IsDependencyGraph && node.Attributes.ContainsKey("Cycle"),
                Warning = IsDependencyGraph && node.Attributes.ContainsKey("OtherVersions"),
                Tip = IsDependencyGraph ? TipOf(node) : null,
            });
        }

        _linkVisuals.Clear();
        for (var i = 0; i < links.Count; i++)
        {
            var route = i < routes.Count ? routes[i].Select(p => new Point(p.X, p.Y)).ToList() : [];
            _linkVisuals.Add(new GraphLinkVisual(links[i].Source, links[i].Target, links[i].Categories[0].Category, links[i].Categories.Sum(c => c.Count), route)
            {
                Categories = links[i].Categories,
            });
        }

        OnPropertyChanged(nameof(IsMapEmpty));
        LaidOut?.Invoke(this, fit);
    }

    /// <summary>
    /// Whether Show Related offers a relation for a node: a type's fields, members and derived types; a member's callers
    /// and containing type; a constructor has no bases or derived members. An assembly or namespace has none.
    /// </summary>
    public static bool CanRelate(MapNode node, string relation)
    {
        var type = node.Category is "Class" or "Record" or "Interface" or "Struct" or "Enum" or "Delegate" or "Module";
        var member = node.Category is "Method" or "Property" or "Field" or "Event" or "Operator" or "Constructor";
        return relation switch
        {
            "calls" or "references" => type || member,
            "callers" => member,
            "base" or "derived" => type || node.Category is "Method" or "Property" or "Event",
            "fields" or "members" => type && node.Category is not ("Enum" or "Delegate"),
            "containingType" => member || (type && node.Parent is { } parent && parent.Contains("|T:", StringComparison.Ordinal)),
            _ => false,
        };
    }

    private static int CategoryRank(string category) => category switch
    {
        "InheritsFrom" => 0,
        "Implements" => 1,
        "Calls" => 2,
        "References" => 3,
        _ => 4,
    };

    /// <summary>The icon of a node's category, as Class View shows the same symbols.</summary>
    public static string IconOf(MapNode node) => node.Category switch
    {
        DependencyGraph.PackageCategory or DependencyGraph.TransitiveCategory => "package",
        "Assembly" => "references",
        "Externals" => "folder",
        "Namespace" => "symbol-namespace",
        "Class" or "Record" => "symbol-class",
        "Interface" => "symbol-interface",
        "Struct" => "symbol-struct",
        "Enum" => "symbol-enum",
        "Delegate" => "symbol-delegate",
        "Module" => "symbol-module",
        "Method" or "Constructor" => "symbol-method",
        "Operator" => "symbol-operator",
        "Property" => "symbol-property",
        "Field" => "symbol-field",
        "Event" => "symbol-event",
        _ => "diagram",
    };
}
