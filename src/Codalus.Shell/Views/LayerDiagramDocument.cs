using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia;
using Codalus.DependencyValidation;
using Codalus.Shell.Controls;
using Codalus.Shell.Docking;
using Codalus.Shell.Editor;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.CodeMaps;
using Codalus.Workbench.Localization;
using LayoutNode = Codalus.Workbench.CodeMaps.LayoutNode;

namespace Codalus.Shell.Views;

/// <summary>A layer a combo box offers (the selected layer's container, or a dependency's target).</summary>
public sealed class LayerChoice(string? id, string name)
{
    public string? Id { get; } = id;

    public string Name { get; } = name;

    public override string ToString() => Name;
}

/// <summary>One of the selected layer's dependencies, in the side pane.</summary>
public sealed class LayerDependencyRow(LayerDependency dependency, string target, Action changed, Action<LayerDependency> remove) : ObservableObject
{
    public LayerDependency Dependency { get; } = dependency;

    public string Target { get; } = target;

    public bool BothWays
    {
        get => Dependency.Bidirectional;
        set
        {
            if (Dependency.Bidirectional != value)
            {
                Dependency.Bidirectional = value;
                OnPropertyChanged();
                changed();
            }
        }
    }

    public ICommand RemoveCommand { get; } = new RelayCommand(() => remove(dependency));

    public string RemoveLabel => Localizer.Format("layerDiagram.removeDependencyTo", "Remove the dependency to {0}", Target);
}

/// <summary>One of the selected layer's links to code, in the side pane.</summary>
public sealed class LayerLinkRow(LayerReference reference, Action<LayerReference> remove)
{
    public LayerReference Reference { get; } = reference;

    public string Name => Reference.Name;

    /// <summary>What it links: an assembly or project, a namespace, a type, or something validation doesn't read.</summary>
    public string Kind => Reference.Artifact?.Kind switch
    {
        ArtifactKind.Assembly => Localizer.Get("layerDiagram.link.assembly", "Project"),
        ArtifactKind.Namespace => Localizer.Get("layerDiagram.link.namespace", "Namespace"),
        ArtifactKind.Type => Localizer.Get("layerDiagram.link.type", "Type"),
        _ => Localizer.Get("layerDiagram.link.other", "Not validated"),
    };

    public string Icon => Reference.Artifact?.Kind switch
    {
        ArtifactKind.Assembly => "references",
        ArtifactKind.Namespace => "symbol-namespace",
        ArtifactKind.Type => "symbol-class",
        _ => "file",
    };

    public ICommand RemoveCommand { get; } = new RelayCommand(() => remove(reference));

    public string RemoveLabel => Localizer.Format("layerDiagram.removeLink", "Remove the link to {0}", Name);
}

/// <summary>Code that breaks the diagram, in its results list.</summary>
public sealed class LayerViolationRow(LayerViolationItem item, string layers)
{
    public LayerViolationItem Item { get; } = item;

    public string Rule => Item.Rule;

    public string Message => Item.Message;

    /// <summary>The file and line, or empty when it's the diagram's own.</summary>
    public string Where => Item.Uri is { } uri && Codalus.LanguageServices.Protocol.DocumentUris.ToPath(uri) is { } path
        ? $"{System.IO.Path.GetFileName(path)} ({Item.Line + 1})"
        : string.Empty;

    public string Layers { get; } = layers;

    public string AccessibleName => $"{Rule}: {Message} {Where}";
}

/// <summary>
/// A layer diagram (M78b, ADR 0142): the classic IDE's <c>.layerdiagram</c>, its layers (nested in each other) linked
/// to projects, namespaces and types, and the dependencies they're allowed. Validate runs the
/// <c>Codalus.DependencyValidation</c> analyzer over the solution in the C# language host and shows what breaks it;
/// Generate Dependencies draws the ones the code has. Layers' boxes save to the <c>.layerdiagram.layout</c> beside it.
/// </summary>
public sealed class LayerDiagramDocument : ShellDocument, ISavableDocument
{
    private static int s_untitled;

