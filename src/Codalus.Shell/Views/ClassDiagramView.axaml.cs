using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Controls;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Views;

/// <summary>
/// A class diagram's view (M78c): the canvas, its context menus, an inline rename, and what's dropped on it (files and
/// projects from Solution Explorer, types from Class View, the Toolbox's items); see <see cref="ClassDiagramDocument"/>.
/// </summary>
public sealed partial class ClassDiagramView : UserControl, IPaneView
{
    /// <summary>Drag payload of a Class View item: its project and its id, a line apart.</summary>
    public static readonly DataFormat<string> ClassViewFormat = DataFormat.CreateInProcessFormat<string>("codalus.classview.symbol");

    /// <summary>The same in a format the platform holds: macOS needs one on every dragged item (#837).</summary>
    private static readonly DataFormat<string> s_classViewPlatformFormat = DataFormat.CreateStringApplicationFormat("codalus.classview.item");

    /// <summary>A Class View item's drag payload: its project and id, a line apart.</summary>
    internal static DataTransfer CreateClassViewDragData(string project, string id)
    {
        var transfer = new DataTransfer();
        var item = new DataTransferItem();
        item.Set(ClassViewFormat, project + "\n" + id);
        item.Set(s_classViewPlatformFormat, project + "\n" + id);
        transfer.Add(item);
        return transfer;
    }

    /// <summary>A Toolbox item's type for the Class Designer: <c>classDesigner:</c> and the kind of type, or the line.</summary>
    public const string ToolboxPrefix = ViewModels.ToolboxViewModel.ClassDesignerPrefix;

    private ClassDiagramDocument? _document;
    private (string Shape, string? Member)? _renaming;

    public ClassDiagramView()
    {
        InitializeComponent();
        Canvas.SelectionChanged += (_, _) => _document?.Select(Canvas.SelectedShape?.Id, Canvas.SelectedMember);
        Canvas.ShapesMoved += (_, ids) => _document?.Moved(ids);
        Canvas.RemoveRequested += (_, ids) => _document?.Remove(ids);
        Canvas.ToggleShapeRequested += (_, id) => _document?.ToggleShape(id);
        Canvas.ToggleCompartmentRequested += (_, at) => _document?.ToggleCompartment(at.Shape, at.Compartment);
        Canvas.ActivateRequested += (_, hit) =>
        {
            if (hit.Shape is { } shape)
            {
                _document?.Open(shape, hit.Member);
            }
        };
        Canvas.RenameRequested += (_, hit) => BeginRename(hit.Shape!, hit.Member);
        Canvas.ConnectRequested += (_, connect) =>
        {
            _document?.UseTool();
            _ = _document?.ConnectAsync(connect.Kind, connect.From, connect.To);
        };
        Canvas.ConnectCancelled += (_, _) => _document?.UseTool();
        Canvas.ContextRequested += OnContextRequested;
        Canvas.AddHandler(PointerPressedEvent, OnCanvasPressed, RoutingStrategies.Tunnel);
        Canvas.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        Canvas.AddHandler(DragDrop.DropEvent, OnDrop);
        RenameBox.AddHandler(KeyDownEvent, OnRenameKeyDown, RoutingStrategies.Tunnel);
        Canvas.AddHandler(KeyDownEvent, OnCanvasKeyDown, RoutingStrategies.Tunnel);
        RenameBox.LostFocus += (_, _) => EndRename(commit: true);
        FormatBox.SelectedIndex = 1;
    }

    private ShellHost? Shell => (TopLevel.GetTopLevel(this) as MainWindow)?.DataContext as ShellHost;

    public void FocusPrimary() => Canvas.Focus();

