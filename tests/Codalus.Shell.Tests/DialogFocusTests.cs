using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Codalus.Shell.Editor;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>
/// The in-window dialogs give the focus back when they close (#597): F2's Rename, cancelled with Escape, left the focus
/// on the hidden dialog's name box, so the editor had no caret and none of its keys worked until it was clicked.
/// </summary>
public sealed class DialogFocusTests
{
    private static async Task<CodeEditorController> OpenFocusedAsync(ShellFixture f)
    {
        var file = Path.Combine(f.UserData, "Notes.txt");
        await File.WriteAllTextAsync(file, "alpha beta", TestContext.Current.CancellationToken);
        var document = await f.Shell.OpenFileAsync(file, preview: false);
        Assert.NotNull(document);
        await ShellFixture.PumpUntil(() => document.Controller is not null);
        var editor = document.Controller!;
        editor.Editor.CaretOffset = editor.Model.Text.TextLength;
        editor.Editor.TextArea.Focus();
        ShellFixture.Pump();
        Assert.True(editor.Editor.TextArea.IsKeyboardFocusWithin);
        return editor;
    }

    private static async Task DialogFocusedAsync(ShellFixture f) =>
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen && f.Window.FocusManager?.GetFocusedElement() is Visual focused && focused.FindAncestorOfType<DialogView>() is not null,
            describe: () => $"the focus is on {f.Window.FocusManager?.GetFocusedElement()}, not in the dialog");

    private static string Focused(ShellFixture f) => f.Window.FocusManager?.GetFocusedElement()?.ToString() ?? "nothing";

    [AvaloniaFact]
    public async Task Escape_on_a_dialog_puts_the_focus_back_in_the_editor()
    {
        await using var f = ShellFixture.Create();
        var editor = await OpenFocusedAsync(f);

        // As Rename asks for the new name: the name box takes the focus.
        var renaming = f.Shell.Dialogs.ShowAsync(new DialogRequest("Rename", "New name for 'beta':", ["Preview", "Cancel"]) { Input = "beta" });
        await DialogFocusedAsync(f);

        f.Press(Key.Escape);
        Assert.Null((await renaming.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Button);
        await ShellFixture.PumpUntil(() => editor.Editor.TextArea.IsKeyboardFocusWithin, describe: () => $"the focus is on {Focused(f)}");

        // The caret is live: typing goes into the editor.
        f.Type("!");
        Assert.Equal("alpha beta!", editor.Model.Text.Text);
    }

    [AvaloniaFact]
    public async Task Enter_on_a_picked_alternative_accepts_the_dialog()
    {
        // A radio button took Enter for itself, so picking an answer with the keyboard then needed Tab to the button (M102a's QA).
        await using var f = ShellFixture.Create();
        var asking = f.Shell.Dialogs.ShowAsync(new DialogRequest("New Tunnel", "Who can open it?", ["Create", "Cancel"])
        {
            Input = "Tunnel",
            Alternatives = [new DialogAlternative("listed", "Only people I list", false), new DialogAlternative("anyone", "Anyone", false)],
            AlternativeRequired = true,
        });
        await DialogFocusedAsync(f);
        f.Press(Key.Enter); // nothing picked: it waits
        Assert.True(f.Shell.Dialogs.IsOpen);

        var radio = f.Window.GetVisualDescendants().OfType<Avalonia.Controls.RadioButton>().First(r => r.IsEffectivelyVisible && r.FindAncestorOfType<DialogView>() is not null);
        radio.Focus();
        f.Press(Key.Space);
        Assert.True(f.Shell.Dialogs.Alternatives[0].IsSelected);
        f.Press(Key.Enter);
        var answer = await asking.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal("Create", answer.Button);
        Assert.Equal(["listed"], answer.Checked);
    }

    [AvaloniaFact]
    public async Task A_dialog_of_alternatives_with_none_picked_is_answered_with_the_keyboard()
    {
        // With nothing picked the focus went nowhere: no arrow, Tab or Escape reached the dialog (M102c's QA).
        await using var f = ShellFixture.Create();
        DialogRequest Request(bool picked) => new("New Tunnel", "Who can open it?", ["Create", "Cancel"])
        {
            Alternatives = [new DialogAlternative("listed", "Only people I list", picked), new DialogAlternative("anyone", "Anyone", false)],
            AlternativeRequired = true,
        };
        string? Picked() => f.Shell.Dialogs.Alternatives.SingleOrDefault(a => a.IsSelected)?.Id;

        var asking = f.Shell.Dialogs.ShowAsync(Request(picked: false));
        await DialogFocusedAsync(f);
        Assert.Null(Picked()); // the focus alone picks nothing
        f.Press(Key.Escape);
        Assert.Equal("Cancel", (await asking.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Button ?? "Cancel");

        asking = f.Shell.Dialogs.ShowAsync(Request(picked: false));
        await DialogFocusedAsync(f);
        f.Press(Key.Down);
        Assert.Equal("listed", Picked());
        f.Press(Key.Down);
        Assert.Equal("anyone", Picked());
        f.Press(Key.Enter);
        Assert.Equal(["anyone"], (await asking.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Checked);

        // One picked already: the arrows go on from it, round the ends.
        asking = f.Shell.Dialogs.ShowAsync(Request(picked: true));
        await DialogFocusedAsync(f);
        f.Press(Key.Up);
        Assert.Equal("anyone", Picked());
        f.Press(Key.Enter);
        Assert.Equal(["anyone"], (await asking.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Checked);
    }

    [AvaloniaFact]
    public async Task The_Enter_that_accepts_a_dialog_presses_nothing_behind_it()
    {
        // New Tunnel, opened from the Start button's menu and accepted with Enter, also started the app: the focus was back
        // on the button when Enter came up, and a split button clicks on that (M102a's QA).
        await using var f = ShellFixture.Create();
        var clicks = 0;
        var button = new Avalonia.Controls.SplitButton { Content = "Start" };
        button.Click += (_, _) => clicks++;
        var host = f.Window.GetVisualDescendants().OfType<Avalonia.Controls.Panel>().First(p => p.IsEffectivelyVisible && p.GetVisualDescendants().OfType<StandardToolbar>().Any());
        host.Children.Add(button);
        ShellFixture.Pump();
        button.Focus();
        Assert.True(button.IsKeyboardFocusWithin);

        var asking = f.Shell.Dialogs.InputAsync("Rename", "New name:", "beta");
        await DialogFocusedAsync(f);
        f.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
        await ShellFixture.PumpUntil(() => button.IsKeyboardFocusWithin, describe: () => $"the focus is on {Focused(f)}");
        f.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
        ShellFixture.Pump();
        Assert.Equal("beta", await asking.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal(0, clicks);

        // The next Enter is the button's.
        f.Press(Key.Enter);
        Assert.Equal(1, clicks);
    }

    [AvaloniaFact]
    public async Task A_dialog_that_leads_to_another_gives_the_focus_back_after_the_last()
    {
        // Rename's name, then its preview: the focus goes back to the editor, not to the first dialog's hidden name box.
        await using var f = ShellFixture.Create();
        var editor = await OpenFocusedAsync(f);

        var name = f.Shell.Dialogs.InputAsync("Rename", "New name for 'beta':", "beta");
        await DialogFocusedAsync(f);
        f.Shell.Dialogs.InputText = "gamma";
        f.Press(Key.Enter);
        Assert.Equal("gamma", await name.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        var preview = f.Shell.Dialogs.ConfirmAsync("Rename 'beta' to 'gamma'", "Changes in 1 file:", "Apply");
        await DialogFocusedAsync(f);
        f.Shell.Dialogs.Cancel();
        Assert.False(await preview.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        await ShellFixture.PumpUntil(() => editor.Editor.TextArea.IsKeyboardFocusWithin, describe: () => $"the focus is on {Focused(f)}");
    }

    [AvaloniaFact]
    public async Task A_dialog_asked_for_while_another_is_open_gives_the_focus_back_after_both()
    {
        // The queue: the second opens as the first closes, with no moment between them where none is open.
        await using var f = ShellFixture.Create();
        var editor = await OpenFocusedAsync(f);

        var first = f.Shell.Dialogs.ConfirmAsync("Save Changes", "Save the changes?", "Save");
        await DialogFocusedAsync(f);
        var second = f.Shell.Dialogs.ConfirmAsync("Reload", "The file changed on disk. Reload it?", "Reload");
        f.Shell.Dialogs.Cancel();
        Assert.False(await first.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        await DialogFocusedAsync(f);

        f.Press(Key.Escape);
        Assert.False(await second.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        await ShellFixture.PumpUntil(() => editor.Editor.TextArea.IsKeyboardFocusWithin, describe: () => $"the focus is on {Focused(f)}");
    }

    [AvaloniaFact]
    public async Task A_dialog_asked_from_a_context_menu_gives_the_focus_back_to_what_the_menu_was_opened_on()
    {
        // Git Changes' Take Current… from the Menu key: the item that asked was in the menu's popup, gone once the
        // dialog closed, so the focus went nowhere and the Menu key did nothing until the row was clicked again.
        await using var f = ShellFixture.Create();
        var editor = await OpenFocusedAsync(f);

        Task<bool>? asking = null;
        var item = new Avalonia.Controls.MenuItem { Header = "Take Current…" };
        item.Click += (_, _) => asking = f.Shell.Dialogs.ConfirmAsync("Take Current for Three.cs?", "The incoming changes to Three.cs will be dropped.", "Take Current");
        var menu = new Avalonia.Controls.ContextMenu { ItemsSource = new[] { item } };
        menu.Open(editor.Editor.TextArea);
        ShellFixture.Pump();
        f.Press(Key.Down);
        ShellFixture.Pump();
        Assert.True(item.IsFocused, $"the focus is on {Focused(f)}, not on the menu's item");

        f.Press(Key.Enter);
        await ShellFixture.PumpUntil(() => asking is not null);
        await DialogFocusedAsync(f);
        f.Press(Key.Escape);
        Assert.False(await asking!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        await ShellFixture.PumpUntil(() => editor.Editor.TextArea.IsKeyboardFocusWithin, describe: () => $"the focus is on {Focused(f)}");
    }

    [AvaloniaFact]
    public async Task A_dialog_asked_from_a_list_s_menu_gives_the_focus_back_to_the_selected_row()
    {
        // Solution Explorer's Discard Changes… (#1016) or Delete from a right-click: that menu opens on the list, which
        // takes no focus itself, so once the question closed the arrows did nothing until the row was clicked again.
        await using var f = ShellFixture.Create();
        var folder = Path.Combine(f.UserData, "App");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        File.WriteAllText(Path.Combine(folder, "b.txt"), "b");
        f.Shell.Trust.Trust(folder);
        await f.Shell.OpenFolderAsync(folder);
        f.Shell.Layout.ShowToolWindow(ViewModels.SolutionExplorerViewModel.ToolWindowId, focus: true);
        await ShellFixture.PumpUntil(() => f.Shell.Explorer.Rows.Any(r => r.Node.Name == "b.txt") && f.Window.GetVisualDescendants().OfType<SolutionExplorerView>().Any());
        var list = f.Window.GetVisualDescendants().OfType<SolutionExplorerView>().Single().GetVisualDescendants().OfType<TreeRowsList>().Single();
        Avalonia.Controls.Control? Row() => f.Shell.Explorer.Rows.FirstOrDefault(r => r.Node.Name == "a.txt") is { } row ? list.ContainerFromItem(row) : null;
        await ShellFixture.PumpUntil(() => Row() is not null, 10, () => $"{f.Shell.Explorer.Rows.Count} rows, the list {list.Bounds}, visible {list.IsEffectivelyVisible}");
        f.Shell.Explorer.Selected = f.Shell.Explorer.Rows.Single(r => r.Node.Name == "a.txt");
        ShellFixture.Pump();

        Task<bool>? asking = null;
        var item = new Avalonia.Controls.MenuItem { Header = "Discard Changes…" };
        item.Click += (_, _) => asking = f.Shell.Dialogs.ConfirmAsync("Discard changes to a.txt?", "The changes to a.txt will be lost.", "Discard");
        var menu = new Avalonia.Controls.ContextMenu { ItemsSource = new[] { item } };
        menu.Open(list);
        ShellFixture.Pump();
        f.Press(Key.Down);
        ShellFixture.Pump();
        Assert.True(item.IsFocused, $"the focus is on {Focused(f)}, not on the menu's item");
        f.Press(Key.Enter);
        await ShellFixture.PumpUntil(() => asking is not null);
        await DialogFocusedAsync(f);
        f.Press(Key.Escape);
        Assert.False(await asking!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        await ShellFixture.PumpUntil(() => Row() is { IsKeyboardFocusWithin: true }, 10, () => $"the focus is on {Focused(f)}");
    }

    [AvaloniaFact]
    public void Shift_F10_opens_the_focused_control_s_menu_as_the_Menu_key_does()
    {
        // The classic IDE's key, which the user guide names for Git Changes and the data tips; Avalonia gives Linux the
        // Menu key alone, so Shift+F10 opened nothing there.
        var button = new Avalonia.Controls.Button { Content = "Three.cs" };
        var window = new Avalonia.Controls.Window { Content = button, Width = 200, Height = 100 };
        window.Show();
        try
        {
            var asked = 0;
            button.ContextRequested += (_, e) =>
            {
                asked++;
                e.Handled = true;
            };
            button.Focus();
            // Shift let go first, then F10 (as xdotool sends it): the menu opens on the press, once.
            window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.None, null);
            window.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.None, null);
            ShellFixture.Pump();
            Assert.Equal(1, asked);

            window.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.None, null);
            ShellFixture.Pump();
            Assert.Equal(2, asked);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_focus_goes_where_the_dialogs_action_moved_it_once_the_dialog_closes()
    {
        // A dialog's choice that opens something (a tool window, another document) has the focus once the dialog closes.
        await using var f = ShellFixture.Create();
        await OpenFocusedAsync(f);

        var asking = f.Shell.Dialogs.ConfirmAsync("Open", "Open the Output window?", "Open");
        await DialogFocusedAsync(f);
        f.Shell.Layout.ShowToolWindow(BuiltIns.OutputWindow, focus: true);
        ShellFixture.Pump();

        // Not while the dialog is open: its Enter would go behind it (M94's QA: Fix with AI's into the file it opened).
        Assert.True(f.Window.FocusManager?.GetFocusedElement() is Visual open && open.FindAncestorOfType<DialogView>() is not null, $"the focus is on {Focused(f)}");

        f.Shell.Dialogs.Cancel();
        Assert.False(await asking.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        await ShellFixture.PumpUntil(() => (f.Window.FocusManager?.GetFocusedElement() as Visual)?.FindAncestorOfType<OutputView>(includeSelf: true) is not null, describe: () => $"the focus is on {Focused(f)}");
    }
}
