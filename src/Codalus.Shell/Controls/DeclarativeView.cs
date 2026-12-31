using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Codalus.Plugins.Protocol;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Controls;

/// <summary>
/// Renders a plugin's declarative view (D2, plugin API 1.0, M22a) with the shell's own controls and theme. Built in code
/// from the element tree (no bindings, so AOT stays clean); an update rebuilds it, keeping what the user typed in a
/// text box whose value the plugin didn't change, and (plugin API 1.7.0) the items and sections they expanded or collapsed,
/// a split's width and where a tree or table was scrolled. What the user does goes to <see cref="Raised"/>.
/// </summary>
public sealed class DeclarativeView : UserControl
{
    private readonly Dictionary<string, string> _typed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _expanded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _splits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Vector> _scrolled = new(StringComparer.Ordinal);
    private readonly ScrollViewer _scroller = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private Dictionary<string, string?> _values = new(StringComparer.Ordinal);
    private Dictionary<string, bool?> _expandedValues = new(StringComparer.Ordinal);
    private ViewNodeDto? _root;
    private ViewNodeDto? _shown;
    private IPointer? _pressed;

    /// <summary>A tree's items in pre-order, by the tree's id (its rows, as the row menu counts them).</summary>
    private readonly Dictionary<string, List<TreeViewItem>> _treeRows = new(StringComparer.Ordinal);

