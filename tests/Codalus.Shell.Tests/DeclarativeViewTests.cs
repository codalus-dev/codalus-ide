using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Codalus.Plugins.Protocol;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>
/// Declarative views and custom editors (plugin API 1.0, M22a) with samples/plugins/TodoBoard: a <c>*.todos.json</c>
/// file opens in the plugin's board, its events reach the plugin, its new text saves, and its tool window follows.
/// </summary>
public sealed class DeclarativeViewTests
{
    [AvaloniaFact]
    public void A_row_with_a_text_box_gives_it_the_width_the_rest_leave()
    {
        // A path with a Browse… button beside it (plugin API 1.6.0): a wrapping row left the text box as narrow as its text.
        var view = new Controls.DeclarativeView
        {
            Root = new ViewNodeDto("stack")
            {
                Orientation = "horizontal",
                Children = [new ViewNodeDto("textbox") { Id = "folder", Value = "$/" }, new ViewNodeDto("button") { Id = "browse", Text = "Browse…" }],
            },
        };
        var window = new Window { Width = 500, Height = 200, Content = view };
        window.Show();
        try
        {
            window.UpdateLayout();
            var box = view.GetVisualDescendants().OfType<TextBox>().Single();
            var button = view.GetVisualDescendants().OfType<Button>().Single();
            Assert.True(box.Bounds.Width > 300, $"The text box is {box.Bounds.Width} wide.");
            Assert.True(box.TranslatePoint(new Point(box.Bounds.Width, 0), view)!.Value.X <= button.TranslatePoint(default, view)!.Value.X);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("table", "never")]
    [InlineData("table", "afterRelease")]
    [InlineData("table", "beforeRelease")]
    [InlineData("tree", "never")]
    [InlineData("tree", "afterRelease")]
    [InlineData("tree", "beforeRelease")]
    public void Right_clicking_a_row_that_isnt_selected_selects_it_and_opens_its_menu_while_the_plugin_draws_the_view_again(string kind, string redrawn)
    {
        // A plugin that answers a row's select with SetView (the Todo Board): the view is built again, its table or tree
        // replaced, while the right-click that selected the row is still opening the row's menu. The first right-click
        // showed no menu; only a second one, on the row already selected, did.
        var view = new Controls.DeclarativeView { Root = Board(kind, -1) };
        ContextMenu? opened = null;
        var asked = new List<int>();
        view.RowMenu = (_, rows) =>
        {
            asked.Add(rows[0]);
            opened = new ContextMenu { Items = { new Avalonia.Controls.MenuItem { Header = "Mark Done" } } };
            return opened;
        };
        view.Raised += (_, eventKind, _, row) =>
        {
            if (eventKind == "select" && row is { } selected && redrawn != "never")
            {
                // The plugin's answer comes back through the plugin host, so after the event, on the UI thread.
                Avalonia.Threading.Dispatcher.UIThread.Post(() => view.Root = Board(kind, selected));
            }
        };

        var window = new Window { Width = 400, Height = 300, Content = view };
        window.Show();
        try
        {
            window.UpdateLayout();
            Control Row(int index) => kind == "table"
                ? view.GetVisualDescendants().OfType<ListBox>().Single().ContainerFromIndex(index)!
                : view.GetVisualDescendants().OfType<TreeViewItem>().ElementAt(index);
            var row = Row(1);
            var at = row.TranslatePoint(new Point(20, row.Bounds.Height / 2), window)!.Value;
            Row(0).Focus(); // the keyboard was on another row

            window.MouseDown(at, MouseButton.Right);
            if (redrawn == "beforeRelease")
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            window.MouseUp(at, MouseButton.Right);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Contains(redrawn == "never" ? "Nothing selected" : "Selected 1", string.Join(" | ", view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)), StringComparison.Ordinal);
            Assert.Equal([1], asked);
            Assert.NotNull(opened);
            Assert.True(opened.IsOpen, "The row's menu closed when the view was drawn again.");

            // Closed (Escape), the focus is on its row, in the view drawn again: Down and Shift+F10 go on from there.
            opened.Close();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(Row(1).IsFocused, $"The row hasn't the focus back: {window.FocusManager?.GetFocusedElement()}");

            // From the keyboard (Shift+F10, the Menu key) the selected row's menu opens under that row, not under the rows
            // a tree item holds.
            var selected = Row(1);
            var request = new ContextRequestedEventArgs();
            (kind == "table" ? (Control)view.GetVisualDescendants().OfType<ListBox>().Single() : view.GetVisualDescendants().OfType<TreeView>().Single()).RaiseEvent(request);
            Assert.True(request.Handled);
            Assert.Equal([1, 1], asked);
            Assert.True(opened.IsOpen);
            Assert.Equal(Avalonia.Controls.PlacementMode.BottomEdgeAlignedLeft, opened.Placement);
            Assert.Equal(selected.TranslatePoint(default, view)!.Value.Y, opened.PlacementRect!.Value.Y, precision: 1);
            Assert.InRange(opened.PlacementRect!.Value.Height, 1, selected.Bounds.Height);
            opened.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_custom_editor_shows_the_plugins_view_and_saves_its_text()
    {
        await using var f = ShellFixture.Create(builtInPlugins: Path.Combine(ShellFixture.RepoRoot, "samples", "plugins", "TodoBoard", "bin", ShellFixture.Configuration, "net10.0"));
        var file = Path.Combine(f.UserData, "chores.todos.json");
        File.WriteAllText(file, """[ { "title": "Water the plants", "done": false }, { "title": "Buy milk", "done": true } ]""");

        // The file opens in the board, not the text editor.
        Assert.Null(await f.Shell.OpenFileAsync(file));
        await ShellFixture.PumpUntil(() => f.Shell.Layout.ActiveDocument is CustomEditorDocument, seconds: 60);
        var document = (CustomEditorDocument)f.Shell.Layout.ActiveDocument!;
        Assert.Equal("Todo Board", document.Editor.DisplayName);
        await ShellFixture.PumpUntil(() => f.Shell.Plugins.GetView(document.ViewId) is not null, seconds: 60);

        // Rendered with the shell's controls: the table has the file's two items.
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<Controls.DeclarativeView>().Any(v => v.Root is not null));
        var list = f.Window.GetVisualDescendants().OfType<ListBox>().First(l => Avalonia.Automation.AutomationProperties.GetName(l) == "items");
        Assert.Equal(2, list.ItemCount);

        // Selecting the first item and checking it: the plugin gives the file's new text, and the document is modified.
        list.SelectedIndex = 0;
        await ShellFixture.PumpUntil(() => Text(f, document.ViewId).Contains("Done: Water the plants", StringComparison.Ordinal));
        await f.Shell.Plugins.SendViewEventAsync(new ViewEventParams(document.ViewId, "done", "change", "true", null), CancellationToken.None);
        await ShellFixture.PumpUntil(() => document.IsModified);
        // The plugin sends the file's text (which marks the document modified) before it draws the view again, so the
        // view's count comes a moment later.
        await ShellFixture.PumpUntil(() => Text(f, document.ViewId).Contains("2 of 2 done", StringComparison.Ordinal));

        // A new item from the text box.
        await f.Shell.Plugins.SendViewEventAsync(new ViewEventParams(document.ViewId, "new", "change", "Call the vet", null), CancellationToken.None);
        await ShellFixture.PumpUntil(() => Text(f, document.ViewId).Contains("2 of 3 done", StringComparison.Ordinal));
        await ShellFixture.PumpUntil(() => document.PendingText?.Contains("Call the vet", StringComparison.Ordinal) == true);

        // Saved: the file has the plugin's text.
        await f.Shell.SaveActiveDocumentAsync();
        Assert.False(document.IsModified);
        var saved = File.ReadAllText(file);
        Assert.Contains("\"Call the vet\"", saved, StringComparison.Ordinal);
        Assert.Contains("\"done\": true", saved, StringComparison.Ordinal);

        // The plugin's tool window (kind "view") lists the open board.
        Assert.Contains("chores.todos.json", Text(f, "todoboard.summary"), StringComparison.Ordinal);

        // Reopen With Text Editor: the same file as text; the board's view goes.
        await f.RunAsync(ShellHost.ReopenWithTextEditorCommand);
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Model.Path == file);
        await ShellFixture.PumpUntil(() => f.Shell.Plugins.GetView(document.ViewId) is null);
        await ShellFixture.PumpUntil(() => !Text(f, "todoboard.summary").Contains("chores.todos.json", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task A_double_click_opens_one_custom_editor_that_closing_its_tab_closes()
    {
        await using var f = ShellFixture.Create(builtInPlugins: Path.Combine(ShellFixture.RepoRoot, "samples", "plugins", "TodoBoard", "bin", ShellFixture.Configuration, "net10.0"));
        var file = Path.Combine(f.UserData, "week.todos.json");
        File.WriteAllText(file, """[ { "title": "A", "done": false }, { "title": "B", "done": true }, { "title": "C", "done": false } ]""");

        // A double click in Solution Explorer: the first click's preview is still opening (its text being read, its plugin
        // filling the view) when the second asks for the permanent tab. The plugin gets one board, not one it's never
        // told is closed (Todo Summary listed the file twice).
        var preview = f.Shell.OpenFileAsync(file, preview: true);
        var permanent = f.Shell.OpenFileAsync(file);
        Assert.Null(await preview);
        Assert.Null(await permanent);
        var document = Assert.Single(f.Shell.Layout.Documents.OfType<CustomEditorDocument>());
        Assert.False(document.IsPreview);
        await ShellFixture.PumpUntil(() => f.Shell.Plugins.GetView(document.ViewId) is not null, seconds: 60);
        await ShellFixture.PumpUntil(() => Text(f, "todoboard.summary").Contains("week.todos.json", StringComparison.Ordinal), seconds: 30);
        ShellFixture.Pump(); // a second board would have come with the first
        Assert.Equal(1, Boards(f));

        // Enter on it again (or another click): the same tab, still one board.
        Assert.Null(await f.Shell.OpenFileAsync(file));
        Assert.Same(document, Assert.Single(f.Shell.Layout.Documents.OfType<CustomEditorDocument>()));
        ShellFixture.Pump();
        Assert.Equal(1, Boards(f));

        // Closing the tab closes the board: the summary has none left.
        f.Shell.Layout.CloseDocument(document);
        await ShellFixture.PumpUntil(() => Boards(f) == 0, seconds: 30);
        Assert.Null(f.Shell.Plugins.GetView(document.ViewId));

        static int Boards(ShellFixture f) =>
            Text(f, "todoboard.summary").Split(" | ").Count(t => t == "week.todos.json");
    }

    [AvaloniaFact]
    public async Task A_plugin_views_rows_have_the_plugins_menu_on_one_row_or_several()
    {
        await using var f = ShellFixture.Create(builtInPlugins: Path.Combine(ShellFixture.RepoRoot, "samples", "plugins", "TodoBoard", "bin", ShellFixture.Configuration, "net10.0"));
        var file = Path.Combine(f.UserData, "chores.todos.json");
        File.WriteAllText(file, """[ { "title": "Water the plants", "done": false }, { "title": "Buy milk", "done": true }, { "title": "Call the vet", "done": false } ]""");
        Assert.Null(await f.Shell.OpenFileAsync(file));
        await ShellFixture.PumpUntil(() => f.Shell.Layout.ActiveDocument is CustomEditorDocument, seconds: 60);
        var document = (CustomEditorDocument)f.Shell.Layout.ActiveDocument!;
        await ShellFixture.PumpUntil(() => f.Shell.Plugins.GetView(document.ViewId) is not null, seconds: 60);

        // The table's row ids and contexts reach the shell; when-clauses see the custom editor's view type, the table and
        // the row's context: an open item can be marked done, a done one not done, and both removed.
        var rows = ShellHost.PluginViewRows(f.Shell.Plugins.GetView(document.ViewId), "items", [0, 2]);
        Assert.NotNull(rows);
        Assert.Equal(["0", "2"], rows.Value.Ids);
        Assert.Equal("open", rows.Value.Context);
        Assert.Equal(["todoboard.markDone", "todoboard.remove"], Commands(f.Shell.PluginViewRowMenuItems("todoboard.board", document.ViewId, "items", [0])));
        Assert.Equal(["todoboard.markOpen", "todoboard.remove"], Commands(f.Shell.PluginViewRowMenuItems("todoboard.board", document.ViewId, "items", [1])));
        Assert.Empty(f.Shell.PluginViewRowMenuItems("todoboard.summary", document.ViewId, "items", [0])); // another view
        Assert.Empty(f.Shell.PluginViewRowMenuItems("todoboard.board", document.ViewId, "items", [3])); // no such row
        Assert.Null(ShellHost.PluginViewRows(f.Shell.Plugins.GetView(document.ViewId), "boards", [0])); // no such table

        // Two rows selected (the table is multi-select), then right-clicking one of them keeps both and opens the menu.
        await ShellFixture.PumpUntil(() => Items(f)?.ContainerFromIndex(2) is not null);
        var list = Items(f)!;
        Assert.Equal(SelectionMode.Multiple, list.SelectionMode);
        list.Selection.Select(0);
        list.Selection.Select(2);
        var request = new ContextRequestedEventArgs();
        list.ContainerFromIndex(2)!.RaiseEvent(request);
        Assert.True(request.Handled);
        Assert.Equal([0, 2], list.Selection.SelectedIndexes.Order());

        // Its Mark Done marks both: the command gets the view, the table and both rows' ids.
        var args = ShellHost.PluginViewRowArguments(document.ViewId, "items", ["2", "0"]);
        Assert.Equal([document.ViewId, "items"], args[..2].Select(a => a.GetString()));
        Assert.Equal(["2", "0"], args[2].EnumerateArray().Select(a => a.GetString()));
        var menu = f.Shell.PluginViewRowMenu("todoboard.board", document.ViewId, "items", [2, 0]);
        Assert.NotNull(menu);
        var markDone = menu.Items.OfType<Avalonia.Controls.MenuItem>().Single(i => Avalonia.Automation.AutomationProperties.GetName(i)?.Contains("Mark Done", StringComparison.Ordinal) == true);
        markDone.Command!.Execute(null);
        await ShellFixture.PumpUntil(() => Text(f, document.ViewId).Contains("3 of 3 done", StringComparison.Ordinal), seconds: 30);
        Assert.True(document.IsModified);

        // The selection the plugin keeps comes back with the view: both rows are still selected.
        await ShellFixture.PumpUntil(() => Items(f)?.Selection.SelectedIndexes.Count == 2);
    }

    [AvaloniaFact]
    public async Task A_plugin_view_has_trees_menu_buttons_links_and_text_areas()
    {
        await using var f = ShellFixture.Create(builtInPlugins: Path.Combine(ShellFixture.RepoRoot, "samples", "plugins", "TodoBoard", "bin", ShellFixture.Configuration, "net10.0"));
        var file = Path.Combine(f.UserData, "chores.todos.json");
        File.WriteAllText(file, """[ { "title": "Water the plants", "done": false }, { "title": "Buy milk", "done": true } ]""");
        Assert.Null(await f.Shell.OpenFileAsync(file));
        await ShellFixture.PumpUntil(() => f.Shell.Layout.ActiveDocument is CustomEditorDocument, seconds: 60);
        var document = (CustomEditorDocument)f.Shell.Layout.ActiveDocument!;
        await ShellFixture.PumpUntil(() => f.Shell.Plugins.GetView(document.ViewId) is not null, seconds: 60);

        // The board: a menu button whose entries raise their clicks, a link, and a text area.
        await ShellFixture.PumpUntil(() => Find<DropDownButton>(f, "actions") is not null);
        var actions = Find<DropDownButton>(f, "actions")!;
        var entries = ((MenuFlyout)actions.Flyout!).Items.OfType<Avalonia.Controls.MenuItem>().ToList();
        Assert.Equal(["Mark All Done", "Remove Done Items"], entries.Select(e => e.Header?.ToString()));
        Assert.Contains("link", Find<Button>(f, "clearDone")!.Classes);
        var area = Find<TextBox>(f, "bulk:0")!;
        Assert.True(area.AcceptsReturn);

        // Ctrl+Enter in the text area submits its lines: the plugin adds an item per line.
        area.Text = "Call the vet\nPay the rent";
        area.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.Control });
        await ShellFixture.PumpUntil(() => Text(f, document.ViewId).Contains("1 of 4 done", StringComparison.Ordinal), seconds: 30);

        // Mark All Done from the menu button.
        await ShellFixture.PumpUntil(() => Find<DropDownButton>(f, "actions") is not null);
        ((MenuFlyout)Find<DropDownButton>(f, "actions")!.Flyout!).Items.OfType<Avalonia.Controls.MenuItem>().First().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.MenuItem.ClickEvent));
        await ShellFixture.PumpUntil(() => Text(f, document.ViewId).Contains("4 of 4 done", StringComparison.Ordinal), seconds: 30);

