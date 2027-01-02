using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;

namespace Codalus.Shell.Tests;

/// <summary>Named window layouts, full screen and distraction-free mode (M23a).</summary>
public sealed class WindowLayoutTests
{
    [AvaloniaFact]
    public async Task A_saved_layout_comes_back_and_distraction_free_mode_hides_everything_but_the_documents_and_returns()
    {
        await using var f = ShellFixture.Create();

        // The tool windows the test arranges: the Start page opens on its own when the Welcome plugin activates.
        List<string> Tools() => [.. f.Shell.Layout.OpenToolWindows.Select(t => t.Id).Order(StringComparer.Ordinal)];
        f.Shell.Layout.ShowToolWindow(ViewModels.ErrorListViewModel.ToolWindowId, focus: false);
        ShellFixture.Pump();
        var withErrorList = Tools();
        Assert.Contains(ViewModels.ErrorListViewModel.ToolWindowId, withErrorList);

        // Saved, changed, applied: the tool windows are back.
        await f.Shell.SaveWindowLayoutAsync("Debugging");
        Assert.Contains("Debugging", f.Shell.SavedLayouts().Keys);
        f.Shell.Layout.CloseToolWindow(ViewModels.ErrorListViewModel.ToolWindowId);
        ShellFixture.Pump();
        Assert.False(f.Shell.Layout.IsVisible(ViewModels.ErrorListViewModel.ToolWindowId));
        await f.Shell.ApplyWindowLayoutAsync("Debugging");
        ShellFixture.Pump();
        Assert.Equal(withErrorList, Tools());
        await f.Shell.DeleteWindowLayoutAsync("Debugging");
        Assert.DoesNotContain("Debugging", f.Shell.SavedLayouts().Keys);

        // Full screen, and back.
        await f.RunAsync("workbench.toggleFullScreen");
        Assert.True(f.Shell.Window!.IsFullScreen);
        await f.RunAsync("workbench.toggleFullScreen");
        Assert.False(f.Shell.Window.IsFullScreen);

        // Distraction-free: no tool windows, toolbar or status bar, full screen; again: as before.
        await f.RunAsync("workbench.toggleDistractionFree");
        ShellFixture.Pump();
        Assert.True(f.Shell.IsDistractionFree);
        Assert.Empty(Tools());
        Assert.False(f.Shell.Toolbar.IsVisible);
        Assert.False(f.Shell.StatusBar.IsVisible);
        Assert.True(f.Shell.Window.IsFullScreen);
        Assert.Equal(true, f.Shell.Workbench.Context.GetValue("distractionFree"));
        await f.RunAsync("workbench.toggleDistractionFree");
        ShellFixture.Pump();
        Assert.False(f.Shell.IsDistractionFree);
        Assert.Equal(withErrorList, Tools());
        Assert.True(f.Shell.Toolbar.IsVisible);
        Assert.True(f.Shell.StatusBar.IsVisible);
        Assert.False(f.Shell.Window.IsFullScreen);
    }

    [AvaloniaFact]
    public async Task A_floated_tool_window_opens_in_a_shown_window_and_comes_back_after_that_window_closes()
    {
        await using var f = ShellFixture.Create();
        var id = ViewModels.ErrorListViewModel.ToolWindowId;
        var tool = f.Shell.Layout.ShowToolWindow(id, focus: false)!;
        ShellFixture.Pump();

        // Floating gives the tool window a window of its own, shown: it used to get one with no host, never shown.
        f.Shell.Layout.Factory.FloatDockable(tool);
        ShellFixture.Pump();
        var floating = Assert.Single(f.Shell.Layout.Root.Windows ?? []);
        var host = Assert.IsAssignableFrom<Avalonia.Controls.Window>(floating.Host);
        Assert.True(host.IsVisible);
        Assert.True(f.Shell.Layout.IsVisible(id));

        // Closing that window closes the tool window; showing it again puts it back in the main window.
        host.Close();
        ShellFixture.Pump();
        Assert.Empty(f.Shell.Layout.Root.Windows ?? []);
        f.Shell.Layout.ShowToolWindow(id, focus: false);
        ShellFixture.Pump();
        Assert.True(f.Shell.Layout.IsVisible(id));
        Assert.Empty(f.Shell.Layout.Root.Windows ?? []);
    }