    public DeclarativeView()
    {
        Content = _scroller;

        // A pointer pressed in the view holds a new view back until it's released (see Root).
        AddHandler(PointerPressedEvent, (_, e) => _pressed = e.Pointer, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, e) => Released(e.Pointer), Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_pressed is { } pressed && !Pressing())
            {
                Released(pressed); // its capture went without a release here (a window that took it)
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>What the user did: element id, kind, value and row (as the plugin API's <c>ViewEvent</c>).</summary>
    public event Action<string, string, string?, int?>? Raised;

    /// <summary>
    /// A table row's menu: the table's id and the selected rows (the row the menu opened on first), selected before. The
    /// shell's own views (the Source Control Providers window) and, since plugin API 1.4.0, plugins' views (<c>view/row</c>).
    /// Null, or a null menu, leaves the row without one.
    /// </summary>
    public Func<string, IReadOnlyList<int>, ContextMenu?>? RowMenu { get; set; }

    /// <summary>
    /// What the view's state (a table's column widths, plugin API 1.7.0) is kept by between sessions: its view's id; null
    /// keeps none.
    /// </summary>
    public string? StateKey { get; set; }

    /// <summary>The space around the content (a dialog's lines its content up with its title).</summary>
    public Thickness ContentPadding { get; set; } = new(12);

    /// <summary>
    /// What the user typed, checked or picked since the plugin last set each of those values, by element id: a text box's
    /// text, a check box's or a tree item's <c>true</c> or <c>false</c>, a drop-down's option (a dialog's values, plugin API 1.6.0).
    /// </summary>
    public IReadOnlyDictionary<string, string> Typed => _typed;

    /// <summary>The empty state while the plugin hasn't set its view yet.</summary>
    public string EmptyText { get; set; } = Localizer.Get("msg.declarativeView.loading", "Loading…");

    /// <summary>
    /// The view. One set while a pointer pressed in the view is still down is drawn once it's released: a plugin that
    /// answers a row's <c>select</c> with a new view (the press selects the row) would otherwise replace the table or tree
    /// under the pointer, and the right-click's release would find no row to open the row's menu on. Drawn again, the
    /// view gives the keyboard focus back to the element (the row, the text box) that had it.
    /// </summary>
    public ViewNodeDto? Root
    {
        get => _root;
        set
        {
            _root = value;
            if (Pressing())
            {
                return;
            }

            Show(value);
        }
    }

    /// <summary>Whether the pointer pressed in the view is still down: it's still captured by the view or an element in it.</summary>
    private bool Pressing() =>
        _pressed?.Captured is Visual captured && (captured == this || this.IsVisualAncestorOf(captured));

    private void Released(IPointer pointer)
    {
        if (pointer != _pressed)
        {
            return;
        }

        _pressed = null;
        if (!ReferenceEquals(_shown, _root))
        {
            // After the release's own work (a right-click's menu opens on the row it was released on).
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!Pressing() && !ReferenceEquals(_shown, _root))
                {
                    Show(_root);
                }
            });
        }
    }

    private void Show(ViewNodeDto? value)
    {
        var focus = Focused();
        Draw(value);
        if (focus is { } focused)
        {
            Refocus(focused);
        }
    }

    /// <summary>
    /// The element of the view that has the keyboard focus, by its id, with the row (a table's or a tree's) or the caret
    /// (a text box's) in it: drawn again, the view gives the focus back to the same element, as the user had it.
    /// </summary>
    private (string Id, int Row, int Caret)? Focused()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Visual focused || !this.IsVisualAncestorOf(focused)
            || focused.GetSelfAndVisualAncestors().TakeWhile(v => v != this).OfType<Control>().FirstOrDefault(c => c.Name?.StartsWith("view_", StringComparison.Ordinal) == true) is not { } owner)
        {
            return null;
        }

        var id = owner.Name!["view_".Length..];
        var row = focused.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } listItem && listItem.FindAncestorOfType<ListBox>() is { } list
            ? list.IndexFromContainer(listItem)
            : focused.FindAncestorOfType<TreeViewItem>(includeSelf: true) is { } treeItem && _treeRows.TryGetValue(id, out var rows)
                ? rows.IndexOf(treeItem)
                : -1;
        return (id, row, focused is Avalonia.Controls.TextBox box ? box.CaretIndex : -1);
    }

    /// <summary>
    /// Gives the focus to an element of the view by its id: a text box (with its caret where it was), a check box, a
    /// button at once; a table's or a tree's row (only rows take the focus) once the rows are laid out, and only while
    /// nothing else has the focus (the user didn't move on in the meantime).
    /// </summary>
    private void Refocus((string Id, int Row, int Caret) focused)
    {
        Control? Owner() => this.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "view_" + focused.Id);
        if (focused.Row < 0)
        {
            if (Owner()?.GetSelfAndVisualDescendants().OfType<InputElement>().FirstOrDefault(c => c.Focusable && c.IsEffectivelyEnabled) is { } control)
            {
                control.Focus();
                if (control is Avalonia.Controls.TextBox box && focused.Caret >= 0)
                {
                    box.CaretIndex = Math.Min(focused.Caret, box.Text?.Length ?? 0);
                }
            }

            return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not null)
                {
                    return;
                }

                Control? row = Owner()?.GetSelfAndVisualDescendants().FirstOrDefault(c => c is ListBox or TreeView) switch
                {
                    ListBox list => list.ContainerFromIndex(focused.Row) ?? list.ContainerFromIndex(Math.Max(0, list.SelectedIndex)),
                    TreeView tree when _treeRows.TryGetValue(focused.Id, out var rows) => rows.ElementAtOrDefault(focused.Row) ?? tree.SelectedItem as TreeViewItem,
                    _ => null,
                };
                row?.Focus();
            },
            Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void Draw(ViewNodeDto? value)
    {
        _shown = value;
        _treeRows.Clear();
        var previous = _values;
        var previousExpanded = _expandedValues;
        _values = new Dictionary<string, string?>(StringComparer.Ordinal);
        _expandedValues = new Dictionary<string, bool?>(StringComparer.Ordinal);
        if (value is not null)
        {
            Collect(value, _values, _expandedValues, null);
        }

        // An item or section the plugin opened or closed itself takes its word; one it left alone keeps the user's choice.
        foreach (var key in _expanded.Keys.ToList())
        {
            if (!_expandedValues.TryGetValue(key, out var now) || !previousExpanded.TryGetValue(key, out var before) || now != before)
            {
                _expanded.Remove(key);
            }
        }

        // A value the plugin changed replaces what was typed; one it kept leaves the typing alone.
        foreach (var id in _typed.Keys.ToList())
        {
            if (!_values.TryGetValue(id, out var now) || !previous.TryGetValue(id, out var before) || now != before)
            {
                _typed.Remove(id);
            }
        }

        if (value is not null && Fills(value))
        {
            // A view with a Fill element (plugin API 1.7.0) fills its window: its trees, tables and panes scroll on their own.
            _scroller.Content = null;
            Content = new Border { Padding = ContentPadding, Child = Build(value) };
            return;
        }

        Content = _scroller;
        _scroller.Content = value is null
            ? new TextBlock { Text = EmptyText, Classes = { "emptyState" } }
            : new Border { Padding = ContentPadding, Child = Build(value) };
    }

    /// <summary>The user's expanded or collapsed state of an item (by its tree) or a section; null when they didn't change it.</summary>
    internal bool? ExpandedByUser(string? tree, string id) => _expanded.TryGetValue(ExpandedKey(tree, id), out var expanded) ? expanded : null;

    private static string ExpandedKey(string? tree, string id) => tree is null ? id : tree + "\n" + id;

    private static void Collect(ViewNodeDto node, Dictionary<string, string?> values, Dictionary<string, bool?> expanded, string? tree)
    {
        if (node.Id is { } id)
        {
            values[id] = node.Checked is { } isChecked && node.Kind is "checkbox" or "item" ? (isChecked ? "true" : "false") : node.Value;
            if (node.Kind is "item" or "section")
            {
                expanded[ExpandedKey(node.Kind == "item" ? tree : null, id)] = node.Expanded;
            }
        }

        var childTree = node.Kind == "tree" ? node.Id ?? string.Empty : tree;
        foreach (var child in node.Children ?? [])
        {
            Collect(child, values, expanded, childTree);
        }
    }

    /// <summary>
    /// Whether the element fills the height it's given (plugin API 1.7.0): it's marked <c>Fill</c>, or it's a column of
    /// elements one of which fills.
    /// </summary>
    internal static bool Fills(ViewNodeDto node) =>
        node.Fill || (node.Kind == "stack" && node.Orientation != "horizontal" && (node.Children ?? []).Any(Fills));

    private void Raise(string id, string kind, string? value = null, int? row = null) => Raised?.Invoke(id, kind, value, row);

    private Control Build(ViewNodeDto node)
    {
        Control control = node.Kind switch
        {
            "stack" => Stack(node),
            "text" => Text(node),
            "button" => Button(node),
            "textbox" => TextBox(node),
            "checkbox" => CheckBox(node),
            "dropdown" => Dropdown(node),
            "table" => Table(node),
            "tree" => Tree(node),
            "menubutton" => MenuButton(node),
            "toolbar" => Toolbar(node),
            "split" => Split(node),
            "progress" => Progress(node),
            "section" => Section(node),
            "separator" => new Border { Height = 1, Margin = new Thickness(0, 4), Classes = { "separator" }, Background = Brush("Shell.Border") },
            _ => new TextBlock { Text = Localizer.Format("msg.declarativeView.unknownElement", "(unknown element '{0}')", node.Kind), Classes = { "muted" } },
        };
        control.IsEnabled = !node.Disabled;
        if (node.Id is { } id)
        {
            control.Name = "view_" + id;
            Avalonia.Automation.AutomationProperties.SetAutomationId(control, id);
        }

        return control;
    }

    private static IBrush? Brush(string key) =>
        Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out var value) == true ? value as IBrush : null;

    /// <summary>
    /// Elements one under another, or side by side (a row): a row wraps onto a new line in a narrow pane rather than cut its
    /// last elements off (plugin API 1.5.0), as a toolbar does.
    /// </summary>
    private Panel Stack(ViewNodeDto node)
    {
        if (node.Orientation == "horizontal" && node.Children?.Any(c => c.Kind == "textbox") == true)
        {
            // A text box with a Browse… button beside it (plugin API 1.6.0): the text boxes share the room the rest leave.
            var grid = new Grid();
            var children = node.Children;
            for (var i = 0; i < children.Length; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition(children[i].Kind == "textbox" ? GridLength.Star : GridLength.Auto));
                var built = Build(children[i]);
                built.Margin = new Thickness(0, 0, i == children.Length - 1 ? 0 : 8, 4);
                built.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(built, i);
                grid.Children.Add(built);
            }

            return grid;
        }

        if (node.Orientation == "horizontal")
        {
            var row = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var child in node.Children ?? [])
            {
                var built = Build(child);
                built.Margin = new Thickness(0, 0, 8, 4);
                built.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(built);
            }

            return row;
        }

        if (node.Children is { } items && items.FirstOrDefault(Fills) is { } filling)
        {
            // One element takes the height the others leave (plugin API 1.7.0).
            var column = new Grid();
            for (var i = 0; i < items.Length; i++)
            {
                column.RowDefinitions.Add(new RowDefinition(ReferenceEquals(items[i], filling) ? GridLength.Star : GridLength.Auto));
                var built = Build(items[i]);
                if (i < items.Length - 1)
                {
                    built.Margin = new Thickness(built.Margin.Left, built.Margin.Top, built.Margin.Right, built.Margin.Bottom + 6);
                }

                Grid.SetRow(built, i);
                column.Children.Add(built);
            }

            return column;
        }

        var panel = new StackPanel { Orientation = Orientation.Vertical, Spacing = 6 };
        foreach (var child in node.Children ?? [])
        {
            panel.Children.Add(Build(child));
        }

        return panel;
    }

    /// <summary>
    /// Two panes side by side with a splitter (plugin API 1.7.0): each scrolls on its own, or fills when it has a Fill
    /// element; the first keeps the width the user dragged it to.
    /// </summary>
    private Grid Split(ViewNodeDto node)
    {
        var id = node.Id ?? string.Empty;
        var children = node.Children ?? [];
        var grid = new Grid();
        var width = _splits.TryGetValue(id, out var dragged) ? dragged : node.Size;
        grid.ColumnDefinitions.Add(width is { } pixels ? new ColumnDefinition(pixels, GridUnitType.Pixel) { MinWidth = 60 } : new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 60 });
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.ColumnDefinitions.Add(new ColumnDefinition(width is null ? 2 : 1, GridUnitType.Star) { MinWidth = 60 });
        for (var i = 0; i < Math.Min(2, children.Length); i++)
        {
            var built = Build(children[i]);
            Control pane = Fills(children[i])
                ? built
                : new ScrollViewer { Content = built, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetColumn(pane, i * 2);
            grid.Children.Add(pane);
        }

        var splitter = new GridSplitter { Width = 5, ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent };
        splitter.DragCompleted += (_, _) => _splits[id] = grid.ColumnDefinitions[0].ActualWidth;
        Grid.SetColumn(splitter, 1);
        grid.Children.Add(splitter);
        return grid;
    }

    /// <summary>A thin progress bar with a line of muted text (plugin API 1.7.0): what the plugin is doing while the user waits.</summary>
    private static StackPanel Progress(ViewNodeDto node)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new ProgressBar
        {
            IsIndeterminate = node.Percent is null,
            Minimum = 0,
            Maximum = 100,
            Value = node.Percent ?? 0,
            Height = 3,
            MinHeight = 3,
        });
        if (node.Text is { Length: > 0 } text)
        {
            panel.Children.Add(new TextBlock { Text = text, Classes = { "muted" }, TextTrimming = TextTrimming.CharacterEllipsis });
        }

        Avalonia.Automation.AutomationProperties.SetName(panel, node.Text ?? Localizer.Get("msg.declarativeView.working", "Working…"));
        return panel;
    }

    /// <summary>
    /// A titled part the user expands and collapses (plugin API 1.7.0), as a Team Explorer page's sections; it keeps the
    /// user's choice across updates, and says so with <c>expand</c> and <c>collapse</c>. Class <c>section</c> draws it as
    /// the IDE's own groups (ShellStyles.axaml): a slim header with its chevron and the theme's colors, no box (#809).
    /// </summary>
    private Expander Section(ViewNodeDto node)
    {
        var id = node.Id ?? string.Empty;
        var content = Stack(node with { Kind = "stack", Orientation = null });
        var expander = new Expander
        {
            Header = new TextBlock { Text = node.Text ?? string.Empty, FontWeight = FontWeight.SemiBold },
            Content = content,
            IsExpanded = ExpandedByUser(null, id) ?? node.Expanded ?? true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Classes = { "section" },
        };
        expander.PropertyChanged += (_, e) =>
        {
            if (e.Property == Expander.IsExpandedProperty && e.NewValue is bool expanded)
            {
                _expanded[ExpandedKey(null, id)] = expanded;
                Raise(id, expanded ? "expand" : "collapse");
            }
        };
        return expander;
    }

    private static TextBlock Text(ViewNodeDto node)
    {
        var text = new TextBlock { Text = node.Text ?? string.Empty, TextWrapping = TextWrapping.Wrap };
        switch (node.Style)
        {
            case "heading":
                text.FontSize = 16;
                text.FontWeight = FontWeight.SemiBold;
                break;
            case "muted":
                text.Classes.Add("muted");
                break;
            case "error":
                text.Classes.Add("error"); // plugin API 1.6.0: what's wrong with a dialog's values
                break;
            case "code":
                text.FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace");
                break;
        }

        return text;
    }

    private Button Button(ViewNodeDto node)
    {
        var text = node.Text ?? node.Id ?? string.Empty;
        var button = new Button { Content = text };
        if (IconKind(node.Icon) is { } icon)
        {
            // An icon before the text, an icon alone (its text the tooltip), or a tile (plugin API 1.7.0).
            var tile = node.Style == "tile";
            var size = tile ? 24 : 16;
            var glyph = new Icon { Kind = icon, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            if (node.Style == "icon")
            {
                button.Content = glyph;
                ToolTip.SetTip(button, text);
            }
            else if (tile)
            {
                // The tile's width is fixed: a long text wraps beside the icon instead of being cut off.
                var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
                content.Children.Add(glyph);
                var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(label, 1);
                content.Children.Add(label);
                button.Content = content;
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            }
            else
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                content.Children.Add(glyph);
                content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
                button.Content = content;
            }

            Avalonia.Automation.AutomationProperties.SetName(button, text);
        }

        if (node.Style == "tile")
        {
            button.Classes.Add("tile");
            button.MinWidth = 150;
            button.Width = 150;
            button.MinHeight = 44;
            if (button.Content is string)
            {
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
            }

            button.Padding = new Thickness(10, 6);
        }
        else if (node.Style == "primary")
        {
            button.Classes.Add("accent");
        }
        else if (node.Style == "link")
        {
            button.Classes.Add("link"); // plugin API 1.5.0
        }

        button.Click += (_, _) => Raise(node.Id ?? string.Empty, "click");
        return button;
    }

    private TextBox TextBox(ViewNodeDto node)
    {
        var id = node.Id ?? string.Empty;
        var box = new TextBox
        {
            Text = _typed.TryGetValue(id, out var typed) ? typed : node.Value ?? string.Empty,
            PlaceholderText = node.Placeholder,
            MinWidth = 160,
        };
        var multiline = node.Style == "multiline"; // plugin API 1.5.0: a comment box
        if (multiline)
        {
            box.AcceptsReturn = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.MinHeight = 64;
            box.MaxHeight = 200;
        }

        Avalonia.Automation.AutomationProperties.SetName(box, node.Placeholder ?? id);
        var committed = box.Text;
        void Commit()
        {
            if (box.Text != committed)
            {
                committed = box.Text;
                Raise(id, "change", box.Text);
            }
        }

        box.TextChanged += (_, _) => _typed[id] = box.Text ?? string.Empty;
        if (multiline)
        {
            // Before the box takes the key: Enter is a new line, Ctrl+Enter (Cmd+Enter) submits.
            box.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.Enter && (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)))
                {
                    Commit();
                    Raise(id, "submit", box.Text);
                    e.Handled = true;
                }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }
        else
        {
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    Commit();
                    e.Handled = true;
                }
            };
        }
        box.LostFocus += (_, _) => Commit();
        return box;
    }

    private CheckBox CheckBox(ViewNodeDto node)
    {
        // A box the user changed stays as they left it when the plugin sets the view again without changing it (API 1.6.0).
        var id = node.Id ?? string.Empty;
        var box = new CheckBox { Content = node.Text, IsChecked = _typed.TryGetValue(id, out var typed) ? typed == "true" : node.Checked == true };
        box.IsCheckedChanged += (_, _) =>
        {
            var value = box.IsChecked == true ? "true" : "false";
            if (id.Length > 0)
            {
                _typed[id] = value;
            }

            Raise(id, "change", value);
        };
        return box;
    }

    private ComboBox Dropdown(ViewNodeDto node)
    {
        var options = node.Options ?? [];
        var id = node.Id ?? string.Empty;
        var shown = _typed.TryGetValue(id, out var typed) ? typed : node.Value;
        var box = new ComboBox { ItemsSource = options, SelectedIndex = shown is { } selected ? Array.IndexOf(options, selected) : -1, MinWidth = 160 };
        Avalonia.Automation.AutomationProperties.SetName(box, node.Id);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is string value && value != shown)
            {
                shown = value;
                if (id.Length > 0)
                {
                    _typed[id] = value;
                }

                Raise(id, "change", value);
            }
        };
        return box;
    }

    /// <summary>
    /// A table: a header row, then rows that select on click and activate on double-click or Enter. With column widths
    /// (plugin API 1.7.0) the header resizes them and the IDE keeps the user's; a row's icon goes before its first cell.
    /// </summary>
    private DockPanel Table(ViewNodeDto node)
    {
        var columns = node.Columns ?? [];
        var rows = node.Rows ?? [];
        var id = node.Id ?? string.Empty;
        var resizable = node.ColumnWidths is { Length: > 0 } && columns.Length > 0;
        var definitions = string.Join(',', Enumerable.Repeat("*", Math.Max(1, columns.Length)));
        Control Row(IReadOnlyList<string> cells, bool header, string? icon = null)
        {
            Panel grid = resizable ? new ColumnsPanel() : new Grid { ColumnDefinitions = ColumnDefinitions.Parse(definitions) };
            for (var i = 0; i < Math.Max(1, columns.Length); i++)
            {
                var cell = new TextBlock { Text = i < cells.Count ? cells[i] : string.Empty, Margin = new Thickness(6, 3), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                if (cell.Text.Length > 0)
                {
                    // A narrow pane trims cells: the whole text is a hover away (docs/ui-guidelines.md).
                    ToolTip.SetTip(cell, cell.Text);
                }

                if (header)
                {
                    cell.FontWeight = FontWeight.SemiBold;
                }

                Control placed = cell;
                if (i == 0 && IconKind(icon) is { } kind)
                {
                    var first = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 0, 0) };
                    first.Children.Add(new Icon { Kind = kind, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center });
                    cell.Margin = new Thickness(4, 3, 6, 3);
                    first.Children.Add(cell);
                    placed = first;
                }

                if (resizable)
                {
                    ColumnsPanel.SetColumn(placed, i);
                }
                else
                {
                    Grid.SetColumn(placed, i);
                }

                grid.Children.Add(placed);
            }

            return grid;
        }

        var icons = node.RowIcons ?? [];
        var list = new ListBox
        {
            ItemsSource = rows.Select((r, i) => Row(r, header: false, i < icons.Length ? icons[i] : null)).ToList(),
            SelectionMode = node.MultiSelect ? SelectionMode.Multiple : SelectionMode.Single,
            Background = Brushes.Transparent, // the window's, as the IDE's own lists: the theme's list color is a gray box in a pane
        };
        if (resizable)
        {
            list.Classes.Add("rows"); // the IDE's own column tables' row height (the References window's)
        }

        if (!node.Fill)
        {
            list.MaxHeight = 480;
        }

        KeepScrolled(list, id);
        // A table's value is its selected row's index (ADR 0113), or a multi-select table's indexes, comma-separated (plugin
        // API 1.4.0): a view drawn again keeps showing what's selected.
        foreach (var part in (node.Value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(node.MultiSelect ? int.MaxValue : 1))
        {
            if (int.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var selected) && selected < rows.Length)
            {
                list.Selection.Select(selected);
            }
        }

        Avalonia.Automation.AutomationProperties.SetName(list, id);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex >= 0)
            {
                Raise(id, "select", node.MultiSelect ? string.Join(',', SelectedRows(list)) : null, list.SelectedIndex);
            }
        };
        list.DoubleTapped += (_, _) =>
        {
            if (list.SelectedIndex >= 0)
            {
                Raise(id, "activate", null, list.SelectedIndex);
            }
        };
        // On its way down: the focused row takes Enter for its own selection before it bubbles to the list.
        list.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && list.SelectedIndex >= 0)
            {
                Raise(id, "activate", null, list.SelectedIndex);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        list.ContextRequested += (_, e) => OnRowContextRequested(list, id, e);
        var panel = new DockPanel { LastChildFill = true };
        Control top;
        if (resizable)
        {
            // The header's splitters (ADR 0120); the widths are kept per view and table.
            var widths = node.ColumnWidths!;
            var fill = Array.FindIndex(widths, w => w <= 0) is >= 0 and var zero ? zero : 0;
            var header = new TableHeader { Target = list, Id = StateKey is { } key ? $"plugin:{key}/{id}" : string.Empty };
            for (var i = 0; i < columns.Length; i++)
            {
                header.Columns.Add(new TableColumn
                {
                    Header = columns[i],
                    ToolTip = columns[i],
                    Width = i == fill ? double.NaN : (i < widths.Length && widths[i] > 0 ? widths[i] : 100),
                });
            }

            top = header;
        }
        else
        {
            top = new Border { BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Brush("Shell.Border"), Child = Row(columns, header: true) };
        }

        DockPanel.SetDock(top, Avalonia.Controls.Dock.Top);
        panel.Children.Add(top);
        panel.Children.Add(list);
        return panel;
    }

    /// <summary>
    /// A row's menu (<see cref="RowMenu"/>): the row under the pointer, or from the keyboard (Shift+F10, the Menu key) the
    /// selected one, under it.
    /// </summary>
    private void OnRowContextRequested(ListBox list, string id, ContextRequestedEventArgs e)
    {
        if (RowMenu is not { } rowMenu)
        {
            return;
        }

        var container = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        var index = container is not null ? list.IndexFromContainer(container) : list.SelectedIndex;
        if (index < 0)
        {
            return;
        }

        // A row outside the selection becomes the selection; one in it keeps the others (several files' menu). A row
        // right-clicked takes the keyboard too, as Solution Explorer's: the arrow keys go on from it.
        if (!SelectedRows(list).Contains(index))
        {
            list.SelectedIndex = index;
        }

        container?.Focus(NavigationMethod.Pointer);

        if (rowMenu(id, [index, .. SelectedRows(list).Where(r => r != index)]) is not { } menu)
        {
            return;
        }

        e.Handled = true;
        OpenRowMenu(menu, e.TryGetPosition(list, out _) ? null : list.ContainerFromIndex(index), id, index);
    }

    /// <summary>
    /// Opens a row's menu at the pointer, or (<paramref name="row"/>, from the keyboard) under the row. It's opened on the
    /// view, not on its table or tree: the view drawn again (the plugin answers the row's <c>select</c> with a new view)
    /// replaces those, and a menu whose control leaves the window closes. Closed, it gives the focus back to its row (the
    /// one drawn again, when the row it opened on was replaced).
    /// </summary>
    private void OpenRowMenu(ContextMenu menu, Control? row, string id, int index)
    {
        if (row?.TranslatePoint(default, this) is { } at)
        {
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
            menu.PlacementRect = new Rect(at, row.Bounds.Size);
        }

        menu.Closed += (_, _) => Refocus((id, index, -1));
        menu.Open(this);
    }

    /// <summary>A tree item's own row (its header's line), not the items under it.</summary>
    private static Control RowHeader(TreeViewItem item) =>
        item.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "PART_LayoutRoot") ?? (Control)item;

    /// <summary>
    /// A tree (plugin API 1.5.0): items with an icon, a label and a muted description, expanded unless the plugin says not;
    /// several selected with Ctrl and Shift in a multi-select tree. Events carry the items' ids; the row menu
    /// (<see cref="RowMenu"/>) gets the items' positions in the tree's pre-order, as <c>ShellHost.PluginViewRows</c> counts them.
    /// </summary>
    private TreeView Tree(ViewNodeDto node)
    {
        var id = node.Id ?? string.Empty;
        var flat = new List<(ViewNodeDto Item, TreeViewItem Control)>();
        TreeViewItem Item(ViewNodeDto item)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            CheckBox? check = null;
            if (item.Checked is { } isChecked && item.Id is { } itemId)
            {
                // A check box before the item (plugin API 1.6.0): Check Out's files. Space checks the selected items.
                check = new CheckBox
                {
                    IsChecked = _typed.TryGetValue(itemId, out var typed) ? typed == "true" : isChecked,
                    IsEnabled = !item.Disabled,
                    IsTabStop = false,
                    MinWidth = 0,
                    Padding = default,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Avalonia.Automation.AutomationProperties.SetName(check, item.Text ?? itemId);
                check.IsCheckedChanged += (_, _) =>
                {
                    var value = check.IsChecked == true ? "true" : "false";
                    _typed[itemId] = value;
                    Raise(itemId, "change", value);
                };
                header.Children.Add(check);
            }

            if (IconKind(item.Icon) is { } kind)
            {
                header.Children.Add(new Icon { Kind = kind, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center });
            }

            header.Children.Add(new TextBlock { Text = item.Text ?? string.Empty, VerticalAlignment = VerticalAlignment.Center });
            if (item.Description is { Length: > 0 } description)
            {
                header.Children.Add(new TextBlock { Text = description, Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            }

            // An item whose children the plugin lists once it's expanded (plugin API 1.7.0) starts collapsed, with a
            // placeholder under it so it has an expander; the placeholder isn't a row (events and row menus skip it).
            var lazy = item.HasChildren && (item.Children ?? []).Length == 0;
            var expanded = (item.Id is { } key ? ExpandedByUser(id, key) : null) ?? item.Expanded ?? !lazy;
            var control = new TreeViewItem { Header = header, IsExpanded = expanded, Tag = check };
            Avalonia.Automation.AutomationProperties.SetName(control, item.Text ?? item.Id ?? string.Empty);
            flat.Add((item, control));
            foreach (var child in item.Children ?? [])
            {
                control.Items.Add(Item(child));
            }

            if (lazy)
            {
                control.Items.Add(new TreeViewItem
                {
                    Header = new TextBlock { Text = Localizer.Get("msg.declarativeView.loading", "Loading…"), Classes = { "muted" } },
                    Focusable = false,
                    IsHitTestVisible = false,
                });
            }

            if (item.Id is { } itemKey)
            {
                control.PropertyChanged += (_, e) =>
                {
                    if (e.Property == TreeViewItem.IsExpandedProperty && e.NewValue is bool now)
                    {
                        _expanded[ExpandedKey(id, itemKey)] = now;
                        Raise(id, now ? "expand" : "collapse", itemKey);
                    }
                };
            }

            return control;
        }

        var tree = new TreeView { SelectionMode = node.MultiSelect ? SelectionMode.Multiple : SelectionMode.Single };
        if (!node.Fill)
        {
            tree.MaxHeight = 640;
        }

        KeepScrolled(tree, id);
        foreach (var item in node.Children ?? [])
        {
            tree.Items.Add(Item(item));
        }

        _treeRows[id] = [.. flat.Select(x => x.Control)];
        Avalonia.Automation.AutomationProperties.SetName(tree, id);

        // A tree's value is its selected items' ids, one per line: a view drawn again keeps showing what's selected.
        var selected = new HashSet<string>((node.Value ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
        foreach (var (item, control) in flat.Where(x => x.Item.Id is { } itemId && selected.Contains(itemId)).Take(node.MultiSelect ? int.MaxValue : 1))
        {
            tree.SelectedItems.Add(control);
        }

        List<int> Selected() => [.. flat.Select((x, i) => (x.Control, i)).Where(x => tree.SelectedItems.Contains(x.Control)).Select(x => x.i)];
        string Ids(IEnumerable<int> rows) => string.Join('\n', rows.Select(r => flat[r].Item.Id ?? r.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        tree.SelectionChanged += (_, _) =>
        {
            if (tree.SelectedItems.OfType<TreeViewItem>().Any(c => !flat.Exists(x => x.Control == c)))
            {
                // A placeholder isn't selectable (it's not hit-testable; the keyboard can still reach it).
                foreach (var placeholder in tree.SelectedItems.OfType<TreeViewItem>().Where(c => !flat.Exists(x => x.Control == c)).ToList())
                {
                    tree.SelectedItems.Remove(placeholder);
                }

                return;
            }

            if (Selected() is [var first, ..] rows)
            {
                Raise(id, "select", Ids(rows), first);
            }
        };
        void Activate()
        {
            if (Selected() is [var first, ..])
            {
                Raise(id, "activate", Ids([first]), first);
            }
        }

        tree.DoubleTapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<CheckBox>(includeSelf: true) is null)
            {
                Activate();
            }
        };
        tree.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Activate();
                e.Handled = true;
            }
            else if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None
                && flat.Where(x => tree.SelectedItems.Contains(x.Control) && x.Control.Tag is CheckBox { IsEffectivelyEnabled: true }).Select(x => (CheckBox)x.Control.Tag!).ToList() is [var firstBox, ..] boxes)
            {
                // Space checks the selected items, or unchecks them when the first is checked.
                var check = firstBox.IsChecked != true;
                foreach (var box in boxes)
                {
                    box.IsChecked = check;
                }

                e.Handled = true;
            }
        };
        tree.ContextRequested += (_, e) =>
        {
            if (RowMenu is not { } rowMenu)
            {
                return;
            }

            var container = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
            var index = container is not null ? flat.FindIndex(x => x.Control == container) : Selected().FirstOrDefault(-1);
            if (index < 0)
            {
                return;
            }

            if (!tree.SelectedItems.Contains(flat[index].Control))
            {
                tree.SelectedItems.Clear();
                tree.SelectedItems.Add(flat[index].Control);
            }

            container?.Focus(NavigationMethod.Pointer);

            if (rowMenu(id, [index, .. Selected().Where(r => r != index)]) is not { } menu)
            {
                return;
            }

            e.Handled = true;
            OpenRowMenu(menu, e.TryGetPosition(tree, out Point _) ? null : RowHeader(flat[index].Control), id, index);
        };
        return tree;
    }

    /// <summary>
    /// Keeps where a tree or a table was scrolled across updates (plugin API 1.7.0): a view set again, as an explorer's
    /// after a folder loads, doesn't jump back to the top.
    /// </summary>
    private void KeepScrolled(Control control, string id)
    {
        if (id.Length == 0)
        {
            return;
        }

        control.Loaded += (_, _) =>
        {
            if (control.FindDescendantOfType<ScrollViewer>() is not { } viewer)
            {
                return;
            }

            // The offset goes back once the rows are measured (before, the extent is empty and clamps it to the top); until
            // then the new viewer's own scrolling isn't recorded, as it would forget the old offset.
            var restored = !_scrolled.ContainsKey(id);
            viewer.ScrollChanged += (_, _) =>
            {
                if (restored && control.IsLoaded)
                {
                    _scrolled[id] = viewer.Offset;
                }
            };
            if (!restored)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(
                    () =>
                    {
                        if (_scrolled.TryGetValue(id, out var offset))
                        {
                            viewer.Offset = offset;
                        }

                        restored = true;
                    },
                    Avalonia.Threading.DispatcherPriority.Background);
            }
        };
    }

    /// <summary>An item's icon: <c>file:&lt;name&gt;</c> and <c>folder:&lt;name&gt;</c> from the icon theme, else a name of the shell's set.</summary>
    internal static string? IconKind(string? icon) => icon switch
    {
        null or "" => null,
        _ when icon.StartsWith("file:", StringComparison.Ordinal) => FileIcons.ForFile(icon["file:".Length..]),
        _ when icon.StartsWith("folder:", StringComparison.Ordinal) => FileIcons.ForFolder(icon["folder:".Length..], open: false),
        _ => icon,
    };

    /// <summary>A button with a menu of its children (plugin API 1.5.0): choosing one raises its click.</summary>
    private DropDownButton MenuButton(ViewNodeDto node)
    {
        var flyout = new MenuFlyout();
        foreach (var child in node.Children ?? [])
        {
            if (child.Kind == "separator")
            {
                flyout.Items.Add(new Separator());
                continue;
            }

            var entry = MenuEntry.Create(child.Text ?? child.Id ?? string.Empty, null, click: () => Raise(child.Id ?? string.Empty, "click"));
            entry.IsEnabled = !child.Disabled;
            flyout.Items.Add(entry);
        }

        var button = new DropDownButton { Content = node.Text ?? node.Id, Flyout = flyout };
        if (node.Style == "link")
        {
            button.Classes.Add("link");
        }

        return button;
    }

    /// <summary>A table's selected rows, in order.</summary>
    private static List<int> SelectedRows(ListBox list) =>
        [.. (list.Selection.SelectedIndexes ?? []).Where(i => i >= 0).Order()];

    /// <summary>A row of buttons that wraps onto a new line in a narrow pane, rather than cutting a button off.</summary>
    private WrapPanel Toolbar(ViewNodeDto node)
    {
        var bar = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var child in node.Children ?? [])
        {
            // A separator divides the buttons with a vertical line (plugin API 1.7.0).
            var built = child.Kind == "separator"
                ? new Border { Width = 1, Height = 16, Margin = new Thickness(2, 0, 6, 4), VerticalAlignment = VerticalAlignment.Center, Classes = { "separator" }, Background = Brush("Shell.Border") }
                : Build(child);
            if (built is Button button)
            {
                button.Classes.Add("toolbar");
            }

            if (child.Kind == "separator")
            {
                bar.Children.Add(built);
                continue;
            }

            built.Margin = new Thickness(0, 0, 4, 4);
            bar.Children.Add(built);
        }

        return bar;
    }
}
