namespace Codalus.Plugins;

/// <summary>
/// An element of a declarative view (D2, API 1.0, M22a). A plugin describes its view as a tree of these and the IDE
/// renders it with its own controls, in its theme, with no plugin UI code. Use the factory methods; <see cref="Kind"/>
/// is one of <c>stack</c>, <c>text</c>, <c>button</c>, <c>textbox</c>, <c>checkbox</c>, <c>dropdown</c>,
/// <c>table</c>, <c>toolbar</c> and <c>separator</c>, and since API 1.5.0 <c>tree</c>, its <c>item</c>s and
/// <c>menubutton</c>, and since API 1.7.0 <c>split</c>, <c>progress</c> and <c>section</c>. Elements the user acts on
/// need an <see cref="Id"/>.
/// </summary>
/// <param name="Kind">What the element is.</param>
public sealed record ViewNode(string Kind)
{
    /// <summary>The element's id within its view: events name it, and input survives updates by it.</summary>
    public string? Id { get; init; }

    /// <summary>A text's text, a button's or a check box's label.</summary>
    public string? Text { get; init; }

    /// <summary>
    /// Text: <c>heading</c>, <c>muted</c>, <c>code</c> or (since 1.6.0) <c>error</c>; button: <c>primary</c>, <c>link</c>
    /// (since 1.5.0), <c>icon</c> or <c>tile</c> (since 1.7.0).
    /// </summary>
    public string? Style { get; init; }

    /// <summary>
    /// A text box's text, or a dropdown's selected option. A table's selected row's index (since 1.1), or with
    /// <see cref="MultiSelect"/> its selected rows' indexes, comma-separated (since 1.4.0).
    /// </summary>
    public string? Value { get; init; }

    /// <summary>A text box's hint while it's empty.</summary>
    public string? Placeholder { get; init; }

    /// <summary>
    /// A check box's state. On a <see cref="TreeItem"/> (since 1.6.0), a check box before the item: <c>change</c> events
    /// with the item's id and <c>true</c> or <c>false</c>; Space checks the selected items. A box the user changed keeps
    /// their state when the view is set again with the same value here (since 1.6.0).
    /// </summary>
    public bool? Checked { get; init; }

    /// <summary>The element is shown but can't be used.</summary>
    public bool Disabled { get; init; }

    /// <summary>A dropdown's options.</summary>
    public IReadOnlyList<string>? Options { get; init; }

    /// <summary>A table's column headers.</summary>
    public IReadOnlyList<string>? Columns { get; init; }

    /// <summary>A table's rows, one string per column.</summary>
    public IReadOnlyList<IReadOnlyList<string>>? Rows { get; init; }

    /// <summary>
    /// A table's id per row, in the order of <see cref="Rows"/> (since API 1.4.0): what the commands of its row menu (the
    /// manifest's menu location <c>view/row</c>) get for the chosen rows, a path or a key that stays the row's when the view
    /// is set again. Without it, a row's id is its index.
    /// </summary>
    public IReadOnlyList<string>? RowIds { get; init; }

    /// <summary>
    /// A table's short value per row that the when-clauses of its row menu read as <c>viewRowContext</c> (since API 1.4.0),
    /// <c>pending</c> or <c>excluded</c>, so a menu offers what applies to the row.
    /// </summary>
    public IReadOnlyList<string>? RowContexts { get; init; }

    /// <summary>
    /// Whether several of a table's rows can be selected (Ctrl and Shift, since API 1.4.0): its row menu's commands get every
    /// selected row, and its <c>select</c> event the selected rows' indexes, comma-separated, as the value.
    /// </summary>
    public bool MultiSelect { get; init; }

    /// <summary>A stack's or a toolbar's elements.</summary>
    public IReadOnlyList<ViewNode>? Children { get; init; }

    /// <summary>A stack's direction: <c>vertical</c> (default) or <c>horizontal</c>.</summary>
    public string? Orientation { get; init; }

    /// <summary>A tree item's muted text after its label (since API 1.5.0): a folder's path, a change's kind.</summary>
    public string? Description { get; init; }

    /// <summary>
    /// A tree item's icon (since API 1.5.0): a name of the IDE's icon set (<c>folder</c>, <c>file</c>, <c>check</c>…), or
    /// <c>file:&lt;name&gt;</c> or <c>folder:&lt;name&gt;</c> for the icon theme's icon of that file or folder, as Solution
    /// Explorer shows it (<c>file:Program.cs</c>). Since API 1.7.0 also a button's, before its text, or alone for an
    /// <see cref="IconButton"/>.
    /// </summary>
    public string? Icon { get; init; }

