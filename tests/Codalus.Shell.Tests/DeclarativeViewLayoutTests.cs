using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Codalus.Plugins.Protocol;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>
/// Plugin API 1.7.0's elements in declarative views: tree items that load their children when expanded and keep the user's
/// expansion across updates, a view that fills its window (a split of two panes, a tree or table that scrolls on its own),
/// a progress bar, sections, icon buttons and tiles, tables with resizable columns and row icons, and view documents
/// (samples/plugins/TodoBoard's Browse Boards).
/// </summary>
public sealed class DeclarativeViewLayoutTests
{
    [AvaloniaFact]
    public void A_tree_item_with_children_to_come_asks_for_them_when_expanded()
    {
        var raised = new List<(string Id, string Kind, string? Value)>();
        var view = new Controls.DeclarativeView();
        view.Raised += (id, kind, value, _) => raised.Add((id, kind, value));
        view.Root = Tree(Item("$/Contoso", lazy: true), Item("$/Fabrikam", lazy: true));
        var window = Show(view);
        try
        {
            // Collapsed, with an expander (a placeholder child that isn't a row).
            var contoso = Items(view).First();
            Assert.False(contoso.IsExpanded);
            Assert.Single(contoso.Items);

            // Expanding it raises expand with its id; the plugin then sets the view with its children.
            contoso.IsExpanded = true;
            Assert.Contains(("folders", "expand", "$/Contoso"), raised);
            view.Root = Tree(Item("$/Contoso", lazy: true, Item("$/Contoso/Main")), Item("$/Fabrikam", lazy: true));
            window.UpdateLayout();
            contoso = Items(view).First();
            Assert.True(contoso.IsExpanded); // the user's expansion survives the update
            Assert.Equal("$/Contoso/Main", Avalonia.Automation.AutomationProperties.GetName((TreeViewItem)contoso.Items[0]!));

            // Collapsing raises collapse, and the next update keeps it collapsed.
            contoso.IsExpanded = false;
            Assert.Contains(("folders", "collapse", "$/Contoso"), raised);
            view.Root = Tree(Item("$/Contoso", lazy: true, Item("$/Contoso/Main")), Item("$/Fabrikam", lazy: true));
            Assert.False(Items(view).First().IsExpanded);

            // A plugin that changes an item's Expanded itself has the last word.
            view.Root = Tree(Item("$/Contoso", lazy: true, Item("$/Contoso/Main")) with { Expanded = true }, Item("$/Fabrikam", lazy: true));
            Assert.True(Items(view).First().IsExpanded);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_lazy_items_placeholder_isnt_a_row()
    {
        // Rows are the items in pre-order, as the row menus count them: the placeholder under a lazy item isn't one.
        var root = Tree(Item("$/Contoso", lazy: true), Item("$/Fabrikam", lazy: true));
        var rows = ShellHost.PluginViewRows(root, "folders", [1]);
        Assert.Equal(["$/Fabrikam"], rows!.Value.Ids);

        var selected = new List<string?>();
        var view = new Controls.DeclarativeView { Root = root };
        view.Raised += (_, kind, value, _) =>
        {
            if (kind == "select")
            {
                selected.Add(value);
            }
        };
        var window = Show(view);
        try
        {
            var tree = view.GetVisualDescendants().OfType<TreeView>().Single();
            tree.SelectedItems.Add(Items(view).Last());
            Assert.Equal(["$/Fabrikam"], selected);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_view_with_a_split_fills_its_window_and_each_pane_scrolls_on_its_own()
    {
        var many = Enumerable.Range(0, 200).Select(i => Item($"$/Contoso/Folder{i}")).ToArray();
        var view = new Controls.DeclarativeView
        {
            Root = new ViewNodeDto("stack")
            {
                Children =
                [
                    new ViewNodeDto("toolbar")
                    {
                        Children =
                        [
                            new ViewNodeDto("button") { Id = "refresh", Text = "Refresh", Icon = "refresh", Style = "icon" },
                            new ViewNodeDto("separator"),
                            new ViewNodeDto("button") { Id = "getLatest", Text = "Get Latest Version", Icon = "download", Style = "icon" },
                        ],
                    },
                    new ViewNodeDto("split")
                    {
                        Id = "panes",
                        Fill = true,
                        Size = 180,
                        Children =
                        [
                            new ViewNodeDto("stack") { Children = [new ViewNodeDto("text") { Text = "Folders" }, Tree(many) with { Fill = true }] },
                            new ViewNodeDto("stack")
                            {
                                Children =
                                [
                                    new ViewNodeDto("text") { Text = "Local Path: not mapped" },
                                    new ViewNodeDto("table")
                                    {
                                        Id = "items",
                                        Fill = true,
                                        Columns = ["Name", "Latest"],
                                        Rows = [["Main", "Yes"], ["Dev", "Not downloaded"]],
                                        RowIcons = ["folder", "folder"],
                                        ColumnWidths = [0, 120],
                                    },
                                ],
                            },
                        ],
                    },
                ],
            },
        };
        var window = Show(view, height: 500);
        try
        {
            // No scroll viewer around the whole view: the tree takes the pane's height and scrolls itself.
            Assert.True(Controls.DeclarativeView.Fills(view.Root!));
            Assert.DoesNotContain(view.GetVisualAncestors().OfType<ScrollViewer>(), _ => true);
            var tree = view.GetVisualDescendants().OfType<TreeView>().Single();
            Assert.InRange(tree.Bounds.Height, 300, 500);
            Assert.True(tree.GetVisualDescendants().OfType<ScrollViewer>().Single().Extent.Height > tree.Bounds.Height);

            // The first pane starts at the width asked for, with the splitter after it.
            var split = view.GetVisualDescendants().OfType<Grid>().First(g => g.Children.OfType<GridSplitter>().Any());
            Assert.Equal(180, split.ColumnDefinitions[0].Width.Value);

            // The table's columns resize from its header, and its rows have their icons.
            var header = view.GetVisualDescendants().OfType<Controls.TableHeader>().Single();
            Assert.Equal(2, header.Columns.Count);
            Assert.True(double.IsNaN(header.Columns[0].Width));
            Assert.Equal(120, header.Columns[1].Width);
            var list = view.GetVisualDescendants().OfType<ListBox>().Single();
            Assert.Equal(2, list.ItemCount);
            Assert.Equal(2, list.GetVisualDescendants().OfType<Controls.Icon>().Count(i => i.Kind == "folder"));
            Assert.Contains("rows", list.Classes); // the IDE's own column tables' rows
            Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(list.Background).Color); // no box of another color in the pane

            // The icon button shows its icon, its text a tooltip.
            var refresh = view.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "refresh");
            Assert.IsType<Controls.Icon>(refresh.Content);
            Assert.Equal("Refresh", ToolTip.GetTip(refresh));

            // A toolbar's separator is a vertical line between its buttons.
            var line = view.GetVisualDescendants().OfType<WrapPanel>().First().Children[1];
            Assert.True(line is Border { Width: 1 } && line.Bounds.Height > 1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_tree_keeps_where_it_was_scrolled_when_the_view_is_set_again()
    {
        var many = Enumerable.Range(0, 200).Select(i => Item($"$/Contoso/Folder{i}")).ToArray();
        var view = new Controls.DeclarativeView { Root = Tree(many) with { Fill = true } };
        var window = Show(view, height: 300);
        try
        {
            var viewer = view.GetVisualDescendants().OfType<TreeView>().Single().GetVisualDescendants().OfType<ScrollViewer>().Single();
            viewer.Offset = new Vector(0, 400);
            window.UpdateLayout();

            view.Root = Tree(many) with { Fill = true };
            window.UpdateLayout();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var again = view.GetVisualDescendants().OfType<TreeView>().Single().GetVisualDescendants().OfType<ScrollViewer>().Single();
            Assert.NotSame(viewer, again);
            Assert.Equal(400, again.Offset.Y);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Progress_sections_and_tiles()
    {
        var raised = new List<(string Id, string Kind)>();
        var view = new Controls.DeclarativeView
        {
            Root = new ViewNodeDto("stack")
            {
                Children =
                [
                    new ViewNodeDto("progress") { Text = "Reading $/Contoso…" },
                    new ViewNodeDto("progress") { Percent = 40 },
                    new ViewNodeDto("section")
                    {
                        Id = "project",
                        Text = "Project",
                        Children =
                        [
                            new ViewNodeDto("button") { Id = "pendingChanges", Text = "Pending Changes", Icon = "branch", Style = "tile" },
                            new ViewNodeDto("button") { Id = "explorer", Text = "Source Control Explorer", Icon = "repository", Style = "tile" },
                        ],
                    },
                    new ViewNodeDto("section") { Id = "solutions", Text = "Solutions", Expanded = false, Children = [new ViewNodeDto("text") { Text = "App.slnx" }] },
                ],
            },
        };
        view.Raised += (id, kind, _, _) => raised.Add((id, kind));
        var window = Show(view);
        try
        {
            var bars = view.GetVisualDescendants().OfType<ProgressBar>().ToList();
            Assert.True(bars[0].IsIndeterminate);
            Assert.False(bars[1].IsIndeterminate);
            Assert.Equal(40, bars[1].Value);
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Reading $/Contoso…");

            var sections = view.GetVisualDescendants().OfType<Expander>().ToList();
            Assert.True(sections[0].IsExpanded);
            Assert.False(sections[1].IsExpanded);
            sections[1].IsExpanded = true;
            Assert.Contains(("solutions", "expand"), raised);

            // The section stays open when the view is set again with the same value.
            view.Root = view.Root! with { };
            window.UpdateLayout();
            Assert.True(view.GetVisualDescendants().OfType<Expander>().Last().IsExpanded);

            var tile = view.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "pendingChanges");
            Assert.Contains("tile", tile.Classes);
            Assert.Equal("branch", tile.GetVisualDescendants().OfType<Controls.Icon>().Single().Kind);
            Assert.Equal("Pending Changes", Avalonia.Automation.AutomationProperties.GetName(tile));

            // A text too long for the tile wraps beside its icon, within the tile.
            var explorer = view.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "explorer");
            var label = explorer.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Source Control Explorer");
            Assert.Equal(150, explorer.Bounds.Width);
            Assert.True(label.Bounds.Right <= explorer.Bounds.Width, $"{label.Bounds} in {explorer.Bounds}");
            Assert.True(label.Bounds.Height > label.FontSize * 1.5, "one line: cut off");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// #809: a section is drawn as the IDE's own groups (the Toolbox's, the classic IDE's Team Explorer sections), not as
    /// Fluent's Expander: no box and no content area of its own color (grey in High Contrast), a slim header in the theme's
    /// text with its chevron, right while closed and down while open, in every theme.
    /// </summary>
    [AvaloniaFact]
    public void A_section_is_drawn_as_the_ides_own_groups_in_every_theme()
    {
        var view = new Controls.DeclarativeView
        {
            Root = new ViewNodeDto("stack")
            {
                Children =
                [
                    new ViewNodeDto("section") { Id = "project", Text = "Project", Children = [new ViewNodeDto("text") { Text = "Contoso" }] },
                    new ViewNodeDto("section") { Id = "solutions", Text = "Solutions", Expanded = false, Children = [new ViewNodeDto("text") { Text = "App.slnx" }] },
                ],
            },
        };
        var window = Show(view);
        try
        {
            foreach (var (id, theme) in Theming.ThemeService.Themes)
            {
                window.RequestedThemeVariant = theme;
                window.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var sections = view.GetVisualDescendants().OfType<Expander>().ToList();
                Assert.Equal(2, sections.Count);
                Assert.True(window.TryFindResource("Shell.Foreground", theme, out var foreground), id);
                foreach (var section in sections)
                {
                    var parts = section.GetVisualDescendants().OfType<Control>().Where(c => c.TemplatedParent == section).ToList();
                    Assert.DoesNotContain(parts.OfType<Border>(), b => b.Background is ISolidColorBrush { Color.A: > 0 });
                    Assert.DoesNotContain(parts.OfType<ContentPresenter>(), p => p.Background is ISolidColorBrush { Color.A: > 0 } || p.BorderThickness != default);

                    var header = parts.OfType<ToggleButton>().Single();
                    Assert.Equal(((ISolidColorBrush)foreground!).Color, Assert.IsAssignableFrom<ISolidColorBrush>(header.Foreground).Color);
                    Assert.True(header.Bounds.Height <= 28, $"{id}: the header is {header.Bounds.Height} px tall");
                    Assert.Same(window.FindResource("Shell.FocusRing"), header.FocusAdorner); // the IDE's focus edge from the keyboard
                    var chevron = header.GetVisualDescendants().OfType<Controls.Icon>().Single();
                    Assert.Equal(section.IsExpanded ? "chevron-down" : "chevron-right", chevron.Kind);
                }

                // The content starts under the title, beside the chevron, not at the edge of the view.
                var title = sections[0].GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Project");
                var text = sections[0].GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Contoso");
                Assert.Equal(title.TranslatePoint(default, view)!.Value.X, text.TranslatePoint(default, view)!.Value.X, 0);
            }
        }
        finally
        {
            window.RequestedThemeVariant = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_plugins_view_document_opens_in_a_tab_and_tells_the_plugin_when_it_closes()
    {
        await using var f = ShellFixture.Create(builtInPlugins: Path.Combine(ShellFixture.RepoRoot, "samples", "plugins", "TodoBoard", "bin", ShellFixture.Configuration, "net10.0"));
        var file = Path.Combine(f.UserData, "chores.todos.json");
        File.WriteAllText(file, """[ { "title": "Water the plants", "done": false }, { "title": "Buy milk", "done": true } ]""");
        Assert.Null(await f.Shell.OpenFileAsync(file));
        await ShellFixture.PumpUntil(() => f.Shell.Layout.ActiveDocument is CustomEditorDocument, seconds: 60);
        var board = ((CustomEditorDocument)f.Shell.Layout.ActiveDocument!).ViewId;

        // Browse Boards opens the plugin's view in a document tab, with its title and icon.
        await f.Shell.Workbench.Commands.ExecuteAsync("todoboard.browse", TestContext.Current.CancellationToken);
        await ShellFixture.PumpUntil(() => f.Shell.Layout.ActiveDocument is PluginViewDocument, seconds: 60);
        var document = (PluginViewDocument)f.Shell.Layout.ActiveDocument!;
        Assert.Equal("todoboard.browser", document.ViewId);
        Assert.Equal("Browse Boards", document.Title);
        Assert.Equal("task-list", document.TabIcon);
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<TreeView>().Any(t => Avalonia.Automation.AutomationProperties.GetName(t) == "boards"), seconds: 30);

        // The board's items load when it's expanded.
        var item = f.Window.GetVisualDescendants().OfType<TreeView>().First(t => Avalonia.Automation.AutomationProperties.GetName(t) == "boards").Items.OfType<TreeViewItem>().Single();
        Assert.False(item.IsExpanded);
        item.IsExpanded = true;
        await ShellFixture.PumpUntil(() => Rows(f).Contains($"{board}#1"), seconds: 30);

        // Opening it again brings the same tab to the front.
        await f.Shell.Workbench.Commands.ExecuteAsync("todoboard.browse", TestContext.Current.CancellationToken);
        Assert.Single(f.Shell.Layout.Documents.OfType<PluginViewDocument>());

        // Closed by the user: the plugin hears it and stops drawing it (a new board doesn't reach it).
        f.Shell.Layout.CloseDocument(document);
        await ShellFixture.PumpUntil(() => !f.Shell.Layout.Documents.OfType<PluginViewDocument>().Any());
        var before = f.Shell.Plugins.GetView("todoboard.browser");
        await f.Shell.Plugins.SendViewEventAsync(new ViewEventParams(board, "new", "change", "Call the vet", null), CancellationToken.None);
        await ShellFixture.PumpUntil(() => f.Shell.Plugins.GetView("todoboard.summary") is { } summary && Texts(summary).Contains("0/3", StringComparison.Ordinal) == false && Texts(summary).Contains("1/3 done", StringComparison.Ordinal), seconds: 30);
        Assert.Same(before, f.Shell.Plugins.GetView("todoboard.browser"));
    }

    private static string Rows(ShellFixture f)
    {
        static IEnumerable<string> Ids(ViewNodeDto node) => new[] { node.Id ?? string.Empty }.Concat((node.Children ?? []).SelectMany(Ids));
        return f.Shell.Plugins.GetView("todoboard.browser") is { } root ? string.Join(" ", Ids(root)) : string.Empty;
    }

    private static string Texts(ViewNodeDto node) =>
        string.Join(" | ", new[] { node.Text, node.Description }.OfType<string>().Concat((node.Children ?? []).Select(Texts)));

    private static ViewNodeDto Tree(params ViewNodeDto[] items) => new("tree") { Id = "folders", Children = items };

    private static ViewNodeDto Item(string id, bool lazy = false, params ViewNodeDto[] children) =>
        new("item") { Id = id, Text = id, HasChildren = lazy, Children = children };

    private static List<TreeViewItem> Items(Controls.DeclarativeView view) =>
        [.. view.GetVisualDescendants().OfType<TreeView>().Single().Items.OfType<TreeViewItem>()];

    private static Window Show(Controls.DeclarativeView view, double height = 400)
    {
        var window = new Window { Width = 700, Height = height, Content = view };
        window.Show();
        window.UpdateLayout();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(); // Loaded
        return window;
    }
}
