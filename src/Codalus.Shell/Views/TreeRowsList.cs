using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Selection;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Views;

/// <summary>
/// A virtualized list of a flattened tree's rows (<see cref="ITreeRow"/>) that a screen reader reads as a tree (M57, the
/// maintainer's "proper peer for all trees"): the Solution Explorer, Git Changes' sections, the Document Outline, the Git
/// Repository tree, a commit's changes, Compare, the Test Explorer and Coverage Results. The list is a <c>Tree</c> and each
/// row a <c>TreeItem</c> (<see cref="TreeRowItemAutomationPeer"/>) with the ExpandCollapse pattern on a folder, its level
/// and its place among its siblings, so a row's name is its name alone (the rows said ", expanded" or ", collapsed" in it,
/// M56). It looks and behaves as the <see cref="ListBox"/> it is: the theme and every <c>ListBoxItem</c> style apply to its
/// rows. Avalonia 12.1
/// passes the role and the expansion to UI Automation and AT-SPI, but of the level and the place only AT-SPI's position
/// and size (its <c>level</c> is a heading's); to NSAccessibility it passes <c>AXExpanded</c> without the disclosure
/// VoiceOver reads on an outline's row, so there a folder's name says its state too (<see cref="NamesCarryState"/>).
/// TODO(issue): the level and the place on UI Automation and NSAccessibility once Avalonia's peers carry them; Narrator,
/// VoiceOver and Orca tried on these trees by hand.
/// </summary>
public sealed class TreeRowsList : ListBox
{
    private (int[] Positions, int[] Sizes)? _places; // each row's place among its siblings, from 1, and how many they are
    private bool _hasPeers; // a screen reader asked for a row: only then do the rows carry their place
    private bool _refreshQueued;
    private int _focusedRow = -1; // the row with the focus, for when it's taken away
    private ITreeRow? _takenAway; // the focused row, taken away
    private bool _refocusQueued;
    private Control? _pressedSelected; // a selected row pressed: its click selects when the button is let go

    // A row's tooltip covers the rows below it and Avalonia keeps it open while the pointer is over it, so the next click
    // (Ctrl+click down a list) went to the tooltip and was lost: it closes as the pointer reaches it.
    static TreeRowsList() => PointerEnteredEvent.AddClassHandler<ToolTip>((tip, _) =>
    {
        if (tip.Parent is Popup { PlacementTarget: Control target } && target.FindAncestorOfType<TreeRowsList>(includeSelf: true) is not null)
        {
            target.ClearValue(ToolTip.IsOpenProperty);
        }
    });