    /// <summary>A tree item's short value that the when-clauses of its row menu read as <c>viewRowContext</c> (since API 1.5.0).</summary>
    public string? Context { get; init; }

    /// <summary>
    /// Whether a tree item with children starts expanded (since API 1.5.0; the default), or a <see cref="Section"/> (since
    /// API 1.7.0). An item or section the user expanded or collapsed keeps their choice when the view is set again with the
    /// same value here (since API 1.7.0); a different value replaces it.
    /// </summary>
    public bool? Expanded { get; init; }

    /// <summary>
    /// A tree item whose children aren't listed yet (since API 1.7.0): it shows an expander, and expanding it raises the
    /// tree's <c>expand</c> event with the item's id; the plugin then sets the view again with the item's children. Every
    /// item's expand and collapse raises <c>expand</c> or <c>collapse</c>, so a plugin can follow what's open.
    /// </summary>
    public bool HasChildren { get; init; }

    /// <summary>
    /// The element takes the height the elements before and after it leave, and scrolls on its own (since API 1.7.0): a
    /// <see cref="Tree"/>, a <see cref="Table"/>, a <see cref="Split"/> or a <see cref="Stack"/> holding one. A view with one
    /// fills its window and doesn't scroll as a whole: a toolbar above an explorer's panes, a list under a heading.
    /// </summary>
    public bool Fill { get; init; }

    /// <summary>A <see cref="Split"/>'s first pane's width in pixels, until the user drags the splitter (since API 1.7.0).</summary>
    public double? Size { get; init; }

    /// <summary>A <see cref="Progress"/> bar's percentage, 0 to 100; null for one that runs without a measure (since API 1.7.0).</summary>
    public double? Percent { get; init; }

    /// <summary>
    /// A table's icon per row, in the order of <see cref="Rows"/>, before its first cell (since API 1.7.0): a name of the
    /// IDE's icon set, or <c>file:&lt;name&gt;</c> and <c>folder:&lt;name&gt;</c> as a <see cref="TreeItem"/>'s.
    /// </summary>
    public IReadOnlyList<string>? RowIcons { get; init; }

    /// <summary>
    /// A table's columns' widths in pixels, in the order of <see cref="Columns"/> (since API 1.7.0): with them the columns
    /// resize from splitters on the header, and the IDE keeps the user's widths per view and table. A width of 0 marks the
    /// column that takes what the others leave (the first, when none is 0). Without them, columns share the width equally.
    /// </summary>
    public IReadOnlyList<double>? ColumnWidths { get; init; }

    /// <summary>Elements one under the other.</summary>
    public static ViewNode Stack(params ViewNode[] children) => new("stack") { Children = children };

    /// <summary>
    /// Elements side by side, wrapping when the row is full. A row with a text box (since API 1.6.0) doesn't wrap: its text
    /// boxes share the width the other elements leave, as a path with a Browse… button beside it.
    /// </summary>
    public static ViewNode Row(params ViewNode[] children) => new("stack") { Children = children, Orientation = "horizontal" };

    /// <summary>A heading.</summary>
    public static ViewNode Heading(string text) => new("text") { Text = text, Style = "heading" };

    /// <summary>A text, plain or <c>muted</c> or <c>code</c>, or since 1.6.0 <c>error</c> (what's wrong with a dialog's values).</summary>
    public static ViewNode Label(string text, string? style = null) => new("text") { Text = text, Style = style };

    /// <summary>A button: a <c>click</c> event.</summary>
    public static ViewNode Button(string id, string text, bool primary = false) => new("button") { Id = id, Text = text, Style = primary ? "primary" : null };

    /// <summary>A text box: a <c>change</c> event with its text when the user presses Enter or leaves it.</summary>
    public static ViewNode TextBox(string id, string? value = null, string? placeholder = null) => new("textbox") { Id = id, Value = value, Placeholder = placeholder };

    /// <summary>A check box: a <c>change</c> event with <c>true</c> or <c>false</c>.</summary>
    public static ViewNode CheckBox(string id, string text, bool isChecked) => new("checkbox") { Id = id, Text = text, Checked = isChecked };

    /// <summary>A dropdown: a <c>change</c> event with the chosen option.</summary>
    public static ViewNode Dropdown(string id, IReadOnlyList<string> options, string? selected = null) => new("dropdown") { Id = id, Options = options, Value = selected };

    /// <summary>A table: <c>select</c> and <c>activate</c> events with the row's index.</summary>
    public static ViewNode Table(string id, IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> rows) => new("table") { Id = id, Columns = columns, Rows = rows };

