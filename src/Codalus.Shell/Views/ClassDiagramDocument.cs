using System.Windows.Input;
using Avalonia;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Controls;
using Codalus.Shell.Docking;
using Codalus.Shell.Editor;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.CodeMaps;
using Codalus.Workbench.Localization;
using Range = Codalus.LanguageServices.Protocol.Range;

namespace Codalus.Shell.Views;

/// <summary>What a new type is called, its access level, its project and its file (null: a new file named after it).</summary>
public sealed record NewTypeChoice(string Name, string Accessibility, string Project, string? File);

/// <summary>
/// What a class diagram asks of the IDE (M78c): the C# language host's types and edits, the shell's undo across files,
/// the new-type dialog, going to code.
/// </summary>
public interface IClassDiagramHost
{
    /// <summary>The types or names asked for; null when no language host is running.</summary>
    Task<ClassDiagramResult?> RequestAsync(ClassDiagramParams request, CancellationToken cancellationToken);

    /// <summary>The change an edit makes; null when no language host is running.</summary>
    Task<ClassDiagramEditResult?> EditAsync(ClassDiagramEditParams edit, CancellationToken cancellationToken);

    /// <summary>Applies a change to the code as one step that undoes in every file; null when it couldn't be applied.</summary>
    Task<WorkspaceTransaction?> ApplyAsync(string title, WorkspaceEdit edit);

    Task<bool> UndoAsync(WorkspaceTransaction transaction, bool redo);

    /// <summary>The new-type dialog, like the classic IDE's: null when cancelled.</summary>
    Task<NewTypeChoice?> AskNewTypeAsync(string kind, string? project);

    void Open(string uri, Range range);

    /// <summary>Where a Class View item dragged onto the diagram is declared; null for one with no code (a namespace, a project).</summary>
    Task<CodeMapSymbol?> ClassViewSymbolAsync(string project, string id);

    /// <summary>Tells the user why a change to the code couldn't be made.</summary>
    void ShowError(string message);
}

/// <summary>How a shape's members are written (the classic IDE's Change Members Format).</summary>
public enum ClassMemberFormat
{
    Name,
    NameAndType,
    Signature,
}

/// <summary>
/// A class diagram (M78c, D71): the classic IDE's <c>.cd</c> file, its types drawn as the code has them (the C# language
/// host's <c>codalus/classDiagram</c>), and changes to the code made from it (<c>codalus/classDiagramEdit</c>): a member
/// added, renamed, retyped or deleted, a base class or an interface, a new type. Every change, to the diagram or to the
/// code, is one step of the diagram's undo, which puts every file the change touched back as it was.
/// </summary>
public sealed class ClassDiagramDocument : ShellDocument, ISavableDocument
{
    private static int s_untitled;

    /// <summary>The compartments, in the order the classic IDE draws them, with the member kinds each holds.</summary>
    private static readonly (string Id, string[] Kinds)[] s_compartments =
    [
        ("Fields", ["Field"]),
        ("Properties", ["Property"]),
        ("Methods", ["Constructor", "Destructor", "Method", "Operator"]),
        ("Events", ["Event"]),
        ("Nested Types", ["NestedType"]),
    ];

    private readonly IClassDiagramHost _host;
    private readonly Func<string, Task<string?>> _pickSavePath;
    private readonly Dictionary<string, ClassDiagramType> _types = new(StringComparer.Ordinal);
    private readonly HashSet<string> _missing = new(StringComparer.Ordinal);
    private readonly List<ClassShapeVisual> _shapeVisuals = [];
    private readonly List<ClassLineVisual> _lineVisuals = [];
    private readonly List<Step> _undo = [];
    private readonly List<Step> _redo = [];
    private TextFileFormat _format = TextFileFormat.Default with { LineEnding = "\r\n" };
    private string _current;
    private int _refreshVersion;
    private string? _status;
    private string? _error;
    private string? _selectedShape;
    private string? _selectedMember;
    private bool _busy;
    private ClassMemberFormat _memberFormat = ClassMemberFormat.NameAndType;
    private string? _armedTool;

    /// <summary>One step of the diagram's undo: the diagram before and after it, and the change to the code it made.</summary>
    private sealed record Step(string Title, string Before, string After, WorkspaceTransaction? Code);

