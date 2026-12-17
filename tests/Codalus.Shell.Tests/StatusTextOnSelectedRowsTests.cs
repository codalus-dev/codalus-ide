using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Codalus.Shell.Theming;

namespace Codalus.Shell.Tests;

/// <summary>
/// D40, found by hand in the Memory tab: an error or warning word on a selected row (a heap type's growth and new
/// objects) kept its color on the selection, 1.4:1 on Harbor High contrast's. On a selected list row, with and without
/// the focus, and on a selected tree item's own header (not on the items under it), the error and warning classes take
/// the selection's text; elsewhere their colors. A view sets them by class, never as a local Foreground, which no style
/// can change.
/// </summary>
public sealed class StatusTextOnSelectedRowsTests
{
    public static TheoryData<string> Themes() => [.. ThemeService.Themes.Select(t => t.Id)];

    private sealed record Item(string Name, IReadOnlyList<Item> Children);

    private static StackPanel Row(Item item) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        Children =
        {
            new TextBlock { Text = item.Name },
            new TextBlock { Text = "+8.0 MB", Classes = { "error" } },
            new TextBlock { Text = "trivia", Classes = { "warning" } },
        },
    };

    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public void Error_and_warning_words_take_the_selections_text(string theme)
    {
        var variant = ThemeService.VariantOf(theme);
        Item[] items = [new("First", []), new("Second", [])];
        var list = new ListBox { ItemsSource = items, ItemTemplate = new FuncDataTemplate<Item>((i, _) => Row(i)) };
        var child = new Item("Child", []);
        var parent = new Item("Parent", [child]);
        var tree = new TreeView
        {
            ItemsSource = new[] { parent },
            ItemTemplate = new FuncTreeDataTemplate<Item>((i, _) => Row(i), i => i.Children),
        };
        var outside = new Button { Content = "Elsewhere" };
        var window = new Window
        {
            Width = 600,
            Height = 400,
            RequestedThemeVariant = variant,
            Content = new StackPanel { Children = { outside, list, tree } },
        };
        window.Show();
        try
        {
            ShellFixture.Pump();
            var error = ControlSetTests.Token("Shell.Error.Foreground", variant);
            var warning = ControlSetTests.Token("Shell.Warning.Foreground", variant);
            var problems = new List<string>();

            void Expect(Control container, string where, Color? selected)
            {
                foreach (var word in container.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("error") || t.Classes.Contains("warning")))
                {
                    if (word.FindAncestorOfType<TreeViewItem>() != container && container is TreeViewItem)
                    {
                        continue; // a child item's own words, checked with it
                    }

                    var expected = selected ?? (word.Classes.Contains("error") ? error : warning);
                    var actual = ControlSetTests.BrushColor(word.Foreground);
                    if (actual != expected)
                    {
                        problems.Add($"{theme} {where} '{word.Text}': {actual} where {expected} was expected");
                    }
                }
            }

            ListBoxItem ListItem(Item item) => window.GetVisualDescendants().OfType<ListBoxItem>().Single(i => ReferenceEquals(i.DataContext, item));
            TreeViewItem TreeItem(Item item) => window.GetVisualDescendants().OfType<TreeViewItem>().Single(i => ReferenceEquals(i.DataContext, item));

            // Without the focus: the inactive selection's text on the selected row, the colors on the other.
            Assert.True(outside.Focus());
            list.SelectedItem = items[0];
            ShellFixture.Pump();
            Expect(ListItem(items[0]), "unfocused selected row", ControlSetTests.Token("Shell.Selection.Inactive.Foreground", variant));
            Expect(ListItem(items[1]), "row", null);

            Assert.True(ListItem(items[0]).Focus());
            ShellFixture.Pump();
            Expect(ListItem(items[0]), "focused selected row", ControlSetTests.Token("Shell.Selection.Foreground", variant));
            Expect(ListItem(items[1]), "row beside the selection", null);

            // A tree: the selected header only; the item under it keeps the colors.
            TreeItem(parent).IsExpanded = true;
            Assert.True(outside.Focus());
            tree.SelectedItem = parent;
            ShellFixture.Pump();
            Expect(TreeItem(parent), "unfocused selected tree item", ControlSetTests.Token("Shell.Selection.Inactive.Foreground", variant));
            Expect(TreeItem(child), "tree item under the selection", null);

            Assert.True(TreeItem(parent).Focus());
            ShellFixture.Pump();
            Expect(TreeItem(parent), "focused selected tree item", ControlSetTests.Token("TreeViewItemForegroundSelected", variant));
            Expect(TreeItem(child), "tree item under the focused selection", null);

            Assert.True(problems.Count == 0, string.Join('\n', problems));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public void The_syntax_visualizers_selected_item_takes_the_selections_text(string theme)
    {
        // Its nodes in the accent and its tokens in green kept them on the selection: the accent was 1:1 on Harbor
        // High contrast's. The item under the selected one keeps its color.
        var variant = ThemeService.VariantOf(theme);
        var range = new Codalus.LanguageServices.Protocol.Range(new(0, 0), new(0, 5));
        var token = new Codalus.LanguageServices.Protocol.SyntaxNodeItem("IdentifierToken", "token", range, []) { Text = "Hello" };
        var node = new Codalus.LanguageServices.Protocol.SyntaxNodeItem("IdentifierName", "node", range, [token]);
        var root = new Codalus.LanguageServices.Protocol.SyntaxNodeItem("CompilationUnit", "node", range, [node]);
        var vm = new Codalus.Shell.ViewModels.SyntaxVisualizerViewModel((_, _) => Task.FromResult<Codalus.LanguageServices.Protocol.SyntaxTreeResult?>(null));
        var outside = new Button { Content = "Elsewhere" };
        var view = new Codalus.Shell.Views.SyntaxVisualizerView { DataContext = vm };
        var window = new Window { Width = 600, Height = 400, RequestedThemeVariant = variant, Content = new DockPanel { Children = { outside, view } } };
        DockPanel.SetDock(outside, Avalonia.Controls.Dock.Top);
        window.Show();
        try
        {
            var rootItem = new Codalus.Shell.ViewModels.SyntaxItemViewModel(root) { IsExpanded = true };
            rootItem.Children[0].IsExpanded = true;
            vm.Roots.Add(rootItem);
            ShellFixture.Pump();
            var problems = new List<string>();
            TreeViewItem Item(Codalus.Shell.ViewModels.SyntaxItemViewModel item) => window.GetVisualDescendants().OfType<TreeViewItem>().Single(i => ReferenceEquals(i.DataContext, item));
            TextBlock Label(Codalus.Shell.ViewModels.SyntaxItemViewModel item) => Item(item).GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && (t.Classes.Contains("node") || t.Classes.Contains("token")) && ReferenceEquals(t.DataContext, item));
            void Expect(Codalus.Shell.ViewModels.SyntaxItemViewModel item, string where, Color expected)
            {
                var actual = ControlSetTests.BrushColor(Label(item).Foreground);
                if (actual != expected)
                {
                    problems.Add($"{theme} {where} '{item.Label}': {actual} where {expected} was expected");
                }
            }

            var middle = rootItem.Children[0];
            var leaf = middle.Children[0];
            var accent = ControlSetTests.Token("Shell.Accent", variant);
            var added = ControlSetTests.Token("Shell.Diff.Added", variant);
            foreach (var selected in new[] { middle, leaf })
            {
                Assert.True(outside.Focus());
                vm.Selected = selected;
                ShellFixture.Pump();
                Expect(selected, "unfocused selected item", ControlSetTests.Token("Shell.Selection.Inactive.Foreground", variant));
                Expect(rootItem, "item above the selection", accent);
                Assert.True(Item(selected).Focus());
                ShellFixture.Pump();
                Expect(selected, "focused selected item", ControlSetTests.Token("TreeViewItemForegroundSelected", variant));
                if (selected == middle)
                {
                    Expect(leaf, "item under the selection", added);
                }
            }

            Assert.True(problems.Count == 0, string.Join('\n', problems));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_heap_types_name_comes_first_and_keeps_its_room_beside_the_numbers()
    {
        // Compared with a baseline, a row's seven numbers took 600 px before the name, which a 560 px list cut to
        // "Syste" and "Order" (found by hand, 2026-12-17); a star column for the name then clipped it away in the
        // same list. The name now comes first in a column of its own, ends in an ellipsis with the whole name in its
        // tooltip, and the list scrolls sideways to the numbers rather than cutting anything.
        var report = new Codalus.Shell.Views.ProfilingReportView();
        var template = report.FindControl<ListBox>("HeapTypeList")!.ItemTemplate;
        const string longName = "System.Collections.Generic.Dictionary<System.Int32, Contoso.Orders.Order>+Entry[]";
        HeapTypeRowFor[] rows =
        [
            new(longName, 77_800_000),
            new("Order", 16_600_000),
        ];
        var list = new ListBox
        {
            ItemTemplate = template,
            [ScrollViewer.HorizontalScrollBarVisibilityProperty] = report.FindControl<ListBox>("HeapTypeList")!.GetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty),
            ItemsSource = rows.Select(r => new Codalus.Shell.ViewModels.HeapTypeRow(new Codalus.Diagnostics.Protocol.HeapType(1, r.Name, 543_000, r.Bytes, 56_000, 1_700_000)
            {
                Retained = r.Bytes,
                Created = 56_000,
                CreatedBytes = 1_700_000,
                Freed = 0,
                FreedBytes = 0,
            })).ToList(),
        };
        var window = new Window { Width = 560, Height = 300, Content = list };
        window.Show();
        try
        {
            ShellFixture.Pump();
            foreach (var item in window.GetVisualDescendants().OfType<ListBoxItem>())
            {
                var row = (Codalus.Shell.ViewModels.HeapTypeRow)item.DataContext!;
                var texts = item.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)).ToList();
                var name = texts.Single(t => t.Text == row.Name);
                var nameLeft = name.TranslatePoint(default, item)!.Value.X;
                Assert.All(texts.Where(t => t != name), t => Assert.True(t.TranslatePoint(default, item)!.Value.X > nameLeft, $"'{t.Text}' comes before the name"));
                Assert.True(name.Bounds.Width >= 120, $"'{row.Name}' has {name.Bounds.Width:0} px");
                Assert.True(name.TranslatePoint(default, list)!.Value.X >= 0, $"'{row.Name}' starts left of the list");
                var scroller = list.GetVisualDescendants().OfType<ScrollViewer>().First();
                foreach (var number in texts.Where(t => t != name))
                {
                    var right = number.TranslatePoint(new Point(number.Bounds.Width, 0), item)!.Value.X;
                    Assert.True(right <= item.Bounds.Width + 0.5, $"'{number.Text}' ends at {right:0} in a row of {item.Bounds.Width:0}");
                    Assert.True(right <= scroller.Extent.Width + 0.5, $"'{number.Text}' ends at {right:0}, past the {scroller.Extent.Width:0} px the list scrolls to");
                    Assert.False(number.TextLayout.TextLines.Any(l => l.HasCollapsed), $"'{number.Text}' is cut");
                }

                Assert.Equal(row.Name, ToolTip.GetTip(name));
                Assert.Equal(row.Name.Length > 30, name.TextLayout.TextLines.Any(l => l.HasCollapsed));
            }
        }
        finally
        {
            window.Close();
        }
    }

    private sealed record HeapTypeRowFor(string Name, long Bytes);

    [Fact]
    public void Views_give_status_text_its_class_not_a_local_color()
    {
        var local = new System.Text.RegularExpressions.Regex(@"<(?:Selectable)?TextBlock\b[^<>]*\bForeground=""\{DynamicResource Shell\.(?:Error|Warning)\.Foreground\}""");
        var offenders = Directory.EnumerateFiles(Path.Combine(ShellFixture.RepoRoot, "src"), "*.axaml", SearchOption.AllDirectories)
            .SelectMany(f => local.Matches(File.ReadAllText(f)).Select(m => Path.GetRelativePath(ShellFixture.RepoRoot, f) + ": " + m.Value[..Math.Min(120, m.Value.Length)]))
            .ToList();
        Assert.True(offenders.Count == 0, "Use Classes=\"error\" or \"warning\", which a selected row recolors:\n" + string.Join('\n', offenders));
    }
}