    /// <summary>A row of buttons.</summary>
    public static ViewNode Toolbar(params ViewNode[] buttons) => new("toolbar") { Children = buttons };

    /// <summary>
    /// A tree of <see cref="TreeItem"/>s (since API 1.5.0): <c>select</c> events with the selected items' ids, one per line,
    /// as the value; <c>activate</c> (double-click, Enter) with the item's id as the value. Its <see cref="Value"/> is the
    /// selected ids, one per line; with <see cref="MultiSelect"/> several are selected with Ctrl and Shift. Its row menu
    /// (<c>view/row</c>) gets the items' ids and reads their <see cref="Context"/>.
    /// </summary>
    public static ViewNode Tree(string id, params ViewNode[] items) => new("tree") { Id = id, Children = items };

    /// <summary>An item of a <see cref="Tree"/> (since API 1.5.0): its id (what events and row menus get), label and children.</summary>
    public static ViewNode TreeItem(string id, string text, params ViewNode[] children) => new("item") { Id = id, Text = text, Children = children };

    /// <summary>A button drawn as a link (since API 1.5.0): <c>Exclude All</c>, <c>Detected: 3 add(s)</c>.</summary>
    public static ViewNode Link(string id, string text) => new("button") { Id = id, Text = text, Style = "link" };

    /// <summary>
    /// A button that opens a menu of <paramref name="items"/> (since API 1.5.0): <c>Actions ▾</c>. Choosing one raises its
    /// <c>click</c>; a <see cref="Separator"/> separates them.
    /// </summary>
    public static ViewNode MenuButton(string id, string text, params ViewNode[] items) => new("menubutton") { Id = id, Text = text, Children = items };

    /// <summary>
    /// A text box of several lines (since API 1.5.0): Enter starts a new line, and Ctrl+Enter (Cmd+Enter on macOS) raises a
    /// <c>submit</c> event with the text, as a comment box's Check In. <c>change</c> comes when it loses the focus.
    /// </summary>
    public static ViewNode TextArea(string id, string? value = null, string? placeholder = null) => new("textbox") { Id = id, Value = value, Placeholder = placeholder, Style = "multiline" };

    /// <summary>A line between elements.</summary>
    public static ViewNode Separator() => new("separator");

    /// <summary>
    /// Two panes side by side with a splitter between them (since API 1.7.0): an explorer's folders and the selected
    /// folder's items. Each pane scrolls on its own, and a pane's last <see cref="Fill"/> element takes its height. The
    /// first pane starts <paramref name="firstWidth"/> pixels wide (a third of the view when null); the IDE keeps the width
    /// the user drags it to, by <paramref name="id"/>.
    /// </summary>
    public static ViewNode Split(string id, ViewNode first, ViewNode second, double? firstWidth = null) =>
        new("split") { Id = id, Children = [first, second], Size = firstWidth, Fill = true };

    /// <summary>
    /// A thin progress bar with a line of muted text (since API 1.7.0): what the plugin is doing while the user waits,
    /// "Reading $/Contoso/Main…". <paramref name="percent"/> 0 to 100, or null for a bar that runs without a measure.
    /// </summary>
    public static ViewNode Progress(string? text = null, double? percent = null) => new("progress") { Text = text, Percent = percent };

    /// <summary>
    /// A titled part of a view that the user expands and collapses (since API 1.7.0), as a Team Explorer page's sections:
    /// expanded unless <see cref="Expanded"/> says not; its <c>expand</c> and <c>collapse</c> events name it.
    /// </summary>
    public static ViewNode Section(string id, string title, params ViewNode[] children) => new("section") { Id = id, Text = title, Children = children };

    /// <summary>
    /// A button showing only an icon (since API 1.7.0), its text as a tooltip and as what screen readers say: a toolbar's
    /// Refresh. <paramref name="icon"/> is a name of the IDE's icon set.
    /// </summary>
    public static ViewNode IconButton(string id, string icon, string text) => new("button") { Id = id, Icon = icon, Text = text, Style = "icon" };

    /// <summary>
    /// A large button with an icon and a label (since API 1.7.0), as a Team Explorer home page's tiles: Pending Changes,
    /// Source Control Explorer. Tiles in a <see cref="Row"/> wrap onto new lines in a narrow pane.
    /// </summary>
    public static ViewNode Tile(string id, string text, string icon) => new("button") { Id = id, Icon = icon, Text = text, Style = "tile" };
}

