using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Codalus.Projects.Protocol;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Projects;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Tests;

/// <summary>
/// Several files and folders selected in the Solution Explorer (#1018): with Ctrl and Shift, the mouse and the keys, and
/// what the commands, the context menu and drag and drop do with them all.
/// </summary>
public sealed class SolutionExplorerMultiSelectTests
{
    private sealed record Opened(ShellFixture F, string App, string Core, ListBox List) : IAsyncDisposable
    {
        public SolutionExplorerViewModel Explorer => F.Shell.Explorer;

        public string[] Selected => [.. Explorer.SelectedRows.Select(r => r.Name)];

        public object? Context(string key) => F.Shell.Workbench.Context.GetValue(key);

        public ExplorerRowViewModel Row(string path) => Find(path) ?? throw new InvalidOperationException($"No row for {path}: {string.Join(", ", Explorer.Rows.Select(r => r.Id))}");

        public ExplorerRowViewModel? Find(string path) => Explorer.Rows.FirstOrDefault(r => r.Node.Kind is ExplorerNodeKind.File or ExplorerNodeKind.Folder or ExplorerNodeKind.Project && r.Node.Path == path);

        public Point At(string path)
        {
            var row = Row(path);
            List.ScrollIntoView(row);
            ShellFixture.Pump();
            var container = (Control)List.ContainerFromItem(row)!;
            return container.TranslatePoint(new Point(Math.Min(120, container.Bounds.Width - 10), container.Bounds.Height / 2), F.Window)!.Value;
        }

        public void Click(string path, RawInputModifiers modifiers = RawInputModifiers.None, MouseButton button = MouseButton.Left)
        {
            var at = At(path);
            F.Window.MouseDown(at, button, modifiers);
            F.Window.MouseUp(at, button, modifiers);
            ShellFixture.Pump();
        }

        public string File(string name) => Path.Combine(App, name);

        public ValueTask DisposeAsync() => F.DisposeAsync();
    }