    public TreeRowsList()
    {
        ItemsView.CollectionChanged += OnRowsChanged;
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } row && IndexFromContainer(row) is >= 0 and var index)
            {
                _focusedRow = index;
            }
        });
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    /// <summary>
    /// A mouse press on a row that is selected already leaves the selection until the button is let go, in a list that
    /// selects several: it may start a drag of them all (<see cref="KeepSelection"/>), as in the file manager. Avalonia
    /// selects at the press, which left only the pressed row to drag, or with Ctrl deselected it.
    /// </summary>
    public override bool UpdateSelectionFromEvent(Control container, Avalonia.Interactivity.RoutedEventArgs eventArgs)
    {
        if (eventArgs is not PointerEventArgs { Handled: false, Pointer.Type: PointerType.Mouse } pointer || !SelectionMode.HasFlag(SelectionMode.Multiple))
        {
            return base.UpdateSelectionFromEvent(container, eventArgs);
        }

        var index = IndexFromContainer(container);
        var toggles = ItemSelectionEventTriggers.HasToggleSelectionModifier(container, eventArgs);
        if (pointer is PointerPressedEventArgs)
        {
            _pressedSelected = null;
            if (pointer.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed || index < 0 || !Selection.IsSelected(index)
                || (Selection.Count < 2 && !toggles) || ItemSelectionEventTriggers.HasRangeSelectionModifier(container, eventArgs))
            {
                return base.UpdateSelectionFromEvent(container, eventArgs);
            }

            _pressedSelected = container;
            eventArgs.Handled = true;
            return true;
        }

        var pressed = _pressedSelected;
        if (pointer.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased || pressed is null)
        {
            return base.UpdateSelectionFromEvent(container, eventArgs);
        }

        _pressedSelected = null;
        if (!ReferenceEquals(pressed, container) || index < 0 || !new Rect(container.Bounds.Size).Contains(pointer.GetPosition(container)))
        {
            return false;
        }

        if (toggles)
        {
            Selection.Deselect(index);
        }
        else
        {
            using (Selection.BatchUpdate())
            {
                Selection.Clear();
                Selection.Select(index);
            }
        }

        eventArgs.Handled = true;
        return true;
    }

    /// <summary>The press on a selected row became a drag: letting the button go changes nothing.</summary>
    public void KeepSelection() => _pressedSelected = null;

    /// <summary>
    /// Expands or collapses a row as the list's keys and its chevron do (the view's own command): a screen reader's Expand
    /// and Collapse come here. Null leaves the rows' state to be read only.
    /// </summary>
    public Action<ITreeRow, bool>? ExpandRow { get; set; }

    /// <summary>
    /// Whether a folder's tree item also says ", expanded" or ", collapsed" after its name: on macOS, where Avalonia 12.1's
    /// native peer passes <c>AXExpanded</c> but neither <c>AXDisclosing</c> nor <c>AXDisclosureLevel</c>, which VoiceOver
    /// reads on an outline's row (M57 review: the state would go unsaid there). TODO(issue): drop it once VoiceOver is
    /// heard reading the state, or Avalonia's native peer passes the disclosure.
    /// </summary>
    public bool NamesCarryState { get; set; } = OperatingSystem.IsMacOS();

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new TreeRowItem();

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey) =>
        NeedsContainer<TreeRowItem>(item, out recycleKey);

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        // Before the list box sets the row's template (it leaves one that is set): the row keeps its controls.
        (container as TreeRowItem)?.KeepRowControls(ItemTemplate);
        base.PrepareContainerForItemOverride(container, item, index);

        // Right away, not deferred: a recycled container still carries its last row's place, and Avalonia's AT-SPI answers
        // a screen reader at Default priority, before anything posted at Background (M57 review: Orca said "4 of 9" for a
        // root 5 of 40 after a scroll). PlaceOf is a lookup once the rows' places are worked out. After a change to the
        // rows, the pass already queued writes it, before AT-SPI's next call.
        if (_hasPeers && !_refreshQueued)
        {
            WritePlace(container, index);
        }
    }

    protected override void ContainerIndexChangedOverride(Control container, int oldIndex, int newIndex)
    {
        base.ContainerIndexChangedOverride(container, oldIndex, newIndex);
        if (container.IsKeyboardFocusWithin)
        {
            _focusedRow = newIndex;
        }

        // A row added or removed above moves the rows in view without preparing them again: the pass queued by the rows'
        // change (the panel hears it after this list does) writes their places, once for a whole batch of changes. Here
        // each change would work out every row's place again (M57 review: the Test Explorer inserts and removes up to 200
        // rows one at a time).
        if (_hasPeers && !_refreshQueued)
        {
            WritePlace(container, newIndex);
        }
    }

    protected override void ClearContainerForItemOverride(Control element)
    {
        // The focused row taken away (staged, discarded, resolved): once the rows have settled, the focus goes to the row
        // in its place, rather than nowhere, where the keys did nothing until the list was clicked.
        if (element.IsKeyboardFocusWithin && !_refocusQueued)
        {
            _refocusQueued = true;
            _takenAway = element.DataContext as ITreeRow;
            Dispatcher.UIThread.Post(KeepFocus, DispatcherPriority.Loaded);
        }

        base.ClearContainerForItemOverride(element);
        element.ClearValue(AutomationProperties.PositionInSetProperty);
        element.ClearValue(AutomationProperties.SizeOfSetProperty);
    }

    /// <summary>
    /// After the focused row went (or was replaced): the folder collapsed over it, or else the row now in its place (the
    /// last row when it was the last), gets the focus, and the selection when it went with the row, unless the focus went
    /// somewhere else meanwhile.
    /// </summary>
    private void KeepFocus()
    {
        _refocusQueued = false;
        var gone = _takenAway;
        _takenAway = null;
        var top = TopLevel.GetTopLevel(this);
        var now = top?.FocusManager?.GetFocusedElement() as Visual;
        var lost = now is null || now == top || !now.IsEffectivelyVisible || TopLevel.GetTopLevel(now) is null
            || (this.IsVisualAncestorOf(now) && now.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { IsEffectivelyVisible: true });
        if (top is null || !lost || !IsEffectivelyVisible || ItemCount == 0)
        {
            return;
        }

        var index = Math.Clamp(_focusedRow, 0, ItemCount - 1);
        if (gone is not null && index > 0 && ItemsView[index - 1] is ITreeRow { HasChildren: true, IsExpanded: false } folder && folder.Depth < gone.Depth
            && (_focusedRow >= ItemCount || ItemsView[index] is not ITreeRow { } next || next.Depth < gone.Depth))
        {
            index--;
        }

        // Where the focus was, so in view (no scroll); the selection moves only when it went with the row.
        if (SelectedIndex < 0)
        {
            SelectedIndex = index;
        }

        (ContainerFromIndex(index) as Control)?.Focus(NavigationMethod.Unspecified);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TreeRowsListAutomationPeer(this);

    /// <summary>
    /// The row at <paramref name="index"/>: its level (from 1), its place among its siblings (from 1) and how many they are;
    /// zeros for no row. One pass over the rows when they've changed, kept until they change again.
    /// </summary>
    public (int Level, int Position, int Size) PlaceOf(int index)
    {
        var rows = ItemsView;
        if (index < 0 || index >= rows.Count || rows[index] is not ITreeRow row)
        {
            return default;
        }

        if (_places is not { } places || places.Positions.Length != rows.Count)
        {
            _places = places = Places(rows);
            PlacesWorkedOut++;
        }

        return (row.Depth + 1, places.Positions[index], places.Sizes[index]);
    }

    /// <summary>How many times the rows' places were worked out (tests).</summary>
    internal int PlacesWorkedOut { get; private set; }

    /// <summary>
    /// A row's container got its peer: from now on the rows in view carry their place (AT-SPI reads it there), from this
    /// one on, which a screen reader is about to ask for.
    /// </summary>
    internal void PeerCreated()
    {
        if (!_hasPeers)
        {
            _hasPeers = true;
            RefreshPlaces();
        }
    }

    /// <summary>
    /// The siblings of a row are the rows of its depth between its parent (the row above it of a smaller depth) and the next
    /// row of a smaller depth: a stack of the groups open at each depth finds them all in one pass.
    /// </summary>
    private static (int[] Positions, int[] Sizes) Places(ItemsSourceView rows)
    {
        var positions = new int[rows.Count];
        var groups = new int[rows.Count];
        var counts = new List<int>();
        var open = new Stack<(int Depth, int Group)>();
        for (var i = 0; i < rows.Count; i++)
        {
            var depth = (rows[i] as ITreeRow)?.Depth ?? 0;
            while (open.Count > 0 && open.Peek().Depth > depth)
            {
                open.Pop();
            }

            if (open.Count == 0 || open.Peek().Depth < depth)
            {
                open.Push((depth, counts.Count));
                counts.Add(0);
            }

            var group = open.Peek().Group;
            positions[i] = ++counts[group];
            groups[i] = group;
        }

        for (var i = 0; i < groups.Length; i++)
        {
            groups[i] = counts[groups[i]];
        }

        return (positions, groups);
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // A row added or removed changes its siblings' places, also those whose containers neither move nor are prepared
        // again (the rows above it). Above Default, where Avalonia's AT-SPI answers a screen reader: it reads them next.
        _places = null;
        if (_hasPeers && !_refreshQueued)
        {
            _refreshQueued = true;
            Dispatcher.UIThread.Post(RefreshPlaces, DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// Gives each row in view its place (<see cref="AutomationProperties.PositionInSetProperty"/>,
    /// <see cref="AutomationProperties.SizeOfSetProperty"/>): Avalonia 12's AT-SPI reads them from the control, not from its
    /// peer.
    /// </summary>
    private void RefreshPlaces()
    {
        _refreshQueued = false;
        foreach (var container in GetRealizedContainers())
        {
            WritePlace(container, IndexFromContainer(container));
        }
    }

    private void WritePlace(Control container, int index)
    {
        var (_, position, size) = PlaceOf(index);
        if (position == 0)
        {
            container.ClearValue(AutomationProperties.PositionInSetProperty);
            container.ClearValue(AutomationProperties.SizeOfSetProperty);
            return;
        }

        AutomationProperties.SetPositionInSet(container, position);
        AutomationProperties.SetSizeOfSet(container, size);
    }
}

/// <summary>
/// A row of a <see cref="TreeRowsList"/>: a <see cref="ListBoxItem"/> whose automation peer is a tree item's, and that
/// keeps its controls when the list gives it another row (<see cref="KeepRowControls"/>).
/// </summary>
public sealed class TreeRowItem : ListBoxItem
{
    private IDataTemplate? _rowTemplate;
    private IDisposable? _keptTemplate;

    protected override Type StyleKeyOverride => typeof(ListBoxItem);

    /// <summary>The controls built for the row's content (tests: the same ones after the list gave it another row).</summary>
    internal Control? RowControls => Presenter?.Child;

    /// <summary>
    /// Makes <paramref name="template"/> (the list's item template) this row's, in a way the list box doesn't take back
    /// when the row scrolls out of view. Avalonia 12 clears a recycled row's content and its template and takes the row
    /// off the panel, so the row's presenter dropped its controls, and built them from the template again for the next
    /// row: 26 rows built for every page scrolled, and for every reveal of a row far away (Track Active Item, at each
    /// switch of document). Set at style priority the template stays, and <see cref="RowTemplate"/> gives the presenter
    /// the controls it built before: the next row only changes their data context (a reveal in a 3,000-row tree took a
    /// quarter less; the rest is the row coming back onto the panel, styled again). Only for a XAML <c>DataTemplate</c>,
    /// which builds the same controls for every row; a template of another kind may build them by the row.
    /// </summary>
    internal void KeepRowControls(IDataTemplate? template)
    {
        if (ReferenceEquals(template, _rowTemplate))
        {
            return;
        }

        _rowTemplate = template;
        _keptTemplate?.Dispose();
        _keptTemplate = template is Avalonia.Markup.Xaml.Templates.DataTemplate
            ? SetValue(ContentTemplateProperty, new RowTemplate(template), Avalonia.Data.BindingPriority.Style)
            : null;
    }

    protected override AutomationPeer OnCreateAutomationPeer()
    {
        var peer = new TreeRowItemAutomationPeer(this);
        (ItemsControl.ItemsControlFromItemContainer(this) as TreeRowsList)?.PeerCreated();
        return peer;
    }
}

/// <summary>
/// One row's own copy of its list's item template (<see cref="TreeRowItem.KeepRowControls"/>): it builds the row's controls
/// once and gives the same ones again for every row the list shows there. It also matches a row without content (a row
/// being recycled), where the template itself matches only its data type and the presenter dropped the controls.
/// </summary>
internal sealed class RowTemplate(IDataTemplate template) : IRecyclingDataTemplate
{
    private Control? _controls;

    public bool Match(object? data) => data is null || template.Match(data);

    public Control? Build(object? param) => Build(param, null);

    public Control? Build(object? data, Control? existing)
    {
        // Left with a presenter that is gone (the row's theme changed, and its template with it): that one's to keep.
        if (existing is null && _controls?.GetVisualParent() is Avalonia.LogicalTree.ILogical { IsAttachedToLogicalTree: false })
        {
            _controls = null;
        }

        return _controls ??= existing ?? (data is null ? null : template.Build(data));
    }
}

/// <summary>The list of a tree's rows, as a screen reader sees it: a tree (selection and scrolling as a list box's).</summary>
public sealed class TreeRowsListAutomationPeer(TreeRowsList owner) : ListBoxAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tree;
}

/// <summary>
/// A tree item for a row of a <see cref="TreeRowsList"/> (M57). Its name is the row's (<c>AutomationProperties.Name</c>;
/// on macOS a folder's says its state too, <see cref="TreeRowsList.NamesCarryState"/>); a folder has the ExpandCollapse
/// pattern, whose Expand and Collapse are the list's <see cref="TreeRowsList.ExpandRow"/>, and whose state follows the row
/// (a file has none: Avalonia's AT-SPI calls anything with the pattern expandable; a folder that loses its children loses
/// it, and raises no change of expansion). Its <see cref="Level"/>,
/// <see cref="PositionInSet"/> and <see cref="SizeOfSet"/> come from the flattened rows; the container is recycled as the
/// list scrolls, so it reads the row it shows now.
/// </summary>
public sealed class TreeRowItemAutomationPeer : ListItemAutomationPeer, IExpandCollapseProvider
{
    private INotifyPropertyChanged? _watched;
    private ExpandCollapseState _reported;

    public TreeRowItemAutomationPeer(TreeRowItem owner)
        : base(owner)
    {
        Watch(owner.IsAttachedToVisualTree());
        owner.DataContextChanged += (_, _) => Watch(Owner.IsAttachedToVisualTree());
        owner.AttachedToVisualTree += (_, _) => Watch(attached: true);
        owner.DetachedFromVisualTree += (_, _) => Watch(attached: false);
    }

    public ExpandCollapseState ExpandCollapseState => StateOf(Row);

    public bool ShowsMenu => false;

    /// <summary>The row's level in the tree, from 1 (a root).</summary>
    public int Level => List?.PlaceOf(Index).Level ?? 0;

    /// <summary>The row's place among its siblings (the rows of its parent), from 1.</summary>
    public int PositionInSet => List?.PlaceOf(Index).Position ?? 0;

    /// <summary>How many siblings the row has, itself included.</summary>
    public int SizeOfSet => List?.PlaceOf(Index).Size ?? 0;

    private ITreeRow? Row => Owner.DataContext as ITreeRow;

    private TreeRowsList? List => ItemsControl.ItemsControlFromItemContainer(Owner) as TreeRowsList;

    private int Index => List?.IndexFromContainer(Owner) ?? -1;

    public void Expand() => SetExpanded(true);

    public void Collapse() => SetExpanded(false);

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TreeItem;

    protected override string? GetNameCore() => NameOf(base.GetNameCore(), StateOf(Row));

    protected override object? GetProviderCore(Type providerType) =>
        providerType == typeof(IExpandCollapseProvider) && Row is not { HasChildren: true } ? null : base.GetProviderCore(providerType);

    private static ExpandCollapseState StateOf(ITreeRow? row) =>
        row is not { HasChildren: true } ? ExpandCollapseState.LeafNode
        : row.IsExpanded ? ExpandCollapseState.Expanded
        : ExpandCollapseState.Collapsed;

    /// <summary>The row's name, and on macOS a folder's state after it (<see cref="TreeRowsList.NamesCarryState"/>).</summary>
    private string? NameOf(string? name, ExpandCollapseState state) =>
        List is not { NamesCarryState: true } || string.IsNullOrEmpty(name) ? name
        : state switch
        {
            ExpandCollapseState.Expanded => Localizer.Format("msg.treeRows.expandedName", "{0}, expanded", name),
            ExpandCollapseState.Collapsed => Localizer.Format("msg.treeRows.collapsedName", "{0}, collapsed", name),
            _ => name,
        };

    private void SetExpanded(bool expanded)
    {
        EnsureEnabled();
        if (Row is { HasChildren: true } row && row.IsExpanded != expanded)
        {
            List?.ExpandRow?.Invoke(row, expanded);
        }
    }

    /// <summary>
    /// Follows the row the container shows. Another row in a recycled container isn't a change of state (M57 review: a
    /// scroll announced "expanded" and "collapsed" for rows nobody touched): only the same row's expansion is announced.
    /// Only while the container is on screen: the rows outlive their views (Dock builds a view again, and the panel pools
    /// a container out of the tree with its last row), and the row's handler would keep the old view alive and announce
    /// rows nobody sees (M57 review).
    /// </summary>
    private void Watch(bool attached)
    {
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnRowChanged;
        }

        _watched = attached ? Owner.DataContext as INotifyPropertyChanged : null;
        if (_watched is not null)
        {
            _watched.PropertyChanged += OnRowChanged;
        }

        _reported = StateOf(Row);
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ITreeRow.IsExpanded) or nameof(ITreeRow.HasChildren) or null or "")
        {
            Report();
        }
    }

    private void Report()
    {
        var state = StateOf(Row);
        if (state != _reported)
        {
            var old = _reported;
            _reported = state;

            // The expansion is the pattern's: raised only while the row has it. A folder that lost its children (a project
            // unloaded) is a leaf with no pattern, and Avalonia.Native reads the pattern's state as it's raised, without
            // asking whether the peer has it: an exception in a native callback, which ended the app on macOS.
            if (state != ExpandCollapseState.LeafNode)
            {
                RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, old, state);
            }
            if (List is { NamesCarryState: true })
            {
                var name = base.GetNameCore();
                RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, NameOf(name, old), NameOf(name, state));
            }
        }
    }
}