    /// <summary>The canvas (tests, the smoke test).</summary>
    internal ClassDiagramCanvas DiagramCanvas => Canvas;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_document is not null)
        {
            _document.Drawn -= OnDrawn;
            _document.SelectionRequested -= OnSelectionRequested;
            _document.PropertyChanged -= OnDocumentPropertyChanged;
        }

        _document = DataContext as ClassDiagramDocument;
        if (_document is not null)
        {
            _document.Drawn += OnDrawn;
            _document.SelectionRequested += OnSelectionRequested;
            _document.PropertyChanged += OnDocumentPropertyChanged;
            Canvas.SetDiagram(_document.ShapeVisuals, _document.LineVisuals, fit: true);
            FormatBox.SelectedIndex = (int)_document.MemberFormat;
            Canvas.ConnectKind = ConnectKindOf(_document.ArmedTool);
        }
    }

    private static string? ConnectKindOf(string? tool) => tool is ClassDiagramDocument.ConnectInheritance or ClassDiagramDocument.ConnectAssociation ? tool : null;

    private void OnDocumentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ClassDiagramDocument.ArmedTool))
        {
            Ui.Post(() => Canvas.ConnectKind = ConnectKindOf(_document?.ArmedTool));
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (e.PreviousSize.Width <= 0 && Canvas.Shapes.Count > 0)
        {
            Canvas.ZoomToFit();
        }
    }

    private void OnDrawn(object? sender, bool fit) =>
        Ui.Post(() =>
        {
            if (_document is null)
            {
                return;
            }

            Canvas.SetDiagram(_document.ShapeVisuals, _document.LineVisuals, fit);
            if (_document.SelectedShape is { } shape && !Canvas.Selected.Contains(shape))
            {
                Canvas.Select(shape, _document.SelectedMemberId);
            }
        });

    private void OnSelectionRequested(object? sender, (string Shape, string? Member) at) => Ui.Post(() => Canvas.Select(at.Shape, at.Member));

    private void OnZoomToFit(object? sender, RoutedEventArgs e) => Canvas.ZoomToFit();

    private void OnZoomIn(object? sender, RoutedEventArgs e) => Canvas.ZoomBy(1.25);

    private void OnZoomOut(object? sender, RoutedEventArgs e) => Canvas.ZoomBy(1 / 1.25);

    private void OnFormatChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_document is not null && FormatBox.SelectedIndex >= 0)
        {
            _document.MemberFormat = (ClassMemberFormat)FormatBox.SelectedIndex;
        }
    }

    /// <summary>A click on the diagram with a kind of type armed in the Toolbox makes one there.</summary>
    private void OnCanvasPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_document?.ArmedTool is { } tool && ConnectKindOf(tool) is null && e.GetCurrentPoint(Canvas).Properties.IsLeftButtonPressed)
        {
            var at = Canvas.ToWorld(e.GetPosition(Canvas));
            _ = _document.UseToolboxItemAsync(tool, at);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ drag and drop

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = Accepts(e.DataTransfer) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private static bool Accepts(IDataTransfer data) =>
        data.Contains(SolutionExplorerView.s_paths) || data.Contains(ClassViewFormat)
        || (data.TryGetValue(WinFormsDesignerView.ToolboxFormat) is { } type && type.StartsWith(ToolboxPrefix, StringComparison.Ordinal));

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_document is not { } document)
        {
            return;
        }

        e.Handled = true;
        var at = Canvas.ToWorld(e.GetPosition(Canvas));
        if (e.DataTransfer.TryGetValue(WinFormsDesignerView.ToolboxFormat) is { } tool && tool.StartsWith(ToolboxPrefix, StringComparison.Ordinal))
        {
            await document.UseToolboxItemAsync(tool[ToolboxPrefix.Length..], at).ConfigureAwait(true);
            return;
        }

        if (e.DataTransfer.TryGetValue(ClassViewFormat) is { } item && item.Split('\n') is [var project, var id]
            && Shell is { } shell && await shell.ClassDiagrams.ClassViewSymbolAsync(project, id).ConfigureAwait(true) is { } symbol)
        {
            await document.AddSymbolsAsync([symbol], at).ConfigureAwait(true);
            return;
        }

        if (e.DataTransfer.TryGetValue(SolutionExplorerView.s_paths) is { Length: > 0 } paths)
        {
            await AddPathsAsync(document, paths, at).ConfigureAwait(true);
        }
    }

    /// <summary>Files from Solution Explorer: their types; a project: all of its types; a folder: the types of its code files.</summary>
    internal static async Task AddPathsAsync(ClassDiagramDocument document, IReadOnlyList<string> paths, Point? at)
    {
        foreach (var project in paths.Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase)))
        {
            await document.AddProjectAsync(project, at).ConfigureAwait(true);
        }

        var files = paths.SelectMany(p => Directory.Exists(p)
                ? Directory.EnumerateFiles(p, "*.*", SearchOption.AllDirectories).Where(f => !f.Contains($"{System.IO.Path.DirectorySeparatorChar}obj{System.IO.Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{System.IO.Path.DirectorySeparatorChar}bin{System.IO.Path.DirectorySeparatorChar}", StringComparison.Ordinal)).Take(500)
                : [p])
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".vb", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (files.Count > 0)
        {
            await document.AddSymbolsAsync([.. files.Select(f => new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(f)), new Position(0, 0)))], at).ConfigureAwait(true);
        }
    }

    // ------------------------------------------------------------------ inline rename

    /// <summary>F2 (or Rename on the context menu): a box over the name, Enter renames in the code, Esc leaves it.</summary>
    internal void BeginRename(string shape, string? member)
    {
        if (_document?.Types.GetValueOrDefault(shape) is not { IsSource: true } type || Canvas.LabelRect(shape, member) is not { } box)
        {
            return;
        }

        var name = member is null ? ClassDiagramDocument.Short(type.Label).Split('<', '(')[0] : type.Members.FirstOrDefault(m => m.Id == member)?.Name;
        if (name is null)
        {
            return;
        }

        _renaming = (shape, member);
        RenameBox.Text = name;
        RenameBox.Width = Math.Max(80, box.Width);
        RenameBox.Height = Math.Max(22, box.Height);
        Avalonia.Controls.Canvas.SetLeft(RenameBox, box.X);
        Avalonia.Controls.Canvas.SetTop(RenameBox, box.Y);
        RenameBox.IsVisible = true;
        RenameBox.Focus();
        RenameBox.SelectAll();
    }

    /// <summary>The diagram's undo keys (Edit ▸ Undo's keys stay with the focused control): the diagram's steps and their code.</summary>
    private void OnCanvasKeyDown(object? sender, KeyEventArgs e)
    {
        var primary = e.KeyModifiers.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (_document is null || !primary)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Z when !shift:
                _ = _document.UndoAsync();
                e.Handled = true;
                break;
            case Key.Y:
            case Key.Z when shift:
                _ = _document.RedoAsync();
                e.Handled = true;
                break;
        }
    }

    private void OnRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape)
        {
            EndRename(commit: e.Key == Key.Enter);
            Canvas.Focus();
            e.Handled = true;
        }
    }

    private void EndRename(bool commit)
    {
        if (_renaming is not { } renaming)
        {
            return;
        }

        _renaming = null;
        RenameBox.IsVisible = false;
        if (commit && _document is not null && RenameBox.Text is { Length: > 0 } text)
        {
            _ = _document.RenameAsync(renaming.Shape, renaming.Member, text.Trim());
        }
    }

    // ------------------------------------------------------------------ context menus

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_document is not { } document)
        {
            return;
        }

        var hit = e.TryGetPosition(Canvas, out var point)
            ? Canvas.HitAt(point)
            : Canvas.SelectedShape is { } selected ? new ClassDiagramHit(selected.Id, Canvas.SelectedMember, null, Canvas.SelectedMember is null ? ClassDiagramHitPart.Header : ClassDiagramHitPart.Member) : new ClassDiagramHit(null, null, null, ClassDiagramHitPart.None);
        var where = e.TryGetPosition(Canvas, out var at) ? Canvas.ToWorld(at) : (Point?)null;
        var menu = new ContextMenu { ItemsSource = MenuFor(document, hit, where) };
        menu.Open(Canvas);
        e.Handled = true;
    }

    private List<Control> MenuFor(ClassDiagramDocument document, ClassDiagramHit hit, Point? at)
    {
        var items = new List<Control>();
        MenuItem Item(string header, string? icon, Action action, bool enabled = true, string? gesture = null)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            if (icon is not null)
            {
                MenuEntry.SetIcon(item, icon);
            }

            if (gesture is not null)
            {
                item.InputGesture = KeyGesture.Parse(gesture);
            }

            item.Click += (_, _) => action();
            return item;
        }

        if (hit.Part == ClassDiagramHitPart.Line && hit.Line is { } line)
        {
            if (line.Kind is "Association" or "Collection" && line.Label is { } member)
            {
                items.Add(Item(Localizer.Get("classDiagram.menu.showAsMember", "Show as Member"), null, () => document.ShowAsMember(line.From, member)));
            }
            else
            {
                items.Add(Item(Localizer.Get("classDiagram.menu.deleteInheritance", "Delete Inheritance"), "trash", () => _ = document.RemoveInheritanceAsync(line.From, line.To), document.Types.GetValueOrDefault(line.From)?.IsSource == true));
            }

            return items;
        }

        if (hit.Shape is not { } shape)
        {
            var add = new MenuItem { Header = Localizer.Get("classDiagram.menu.add", "Add") };
            MenuEntry.SetIcon(add, "add");
            add.ItemsSource = TypeKinds().Select(k => Item(k.Text, k.Icon, () => _ = document.NewTypeAsync(k.Kind, at))).ToList();
            items.Add(add);
            items.Add(new Separator());
            items.Add(Item(Localizer.Get("classDiagram.menu.layOut", "Lay Out Diagram"), "layout", document.LayOut, document.Diagram.Shapes.Count > 0));
            items.Add(Item(Localizer.Get("codeMap.zoomToFit", "Zoom to Fit"), "fit", Canvas.ZoomToFit));
            return items;
        }

        var type = document.Types.GetValueOrDefault(shape);
        var editable = type?.IsSource == true;
        if (hit.Member is { } memberId && type?.Members.FirstOrDefault(m => m.Id == memberId) is { } member2)
        {
            items.Add(Item(Localizer.Get("classDiagram.menu.viewCode", "View Code"), "definition", () => document.Open(shape, memberId), member2.Uri is not null, "F12"));
            items.Add(new Separator());
            items.Add(Item(Localizer.Get("classDiagram.menu.rename", "Rename"), "rename", () => BeginRename(shape, memberId), editable && member2.Kind is not "Constructor" and not "Destructor", "F2"));
            items.Add(Item(Localizer.Get("classDiagram.menu.deleteCode", "Delete Code"), "trash", () => _ = document.DeleteCodeAsync(shape, memberId), editable));
            items.Add(Item(Localizer.Get("classDiagram.menu.hide", "Hide"), null, () => document.HideMember(shape, memberId)));
            if (member2.Association is not null)
            {
                items.Add(Item(Localizer.Get("classDiagram.menu.showAsAssociation", "Show as Association"), "link", () => _ = document.ShowAsAssociationAsync(shape, memberId, collection: false)));
            }

            if (member2.CollectionItem is not null)
            {
                items.Add(Item(Localizer.Get("classDiagram.menu.showAsCollectionAssociation", "Show as Collection Association"), "link", () => _ = document.ShowAsAssociationAsync(shape, memberId, collection: true)));
            }

            items.Add(new Separator());
            items.Add(Item(Localizer.Get("classDiagram.menu.classDetails", "Class Details"), "properties", () => Shell?.ShowClassDetails()));
            return items;
        }

        if (editable)
        {
            var add = new MenuItem { Header = Localizer.Get("classDiagram.menu.add", "Add") };
            MenuEntry.SetIcon(add, "add");
            add.ItemsSource = MemberKinds(type!).Select(k => Item(k.Text, k.Icon, () => _ = AddMemberAndRenameAsync(document, shape, k.Kind))).ToList();
            items.Add(add);
            items.Add(new Separator());
        }

        items.Add(Item(Localizer.Get("classDiagram.menu.viewCode", "View Code"), "definition", () => document.Open(shape, null), type?.Uri is not null, "F12"));
        items.Add(Item(Localizer.Get("classDiagram.menu.rename", "Rename"), "rename", () => BeginRename(shape, null), editable, "F2"));
        items.Add(Item(Localizer.Get("classDiagram.menu.deleteCode", "Delete Code"), "trash", () => _ = document.DeleteCodeAsync(shape, null), editable));
        items.Add(Item(Localizer.Get("classDiagram.menu.remove", "Remove from Diagram"), null, () => document.Remove([.. Canvas.Selected.DefaultIfEmpty(shape)]), true, "Delete"));
        items.Add(new Separator());
        items.Add(Item(Localizer.Get("classDiagram.menu.showBase", "Show Base Class"), "arrow-up", () => _ = document.ShowBaseAsync(shape), type?.BaseType is { } baseType && document.Diagram.Find(baseType) is null));
        items.Add(Item(Localizer.Get("classDiagram.menu.showAll", "Show All Members"), null, () => document.ShowAllMembers(shape), document.HasHiddenMembers(shape)));
        items.Add(Item(document.Diagram.Find(shape)?.Collapsed == true ? Localizer.Get("classDiagram.menu.expand", "Expand") : Localizer.Get("classDiagram.menu.collapse", "Collapse"), null, () => document.ToggleShape(shape)));
        items.Add(new Separator());
        items.Add(Item(Localizer.Get("classDiagram.menu.classDetails", "Class Details"), "properties", () => Shell?.ShowClassDetails()));
        return items;
    }

    /// <summary>Adds a member and starts renaming it in place, as the classic IDE does.</summary>
    private async Task AddMemberAndRenameAsync(ClassDiagramDocument document, string shape, string kind)
    {
        if (await document.AddMemberAsync(shape, kind).ConfigureAwait(true) is { } id && kind != "Constructor")
        {
            // The shape is drawn again with the new row once the refresh lands (posted): rename it after that.
            Ui.Post(() => BeginRename(shape, id));
        }
    }

    /// <summary>The kinds of types the Toolbox and the diagram's Add menu make, with their menu text and icon.</summary>
    internal static IReadOnlyList<(string Kind, string Text, string Icon)> TypeKinds() =>
        [.. ViewModels.ToolboxViewModel.ClassDesignerItems().Where(i => i.Kind is not (ClassDiagramDocument.ConnectInheritance or ClassDiagramDocument.ConnectAssociation))];

    private static IEnumerable<(string Kind, string Text, string Icon)> MemberKinds(ClassDiagramType type) => type.Kind switch
    {
        "Enum" => [("Value", Localizer.Get("classDiagram.add.member", "Member"), "symbol-enum-member")],
        "Interface" => [
            ("Method", Localizer.Get("classDiagram.add.method", "Method"), "symbol-method"),
            ("Property", Localizer.Get("classDiagram.add.property", "Property"), "symbol-property"),
            ("Event", Localizer.Get("classDiagram.add.event", "Event"), "symbol-event"),
        ],
        "Delegate" => [],
        _ => [
            ("Method", Localizer.Get("classDiagram.add.method", "Method"), "symbol-method"),
            ("Property", Localizer.Get("classDiagram.add.property", "Property"), "symbol-property"),
            ("Field", Localizer.Get("classDiagram.add.field", "Field"), "symbol-field"),
            ("Event", Localizer.Get("classDiagram.add.event", "Event"), "symbol-event"),
            ("Constructor", Localizer.Get("classDiagram.add.constructor", "Constructor"), "symbol-method"),
        ],
    };
}