        // The summary is a tree: the board with its file's icon and description, its items under it.
        f.Shell.Layout.ShowToolWindow("todoboard.summary");
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<TreeView>().Any(t => Avalonia.Automation.AutomationProperties.GetName(t) == "boards"), seconds: 30);
        var tree = f.Window.GetVisualDescendants().OfType<TreeView>().First(t => Avalonia.Automation.AutomationProperties.GetName(t) == "boards");
        Assert.Equal(SelectionMode.Multiple, tree.SelectionMode);
        var board = Assert.Single(tree.Items.OfType<TreeViewItem>());
        Assert.True(board.IsExpanded);
        Assert.Equal(4, board.Items.Count);
        Assert.Equal(Controls.FileIcons.ForFile("chores.todos.json"), ((StackPanel)board.Header!).Children.OfType<Controls.Icon>().Single().Kind);
        Assert.Equal("check", Controls.DeclarativeView.IconKind("check"));

        // Its rows are the tree's items in pre-order: the board, then its items; an item's menu marks it.
        var rows = ShellHost.PluginViewRows(f.Shell.Plugins.GetView("todoboard.summary"), "boards", [1, 2]);
        Assert.NotNull(rows);
        Assert.Equal([$"{document.ViewId}#0", $"{document.ViewId}#1"], rows.Value.Ids);
        Assert.Equal("done", rows.Value.Context);
        Assert.Empty(f.Shell.PluginViewRowMenuItems("todoboard.summary", "todoboard.summary", "boards", [0])); // the board itself
        Assert.Equal(["todoboard.markOpen"], Commands(f.Shell.PluginViewRowMenuItems("todoboard.summary", "todoboard.summary", "boards", [1])));

        // Right-clicking an item selects it and opens its menu; Mark Not Done goes to the board's file.
        var item = (TreeViewItem)board.Items[0]!;
        await ShellFixture.PumpUntil(() => item.IsVisible);
        var request = new ContextRequestedEventArgs();
        item.RaiseEvent(request);
        Assert.True(request.Handled);
        Assert.Contains(item, tree.SelectedItems.OfType<TreeViewItem>());
        var menu = f.Shell.PluginViewRowMenu("todoboard.summary", "todoboard.summary", "boards", [1]);
        menu!.Items.OfType<Avalonia.Controls.MenuItem>().Single().Command!.Execute(null);
        await ShellFixture.PumpUntil(() => Text(f, document.ViewId).Contains("3 of 4 done", StringComparison.Ordinal), seconds: 30);
    }

    [AvaloniaTheory]
    [InlineData("table")]
    [InlineData("tree")]
    public void A_table_or_tree_keeps_the_keyboard_focus_while_the_plugin_draws_the_view_again(string kind)
    {
        // The plugin answers each select with a new view: the table or tree that had the focus is replaced, and the focus
        // went with it, so the next Down went nowhere (nor Shift+F10 to the row's menu).
        var view = new Controls.DeclarativeView { Root = Board(kind, 0) };
        var opened = new List<int?>();
        view.Raised += (_, eventKind, _, row) =>
        {
            if (eventKind == "activate")
            {
                opened.Add(row);
            }

            if (eventKind == "select" && row is { } selected)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => view.Root = Board(kind, selected));
            }
        };

        var window = new Window { Width = 400, Height = 300, Content = view };
        window.Show();
        try
        {
            window.UpdateLayout();
            Control Row(int index) => kind == "table"
                ? view.GetVisualDescendants().OfType<ListBox>().Single().ContainerFromIndex(index)!
                : view.GetVisualDescendants().OfType<TreeViewItem>().ElementAt(index);
            Row(0).Focus(NavigationMethod.Tab);
            for (var expected = 1; expected <= 2; expected++)
            {
                window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Contains($"Selected {expected}", string.Join(" | ", view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)), StringComparison.Ordinal);
                Assert.True(Row(expected).IsFocused, $"Row {expected} of the view drawn again hasn't the focus: {window.FocusManager?.GetFocusedElement()} attached={(window.FocusManager?.GetFocusedElement() as Visual)?.IsAttachedToVisualTree()}");
            }

            // Enter opens the row, as a double-click does (the list took the key for its own selection).
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal([2], opened);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A table or a tree of three rows, A to C, and a line saying which is selected: what a plugin draws again on select.</summary>
    private static ViewNodeDto Board(string kind, int selected) => new("stack")
    {
        Children =
        [
            kind == "table"
                ? new ViewNodeDto("table") { Id = "items", Columns = ["Title"], Rows = [["A"], ["B"], ["C"]], Value = selected >= 0 ? selected.ToString(System.Globalization.CultureInfo.InvariantCulture) : null }
                : new ViewNodeDto("tree") { Id = "items", Value = selected >= 0 ? "item" + selected : null, Children = [.. Enumerable.Range(0, 3).Select(i => new ViewNodeDto("item") { Id = "item" + i, Text = ((char)('A' + i)).ToString(System.Globalization.CultureInfo.InvariantCulture) })] },
            new ViewNodeDto("text") { Text = selected >= 0 ? $"Selected {selected}" : "Nothing selected" },
        ],
    };

    private static T? Find<T>(ShellFixture f, string id)
        where T : Control =>
        f.Window.GetVisualDescendants().OfType<T>().FirstOrDefault(c => Avalonia.Automation.AutomationProperties.GetAutomationId(c) == id);

    private static ListBox? Items(ShellFixture f) =>
        f.Window.GetVisualDescendants().OfType<ListBox>().FirstOrDefault(l => Avalonia.Automation.AutomationProperties.GetName(l) == "items");

    private static string[] Commands(IReadOnlyList<Codalus.Workbench.Menus.MenuItem> items) => [.. items.Select(i => i.Command)];

    /// <summary>A view's texts, its table cells included, in one string.</summary>
    private static string Text(ShellFixture f, string viewId)
    {
        static IEnumerable<string> Walk(ViewNodeDto? node) => node is null ? [] :
            new[] { node.Text, node.Value }.Where(t => t is not null).Select(t => t!)
                .Concat((node.Rows ?? []).SelectMany(r => r))
                .Concat((node.Children ?? []).SelectMany(Walk));
        return string.Join(" | ", Walk(f.Shell.Plugins.GetView(viewId)));
    }
}