    private readonly ILayerDiagramHost _host;
    private readonly Func<string, Task<string?>> _pickSavePath;
    private readonly List<GraphNodeVisual> _nodeVisuals = [];
    private readonly List<GraphLinkVisual> _linkVisuals = [];
    private readonly Dictionary<string, IReadOnlyList<(double X, double Y)>> _routes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string From, string To), int> _uses = [];
    private int _layoutVersion;
    private TextFileFormat _format = TextFileFormat.Default;
    private string? _status;
    private string? _error;
    private string? _results;
    private string? _selectedId;
    private bool _busy;
    private bool _syncing;
    private LayerChoice? _selectedParent;
    private LayerChoice? _selectedTarget;

    public LayerDiagramDocument(string? path, ILayerDiagramHost host, Func<string, Task<string?>> pickSavePath)
    {
        Path = path;
        _host = host;
        _pickSavePath = pickSavePath;
        Id = path is null ? "layerdiagram:untitled:" + Interlocked.Increment(ref s_untitled) : IdFor(path);
        Title = path is null ? Localizer.Format("layerDiagram.untitled", "LayerDiagram{0}.layerdiagram", s_untitled) : System.IO.Path.GetFileName(path);
        AddLayerCommand = new RelayCommand(() => AddLayer(Localizer.Get("layerDiagram.newLayer", "Layer")));
        RemoveCommand = new RelayCommand(() => Remove(_selectedId is null ? [] : [_selectedId]), () => Selected is not null);
        ValidateCommand = new RelayCommand(() => _ = ValidateAsync(), () => !_busy);
        GenerateDependenciesCommand = new RelayCommand(() => _ = GenerateDependenciesAsync(), () => !_busy);
        RelayoutCommand = new RelayCommand(() => _ = RelayoutAsync(all: true, fit: true));
        AddDependencyCommand = new RelayCommand(AddDependency, () => Selected is not null && _selectedTarget?.Id is not null);
        OpenViolationCommand = new RelayCommand(row => Open(row as LayerViolationRow));
    }

    public override string Kind => "layerDiagram";

    public override string? FilePath => Path;

    public override string? TabIcon => "layers";

    /// <summary>The file, or null until an untitled diagram is saved.</summary>
    public string? Path { get; private set; }

    /// <inheritdoc/>
    public bool IsUntitled => Path is null;

    public static string IdFor(string path) => "layerdiagram:" + path;

    public static bool IsLayerDiagram(string path) => path.EndsWith(".layerdiagram", StringComparison.OrdinalIgnoreCase);

    public LayerDiagram Diagram { get; private set; } = LayerDiagram.CreateEmpty();

    public LayerDiagramLayout Layout { get; private set; } = new();

    public IReadOnlyList<GraphNodeVisual> NodeVisuals => _nodeVisuals;

    public IReadOnlyList<GraphLinkVisual> LinkVisuals => _linkVisuals;

    /// <summary>The diagram was drawn again: true when the view should zoom to fit it.</summary>
    public event EventHandler<bool>? LaidOut;

    /// <summary>The view should select this layer (one just added).</summary>
    public event EventHandler<string>? SelectionRequested;

    /// <summary>An untitled diagram was saved for the first time, at this path.</summary>
    public event EventHandler<string>? SavedAs;

    /// <summary>Add Dependency Validation: the shell adds the analyzer's package and the diagram to the solution's projects.</summary>
    public Func<LayerDiagramDocument, Task>? AddValidation { get; set; }

    public ObservableCollection<LayerViolationRow> Violations { get; } = [];

    public ObservableCollection<LayerDependencyRow> Dependencies { get; } = [];

    public ObservableCollection<LayerLinkRow> Links { get; } = [];

    public ObservableCollection<LayerChoice> ParentChoices { get; } = [];

    public ObservableCollection<LayerChoice> TargetChoices { get; } = [];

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

    /// <summary>What the last Validate found, or null before one ran.</summary>
    public string? Results
    {
        get => _results;
        private set
        {
            if (SetProperty(ref _results, value))
            {
                OnPropertyChanged(nameof(HasResults));
            }
        }
    }

    public bool HasResults => _results is not null;

    public bool IsBusy
    {
        get => _busy;
        private set
        {
            if (SetProperty(ref _busy, value))
            {
                ((RelayCommand)ValidateCommand).RaiseCanExecuteChanged();
                ((RelayCommand)GenerateDependenciesCommand).RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsDiagramEmpty => Diagram.Layers.Count == 0;

    public string EmptyText => Localizer.Get("layerDiagram.empty", "This diagram has no layers yet. Use Add Layer, or Add to Layer Diagram on a project in Solution Explorer or a namespace or type in Class View.");

    public Layer? Selected => _selectedId is null ? null : Diagram.Find(_selectedId);

    public bool HasSelection => Selected is not null;

    public bool HasNoSelection => Selected is null;

    public string? SelectedId
    {
        get => _selectedId;
        set
        {
            if (SetProperty(ref _selectedId, value))
            {
                ((RelayCommand)RemoveCommand).RaiseCanExecuteChanged();
                RefreshSelection();
            }
        }
    }

    /// <summary>The selected layer's name; renaming it redraws the diagram.</summary>
    public string SelectedName
    {
        get => Selected?.Name ?? string.Empty;
        set
        {
            if (Selected is { } layer && value is { Length: > 0 } && layer.Name != value)
            {
                layer.Name = value;
                Changed(relayout: false);
                RefreshChoices();
            }
        }
    }

    /// <summary>The layer the selected one is inside, or the "(none)" choice at the top.</summary>
    public LayerChoice? SelectedParent
    {
        get => _selectedParent;
        set
        {
            if (!SetProperty(ref _selectedParent, value) || _syncing || value is null || Selected is not { } layer)
            {
                return;
            }

            var target = value.Id is null ? null : Diagram.Find(value.Id);
            if (Diagram.ParentOf(layer) == target)
            {
                return;
            }

            Move(layer, target);
        }
    }

    public LayerChoice? SelectedTarget
    {
        get => _selectedTarget;
        set
        {
            if (SetProperty(ref _selectedTarget, value))
            {
                ((RelayCommand)AddDependencyCommand).RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The namespaces the layer's code mustn't use (Forbidden Namespace Dependencies), <c>;</c>-separated.</summary>
    public string ForbiddenDependencies
    {
        get => Join(Selected?.ForbiddenNamespaceDependencies);
        set => SetRule(l => l.ForbiddenNamespaceDependencies, value);
    }

    /// <summary>The namespaces the layer's code mustn't be in (Forbidden Namespaces).</summary>
    public string ForbiddenNamespaces
    {
        get => Join(Selected?.ForbiddenNamespaces);
        set => SetRule(l => l.ForbiddenNamespaces, value);
    }

    /// <summary>The namespaces the layer's code must be in (Required Namespaces).</summary>
    public string RequiredNamespaces
    {
        get => Join(Selected?.RequiredNamespaces);
        set => SetRule(l => l.RequiredNamespaces, value);
    }

    public ICommand AddLayerCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand ValidateCommand { get; }

    public ICommand GenerateDependenciesCommand { get; }

    public ICommand RelayoutCommand { get; }

    public ICommand AddDependencyCommand { get; }

    public ICommand OpenViolationCommand { get; }

    /// <summary>Reads the diagram and its layout file; layers without a box are laid out.</summary>
    public async Task LoadAsync()
    {
        if (Path is null)
        {
            await RelayoutAsync(all: false, fit: true).ConfigureAwait(true);
            return;
        }

        try
        {
            string text;
            (text, _format) = await TextFiles.ReadAsync(Path, CancellationToken.None).ConfigureAwait(true);
            Diagram = LayerDiagram.Parse(text);
            var layoutPath = LayerDiagramLayout.PathFor(Path);
            Layout = File.Exists(layoutPath)
                ? LayerDiagramLayout.Parse((await TextFiles.ReadAsync(layoutPath, CancellationToken.None).ConfigureAwait(true)).Text)
                : new LayerDiagramLayout();
            Error = null;
            IsModified = false;
            OnPropertyChanged(nameof(IsDiagramEmpty));
            await RelayoutAsync(all: false, fit: true).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            Error = Localizer.Format("layerDiagram.couldNotRead", "This file couldn't be read as a layer diagram: {0}", ex.Message);
        }
    }

    /// <summary>A new layer at the top, to the right of the others; returns it, selected.</summary>
    public Layer AddLayer(string name)
    {
        var layer = new Layer { Name = UniqueName(name) };
        Diagram.Layers.Add(layer);
        var extent = Layout.Boxes.Values.Aggregate((Right: 0d, Top: double.MaxValue), (a, b) => (Math.Max(a.Right, b.X + b.Width), Math.Min(a.Top, b.Y)));
        var size = SizeOf(layer, group: false);
        Layout.Boxes[layer.Id] = new DgmlBounds(extent.Right + (extent.Right > 0 ? 32 : 16), extent.Top == double.MaxValue ? 16 : extent.Top, size.Width, size.Height);
        Changed(relayout: false);
        SelectedId = layer.Id;
        SelectionRequested?.Invoke(this, layer.Id);
        return layer;
    }

    /// <summary>
    /// Add to Layer Diagram: the link goes to the selected layer, or to a new layer named after it, as dragging it onto
    /// the classic IDE's diagram does.
    /// </summary>
    public void AddLink(LayerReference reference)
    {
        var id = reference.Artifact?.ToDgmlId();
        if (id is not null && Diagram.AllLayers.FirstOrDefault(l => l.References.Any(r => r.Artifact?.ToDgmlId() == id)) is { } linked)
        {
            Status = Localizer.Format("layerDiagram.alreadyLinked", "{0} is already in the layer {1}.", reference.Name, linked.Name);
            SelectedId = linked.Id;
            return;
        }

        // A selected layer with no code yet (one Add Layer just made) takes the link; otherwise the code gets a layer of its own, so
        // adding one project after another doesn't pile them into the first one's layer (QA, M78b).
        var layer = Selected is { References.Count: 0 } empty ? empty : AddLayer(reference.Name);
        layer.References.Add(reference);
        Status = Localizer.Format("layerDiagram.linked", "{0} was added to the layer {1}.", reference.Name, layer.Name);
        Changed(relayout: false);
        RefreshSelection();
    }

    /// <summary>Takes layers off the diagram, with what's in them and the dependencies on them.</summary>
    public void Remove(IReadOnlyList<string> ids)
    {
        var removed = ids.Select(Diagram.Find).OfType<Layer>().SelectMany(l => l.SelfAndDescendants).Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        if (removed.Count == 0)
        {
            return;
        }

        foreach (var id in ids)
        {
            if (Diagram.Find(id) is { } layer)
            {
                (Diagram.ParentOf(layer)?.Children ?? Diagram.Layers).Remove(layer);
            }
        }

        foreach (var layer in Diagram.AllLayers)
        {
            layer.Dependencies.RemoveAll(d => removed.Contains(d.Target));
        }

        foreach (var id in removed)
        {
            Layout.Boxes.Remove(id);
        }

        SelectedId = null;
        Changed(relayout: false);
    }

    /// <summary>Puts a layer inside another (or at the top), unless that's inside it; the diagram is laid out again.</summary>
    public void Move(Layer layer, Layer? into)
    {
        if (into is not null && layer.SelfAndDescendants.Contains(into))
        {
            return;
        }

        (Diagram.ParentOf(layer)?.Children ?? Diagram.Layers).Remove(layer);
        (into?.Children ?? Diagram.Layers).Add(layer);
        Changed(relayout: true);
        RefreshSelection();
    }

    /// <summary>A dependency from the selected layer to the one chosen.</summary>
    public void AddDependency()
    {
        if (Selected is not { } layer || _selectedTarget?.Id is not { } target)
        {
            return;
        }

        if (layer.Dependencies.All(d => d.Target != target))
        {
            layer.Dependencies.Add(new LayerDependency { Target = target });
            Changed(relayout: false);
        }

        RefreshSelection();
    }

    /// <summary>The user moved layers: where they are now is kept, and saved.</summary>
    public void Moved(IReadOnlyList<string> ids)
    {
        foreach (var visual in _nodeVisuals)
        {
            Layout.Boxes[visual.Id] = new DgmlBounds(visual.Box.X, visual.Box.Y, visual.Box.Width, visual.Box.Height);
        }

        foreach (var layer in Diagram.AllLayers.Where(l => ids.Contains(l.Id)))
        {
            foreach (var dependency in layer.Dependencies)
            {
                _routes.Remove(dependency.Id);
            }
        }

        foreach (var dependency in Diagram.AllLayers.SelectMany(l => l.Dependencies).Where(d => ids.Contains(d.Target)))
        {
            _routes.Remove(dependency.Id);
        }

        IsModified = true;
    }

    /// <summary>Validate: what the solution's code does that the diagram doesn't allow.</summary>
    public async Task ValidateAsync()
    {
        if (await RequestAsync(LayerValidationModes.Validate, Localizer.Get("layerDiagram.validating", "Validating the code against the layer diagram…")).ConfigureAwait(true) is not { } answer)
        {
            return;
        }

        Violations.Clear();
        foreach (var violation in answer.Violations)
        {
            var names = string.Join(" → ", new[] { Names(violation.FromLayers), Names(violation.ToLayers) }.Where(n => n.Length > 0));
            Violations.Add(new LayerViolationRow(violation, names));
        }

        Results = answer.Violations.Count switch
        {
            0 => Localizer.Get("layerDiagram.noProblems", "The code follows the layer diagram."),
            1 => Localizer.Get("layerDiagram.oneProblem", "1 problem found."),
            var n => Localizer.Format("layerDiagram.problems", "{0} problems found.", n),
        };
        Draw(fit: false);
    }

    /// <summary>Generate Dependencies: a dependency for each pair of layers whose code uses the other's, as the classic IDE adds them.</summary>
    public async Task GenerateDependenciesAsync()
    {
        if (await RequestAsync(LayerValidationModes.Dependencies, Localizer.Get("layerDiagram.generating", "Finding the dependencies between the layers' code…")).ConfigureAwait(true) is not { } answer)
        {
            return;
        }

        _uses.Clear();
        var added = 0;
        foreach (var use in answer.Dependencies)
        {
            _uses[(use.From, use.To)] = use.Count;
            if (Diagram.Find(use.From) is { } from && Diagram.Find(use.To) is not null && from.Dependencies.All(d => d.Target != use.To))
            {
                from.Dependencies.Add(new LayerDependency { Target = use.To });
                added++;
            }
        }

        Status = added switch
        {
            0 => Localizer.Get("layerDiagram.noNewDependencies", "The diagram already shows every dependency the code has."),
            1 => Localizer.Get("layerDiagram.oneDependencyAdded", "1 dependency was added."),
            _ => Localizer.Format("layerDiagram.dependenciesAdded", "{0} dependencies were added.", added),
        };
        if (added > 0)
        {
            // Laid out again, top-down by the new arrows: new layers sit in a row, where an arrow between the first and
            // the third ran under the second and couldn't be seen (QA, M78b).
            Changed(relayout: false);
            RefreshSelection();
            await RelayoutAsync(all: true, fit: true);
        }
        else
        {
            Draw(fit: false);
        }
    }

    public async Task SaveAsync()
    {
        var path = Path ?? await _pickSavePath(Title).ConfigureAwait(true);
        if (path is null)
        {
            throw new OperationCanceledException();
        }

        await TextFiles.WriteAsync(path, Diagram.Write(), _format, CancellationToken.None).ConfigureAwait(true);
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        await TextFiles.WriteAsync(LayerDiagramLayout.PathFor(path), Layout.Write(Diagram, name, _routes), _format, CancellationToken.None).ConfigureAwait(true);
        Error = null;
        IsModified = false;
        if (Path is null)
        {
            Path = path;
            Id = IdFor(path);
            Title = System.IO.Path.GetFileName(path);
            OnPropertyChanged(nameof(FilePath));
            SavedAs?.Invoke(this, path);
        }
    }

    /// <summary>The diagram as the analyzer reads it, with what's not saved yet.</summary>
    public string Text => Diagram.Write();

    /// <summary>Opens a violation's code.</summary>
    public void Open(LayerViolationRow? row)
    {
        if (row?.Item.Uri is { } uri)
        {
            _host.Open(uri, row.Item.Line, row.Item.Character);
        }
    }

    public Task AddValidationAsync() => AddValidation?.Invoke(this) ?? Task.CompletedTask;

    private async Task<LayerValidationAnswer?> RequestAsync(string mode, string status)
    {
        IsBusy = true;
        Status = status;
        try
        {
            var answer = await _host.ValidateAsync(Diagram.Write(), Path ?? Title, mode, CancellationToken.None).ConfigureAwait(true);
            if (answer is null)
            {
                Error = Localizer.Get("layerDiagram.noHost", "Validating a layer diagram needs a solution with C# or Visual Basic projects open, and its language service running.");
                return null;
            }

            if (answer.Error is { } error)
            {
                Error = Localizer.Format("layerDiagram.couldNotValidate", "The layer diagram couldn't be validated: {0}", error);
                return null;
            }

            Error = null;
            return answer;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error = Localizer.Format("layerDiagram.couldNotValidate", "The layer diagram couldn't be validated: {0}", ex.Message);
            return null;
        }
        finally
        {
            IsBusy = false;
            Status = null;
        }
    }

    /// <summary>Something changed: the diagram is modified, drawn again (laid out again when layers moved in or out of others).</summary>
    private void Changed(bool relayout)
    {
        IsModified = true;
        OnPropertyChanged(nameof(IsDiagramEmpty));
        if (relayout)
        {
            _ = RelayoutAsync(all: true, fit: false);
        }
        else
        {
            Draw(fit: false);
        }
    }

    /// <summary>
    /// Lays the diagram out (MSAGL, in the C# language host, or here when there's none): all of it, or only when a layer
    /// has no box yet.
    /// </summary>
    public async Task RelayoutAsync(bool all, bool fit)
    {
        var version = ++_layoutVersion;
        var layers = Diagram.AllLayers.ToList();
        if (layers.Count == 0 || (!all && layers.All(l => Layout.Boxes.ContainsKey(l.Id))))
        {
            Draw(fit);
            return;
        }

        var request = new LayoutRequest(
            [.. layers.Select(l =>
            {
                var size = SizeOf(l, group: l.Children.Count > 0);
                return new LayoutNode(l.Id, size.Width, size.Height, Diagram.ParentOf(l)?.Id);
            })],
            [.. layers.SelectMany(l => l.Dependencies.Where(d => Diagram.Find(d.Target) is not null).Select(d => new LayoutLink(l.Id, d.Target)))],
            "TopToBottom");
        IsBusy = true;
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
            Error = Localizer.Format("codeMap.layoutFailed", "The layout failed, so a simpler one is shown: {0}", ex.Message);
            result = null;
        }
        finally
        {
            IsBusy = false;
        }

        if (version != _layoutVersion)
        {
            return;
        }

        result ??= SimpleGraphLayout.Layout(request);
        _routes.Clear();
        foreach (var (id, box) in result.Boxes)
        {
            Layout.Boxes[id] = box;
        }

        var dependencies = layers.SelectMany(l => l.Dependencies.Where(d => Diagram.Find(d.Target) is not null)).ToList();
        for (var i = 0; i < dependencies.Count && i < result.Routes.Count; i++)
        {
            if (result.Routes[i].Count >= 2)
            {
                _routes[dependencies[i].Id] = result.Routes[i];
            }
        }

        Draw(fit);
    }

    /// <summary>Builds what the canvas draws from the diagram, its boxes and the last validation.</summary>
    private void Draw(bool fit)
    {
        var layers = Diagram.AllLayers.ToList();
        foreach (var layer in layers.Where(l => !Layout.Boxes.ContainsKey(l.Id)))
        {
            var size = SizeOf(layer, group: layer.Children.Count > 0);
            Layout.Boxes[layer.Id] = new DgmlBounds(16, 16, size.Width, size.Height);
        }

        // A layer holds its nested layers' boxes, with room for its header (deepest first, so each holds the next).
        foreach (var layer in layers.Where(l => l.Children.Count > 0).OrderByDescending(Depth))
        {
            var box = Layout.Boxes[layer.Id];
            var inside = layer.Children.Select(c => Layout.Boxes[c.Id]).Aggregate((a, b) => Union(a, b));
            var needed = new DgmlBounds(inside.X - SimpleGraphLayout.Padding, inside.Y - GraphCanvas.HeaderHeight - SimpleGraphLayout.Padding, inside.Width + (SimpleGraphLayout.Padding * 2), inside.Height + GraphCanvas.HeaderHeight + (SimpleGraphLayout.Padding * 2));
            Layout.Boxes[layer.Id] = Union(box, needed);
        }

        var broken = Violations.SelectMany(v => v.Item.FromLayers).ToHashSet(StringComparer.Ordinal);
        _nodeVisuals.Clear();
        foreach (var layer in layers)
        {
            var box = Layout.Boxes[layer.Id];
            var links = layer.References.Count;
            _nodeVisuals.Add(new GraphNodeVisual(layer.Id, layer.Name, "layers", "Layer")
            {
                Box = new Rect(box.X, box.Y, box.Width, box.Height),
                IsOpenGroup = layer.Children.Count > 0,
                Parent = Diagram.ParentOf(layer)?.Id,
                Problem = broken.Contains(layer.Id),
                Tip = links switch
                {
                    0 => Localizer.Format("layerDiagram.tip.noLinks", "{0}: no code is linked to it", layer.Name),
                    1 => Localizer.Format("layerDiagram.tip.oneLink", "{0}: linked to {1}", layer.Name, layer.References[0].Name),
                    _ => Localizer.Format("layerDiagram.tip.links", "{0}: {1} links", layer.Name, links),
                },
            });
        }

        _linkVisuals.Clear();
        foreach (var layer in layers)
        {
            foreach (var dependency in layer.Dependencies)
            {
                if (Diagram.Find(dependency.Target) is not { } target)
                {
                    continue;
                }

                var route = _routes.TryGetValue(dependency.Id, out var points) ? points.Select(p => new Point(p.X, p.Y)).ToList() : [];
                var category = dependency.Bidirectional ? "Bidirectional" : "Dependency";
                var count = _uses.GetValueOrDefault((layer.Id, target.Id)) + (dependency.Bidirectional ? _uses.GetValueOrDefault((target.Id, layer.Id)) : 0);
                _linkVisuals.Add(new GraphLinkVisual(layer.Id, target.Id, category, Math.Max(1, count), route)
                {
                    BothWays = dependency.Bidirectional,
                    Tip = count > 0
                        ? Localizer.Format("layerDiagram.tip.dependencyUses", "{0} → {1}: {2} uses", layer.Name, target.Name, count)
                        : Localizer.Format("layerDiagram.tip.dependency", "{0} → {1}", layer.Name, target.Name),
                });
            }
        }

        // What breaks it: one red line a pair of layers, between the most specific layers named.
        foreach (var pair in Violations.Where(v => v.Rule == "DV0001")
            .SelectMany(v => v.Item.FromLayers.SelectMany(f => v.Item.ToLayers.Select(t => (From: f, To: t))))
            .Where(p => p.From != p.To && Diagram.Find(p.From) is not null && Diagram.Find(p.To) is not null)
            .GroupBy(p => p))
        {
            var (from, to) = (Diagram.Find(pair.Key.From)!, Diagram.Find(pair.Key.To)!);
            _linkVisuals.Add(new GraphLinkVisual(from.Id, to.Id, "Violation", pair.Count(), [])
            {
                Tip = Localizer.Format("layerDiagram.tip.violation", "{0} → {1}: {2} uses the diagram doesn't allow", from.Name, to.Name, pair.Count()),
            });
        }

        OnPropertyChanged(nameof(IsDiagramEmpty));
        LaidOut?.Invoke(this, fit);
    }

    private int Depth(Layer layer)
    {
        var depth = 0;
        for (var at = Diagram.ParentOf(layer); at is not null && depth < 64; at = Diagram.ParentOf(at))
        {
            depth++;
        }

        return depth;
    }

    private static DgmlBounds Union(DgmlBounds a, DgmlBounds b)
    {
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        return new DgmlBounds(x, y, Math.Max(a.X + a.Width, b.X + b.Width) - x, Math.Max(a.Y + a.Height, b.Y + b.Height) - y);
    }

    /// <summary>A layer's box for its name: at least the classic IDE's (2 by 0.75 inches) for a layer on its own.</summary>
    private static Size SizeOf(Layer layer, bool group)
    {
        var measured = GraphCanvas.Measure(layer.Name, canToggle: false, group);
        return group ? measured : new Size(Math.Max(measured.Width, 160), 56);
    }

    private string UniqueName(string name)
    {
        var names = Diagram.AllLayers.Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(name))
        {
            return name;
        }

        for (var i = 2; ; i++)
        {
            if (!names.Contains(name + i))
            {
                return name + i;
            }
        }
    }

    private string Names(IReadOnlyList<string> ids) => string.Join(", ", ids.Select(id => Diagram.Find(id)?.Name).OfType<string>());

    private static string Join(List<string>? values) => values is null ? string.Empty : string.Join("; ", values);

    private void SetRule(Func<Layer, List<string>> rule, string value)
    {
        if (Selected is not { } layer)
        {
            return;
        }

        var list = rule(layer);
        var values = (value ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (!list.SequenceEqual(values, StringComparer.Ordinal))
        {
            list.Clear();
            list.AddRange(values);
            IsModified = true;
        }
    }

    private void RefreshSelection()
    {
        Dependencies.Clear();
        Links.Clear();
        if (Selected is { } layer)
        {
            foreach (var dependency in layer.Dependencies)
            {
                if (Diagram.Find(dependency.Target) is { } target)
                {
                    Dependencies.Add(new LayerDependencyRow(dependency, target.Name, () => Changed(relayout: false), d =>
                    {
                        layer.Dependencies.Remove(d);
                        Changed(relayout: false);
                        RefreshSelection();
                    }));
                }
            }

            foreach (var reference in layer.References)
            {
                Links.Add(new LayerLinkRow(reference, r =>
                {
                    layer.References.Remove(r);
                    Changed(relayout: false);
                    RefreshSelection();
                }));
            }
        }

        RefreshChoices();
        foreach (var name in new[] { nameof(Selected), nameof(HasSelection), nameof(HasNoSelection), nameof(SelectedName), nameof(ForbiddenDependencies), nameof(ForbiddenNamespaces), nameof(RequiredNamespaces) })
        {
            OnPropertyChanged(name);
        }

        ((RelayCommand)AddDependencyCommand).RaiseCanExecuteChanged();
    }

    private void RefreshChoices()
    {
        _syncing = true;
        try
        {
            ParentChoices.Clear();
            TargetChoices.Clear();
            if (Selected is not { } layer)
            {
                SelectedParent = null;
                SelectedTarget = null;
                return;
            }

            var top = new LayerChoice(null, Localizer.Get("layerDiagram.topLevel", "(the diagram)"));
            ParentChoices.Add(top);
            var inside = layer.SelfAndDescendants.ToHashSet();
            foreach (var other in Diagram.AllLayers.Where(l => !inside.Contains(l)))
            {
                ParentChoices.Add(new LayerChoice(other.Id, other.Name));
            }

            foreach (var other in Diagram.AllLayers.Where(l => l != layer && layer.Dependencies.All(d => d.Target != l.Id)))
            {
                TargetChoices.Add(new LayerChoice(other.Id, other.Name));
            }

            var parent = Diagram.ParentOf(layer);
            SelectedParent = ParentChoices.FirstOrDefault(c => c.Id == parent?.Id) ?? top;
            SelectedTarget = TargetChoices.FirstOrDefault();
        }
        finally
        {
            _syncing = false;
        }
    }
}
