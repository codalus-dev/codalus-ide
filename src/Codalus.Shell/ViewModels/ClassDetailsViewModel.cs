using System.Collections.ObjectModel;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.Views;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

/// <summary>An access level as Class Details lists it: the host's word (<c>protected internal</c>) and its language's.</summary>
public sealed record ClassAccessOption(string Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>
/// Class Details (M78c, D71): the members of the type selected on the active class diagram, as the classic IDE's window
/// lists them, in groups (Methods, Properties, Fields, Events; an enum's Values), each with its name, type, access,
/// summary and Hide. A change made in a row is a change to the code, made by the diagram (one step of its undo); the
/// last row of each group adds a member of its kind.
/// </summary>
public sealed class ClassDetailsViewModel : ObservableObject
{
    public const string ToolWindowId = "classDetails";

    /// <summary>The groups, each with the member kinds it lists, the kind its add row makes, and the add row's text.</summary>
    private static readonly (string Id, string[] Kinds, string AddKind)[] s_groups =
    [
        ("Methods", ["Constructor", "Destructor", "Method", "Operator"], "Method"),
        ("Properties", ["Property"], "Property"),
        ("Fields", ["Field"], "Field"),
        ("Events", ["Event"], "Event"),
    ];

    private ClassDiagramDocument? _document;
    private string? _title;
    private string? _shape;

    public ObservableCollection<ClassDetailsGroupViewModel> Groups { get; } = [];

    /// <summary>The diagram it follows: the active one (null: none is active).</summary>
    public ClassDiagramDocument? Document => _document;

    /// <summary>The selected type's name and kind, over its members.</summary>
    public string? Title
    {
        get => _title;
        private set => SetField(ref _title, value);
    }

    public bool HasType => Groups.Count > 0;

    public string Message => _document is null
        ? Localizer.Get("classDetails.noDiagram", "Open a class diagram and select a type on it to see its members here.")
        : Localizer.Get("classDetails.noType", "Select a type on the class diagram to see its members here.");

    /// <summary>Follows the active class diagram's selection (null: none is active).</summary>
    public void Follow(ClassDiagramDocument? document)
    {
        if (ReferenceEquals(document, _document))
        {
            return;
        }

        if (_document is not null)
        {
            _document.SelectionChanged -= OnSelectionChanged;
        }

        _document = document;
        if (_document is not null)
        {
            _document.SelectionChanged += OnSelectionChanged;
        }

        OnPropertyChanged(nameof(Document));
        OnPropertyChanged(nameof(Message));
        Rebuild();
    }

    private void OnSelectionChanged(object? sender, EventArgs e) => Ui.Post(Rebuild);

    /// <summary>
    /// Lists the selected type's members again. The same members in the same order keep their rows (only what changed in
    /// them is updated), so a row being edited keeps the keyboard focus when the code is read again under it.
    /// </summary>
    internal void Rebuild()
    {
        var type = _document?.SelectedType;
        var shape = type is null ? null : _document!.Diagram.Find(type.Name);
        if (type is null || shape is null || type.Kind == "Delegate")
        {
            _shape = null;
            Title = type is { Kind: "Delegate" } ? type.Label + " — " + ClassDiagramDocument.Keyword(type.Keyword, type.Language) : null;
            if (Groups.Count > 0)
            {
                Groups.Clear();
                OnPropertyChanged(nameof(HasType));
            }

            return;
        }

        Title = type.Label + " — " + ClassDiagramDocument.Keyword(type.Keyword, type.Language);
        var hidden = shape.HiddenMembers.Select(h => h.Name).ToHashSet(StringComparer.Ordinal);
        var access = AccessOptions(type.Language);
        var wanted = new List<(string Id, string Title, string AddKind, string AddText, List<ClassDiagramMember> Members)>();
        if (type.Kind == "Enum")
        {
            wanted.Add(("Values", Localizer.Get("classDiagram.compartment.values", "Values"), "Value", Localizer.Get("classDetails.addValue", "<add member>"), [.. type.Members]));
        }
        else
        {
            foreach (var (id, kinds, addKind) in s_groups)
            {
                if (type.Kind == "Interface" && id == "Fields")
                {
                    continue;
                }

                wanted.Add((id, ClassDiagramDocument.CompartmentTitle(id), addKind, AddText(addKind), [.. type.Members.Where(m => kinds.Contains(m.Kind))]));
            }
        }

        var sameType = _shape == type.Name && Groups.Count == wanted.Count && Groups.Zip(wanted).All(p => p.First.Id == p.Second.Id);
        _shape = type.Name;
        if (!sameType)
        {
            Groups.Clear();
            foreach (var group in wanted)
            {
                Groups.Add(new ClassDetailsGroupViewModel(this, group.Id, group.Title, group.AddKind, group.AddText, type.IsSource));
            }

            OnPropertyChanged(nameof(HasType));
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            Groups[i].Update(wanted[i].Members, hidden, access, type, _document!.SelectedMemberId, type.IsSource);
        }
    }

    private static string AddText(string kind) => kind switch
    {
        "Method" => Localizer.Get("classDetails.addMethod", "<add method>"),
        "Property" => Localizer.Get("classDetails.addProperty", "<add property>"),
        "Field" => Localizer.Get("classDetails.addField", "<add field>"),
        _ => Localizer.Get("classDetails.addEvent", "<add event>"),
    };

    /// <summary>The access levels, in the type's language's words.</summary>
    internal static IReadOnlyList<ClassAccessOption> AccessOptions(string language) => language == "Visual Basic"
        ? [new("public", "Public"), new("protected", "Protected"), new("internal", "Friend"), new("protected internal", "Protected Friend"), new("private protected", "Private Protected"), new("private", "Private")]
        : [new("public", "public"), new("protected", "protected"), new("internal", "internal"), new("protected internal", "protected internal"), new("private protected", "private protected"), new("private", "private")];

    // ------------------------------------------------------------------ what the rows change

    internal void Rename(ClassDetailsRowViewModel row, string name)
    {
        if (_document is { } document && _shape is { } shape)
        {
            _ = document.RenameAsync(shape, row.Id, name);
        }
    }

    internal void SetType(ClassDetailsRowViewModel row, string type)
    {
        if (_document is { } document && _shape is { } shape)
        {
            _ = document.SetTypeAsync(shape, row.Id, type);
        }
    }

    internal void SetAccess(ClassDetailsRowViewModel row, string access)
    {
        if (_document is { } document && _shape is { } shape)
        {
            _ = document.SetAccessibilityAsync(shape, row.Id, access);
        }
    }

    internal void SetSummary(ClassDetailsRowViewModel row, string summary)
    {
        if (_document is { } document && _shape is { } shape)
        {
            _ = document.SetSummaryAsync(shape, row.Id, summary);
        }
    }

    internal void SetHidden(ClassDetailsRowViewModel row, bool hidden)
    {
        if (_document is not { } document || _shape is not { } shape)
        {
            return;
        }

        if (hidden)
        {
            document.HideMember(shape, row.Id);
        }
        else
        {
            document.ShowMember(shape, row.Id);
        }
    }

    internal void Add(string kind, string name)
    {
        if (_document is { } document && _shape is { } shape)
        {
            _ = document.AddMemberAsync(shape, kind, name.Trim());
        }
    }

    /// <summary>A row selected here selects its member on the diagram.</summary>
    internal void Select(ClassDetailsRowViewModel row)
    {
        if (_document is { } document && _shape is { } shape)
        {
            document.RequestSelection(shape, row.Id);
        }
    }

    /// <summary>Goes to the member's code.</summary>
    internal void Open(ClassDetailsRowViewModel row)
    {
        if (_document is { } document && _shape is { } shape)
        {
            document.Open(shape, row.Id);
        }
    }
}

/// <summary>A group of Class Details' rows (Methods, Properties…), with the row that adds a member of its kind.</summary>
public sealed class ClassDetailsGroupViewModel : ObservableObject
{
    private readonly ClassDetailsViewModel _owner;
    private bool _isExpanded = true;
    private string _newName = string.Empty;
    private bool _canAdd;

    internal ClassDetailsGroupViewModel(ClassDetailsViewModel owner, string id, string title, string addKind, string addText, bool canAdd)
    {
        _owner = owner;
        Id = id;
        Title = title;
        AddKind = addKind;
        AddText = addText;
        _canAdd = canAdd;
    }

    public string Id { get; }

    public string Title { get; }

    public string AddKind { get; }

    /// <summary>The add row's text (<c>&lt;add method&gt;</c>), as the classic IDE shows it.</summary>
    public string AddText { get; }

    public bool CanAdd
    {
        get => _canAdd;
        private set => SetField(ref _canAdd, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    public ObservableCollection<ClassDetailsRowViewModel> Rows { get; } = [];

    /// <summary>The add row's name: committed (Enter, or leaving it), a member of the group's kind is added with it.</summary>
    public string NewName
    {
        get => _newName;
        set
        {
            var name = value?.Trim() ?? string.Empty;
            if (name.Length > 0 && _canAdd)
            {
                _owner.Add(AddKind, name);
            }

            // The row goes back to its prompt: the new member's row comes with the code read again.
            _newName = string.Empty;
            OnPropertyChanged();
        }
    }

    internal void Update(IReadOnlyList<ClassDiagramMember> members, IReadOnlySet<string> hidden, IReadOnlyList<ClassAccessOption> access, ClassDiagramType type, string? selected, bool editable)
    {
        CanAdd = editable;
        if (Rows.Count != members.Count || !Rows.Zip(members).All(p => p.First.Id == p.Second.Id))
        {
            Rows.Clear();
            foreach (var member in members)
            {
                Rows.Add(new ClassDetailsRowViewModel(_owner, member.Id));
            }
        }

        for (var i = 0; i < members.Count; i++)
        {
            Rows[i].Update(members[i], hidden.Contains(members[i].Name), access, type, members[i].Id == selected, editable);
        }
    }
}

/// <summary>
/// A member's row of Class Details. Each column's setter (bound with the binding updating on leaving the box) changes the
/// code when the value differs from the code's; <see cref="Update"/> sets what the code has without changing it.
/// </summary>
public sealed class ClassDetailsRowViewModel : ObservableObject
{
    private readonly ClassDetailsViewModel _owner;
    private string _name = string.Empty;
    private string _type = string.Empty;
    private string _summary = string.Empty;
    private ClassAccessOption? _access;
    private IReadOnlyList<ClassAccessOption> _accessOptions = [];
    private bool _hidden;
    private bool _isSelected;
    private bool _editable;
    private string _kind = string.Empty;
    private string _icon = "symbol-method";
    private bool _updating;

    internal ClassDetailsRowViewModel(ClassDetailsViewModel owner, string id)
    {
        _owner = owner;
        Id = id;
    }

    /// <summary>The member's documentation comment id.</summary>
    public string Id { get; }

    public string Kind => _kind;

    public string Icon
    {
        get => _icon;
        private set => SetField(ref _icon, value);
    }

    public string Name
    {
        get => _name;
        set
        {
            if (Change(ref _name, value?.Trim() ?? string.Empty) && _editable && _name.Length > 0)
            {
                _owner.Rename(this, _name);
            }
        }
    }

    /// <summary>Its type (a method's return type), as its language writes it.</summary>
    public string Type
    {
        get => _type;
        set
        {
            if (Change(ref _type, value?.Trim() ?? string.Empty) && _editable)
            {
                _owner.SetType(this, _type);
            }
        }
    }

    public IReadOnlyList<ClassAccessOption> AccessOptions
    {
        get => _accessOptions;
        private set => SetField(ref _accessOptions, value);
    }

    public ClassAccessOption? Access
    {
        get => _access;
        set
        {
            if (value is not null && Change(ref _access, value) && _editable)
            {
                _owner.SetAccess(this, value.Value);
            }
        }
    }

    public string Summary
    {
        get => _summary;
        set
        {
            if (Change(ref _summary, value?.Trim() ?? string.Empty) && _editable)
            {
                _owner.SetSummary(this, _summary);
            }
        }
    }

    /// <summary>Hide: the member stays in the code, off the diagram's shape.</summary>
    public bool Hidden
    {
        get => _hidden;
        set
        {
            if (Change(ref _hidden, value))
            {
                _owner.SetHidden(this, value);
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        private set => SetField(ref _isSelected, value);
    }

    /// <summary>The code can be changed (the type is the solution's, not a referenced assembly's).</summary>
    public bool IsEditable
    {
        get => _editable;
        private set
        {
            if (SetField(ref _editable, value))
            {
                OnPropertyChanged(nameof(IsReadOnly));
                OnPropertyChanged(nameof(CanEditType));
                OnPropertyChanged(nameof(CanRename));
            }
        }
    }

    public bool IsReadOnly => !_editable;

    /// <summary>A constructor's name is its type's, and it has no type; an enum value's "type" is its value.</summary>
    public bool CanRename => _editable && _kind is not "Constructor" and not "Destructor" and not "Operator";

    public bool CanEditType => _editable && _kind is not "Constructor" and not "Destructor" and not "Value" and not "Operator";

    public bool CanChangeAccess => _editable && _kind != "Value";

    public void Select() => _owner.Select(this);

    public void Open() => _owner.Open(this);

    internal void Update(ClassDiagramMember member, bool hidden, IReadOnlyList<ClassAccessOption> access, ClassDiagramType type, bool selected, bool editable)
    {
        _updating = true;
        try
        {
            if (_kind != member.Kind)
            {
                _kind = member.Kind;
                OnPropertyChanged(nameof(Kind));
                OnPropertyChanged(nameof(CanRename));
                OnPropertyChanged(nameof(CanEditType));
                OnPropertyChanged(nameof(CanChangeAccess));
            }

            Icon = member.Kind switch
            {
                "Field" => "symbol-field",
                "Property" => "symbol-property",
                "Event" => "symbol-event",
                "Operator" => "symbol-operator",
                "Value" => "symbol-enum-member",
                _ => "symbol-method",
            };
            IsEditable = editable;
            AccessOptions = access;
            Name = member.Kind == "Constructor" ? ClassDiagramDocument.Short(type.Label).Split('<', '(')[0] : member.Name;
            Type = member.Type;
            Access = access.FirstOrDefault(a => a.Value == member.Accessibility) ?? (access.Count > 0 ? access[0] : null);
            Summary = member.Summary ?? string.Empty;
            Hidden = hidden;
            IsSelected = selected;
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>Sets a column: true when the user changed it (not <see cref="Update"/>), so the code is to change.</summary>
    private bool Change<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!SetField(ref field, value, name))
        {
            return false;
        }

        return !_updating;
    }
}