    public ClassDiagramDocument(string? path, IClassDiagramHost host, Func<string, Task<string?>> pickSavePath)
    {
        Path = path;
        _host = host;
        _pickSavePath = pickSavePath;
        Id = path is null ? "classdiagram:untitled:" + Interlocked.Increment(ref s_untitled) : IdFor(path);
        Title = path is null ? Localizer.Format("classDiagram.untitled", "ClassDiagram{0}.cd", s_untitled) : System.IO.Path.GetFileName(path);
        _current = Diagram.Write();
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync(fit: false));
        LayoutCommand = new RelayCommand(() => LayOut());
        UndoCommand = new RelayCommand(() => _ = UndoAsync(), () => CanUndo);
        RedoCommand = new RelayCommand(() => _ = RedoAsync(), () => CanRedo);
    }

    public override string Kind => "classDiagram";

    public override string? FilePath => Path;

    public override string? TabIcon => "symbol-class";

    /// <summary>The file, or null until an untitled diagram is saved.</summary>
    public string? Path { get; private set; }

    /// <inheritdoc/>
    public bool IsUntitled => Path is null;

    public static string IdFor(string path) => "classdiagram:" + path;

    public static bool IsClassDiagram(string path) => path.EndsWith(".cd", StringComparison.OrdinalIgnoreCase);

    public ClassDiagramFile Diagram { get; private set; } = ClassDiagramFile.Empty();

    /// <summary>The project new types go to by default (the one the diagram is in, or the one it was made for).</summary>
    public string? Project { get; set; }

    public IReadOnlyList<ClassShapeVisual> ShapeVisuals => _shapeVisuals;

    public IReadOnlyList<ClassLineVisual> LineVisuals => _lineVisuals;

    /// <summary>The types the diagram draws, as the code has them now, by full name.</summary>
    public IReadOnlyDictionary<string, ClassDiagramType> Types => _types;

    /// <summary>The diagram was drawn again: true when the view should zoom to fit it.</summary>
    public event EventHandler<bool>? Drawn;

    /// <summary>The view should select this shape (and member).</summary>
    public event EventHandler<(string Shape, string? Member)>? SelectionRequested;

    /// <summary>The selected type or member changed, or what the code has for them (Class Details follows it).</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>An untitled diagram was saved for the first time, at this path.</summary>
    public event EventHandler<string>? SavedAs;

    public ICommand RefreshCommand { get; }

    public ICommand LayoutCommand { get; }

    public ICommand UndoCommand { get; }

    public ICommand RedoCommand { get; }

    public bool CanUndo => _undo.Count > 0 && !_busy;

    public bool CanRedo => _redo.Count > 0 && !_busy;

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
        private set
        {
            if (SetProperty(ref _busy, value))
            {
                RaiseUndoChanged();
            }
        }
    }

    public bool IsDiagramEmpty => Diagram.Shapes.Count == 0;

    public string EmptyText => Localizer.Get("classDiagram.empty", "This diagram has no types yet. Drag files or types here from Solution Explorer or Class View, or create one from the Toolbox.");

    /// <summary>How members are written: name, name and type (the default), or the full signature.</summary>
    public ClassMemberFormat MemberFormat
    {
        get => _memberFormat;
        set
        {
            if (SetProperty(ref _memberFormat, value))
            {
                Draw(fit: false);
            }
        }
    }

    /// <summary>
    /// The Toolbox's armed item while the diagram is active: a kind of type (<c>Class</c>, <c>Interface</c>…) a click on
    /// the diagram creates there, or <c>Inheritance</c> or <c>Association</c>, which join two shapes; null for none.
    /// </summary>
    public string? ArmedTool
    {
        get => _armedTool;
        set => SetProperty(ref _armedTool, value);
    }

    /// <summary>The armed Toolbox item was used (or cancelled): the Toolbox goes back to the Pointer.</summary>
    public event EventHandler? ToolUsed;

    public void UseTool()
    {
        ArmedTool = null;
        ToolUsed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A Toolbox item dropped or picked: a type made (at the point, else beside the shapes), or a line armed.</summary>
    public async Task UseToolboxItemAsync(string tool, Point? at)
    {
        if (tool is ConnectInheritance or ConnectAssociation)
        {
            ArmedTool = tool;
            Status = Localizer.Get("classDiagram.connectHint", "Click the shape it starts at, then the one it goes to (Esc cancels).");
            return;
        }

        UseTool();
        await NewTypeAsync(tool, at).ConfigureAwait(true);
    }

    public const string ConnectInheritance = "Inheritance";

    public const string ConnectAssociation = "Association";

    public string? SelectedShape => _selectedShape;

    public string? SelectedMemberId => _selectedMember;

    /// <summary>The selected type, as the code has it (null: none, or one the solution doesn't have).</summary>
    public ClassDiagramType? SelectedType => _selectedShape is { } name ? _types.GetValueOrDefault(name) : null;

    public ClassDiagramMember? SelectedMember => SelectedType?.Members.FirstOrDefault(m => m.Id == _selectedMember);

    /// <summary>The canvas's selection: a shape, and one of its members or none.</summary>
    public void Select(string? shape, string? member)
    {
        if (_selectedShape == shape && _selectedMember == member)
        {
            return;
        }

        _selectedShape = shape;
        _selectedMember = member;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ loading and saving

    /// <summary>Reads the diagram, then asks the code for its types.</summary>
    public async Task LoadAsync()
    {
        if (Path is not null)
        {
            try
            {
                string text;
                (text, _format) = await TextFiles.ReadAsync(Path, CancellationToken.None).ConfigureAwait(true);
                Diagram = ClassDiagramFile.Parse(text);
                _current = Diagram.Write();
                Error = null;
                IsModified = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                Error = Localizer.Format("classDiagram.couldNotRead", "This file couldn't be read as a class diagram: {0}", ex.Message);
                return;
            }
        }

        OnPropertyChanged(nameof(IsDiagramEmpty));
        Draw(fit: true);
        await RefreshAsync(fit: true).ConfigureAwait(true);
    }

    public async Task SaveAsync()
    {
        var path = Path ?? await _pickSavePath(Title).ConfigureAwait(true);
        if (path is null)
        {
            throw new OperationCanceledException();
        }

        await SaveAsAsync(path).ConfigureAwait(true);
    }

    /// <summary>Saves the diagram at <paramref name="path"/> (View Class Diagram saves a new one in its project's folder).</summary>
    public async Task SaveAsAsync(string path)
    {
        await TextFiles.WriteAsync(path, Diagram.Write(), _format, CancellationToken.None).ConfigureAwait(true);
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

    /// <summary>
    /// Asks the code for the diagram's types again (after a change, or when the code changed): what's gone is drawn as
    /// missing, and a newer refresh wins over an older one still on its way.
    /// </summary>
    public async Task RefreshAsync(bool fit)
    {
        var version = ++_refreshVersion;
        var names = Diagram.Shapes.Select(s => s.Name).Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length == 0)
        {
            _types.Clear();
            _missing.Clear();
            Draw(fit);
            return;
        }

        ClassDiagramResult? result;
        try
        {
            result = await _host.RequestAsync(new ClassDiagramParams(ClassDiagramParams.Types, names), CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error = Localizer.Format("classDiagram.couldNotLoad", "The diagram's types couldn't be read from the code: {0}", ex.Message);
            return;
        }

        if (version != _refreshVersion)
        {
            return;
        }

        if (result is null)
        {
            Error = Localizer.Get("classDiagram.noHost", "A class diagram needs a solution with C# or Visual Basic projects open, and its language service running.");
            Draw(fit);
            return;
        }

        Error = null;
        _types.Clear();
        foreach (var type in result.Types)
        {
            _types[type.Name] = type;
        }

        _missing.Clear();
        _missing.UnionWith(result.Missing);
        Draw(fit);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ the diagram's own changes

    /// <summary>
    /// Adds the types of these names to the diagram (those already on it are selected instead), from <paramref name="at"/>
    /// on (the diagram's pixels), else to the right of what's there.
    /// </summary>
    public async Task AddTypesAsync(IReadOnlyList<string> names, Point? at = null, WorkspaceTransaction? code = null, string? title = null)
    {
        var before = _current;
        var fresh = names.Distinct(StringComparer.Ordinal).Where(n => Diagram.Find(n) is null).ToList();
        if (fresh.Count == 0)
        {
            if (names.Count > 0)
            {
                Status = names.Count == 1
                    ? Localizer.Format("classDiagram.alreadyOn", "{0} is already on the diagram.", Short(names[0]))
                    : Localizer.Get("classDiagram.allAlreadyOn", "These types are already on the diagram.");
                SelectionRequested?.Invoke(this, (names[0], null));
            }

            return;
        }

        ClassDiagramResult? result = null;
        try
        {
            result = await _host.RequestAsync(new ClassDiagramParams(ClassDiagramParams.Types, [.. fresh]), CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error = Localizer.Format("classDiagram.couldNotLoad", "The diagram's types couldn't be read from the code: {0}", ex.Message);
        }

        foreach (var type in result?.Types ?? [])
        {
            _types[type.Name] = type;
        }

        var start = at ?? NextSpot();
        var x = start.X;
        var y = start.Y;
        foreach (var name in fresh)
        {
            var type = _types.GetValueOrDefault(name);
            var width = Math.Max(ClassDiagramFile.DefaultWidth, ClassDiagramCanvas.WidthFor(type?.Label ?? Short(name)) / ClassDiagramFile.PixelsPerInch);
            Diagram.Shapes.Add(new ClassDiagramShape
            {
                Kind = type?.Kind ?? "Class",
                Name = name,
                X = Math.Round(x / ClassDiagramFile.PixelsPerInch, 3),
                Y = Math.Round(y / ClassDiagramFile.PixelsPerInch, 3),
                Width = Math.Round(width, 3),
                FileName = type?.FileName,
                HashCode = type is null ? null : ClassDiagramFile.HashCode(type.Members.Select(m => m.Name)),
            });
            x += (width * ClassDiagramFile.PixelsPerInch) + 32;
        }

        Record(title ?? Localizer.Get("classDiagram.step.add", "Add to Class Diagram"), before, code);
        Status = fresh.Count == 1
            ? Localizer.Format("classDiagram.added", "{0} was added to the diagram.", Short(fresh[0]))
            : Localizer.Format("classDiagram.addedMany", "{0} types were added to the diagram.", fresh.Count);
        await RefreshAsync(fit: false).ConfigureAwait(true);
        SelectionRequested?.Invoke(this, (fresh[^1], null));
    }

    /// <summary>Adds the types at these places in the code (a file's types, the type at a caret or of a Class View item).</summary>
    public async Task AddSymbolsAsync(IReadOnlyList<CodeMapSymbol> symbols, Point? at = null) =>
        await AddNamesAsync(new ClassDiagramParams(ClassDiagramParams.SymbolsRequest, Symbols: [.. symbols]), at).ConfigureAwait(true);

    /// <summary>Adds a project's types (View Class Diagram on a project).</summary>
    public async Task AddProjectAsync(string project, Point? at = null) =>
        await AddNamesAsync(new ClassDiagramParams(ClassDiagramParams.ProjectRequest, Project: project), at).ConfigureAwait(true);

    private async Task AddNamesAsync(ClassDiagramParams request, Point? at)
    {
        ClassDiagramResult? result;
        IsBusy = true;
        try
        {
            result = await _host.RequestAsync(request, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error = Localizer.Format("classDiagram.couldNotLoad", "The diagram's types couldn't be read from the code: {0}", ex.Message);
            return;
        }
        finally
        {
            IsBusy = false;
        }

        if (result is null)
        {
            Error = Localizer.Get("classDiagram.noHost", "A class diagram needs a solution with C# or Visual Basic projects open, and its language service running.");
            return;
        }

        if (result.Names.Length == 0)
        {
            Status = Localizer.Get("classDiagram.noTypes", "There are no types there to add.");
            return;
        }

        await AddTypesAsync(result.Names, at).ConfigureAwait(true);
        if (at is null && request.Request == ClassDiagramParams.ProjectRequest)
        {
            LayOut();
        }
    }

    /// <summary>Takes shapes off the diagram (the code stays as it is).</summary>
    public void Remove(IReadOnlyList<string> names)
    {
        var before = _current;
        if (Diagram.Shapes.RemoveAll(s => names.Contains(s.Name)) == 0)
        {
            return;
        }

        Record(Localizer.Get("classDiagram.step.remove", "Remove from Diagram"), before, null);
        Draw(fit: false);
        Select(null, null);
    }

    /// <summary>The user moved or resized shapes: where they are now is kept (one undo step).</summary>
    public void Moved(IReadOnlyList<string> names)
    {
        var before = _current;
        foreach (var visual in _shapeVisuals.Where(v => names.Contains(v.Id)))
        {
            if (Diagram.Find(visual.Id) is { } shape)
            {
                shape.X = Math.Round(visual.Box.X / ClassDiagramFile.PixelsPerInch, 3);
                shape.Y = Math.Round(visual.Box.Y / ClassDiagramFile.PixelsPerInch, 3);
                shape.Width = Math.Round(visual.Box.Width / ClassDiagramFile.PixelsPerInch, 3);
            }
        }

        Record(Localizer.Get("classDiagram.step.move", "Move"), before, null);
    }

    public void ToggleShape(string name) => ChangeShape(name, Localizer.Get("classDiagram.step.collapse", "Collapse or Expand"), s => s.Collapsed = !s.Collapsed);

    public void ToggleCompartment(string name, string compartment) => ChangeShape(name, Localizer.Get("classDiagram.step.collapse", "Collapse or Expand"), s =>
    {
        if (!s.CollapsedCompartments.Remove(compartment))
        {
            s.CollapsedCompartments.Add(compartment);
        }
    });

    /// <summary>Hide: the member stays in the code, off the shape (the <c>.cd</c> file's <c>Hidden</c>).</summary>
    public void HideMember(string name, string memberId)
    {
        if (_types.GetValueOrDefault(name)?.Members.FirstOrDefault(m => m.Id == memberId) is not { } member)
        {
            return;
        }

        ChangeShape(name, Localizer.Get("classDiagram.step.hide", "Hide"), s => s.HiddenMembers.Add((HiddenKind(member.Kind), member.Name)));
        Select(name, null);
    }

    /// <summary>Shows a hidden member on its shape again (Class Details' Hide, cleared).</summary>
    public void ShowMember(string name, string memberId)
    {
        if (_types.GetValueOrDefault(name)?.Members.FirstOrDefault(m => m.Id == memberId) is not { } member)
        {
            return;
        }

        ChangeShape(name, Localizer.Get("classDiagram.step.show", "Show"), s => s.HiddenMembers.RemoveAll(h => h.Name == member.Name));
    }

    /// <summary>Selects a shape (and a member) on the diagram, as a click on it would (Class Details' rows).</summary>
    public void RequestSelection(string shape, string? member) => SelectionRequested?.Invoke(this, (shape, member));

    public void ShowAllMembers(string name) => ChangeShape(name, Localizer.Get("classDiagram.step.showAll", "Show All Members"), s => s.HiddenMembers.Clear());

    public bool HasHiddenMembers(string name) => Diagram.Find(name)?.HiddenMembers.Count > 0;

    /// <summary>Show as Association (or Collection Association): the member becomes a line to its type's shape, which joins the diagram.</summary>
    public async Task ShowAsAssociationAsync(string name, string memberId, bool collection)
    {
        if (_types.GetValueOrDefault(name)?.Members.FirstOrDefault(m => m.Id == memberId) is not { } member
            || (collection ? member.CollectionItem : member.Association) is not { } target)
        {
            return;
        }

        var before = _current;
        var shape = Diagram.Find(name)!;
        shape.Associations.Remove(member.Name);
        shape.CollectionAssociations.Remove(member.Name);
        (collection ? shape.CollectionAssociations : shape.Associations).Add(member.Name);
        if (Diagram.Find(target) is null)
        {
            // The type it holds joins the diagram to the right of the shape, as one step with the line.
            var at = new Point((shape.X + shape.Width + 1) * ClassDiagramFile.PixelsPerInch, shape.Y * ClassDiagramFile.PixelsPerInch);
            _current = before;
            await AddTypesAsync([target], at, title: Localizer.Get("classDiagram.step.association", "Show as Association")).ConfigureAwait(true);
            return;
        }

        Record(Localizer.Get("classDiagram.step.association", "Show as Association"), before, null);
        Draw(fit: false);
    }

    /// <summary>Show as Property: the association line goes back to a row of its shape.</summary>
    public void ShowAsMember(string name, string memberName) => ChangeShape(name, Localizer.Get("classDiagram.step.showAsMember", "Show as Member"), s =>
    {
        s.Associations.Remove(memberName);
        s.CollectionAssociations.Remove(memberName);
    });

    /// <summary>Show Base Class: the type's base joins the diagram above it.</summary>
    public async Task ShowBaseAsync(string name)
    {
        if (_types.GetValueOrDefault(name) is not { BaseType: { } baseType } || Diagram.Find(name) is not { } shape)
        {
            return;
        }

        await AddTypesAsync([baseType], new Point(shape.X * ClassDiagramFile.PixelsPerInch, Math.Max(0, (shape.Y - 1.5) * ClassDiagramFile.PixelsPerInch))).ConfigureAwait(true);
    }

    /// <summary>Lays the shapes out again: bases above what derives from them, in rows.</summary>
    public void LayOut()
    {
        if (Diagram.Shapes.Count == 0)
        {
            return;
        }

        var before = _current;
        var depth = new Dictionary<string, int>(StringComparer.Ordinal);
        int Depth(string name, int guard)
        {
            if (depth.TryGetValue(name, out var known))
            {
                return known;
            }

            var type = _types.GetValueOrDefault(name);
            var parents = new List<string>();
            if (type?.BaseType is { } baseType && Diagram.Find(baseType) is not null)
            {
                parents.Add(baseType);
            }

            parents.AddRange(type?.Interfaces.Where(i => Diagram.Find(i) is not null) ?? []);
            var value = guard > 32 || parents.Count == 0 ? 0 : parents.Max(p => Depth(p, guard + 1)) + 1;
            depth[name] = value;
            return value;
        }

        var y = 0.5;
        foreach (var row in Diagram.Shapes.GroupBy(s => Depth(s.Name, 0)).OrderBy(g => g.Key))
        {
            var x = 0.5;
            var tallest = 0d;
            foreach (var shape in row.OrderBy(s => s.Name, StringComparer.Ordinal))
            {
                shape.X = x;
                shape.Y = y;
                x += shape.Width + 0.5;
                // The shape's height from what it draws, not its box: the canvas sizes the boxes only when it next
                // measures, and a layout before that stacked the shapes on each other (QA).
                tallest = Math.Max(tallest, (_shapeVisuals.FirstOrDefault(v => v.Id == shape.Name) is { } visual ? ClassDiagramCanvas.HeightOf(visual) : 120) / ClassDiagramFile.PixelsPerInch);
            }

            y += tallest + 0.75;
        }

        Record(Localizer.Get("classDiagram.step.layout", "Lay Out Diagram"), before, null);
        Draw(fit: true);
    }

    private void ChangeShape(string name, string title, Action<ClassDiagramShape> change)
    {
        if (Diagram.Find(name) is not { } shape)
        {
            return;
        }

        var before = _current;
        change(shape);
        Record(title, before, null);
        Draw(fit: false);
    }

    /// <summary>A step done: the diagram is modified, and the step can be undone (what was undone can't be redone any more).</summary>
    private void Record(string title, string before, WorkspaceTransaction? code)
    {
        _current = Diagram.Write();
        if (_current == before && code is null)
        {
            return;
        }

        _undo.Add(new Step(title, before, _current, code));
        _redo.Clear();
        IsModified = true;
        OnPropertyChanged(nameof(IsDiagramEmpty));
        RaiseUndoChanged();
    }

    private void RaiseUndoChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        ((RelayCommand)UndoCommand).RaiseCanExecuteChanged();
        ((RelayCommand)RedoCommand).RaiseCanExecuteChanged();
    }

    // ------------------------------------------------------------------ undo

    /// <summary>
    /// Undo: the last step, in the diagram and in every file its change to the code touched. A file changed since makes
    /// it refuse (the host says which), and the step stays.
    /// </summary>
    public async Task UndoAsync()
    {
        if (_undo.Count == 0 || _busy)
        {
            return;
        }

        var step = _undo[^1];
        if (step.Code is { } code)
        {
            IsBusy = true;
            try
            {
                if (!await _host.UndoAsync(code, redo: false).ConfigureAwait(true))
                {
                    return;
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(step);
        Restore(step.Before);
        Status = Localizer.Format("classDiagram.undone", "Undid {0}.", step.Title);
        await RefreshAsync(fit: false).ConfigureAwait(true);
    }

    public async Task RedoAsync()
    {
        if (_redo.Count == 0 || _busy)
        {
            return;
        }

        var step = _redo[^1];
        if (step.Code is { } code)
        {
            IsBusy = true;
            try
            {
                if (!await _host.UndoAsync(code, redo: true).ConfigureAwait(true))
                {
                    return;
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(step);
        Restore(step.After);
        Status = Localizer.Format("classDiagram.redone", "Redid {0}.", step.Title);
        await RefreshAsync(fit: false).ConfigureAwait(true);
    }

    private void Restore(string text)
    {
        Diagram = ClassDiagramFile.Parse(text);
        _current = text;
        IsModified = true;
        OnPropertyChanged(nameof(IsDiagramEmpty));
        RaiseUndoChanged();
        Draw(fit: false);
    }

    // ------------------------------------------------------------------ changes to the code

    /// <summary>
    /// Makes a change to the code (the language host writes it, the shell applies it as one undo step across files);
    /// <paramref name="diagram"/> changes the diagram with it (a renamed type's shape) given the edit's result. Returns
    /// the result (a member's id, a type's name), or null when nothing changed.
    /// </summary>
    public async Task<string?> EditCodeAsync(string title, ClassDiagramEditParams edit, Action<string?>? diagram = null)
    {
        if (_busy)
        {
            return null;
        }

        IsBusy = true;
        Status = Localizer.Format("classDiagram.changing", "{0}…", title);
        try
        {
            var answer = await _host.EditAsync(edit, CancellationToken.None).ConfigureAwait(true);
            if (answer is null)
            {
                _host.ShowError(Localizer.Get("classDiagram.noHost", "A class diagram needs a solution with C# or Visual Basic projects open, and its language service running."));
                return null;
            }

            if (answer.Error is { } error)
            {
                _host.ShowError(error);
                return null;
            }

            if (answer.Edit is not { } change)
            {
                return answer.Result;
            }

            var before = _current;
            if (await _host.ApplyAsync(title, change).ConfigureAwait(true) is not { } code)
            {
                return null;
            }

            diagram?.Invoke(answer.Result);
            Record(title, before, code);
            return answer.Result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _host.ShowError(Localizer.Format("classDiagram.couldNotChange", "The code couldn't be changed: {0}", ex.Message));
            return null;
        }
        finally
        {
            IsBusy = false;
            Status = null;
            await RefreshAsync(fit: false).ConfigureAwait(true);
        }
    }

    /// <summary>Renames a type (its shape follows) or a member, and every reference to it.</summary>
    public async Task RenameAsync(string shape, string? memberId, string name)
    {
        var current = memberId is null ? _types.GetValueOrDefault(shape)?.Label : _types.GetValueOrDefault(shape)?.Members.FirstOrDefault(m => m.Id == memberId)?.Name;
        if (string.IsNullOrWhiteSpace(name) || name == current || (memberId is null && current is not null && name == Short(shape)))
        {
            return;
        }

        var result = await EditCodeAsync(Localizer.Get("classDiagram.step.rename", "Rename"), new ClassDiagramEditParams(ClassDiagramEditParams.Rename, shape, memberId, Name: name.Trim()), renamed =>
        {
            if (memberId is null && renamed is not null && Diagram.Find(shape) is { } moved)
            {
                moved.Name = renamed;
            }
        }).ConfigureAwait(true);
        if (result is not null)
        {
            SelectionRequested?.Invoke(this, memberId is null ? (result, null) : (shape, result));
        }
    }

    /// <summary>Adds a member of a kind (<c>Method</c>, <c>Property</c>, <c>Field</c>, <c>Event</c>, <c>Constructor</c>, <c>Value</c>), named for it; its row is selected to be renamed.</summary>
    public async Task<string?> AddMemberAsync(string shape, string kind, string? name = null, string? type = null, string? accessibility = null)
    {
        if (_types.GetValueOrDefault(shape) is not { IsSource: true } owner)
        {
            return null;
        }

        name ??= UniqueMemberName(owner, kind switch
        {
            "Method" => "Method",
            "Property" => "Property",
            "Field" => "field",
            "Event" => "Event",
            "Value" => "Member",
            _ => owner.Label,
        });
        var id = await EditCodeAsync(Localizer.Get("classDiagram.step.addMember", "Add Member"), new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, shape, Name: name, Type: type, Accessibility: accessibility, Kind: kind)).ConfigureAwait(true);
        if (id is not null)
        {
            SelectionRequested?.Invoke(this, (shape, id));
        }

        return id;
    }

    /// <summary>Delete Code: the type's declarations (its shape goes too), or a member.</summary>
    public async Task DeleteCodeAsync(string shape, string? memberId) =>
        await EditCodeAsync(Localizer.Get("classDiagram.step.delete", "Delete Code"), new ClassDiagramEditParams(ClassDiagramEditParams.Delete, shape, memberId), _ =>
        {
            if (memberId is null)
            {
                Diagram.Shapes.RemoveAll(s => s.Name == shape);
            }
        }).ConfigureAwait(true);

    public Task<string?> SetTypeAsync(string shape, string memberId, string type) =>
        EditCodeAsync(Localizer.Get("classDiagram.step.setType", "Change Type"), new ClassDiagramEditParams(ClassDiagramEditParams.SetType, shape, memberId, Type: type));

    public Task<string?> SetAccessibilityAsync(string shape, string? memberId, string accessibility) =>
        EditCodeAsync(Localizer.Get("classDiagram.step.setAccess", "Change Access"), new ClassDiagramEditParams(ClassDiagramEditParams.SetAccessibility, shape, memberId, Accessibility: accessibility));

    public Task<string?> SetSummaryAsync(string shape, string? memberId, string summary) =>
        EditCodeAsync(Localizer.Get("classDiagram.step.setSummary", "Change Summary"), new ClassDiagramEditParams(ClassDiagramEditParams.SetSummary, shape, memberId, Text: summary));

    /// <summary>
    /// The Toolbox's Inheritance (from the derived type to its base class or an interface) or Association (a property of
    /// the other type, drawn as a line).
    /// </summary>
    public async Task ConnectAsync(string kind, string from, string to)
    {
        if (_types.GetValueOrDefault(from) is not { } source || _types.GetValueOrDefault(to) is not { } target)
        {
            _host.ShowError(Localizer.Get("classDiagram.connectNeedsTypes", "Both types must be in the solution's code to join them."));
            return;
        }

        if (kind == "Inheritance")
        {
            var edit = target.Kind == "Interface"
                ? new ClassDiagramEditParams(ClassDiagramEditParams.AddInterface, from, Type: to)
                : new ClassDiagramEditParams(ClassDiagramEditParams.SetBase, from, Type: to);
            await EditCodeAsync(Localizer.Get("classDiagram.step.inheritance", "Inheritance"), edit).ConfigureAwait(true);
            return;
        }

        var name = UniqueMemberName(source, Short(target.Label).Split('<', '(')[0]);
        await EditCodeAsync(Localizer.Get("classDiagram.step.association", "Show as Association"), new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, from, Name: name, Type: to, Kind: "Property"), _ =>
        {
            if (Diagram.Find(from) is { } shape)
            {
                shape.Associations.Add(name);
            }
        }).ConfigureAwait(true);
    }

    /// <summary>Removes the base class, or an interface, of a type (the context menu of its line).</summary>
    public Task<string?> RemoveInheritanceAsync(string from, string to) =>
        EditCodeAsync(Localizer.Get("classDiagram.step.removeInheritance", "Delete Inheritance"), _types.GetValueOrDefault(to)?.Kind == "Interface"
            ? new ClassDiagramEditParams(ClassDiagramEditParams.RemoveInterface, from, Type: to)
            : new ClassDiagramEditParams(ClassDiagramEditParams.SetBase, from, Type: null));

    /// <summary>A new type from the Toolbox: the dialog asks its name, access, project and file; its shape goes at <paramref name="at"/>.</summary>
    public async Task NewTypeAsync(string kind, Point? at)
    {
        if (await _host.AskNewTypeAsync(kind, Project ?? _types.Values.FirstOrDefault(t => t.IsSource)?.Project).ConfigureAwait(true) is not { } choice)
        {
            return;
        }

        Project = choice.Project;
        var place = at ?? NextSpot();
        var name = await EditCodeAsync(Localizer.Get("classDiagram.step.newType", "New Type"), new ClassDiagramEditParams(ClassDiagramEditParams.NewType, Name: choice.Name, Accessibility: choice.Accessibility, Kind: kind, Project: choice.Project, File: choice.File), created =>
        {
            if (created is not null && Diagram.Find(created) is null)
            {
                Diagram.Shapes.Add(new ClassDiagramShape
                {
                    Kind = kind switch
                    {
                        "Interface" or "Struct" or "Enum" or "Delegate" => kind,
                        _ => "Class",
                    },
                    Name = created,
                    X = Math.Round(place.X / ClassDiagramFile.PixelsPerInch, 3),
                    Y = Math.Round(place.Y / ClassDiagramFile.PixelsPerInch, 3),
                    Width = Math.Max(ClassDiagramFile.DefaultWidth, Math.Round(ClassDiagramCanvas.WidthFor(choice.Name) / ClassDiagramFile.PixelsPerInch, 3)),
                });
            }
        }).ConfigureAwait(true);
        if (name is not null)
        {
            SelectionRequested?.Invoke(this, (name, null));
        }
    }

    /// <summary>Opens the code of a type or a member.</summary>
    public void Open(string shape, string? memberId)
    {
        var type = _types.GetValueOrDefault(shape);
        var member = memberId is null ? null : type?.Members.FirstOrDefault(m => m.Id == memberId);
        if ((member?.Uri ?? type?.Uri) is { } uri && (member?.Range ?? type?.Range) is { } range)
        {
            _host.Open(uri, range);
        }
        else if (type is { IsSource: false })
        {
            Status = Localizer.Format("classDiagram.noSource", "{0} is in a referenced assembly: it has no code in the solution.", type.Label);
        }
    }

    // ------------------------------------------------------------------ drawing

    /// <summary>Builds what the canvas draws from the diagram and the types.</summary>
    private void Draw(bool fit)
    {
        _shapeVisuals.Clear();
        _lineVisuals.Clear();
        var drawn = Diagram.Shapes.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var shape in Diagram.Shapes)
        {
            var type = _types.GetValueOrDefault(shape.Name);
            var box = new Rect(shape.X * ClassDiagramFile.PixelsPerInch, shape.Y * ClassDiagramFile.PixelsPerInch, shape.Width * ClassDiagramFile.PixelsPerInch, 0);
            if (type is null)
            {
                var missing = _missing.Contains(shape.Name);
                _shapeVisuals.Add(new ClassShapeVisual(shape.Name, Short(shape.Name), missing ? Localizer.Get("classDiagram.missing", "Not in the solution") : Keyword(shape.Kind, "C#"), IconOf(shape.Kind, null))
                {
                    Box = box,
                    Collapsed = true,
                    Missing = missing,
                    Tip = missing ? Localizer.Format("classDiagram.tip.missing", "{0} isn't in the solution's code any more: remove it from the diagram, or undo what removed it.", shape.Name) : shape.Name,
                });
                continue;
            }

            var shownAsLines = shape.Associations.Concat(shape.CollectionAssociations).ToHashSet(StringComparer.Ordinal);
            var hidden = shape.HiddenMembers.Select(h => h.Name).ToHashSet(StringComparer.Ordinal);
            var compartments = new List<ClassCompartmentVisual>();
            if (type.Kind == "Enum")
            {
                var values = type.Members.Where(m => !hidden.Contains(m.Name)).Select(m => MemberVisual(m, type.Kind)).ToList();
                if (values.Count > 0)
                {
                    compartments.Add(new ClassCompartmentVisual("Values", Localizer.Get("classDiagram.compartment.values", "Values"), shape.CollapsedCompartments.Contains("Values"), values));
                }
            }
            else
            {
                foreach (var (id, kinds) in s_compartments)
                {
                    var members = type.Members.Where(m => kinds.Contains(m.Kind) && !hidden.Contains(m.Name) && !shownAsLines.Contains(m.Name)).Select(m => MemberVisual(m, type.Kind)).ToList();
                    if (members.Count > 0)
                    {
                        compartments.Add(new ClassCompartmentVisual(id, CompartmentTitle(id), shape.CollapsedCompartments.Contains(id), members));
                    }
                }
            }

            _shapeVisuals.Add(new ClassShapeVisual(shape.Name, type.Label, type.Kind == "Delegate" && type.Signature is { } signature ? signature : Keyword(type.Keyword, type.Language), IconOf(type.Kind, type.Keyword))
            {
                Box = box,
                Collapsed = shape.Collapsed,
                ReadOnly = !type.IsSource,
                Compartments = compartments,
                Lollipop = [.. type.Interfaces.Where(i => !drawn.Contains(i)).Select(Short)],
                Tip = Tip(type),
            });

            if (type.BaseType is { } baseType && drawn.Contains(baseType))
            {
                _lineVisuals.Add(new ClassLineVisual(shape.Name, baseType, "Inheritance"));
            }

            foreach (var face in type.Interfaces.Where(drawn.Contains))
            {
                _lineVisuals.Add(new ClassLineVisual(shape.Name, face, type.Kind == "Interface" ? "Inheritance" : "Realization"));
            }

            foreach (var member in type.Members)
            {
                if (shape.Associations.Contains(member.Name) && member.Association is { } held && drawn.Contains(held))
                {
                    _lineVisuals.Add(new ClassLineVisual(shape.Name, held, "Association") { Label = member.Name, MemberId = member.Id });
                }
                else if (shape.CollectionAssociations.Contains(member.Name) && member.CollectionItem is { } item && drawn.Contains(item))
                {
                    _lineVisuals.Add(new ClassLineVisual(shape.Name, item, "Collection") { Label = member.Name, MemberId = member.Id });
                }
            }
        }

        // Sized here, not by the canvas alone: it draws on the UI thread's next turn, and until then the shapes had no height
        // (Linux CI, run 51348105229).
        foreach (var visual in _shapeVisuals)
        {
            visual.Box = ClassDiagramCanvas.BoxOf(visual);
        }

        OnPropertyChanged(nameof(IsDiagramEmpty));
        Drawn?.Invoke(this, fit);
    }

    private ClassMemberVisual MemberVisual(ClassDiagramMember member, string owner)
    {
        var name = member.Kind == "Property" && member.Parameters.Length > 0 ? $"{member.Name}[{member.Parameters}]" : member.Name;
        var text = _memberFormat switch
        {
            ClassMemberFormat.Name => member.Name,
            ClassMemberFormat.Signature when member.Kind is "Method" or "Constructor" or "Destructor" or "Operator" =>
                $"{member.Name}({member.Parameters})" + (member.Type.Length > 0 ? " : " + member.Type : string.Empty),
            _ when member.Kind == "Value" => member.Type.Length > 0 && _memberFormat == ClassMemberFormat.Signature ? $"{member.Name} = {member.Type}" : member.Name,
            _ => member.Type.Length > 0 ? $"{name} : {member.Type}" : name,
        };
        return new ClassMemberVisual(member.Id, member.Name, text, member.Kind switch
        {
            "Field" => "symbol-field",
            "Property" => "symbol-property",
            "Event" => "symbol-event",
            "Operator" => "symbol-operator",
            "Value" => "symbol-enum-member",
            "NestedType" => "symbol-class",
            _ => "symbol-method",
        })
        {
            IsAbstract = member.IsAbstract && owner != "Interface",
            Tip = string.Join("\n", new[] { $"{member.Accessibility} {member.Name}{(member.Kind is "Method" or "Constructor" ? "(" + member.Parameters + ")" : string.Empty)}{(member.Type.Length > 0 ? " : " + member.Type : string.Empty)}", member.Summary }.Where(s => !string.IsNullOrEmpty(s))),
        };
    }

    private static string Tip(ClassDiagramType type) =>
        string.Join("\n", new[] { type.Name, type.Summary, type.IsSource ? null : Localizer.Get("classDiagram.tip.readOnly", "In a referenced assembly: its code can't be changed here.") }.Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>The <c>.cd</c> file's member element for a kind (constructors and operators are <c>Method</c>s).</summary>
    public static string HiddenKind(string kind) => kind switch
    {
        "Constructor" or "Destructor" or "Operator" => "Method",
        "Value" => "Field",
        _ => kind,
    };

    public static string CompartmentTitle(string id) => id switch
    {
        "Fields" => Localizer.Get("classDiagram.compartment.fields", "Fields"),
        "Properties" => Localizer.Get("classDiagram.compartment.properties", "Properties"),
        "Methods" => Localizer.Get("classDiagram.compartment.methods", "Methods"),
        "Events" => Localizer.Get("classDiagram.compartment.events", "Events"),
        "Nested Types" => Localizer.Get("classDiagram.compartment.nestedTypes", "Nested Types"),
        _ => id,
    };

    /// <summary>What a shape's header says the type is, in its language's words.</summary>
    public static string Keyword(string keyword, string language)
    {
        var vb = language == "Visual Basic";
        return keyword switch
        {
            "abstractClass" or "AbstractClass" => vb ? Localizer.Get("classDiagram.kind.mustInheritClass", "MustInherit Class") : Localizer.Get("classDiagram.kind.abstractClass", "Abstract Class"),
            "staticClass" => Localizer.Get("classDiagram.kind.staticClass", "Static Class"),
            "sealedClass" => vb ? Localizer.Get("classDiagram.kind.notInheritableClass", "NotInheritable Class") : Localizer.Get("classDiagram.kind.sealedClass", "Sealed Class"),
            "record" or "Record" => Localizer.Get("classDiagram.kind.record", "Record"),
            "abstractRecord" => Localizer.Get("classDiagram.kind.abstractRecord", "Abstract Record"),
            "recordStruct" => Localizer.Get("classDiagram.kind.recordStruct", "Record Struct"),
            "struct" or "Struct" => vb ? Localizer.Get("classDiagram.kind.structure", "Structure") : Localizer.Get("classDiagram.kind.struct", "Struct"),
            "interface" or "Interface" => Localizer.Get("classDiagram.kind.interface", "Interface"),
            "enum" or "Enum" => Localizer.Get("classDiagram.kind.enum", "Enum"),
            "delegate" or "Delegate" => Localizer.Get("classDiagram.kind.delegate", "Delegate"),
            "module" or "Module" => Localizer.Get("classDiagram.kind.module", "Module"),
            _ => Localizer.Get("classDiagram.kind.class", "Class"),
        };
    }

    private static string IconOf(string kind, string? keyword) => (kind, keyword) switch
    {
        (_, "module") => "symbol-module",
        ("Interface", _) => "symbol-interface",
        ("Struct", _) => "symbol-struct",
        ("Enum", _) => "symbol-enum",
        ("Delegate", _) => "symbol-delegate",
        _ => "symbol-class",
    };

    /// <summary>A full name without its namespace (<c>App.Core.Shapes.Circle</c> is <c>Circle</c>; generics keep their parameters).</summary>
    public static string Short(string name)
    {
        var depth = 0;
        for (var i = name.Length - 1; i >= 0; i--)
        {
            switch (name[i])
            {
                case '>' or ')':
                    depth++;
                    break;
                case '<' or '(':
                    depth--;
                    break;
                case '.' when depth == 0:
                    return name[(i + 1)..];
            }
        }

        return name;
    }

    private static string UniqueMemberName(ClassDiagramType type, string name)
    {
        var names = type.Members.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        names.Add(Short(type.Label).Split('<', '(')[0]);
        if (!names.Contains(name))
        {
            return name;
        }

        for (var i = 1; ; i++)
        {
            if (!names.Contains(name + i))
            {
                return name + i;
            }
        }
    }

    /// <summary>To the right of the shapes (diagram pixels): where added shapes go without a point.</summary>
    private Point NextSpot()
    {
        if (Diagram.Shapes.Count == 0)
        {
            return new Point(48, 48);
        }

        var right = Diagram.Shapes.Max(s => s.X + s.Width);
        var top = Diagram.Shapes.Min(s => s.Y);
        return new Point((right + 0.4) * ClassDiagramFile.PixelsPerInch, top * ClassDiagramFile.PixelsPerInch);
    }
}