    [AvaloniaFact]
    public async Task Key_bindings_work_in_a_floating_window_and_the_palette_comes_forward_for_it()
    {
        await using var f = ShellFixture.Create();
        var path = Path.Combine(f.CopySample("Avalonia"), "AvaloniaApp", "Program.cs");
        var document = (Editor.CodeEditorDocument)(await f.Shell.OpenFileAsync(path, preview: false, null))!;
        f.Shell.Layout.Factory.FloatDockable(document);
        ShellFixture.Pump();
        var host = Host(Assert.Single(Floating(f)));
        host.Activate();
        document.View!.Editor.TextArea.Focus();
        ShellFixture.Pump();
        Assert.Equal("textFile", f.Shell.LastFocusedView);

        // Ctrl+S saves the floating document.
        document.View!.Editor.Document.Insert(0, "// floating\n");
        Assert.True(document.IsModified);
        host.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
        await ShellFixture.PumpUntil(() => !document.IsModified);
        Assert.StartsWith("// floating", await File.ReadAllTextAsync(path), StringComparison.Ordinal);

        // The palette opens in the main window, which takes the keyboard, and gives it back.
        host.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control | RawInputModifiers.Shift);
        ShellFixture.Pump();
        Assert.True(f.Shell.Palette.IsOpen);
        Assert.True(f.Window.IsActive);
        f.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        ShellFixture.Pump();
        Assert.False(f.Shell.Palette.IsOpen);
        Assert.True(host.IsActive);
    }

    private static string? TabTitle(Dock.Model.Core.IDockWindow window) =>
        ((Dock.Model.Core.IDock)window.Layout!.VisibleDockables![0]).ActiveDockable!.Title;

    private static IReadOnlyList<Dock.Model.Core.IDockWindow> Floating(ShellFixture f) => [.. f.Shell.Layout.Root.Windows ?? []];

    private static Avalonia.Controls.Window Host(Dock.Model.Core.IDockWindow window) => Assert.IsAssignableFrom<Avalonia.Controls.Window>(window.Host);

    [AvaloniaFact]
    public async Task Floating_windows_come_back_after_a_restart_with_their_tool_windows_and_documents()
    {
        const string errors = ViewModels.ErrorListViewModel.ToolWindowId;
        await using var first = ShellFixture.Create();
        var folder = first.CopySample("Avalonia");
        var solution = Path.Combine(folder, "Avalonia.slnx");
        string[] paths = [Path.Combine(folder, "AvaloniaApp", "Program.cs"), Path.Combine(folder, "AvaloniaApp", "App.axaml.cs"), Path.Combine(folder, "AvaloniaControls", "RatingControl.cs")];
        first.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await first.Shell.OpenSolutionAsync(solution);
        var layout = first.Shell.Layout;
        var documents = new List<Docking.ShellDocument>();
        foreach (var path in paths)
        {
            documents.Add((await first.Shell.OpenFileAsync(path, preview: false, null))!);
        }

        layout.Factory.FloatDockable(layout.ShowToolWindow(errors, focus: false)!);
        layout.Factory.FloatDockable(documents[1]);
        ShellFixture.Pump();
        Assert.Equal(2, Floating(first).Count);
        Host(Floating(first)[0]).Width = 511;
        Host(Floating(first)[0]).Height = 333;
        Host(Floating(first)[0]).Position = new Avalonia.PixelPoint(120, 90);
        layout.OpenDocument(documents[2]);
        ShellFixture.Pump();
        first.Shell.SaveState(null);

        // Closing the solution closes its documents, and their window with them.
        await first.Shell.CloseSolutionAsync();
        await ShellFixture.PumpUntil(() => Floating(first).Count == 1, seconds: 60);

        // The next start: the tool window's window comes with the layout, at its place and size.
        await using var f = ShellFixture.Create(first.UserData);
        var window = Assert.Single(Floating(f));
        Assert.True(Host(window).IsVisible);
        Assert.Equal((511d, 333d), (Host(window).Width, Host(window).Height));
        Assert.Equal(new Avalonia.PixelPoint(120, 90), Host(window).Position);
        Assert.Equal(1, f.Shell.Layout.OpenToolWindows.Count(t => t.Id == errors));

        // The document's comes with the solution.
        await f.Shell.OpenSolutionAsync(solution);
        await ShellFixture.PumpUntil(() => f.Shell.Editors.Count() == 3 && Floating(f).Count == 2, seconds: 60);
        var (_, _, floated, _) = Assert.Single(f.Shell.Layout.FloatingDocuments());
        Assert.Equal(paths[1], Assert.IsType<Editor.CodeEditorDocument>(Assert.Single(floated)).Model.Path);
        Assert.Equal([.. Floating(f).Select(TabTitle)], Floating(f).Select(w => Host(w).Title)); // not Dock's "Window"
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Model.Path == paths[2]);
    }

    [AvaloniaFact]
    public async Task Another_layout_closes_floating_tool_windows_and_keeps_their_documents()
    {
        const string errors = ViewModels.ErrorListViewModel.ToolWindowId;
        await using var f = ShellFixture.Create();
        var layout = f.Shell.Layout;
        var folder = f.CopySample("Avalonia");
        var one = (await f.Shell.OpenFileAsync(Path.Combine(folder, "AvaloniaApp", "Program.cs"), preview: false, null))!;
        var two = (await f.Shell.OpenFileAsync(Path.Combine(folder, "AvaloniaApp", "App.axaml.cs"), preview: false, null))!;
        layout.ShowToolWindow(errors, focus: false);
        ShellFixture.Pump();
        var docked = layout.Capture(null);

        // Floating, captured and applied again: one window for the tool window, as it was.
        layout.Factory.FloatDockable(layout.ToolWindow(errors)!);
        layout.Factory.FloatDockable(two);
        ShellFixture.Pump();
        var floating = layout.Capture(null);
        Assert.Single(floating.Floating!);
        var documentWindow = Host(Floating(f)[1]);
        Assert.True(layout.Restore(floating));
        ShellFixture.Pump();
        Assert.Equal(2, Floating(f).Count);
        Assert.Contains(Floating(f), w => w.Host == documentWindow); // the document's window stays as it is

        // The docked layout: the tool window's window goes, the tool window is in the main window, no document closes.
        Assert.True(layout.Restore(docked));
        ShellFixture.Pump();
        Assert.Same(documentWindow, Assert.Single(Floating(f)).Host);
        Assert.True(layout.IsVisible(errors));
        Assert.Equal([one, two], layout.Documents.OrderBy(d => d == two));

        // Reset Layout brings the document back too, and its window goes.
        layout.Factory.SetFocusedDockable((Dock.Model.Core.IDock)two.Owner!, two);
        Assert.Same(two, layout.ActiveDocument);
        layout.ResetLayout();
        ShellFixture.Pump();
        Assert.Empty(Floating(f));
        Assert.False(documentWindow.IsVisible);
        Assert.Equal([one, two], layout.Documents.OrderBy(d => d == two));
        Assert.Same(two, layout.ActiveDocument); // the document the user was in, not the first tab
        Assert.Same(two, ((Dock.Model.Core.IDock)two.Owner!).ActiveDockable);
        Assert.True(layout.Restore(docked));
        Assert.Same(two, ((Dock.Model.Core.IDock)two.Owner!).ActiveDockable);
    }

    [AvaloniaFact]
    public async Task A_floating_window_saved_on_a_monitor_that_is_gone_opens_where_the_system_puts_it()
    {
        const string errors = ViewModels.ErrorListViewModel.ToolWindowId;
        await using var f = ShellFixture.Create();
        var layout = f.Shell.Layout;
        layout.Factory.FloatDockable(layout.ShowToolWindow(errors, focus: false)!);
        ShellFixture.Pump();
        var saved = layout.Capture(null);
        var far = saved with { Floating = [saved.Floating![0] with { Window = new(400, 300, 90000, 90000, Maximized: false) }] };
        Assert.True(layout.Restore(far));
        ShellFixture.Pump();
        var host = Host(Assert.Single(Floating(f)));
        Assert.Equal(400, host.Width);
        Assert.True(host.Position.X < 90000, $"at {host.Position}");

        // A plugin's tool window that is no longer installed leaves no empty window.
        Assert.True(layout.Restore(saved with { Floating = [new Docking.FloatingWindow("x", new(400, 300, 1, 1, false), new Docking.LayoutNode("tools") { Tools = ["gone.plugin"] })] }));
        ShellFixture.Pump();
        Assert.Empty(Floating(f));
    }
}