    /// <summary>The fixture's solution with App and Core expanded, App with two folders and three files of the test's own.</summary>
    private static async Task<Opened> OpenAsync()
    {
        var f = ShellFixture.Create();
        try
        {
            var solution = f.CopyFixture();
            var folder = Path.GetDirectoryName(solution)!;
            var app = Path.Combine(folder, "src", "App");
            var core = Path.Combine(folder, "src", "Core");
            foreach (var file in new[] { "One.cs", "Two.cs", "Three.cs", Path.Combine("Aaa", "Inner.cs"), Path.Combine("Bbb", "Other.cs") })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(app, file))!);
                await File.WriteAllTextAsync(Path.Combine(app, file), "// " + file + "\n", TestContext.Current.CancellationToken);
            }

            await f.Shell.Workbench.Settings.SetAsync(ShellHost.RestoreOnOpenSetting, false, SettingScope.User, TestContext.Current.CancellationToken);
            f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
            await f.Shell.OpenSolutionAsync(solution);
            await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 3 && f.Shell.Solutions.Progress is { Completed: true } && f.Shell.Solutions.DesignTimeProgress is { Completed: true }, seconds: 120);
            f.Shell.Layout.ShowToolWindow(SolutionExplorerViewModel.ToolWindowId, focus: true);
            f.Shell.Explorer.Reveal("f:" + Path.Combine(core, "Greeter.cs"));
            f.Shell.Explorer.Reveal("f:" + Path.Combine(app, "One.cs"));
            ShellFixture.Pump();
            var list = f.Window.GetVisualDescendants().OfType<SolutionExplorerView>().Single(v => v.IsEffectivelyVisible).GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "List");
            return new Opened(f, app, core, list);
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }

    [AvaloniaFact]
    public async Task A_rows_tooltip_does_not_take_the_click_on_the_row_under_it()
    {
        await using var o = await OpenAsync();
        o.Click(o.File("One.cs"));
        var row = o.List.ContainerFromItem(o.Row(o.File("One.cs")))!.GetVisualDescendants().OfType<Control>().First(c => ToolTip.GetTip(c) is not null);
        ToolTip.SetIsOpen(row, true);
        ShellFixture.Pump();
        var tip = o.F.Window.GetVisualDescendants().OfType<ToolTip>().Single();
        Assert.True(ToolTip.GetIsOpen(row));

        o.F.Window.MouseMove(tip.TranslatePoint(new Point(tip.Bounds.Width / 2, tip.Bounds.Height / 2), o.F.Window)!.Value);
        ShellFixture.Pump();

        Assert.False(ToolTip.GetIsOpen(row));
    }

    [AvaloniaFact]
    public async Task Ctrl_and_shift_select_several_and_a_click_selects_one_again()
    {
        await using var o = await OpenAsync();
        o.Click(o.File("One.cs"));
        Assert.Equal(["One.cs"], o.Selected);
        Assert.Equal("file", o.Context("explorerItemKind"));

        // Ctrl+click adds and takes away; the row last clicked is the one that single things go by.
        o.Click(o.File("Two.cs"), RawInputModifiers.Control);
        Assert.Equal(["One.cs", "Two.cs"], o.Selected);
        Assert.Equal("Two.cs", o.Explorer.Selected?.Name);
        Assert.Equal(SolutionExplorerViewModel.MultipleKind, o.Context("explorerItemKind"));
        Assert.Null(o.Context("explorerItemName"));
        o.Click(o.File("One.cs"), RawInputModifiers.Control);
        Assert.Equal(["Two.cs"], o.Selected);
        Assert.Equal("file", o.Context("explorerItemKind"));

        // Shift+click selects the rows from the last one, in the tree's order, and Shift+Up takes the last away. Another row
        // is clicked first: a second click on One.cs at once is a double-click on a fast machine, which opens it, and its
        // editor took the keys below (nightly 53103858732).
        o.Click(o.File("Three.cs"));
        o.Click(o.File("One.cs"));
        o.Click(o.File("Two.cs"), RawInputModifiers.Shift);
        Assert.Equal(["One.cs", "Program.cs", "Three.cs", "Two.cs"], o.Selected);
        o.F.Press(Key.Up, RawInputModifiers.Shift);
        Assert.Equal(["One.cs", "Program.cs", "Three.cs"], o.Selected);
        Assert.Equal("Three.cs", o.Explorer.Selected?.Name);

        // A click on one of them selects it alone, once the button is let go.
        var at = o.At(o.File("Program.cs"));
        o.F.Window.MouseDown(at, MouseButton.Left);
        ShellFixture.Pump();
        Assert.Equal(3, o.Selected.Length);
        o.F.Window.MouseUp(at, MouseButton.Left);
        ShellFixture.Pump();
        Assert.Equal(["Program.cs"], o.Selected);

        // Ctrl+A: the files and folders beside it, not the project's Dependencies nor what is in another project.
        o.F.Press(Key.A, RawInputModifiers.Control);
        Assert.True(o.Selected.Contains("Aaa"), $"Selected: {string.Join(", ", o.Selected)}; the focus is on {o.F.Window.FocusManager?.GetFocusedElement()}.");
        Assert.Contains("One.cs", o.Selected);
        Assert.DoesNotContain("Greeter.cs", o.Selected);
        Assert.All(o.Explorer.SelectedRows, r => Assert.True(r.Node.Kind is ExplorerNodeKind.File or ExplorerNodeKind.Folder));
        Assert.Equal("Program.cs", o.Explorer.Selected?.Name);
    }

    [AvaloniaFact]
    public async Task The_selection_stays_after_a_dialog_asked_from_the_menu()
    {
        // The focus goes back to the row last clicked (#1016), which leaves the others selected. Discard Changes… is for one file.
        await using var o = await OpenAsync();
        o.Click(o.File("One.cs"));
        o.Click(o.File("Two.cs"), RawInputModifiers.Control);
        Assert.Equal(false, o.Context("explorerItemGitModified"));

        Task<bool>? asking = null;
        var item = new MenuItem { Header = "Delete" };
        item.Click += (_, _) => asking = o.F.Shell.Dialogs.ConfirmAsync("Delete", "Delete 2 items?", "Delete");
        var menu = new ContextMenu { ItemsSource = new[] { item } };
        menu.Open(o.List);
        ShellFixture.Pump();
        o.F.Press(Key.Down);
        ShellFixture.Pump();
        o.F.Press(Key.Enter);
        await ShellFixture.PumpUntil(() => asking is not null && o.F.Shell.Dialogs.IsOpen);
        o.F.Press(Key.Escape);
        await ShellFixture.PumpUntil(() => !o.F.Shell.Dialogs.IsOpen && o.List.ContainerFromItem(o.Row(o.File("Two.cs"))) is { IsKeyboardFocusWithin: true }, 10);
        Assert.False(await asking!);
        Assert.Equal(["One.cs", "Two.cs"], o.Selected);
        Assert.Equal("Two.cs", o.Explorer.Selected?.Name);
    }

    [AvaloniaFact]
    public async Task The_selection_stays_when_the_tree_is_built_again()
    {
        await using var o = await OpenAsync();
        o.Click(o.File("One.cs"));
        o.Click(o.File("Two.cs"), RawInputModifiers.Control);
        o.Click(o.File("Three.cs"), RawInputModifiers.Control);

        // A file added between them: the rows between are made again.
        var added = o.File("Slide.cs");
        await File.WriteAllTextAsync(added, "// added\n", TestContext.Current.CancellationToken);
        await ShellFixture.PumpUntil(() => o.Find(added) is not null, seconds: 60);
        ShellFixture.Pump();
        Assert.Equal(["One.cs", "Three.cs", "Two.cs"], o.Selected);
        Assert.Equal(o.Explorer.SelectedRows.ToHashSet(), [.. o.List.SelectedItems!.OfType<ExplorerRowViewModel>()]);

        // One of them deleted: the others stay selected.
        File.Delete(o.File("Three.cs"));
        await ShellFixture.PumpUntil(() => o.Find(o.File("Three.cs")) is null, seconds: 60);
        ShellFixture.Pump();
        Assert.Equal(["One.cs", "Two.cs"], o.Selected);

        // A search and back: the ones it shows. Then their project collapses: nothing is selected that isn't shown.
        o.Explorer.Filter = "Two";
        await ShellFixture.PumpUntil(() => o.Find(o.File("One.cs")) is null && o.Find(o.File("Two.cs")) is not null, seconds: 30);
        Assert.Equal(["Two.cs"], o.Selected);
        o.Explorer.Filter = string.Empty;
        await ShellFixture.PumpUntil(() => o.Find(o.File("One.cs")) is not null, seconds: 30);
        o.Click(o.File("One.cs"), RawInputModifiers.Control);
        Assert.Equal(2, o.Selected.Length);
        o.Explorer.SetExpanded(o.Row(Path.Combine(o.App, "App.csproj")), false);
        Assert.Empty(o.Selected);
        Assert.Empty(o.List.SelectedItems!);
        Assert.Null(o.Context("explorerItemKind"));
    }

    [AvaloniaFact]
    public async Task Only_commands_that_act_on_every_selected_item_are_offered()
    {
        await using var o = await OpenAsync();
        var menus = o.F.Shell.Workbench.Menus;
        string[] Commands() => [.. menus.GetItems(SolutionExplorerView.ContextMenuLocation).Select(i => i.Command).OfType<string>()];

        o.Click(o.File("One.cs"));
        o.Click(o.File("Aaa"), RawInputModifiers.Control);
        Assert.Equal(["explorer.cut", "explorer.copy", "explorer.paste", "explorer.delete", "explorer.excludeFromProject", "explorer.copyPath"], Commands());

        // In another project too: no folder to paste into. With a project among them, only their paths are common.
        o.Click(Path.Combine(o.Core, "Greeter.cs"), RawInputModifiers.Control);
        Assert.Equal(["explorer.cut", "explorer.copy", "explorer.delete", "explorer.excludeFromProject", "explorer.copyPath"], Commands());
        o.Click(Path.Combine(o.Core, "Core.csproj"), RawInputModifiers.Control);
        Assert.Equal(["explorer.copyPath"], Commands());
        Assert.False(o.F.Shell.Workbench.Commands.IsEnabled("explorer.delete"));
        Assert.False(o.F.Shell.Workbench.Commands.IsEnabled("explorer.rename"));

        // The Properties window says why it's empty.
        await ShellFixture.PumpUntil(() => o.F.Shell.PropertiesWindow.Message?.StartsWith("4 items are selected", StringComparison.Ordinal) == true);

        // A right-click on one of them keeps them; on another row it selects that one.
        using (TestAppBuilder.PopupsInWindowsOfTheirOwn())
        {
            o.Click(o.File("One.cs"), button: MouseButton.Right);
            Assert.Equal(4, o.Selected.Length);
            o.F.Press(Key.Escape);
            o.Click(o.File("Two.cs"), button: MouseButton.Right);
            Assert.Equal(["Two.cs"], o.Selected);
            o.F.Press(Key.Escape);
        }
    }

    [AvaloniaFact]
    public async Task Cut_paste_copy_and_delete_take_every_selected_item()
    {
        await using var o = await OpenAsync();
        var shell = o.F.Shell;

        // A folder and a file in it: the folder takes the file along. Cut here, pasted into another project.
        o.Explorer.SetExpanded(o.Row(o.File("Aaa")), true);
        o.Click(o.File("Aaa"));
        o.Click(o.File(Path.Combine("Aaa", "Inner.cs")), RawInputModifiers.Control);
        o.Click(o.File("One.cs"), RawInputModifiers.Control);
        await o.F.ExecuteAsync("explorer.cut");
        o.Click(Path.Combine(o.Core, "Core.csproj"));
        await o.F.ExecuteAsync("explorer.paste");
        Assert.True(File.Exists(Path.Combine(o.Core, "One.cs")));
        Assert.True(File.Exists(Path.Combine(o.Core, "Aaa", "Inner.cs")));
        Assert.False(File.Exists(o.File("One.cs")) || Directory.Exists(o.File("Aaa")));

        // Both projects' rows first: Core's can come after App's have gone, and they push App's down. Between finding Two.cs
        // and the press on it, that put the click on Program.cs, which was copied instead (Linux CI, run 52957828457).
        await ShellFixture.PumpUntil(() => o.Find(o.File("One.cs")) is null && o.Find(o.File("Aaa")) is null
            && o.Find(Path.Combine(o.Core, "One.cs")) is not null && o.Find(Path.Combine(o.Core, "Aaa")) is not null, seconds: 60);

        // Copied and pasted with them still selected: each beside itself, with no question for a name.
        o.Click(o.File("Two.cs"));
        o.Click(o.File("Bbb"), RawInputModifiers.Control);
        await o.F.ExecuteAsync("explorer.copy");
        await o.F.ExecuteAsync("explorer.paste");
        Assert.True(File.Exists(o.File("Two - Copy.cs")));
        Assert.True(File.Exists(Path.Combine(o.File("Bbb - Copy"), "Other.cs")));
        Assert.False(shell.Dialogs.IsOpen);

        // Delete: one question that names them, then all of them go.
        await ShellFixture.PumpUntil(() => o.Find(o.File("Two - Copy.cs")) is not null && o.Find(o.File("Bbb - Copy")) is not null, seconds: 60);
        o.Click(o.File("Two - Copy.cs"));
        o.Click(o.File("Bbb - Copy"), RawInputModifiers.Control);
        var delete = o.F.ExecuteAsync("explorer.delete");
        await ShellFixture.PumpUntil(() => shell.Dialogs.IsOpen);
        Assert.Contains("these 2 items", shell.Dialogs.Message, StringComparison.Ordinal);
        Assert.Contains("Two - Copy.cs", shell.Dialogs.Message, StringComparison.Ordinal);
        ShellFixture.ConfirmDanger(shell.Dialogs);
        await delete;
        Assert.False(File.Exists(o.File("Two - Copy.cs")) || Directory.Exists(o.File("Bbb - Copy")));
        Assert.True(File.Exists(o.File("Two.cs")));
    }

    [AvaloniaFact]
    public async Task Enter_opens_the_files_and_exclude_takes_them_all_out()
    {
        await using var o = await OpenAsync();
        o.Click(o.File("Three.cs"));
        o.Click(o.File("Two.cs"), RawInputModifiers.Control);
        o.F.Press(Key.Enter);
        await ShellFixture.PumpUntil(() => o.F.Shell.Layout.Documents.Count(d => d.FilePath == o.File("Two.cs") || d.FilePath == o.File("Three.cs")) == 2);

        await o.F.ExecuteAsync("explorer.excludeFromProject");
        await ShellFixture.PumpUntil(() => o.Find(o.File("Two.cs")) is null && o.Find(o.File("Three.cs")) is null, seconds: 60);
        var project = await File.ReadAllTextAsync(Path.Combine(o.App, "App.csproj"), TestContext.Current.CancellationToken);
        Assert.Contains("Three.cs", project, StringComparison.Ordinal);
        Assert.Contains("Two.cs", project, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_drag_from_one_of_them_takes_them_all_and_moves_all_or_none()
    {
        await using var o = await OpenAsync();
        o.Click(o.File("One.cs"));
        o.Click(o.File("Two.cs"), RawInputModifiers.Control);

        // Pressed on a selected row, which must not select it alone before the drag starts.
        var from = o.At(o.File("One.cs"));
        o.F.Window.MouseDown(from, MouseButton.Left);
        ShellFixture.Pump();
        Assert.Equal(["One.cs", "Two.cs"], o.Selected);
        o.F.Window.MouseUp(from, MouseButton.Left);
        o.Click(o.File("Two.cs"), RawInputModifiers.Control);

        var nodes = o.Explorer.DraggedWith(o.Row(o.File("One.cs")).Node);
        Assert.Equal([o.File("One.cs"), o.File("Two.cs")], nodes.Select(n => n.Path));
        Assert.Equal([o.File("Three.cs")], o.Explorer.DraggedWith(o.Row(o.File("Three.cs")).Node).Select(n => n.Path)); // not among them

        // A linked file goes along: its link moves, in the project file.
        var project = o.File("App.csproj");
        var shared = Path.GetFullPath(Path.Combine(o.App, "..", "Shared", "Shared.cs"));
        nodes = [new ExplorerNode("f:" + shared, ExplorerNodeKind.File, "Shared.cs") { Path = shared, IsLinked = true, ProjectPath = project }, .. nodes];
        string Project() => File.ReadAllText(project);

        void Drop(string onto)
        {
            o.Explorer.BeginDrag(nodes);
            var data = SolutionExplorerView.CreateDragData([.. nodes.Select(n => n.Path!)]);
            var at = o.At(onto);
            o.F.Window.DragDrop(at, RawDragEventType.DragEnter, data, DragDropEffects.Move | DragDropEffects.Copy, RawInputModifiers.None);
            o.F.Window.DragDrop(at, RawDragEventType.DragOver, data, DragDropEffects.Move | DragDropEffects.Copy, RawInputModifiers.None);
            o.F.Window.DragDrop(at, RawDragEventType.Drop, data, DragDropEffects.Move | DragDropEffects.Copy, RawInputModifiers.None);
        }

        // The folder has a Two.cs: neither moves, and the message names it.
        await File.WriteAllTextAsync(Path.Combine(o.File("Bbb"), "Two.cs"), "// there\n", TestContext.Current.CancellationToken);
        Drop(o.File("Bbb"));
        await ShellFixture.PumpUntil(() => o.F.Shell.Workbench.Notifications.Items.Any(n => n.Message.Contains("'Two.cs' already exists", StringComparison.Ordinal)), seconds: 30);
        Assert.True(File.Exists(o.File("One.cs")) && File.Exists(o.File("Two.cs")));
        Assert.Contains(@"Link=""Shared\Shared.cs""", Project(), StringComparison.Ordinal);

        Drop(o.File("Aaa"));
        await ShellFixture.PumpUntil(() => File.Exists(Path.Combine(o.File("Aaa"), "One.cs")) && File.Exists(Path.Combine(o.File("Aaa"), "Two.cs")), seconds: 30);
        await ShellFixture.PumpUntil(() => o.Find(o.File("One.cs")) is null, seconds: 60);
        Assert.False(File.Exists(o.File("One.cs")) || File.Exists(o.File("Two.cs")));
        await ShellFixture.PumpUntil(() => Project().Contains(@"Link=""Aaa\Shared.cs""", StringComparison.Ordinal), seconds: 30);
        Assert.True(File.Exists(shared));
    }

    [Fact]
    public void Files_in_a_selected_folder_go_with_it_but_a_link_shown_there_does_not()
    {
        static ExplorerNode Node(ExplorerNodeKind kind, string path, bool linked = false) => new((kind == ExplorerNodeKind.Folder ? "d:" : "f:") + path, kind, Path.GetFileName(path)) { Path = path, IsLinked = linked, ProjectPath = "p" };
        var root = Path.Combine(Path.GetTempPath(), "codalus-topmost");
        string P(params string[] segments) => Path.Combine([root, .. segments]);

        var kept = SolutionExplorerViewModel.Topmost(
        [
            Node(ExplorerNodeKind.Folder, P("Models")),
            Node(ExplorerNodeKind.Folder, P("Models", "Deep")),
            Node(ExplorerNodeKind.File, P("Models", "Deep", "A.cs")),
            Node(ExplorerNodeKind.File, P("Models", "Shared.cs"), linked: true),
            Node(ExplorerNodeKind.File, P("ModelsToo.cs")),
        ]);

        Assert.Equal([P("Models"), P("Models", "Shared.cs"), P("ModelsToo.cs")], kept.Select(n => n.Path));
    }
}