/// <summary>
/// What the user did in a declarative view: <c>click</c> (a button), <c>change</c> (a text box's text when confirmed,
/// a check box, a dropdown: <see cref="Value"/>), <c>select</c> (a table row, <see cref="Row"/>) or <c>activate</c>
/// (a table row double-clicked or Enter). Since API 1.7.0: <c>expand</c> and <c>collapse</c> (a tree's, with the item's
/// id as the value, or a <see cref="ViewNode.Section"/>'s), and <c>close</c> (a view document closed by the user, with
/// the view's id as the element's).
/// </summary>
/// <param name="ElementId">The element's id.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Value">The new value, for a change; for a select in a <see cref="ViewNode.MultiSelect"/> table, the selected rows' indexes, comma-separated.</param>
/// <param name="Row">The table row, for a select (the first selected) or an activate.</param>
public sealed record ViewEvent(string ElementId, string Kind, string? Value = null, int? Row = null);

/// <summary>A file opened in a plugin's custom editor.</summary>
/// <param name="ViewId">The declarative view to fill, and the id the editor's calls use.</param>
/// <param name="Path">The file's path.</param>
/// <param name="Text">The file's text when it opened.</param>
public sealed record CustomEditorDocument(string ViewId, string Path, string Text);

/// <summary>
/// A custom editor (API 1.0, M22a): files matching the manifest's <c>customEditors</c> open in a document whose content
/// is a declarative view the plugin sets with <see cref="IWindow.SetView"/>. To change the file, the plugin gives its
/// new text with <see cref="IWindow.SetCustomEditorText"/>; the user saves it.
/// </summary>
public interface ICustomEditorProvider
{
    /// <summary>A file opened: fill its view (<see cref="CustomEditorDocument.ViewId"/>) and handle its events.</summary>
    Task OpenAsync(CustomEditorDocument document, CancellationToken cancellationToken);

    /// <summary>Its document closed.</summary>
    Task CloseAsync(string viewId, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// A toolbar or status bar control's state at run time (since API 1.5.0, <see cref="IWindow.SetToolbarItem"/>). A null
/// keeps what the control has: the manifest's, or what was set before.
/// </summary>
public sealed record ToolbarItemState
{
    /// <summary>A button's, check box's or label's text.</summary>
    public string? Text { get; init; }

    /// <summary>A drop-down's chosen option, or a search box's text.</summary>
    public string? Value { get; init; }

    /// <summary>A drop-down's options.</summary>
    public IReadOnlyList<string>? Options { get; init; }

    /// <summary>A check box's state.</summary>
    public bool? Checked { get; init; }

    /// <summary>Whether the user can use it.</summary>
    public bool? Enabled { get; init; }

    /// <summary>The text shown on hover.</summary>
    public string? Tooltip { get; init; }
}

/// <summary>A document tab of a declarative view, opened with <see cref="IWindow.ShowViewDocumentAsync"/> (since API 1.7.0).</summary>
/// <param name="ViewId">The view's id, unique among the plugin's views: <c>tfvc.sourceControlExplorer</c>.</param>
/// <param name="Title">The tab's title.</param>
public sealed record ViewDocumentOptions(string ViewId, string Title)
{
    /// <summary>The tab's icon: a name of the IDE's icon set; null for the IDE's.</summary>
    public string? Icon { get; init; }

    /// <summary>The tab's tooltip; null for its title.</summary>
    public string? Tooltip { get; init; }

    /// <summary>Whether it opens as the active document (the default), or behind it.</summary>
    public bool Activate { get; init; } = true;
}

/// <summary>The versions <see cref="IWindow.ShowMergeEditorAsync"/> merges (since API 1.8.0).</summary>
/// <param name="Path">The file's full path: the tab's name, the language its text is colored in, and the encoding the editor's status bar shows. The file doesn't have to exist.</param>
/// <param name="Current">The user's version. The merged text has its line endings.</param>
/// <param name="Incoming">The other version: the server's, another branch's.</param>
public sealed record MergeEditorOptions(string Path, string Current, string Incoming)
{
    /// <summary>The version both come from; empty when they have none (a file added on both sides), and then every difference is a conflict.</summary>
    public string Base { get; init; } = string.Empty;

    /// <summary>What the current version is, after "Current: " in its header (<c>your version</c>, a branch); null for "Current" alone.</summary>
    public string? CurrentName { get; init; }

    /// <summary>What the incoming version is, after "Incoming: " in its header (<c>changeset 57</c>, a branch); null for "Incoming" alone.</summary>
    public string? IncomingName { get; init; }
}
