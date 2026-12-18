using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Codalus.Platform;
using Codalus.Workbench.Keybindings;
using Xunit;

namespace Codalus.Shell.Tests;

/// <summary>
/// A key bound to a command and pressed with Alt (Alt+., Alt+F6, Alt+[ while debugging) left the menu bar open, as if
/// Alt had been pressed alone, and the menu took the keys typed next (the 1.4 QA pass): Avalonia runs the window's
/// tunneling handlers newest first, so the key bindings took the key before its access key handler heard of it.
/// </summary>
public sealed class AltChordMenuTests
{
    [AvaloniaFact]
    public async Task A_key_binding_pressed_with_Alt_leaves_the_menu_closed_and_Alt_alone_still_opens_it()
    {
        await using var f = ShellFixture.Create();
        var window = f.Window;
        ShellFixture.Pump();
        var menu = window.FindControl<Menu>("MenuBar")!;
        var ran = 0;
        f.Shell.Workbench.Commands.Executed += (_, e) => ran += e.CommandId == "workbench.focusNextPane" ? 1 : 0;

        // Alt+F6 (Next Pane) runs its command, and on Alt's release the menu stays shut with no underlined letters.
        window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
        Assert.True(window.GetValue(Avalonia.Controls.Primitives.AccessText.ShowAccessKeyProperty), "Alt shows the menu's access keys");
        window.KeyPress(Key.F6, RawInputModifiers.Alt, PhysicalKey.F6, null);
        window.KeyRelease(Key.F6, RawInputModifiers.Alt, PhysicalKey.F6, null);
        window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
        ShellFixture.Pump();
        Assert.Equal(1, ran);
        Assert.False(menu.IsOpen, "Alt+F6 opened the menu bar on Alt's release");
        Assert.False(window.GetValue(Avalonia.Controls.Primitives.AccessText.ShowAccessKeyProperty), "the access keys stayed underlined after Alt+F6");

        // Alt pressed alone still opens the menu bar, and Esc closes it, even while a toast shows: its Esc binding
        // (Hide Notifications) took the key and left the menu open (macOS nightly, run 50232387652).
        f.Shell.Workbench.Notifications.Info("Done.");
        await ShellFixture.PumpUntil(() => f.Shell.Workbench.Context.GetValue("toastsVisible") is true);
        window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
        window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
        ShellFixture.Pump();
        // macOS's menus are the system's: the window's menu bar is hidden there, and Option alone leaves it shut
        // (A_hidden_menu_bar_as_on_macOS_neither_opens_on_Alt_nor_keeps_Esc).
        Assert.Equal(menu.IsVisible, menu.IsOpen);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        ShellFixture.Pump();
        Assert.False(menu.IsOpen);
    }

    /// <summary>
    /// A menu opened and closed item by item (as the smoke test's menu steps do) leaves the menu bar marked open: the
    /// key bindings still run, where the check that lets an open menu bar keep Esc took every key from them (PR #807's
    /// smoke, run 50246397167: Ctrl+Space and every chord timed out).
    /// </summary>
    [AvaloniaFact]
    public async Task A_menu_bar_left_marked_open_leaves_the_keys_but_Esc_to_their_bindings()
    {
        await using var f = ShellFixture.Create();
        var window = f.Window;
        ShellFixture.Pump();
        var menu = window.FindControl<Menu>("MenuBar")!;
        if (OperatingSystem.IsMacOS())
        {
            // macOS's menus are the system's, so the window's menu bar is hidden and empty, and has no item to open.
            Assert.False(menu.IsVisible);
            Assert.Empty(menu.Items);
            return;
        }

        var top = menu.Items.OfType<MenuItem>().First();
        top.Open();
        ShellFixture.Pump();
        top.Close();
        ShellFixture.Pump();
        Assert.True(menu.IsOpen, "the menu bar is no longer left marked open, so this test no longer reproduces the smoke's state");

        var ran = 0;
        f.Shell.Workbench.Commands.Executed += (_, e) => ran += e.CommandId == "workbench.showCommandPalette" ? 1 : 0;
        window.KeyPress(Key.P, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.P, null);
        window.KeyRelease(Key.P, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.P, null);
        await ShellFixture.PumpUntil(() => ran == 1, 10, () => $"ran {ran}, menu open {menu.IsOpen}");
    }

    /// <summary>
    /// On macOS the menus are the system's (a native menu), and the window's own menu bar is hidden and empty: Option
    /// pressed alone marked it open all the same, and Esc, kept for an open menu bar, then reached neither it nor its
    /// bindings (macOS, the 1.4.0 dry run 50267967392). A hidden menu bar doesn't open, and Esc runs its binding.
    /// </summary>
    [AvaloniaFact]
    public async Task A_hidden_menu_bar_as_on_macOS_neither_opens_on_Alt_nor_keeps_Esc()
    {
        await using var f = ShellFixture.Create();
        var window = f.Window;
        ShellFixture.Pump();
        var menu = window.FindControl<Menu>("MenuBar")!;
        menu.IsVisible = false;
        menu.Items.Clear();
        ShellFixture.Pump();

        f.Shell.Workbench.Notifications.Info("Done.");
        await ShellFixture.PumpUntil(() => f.Shell.Workbench.Context.GetValue("toastsVisible") is true);
        window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
        window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
        ShellFixture.Pump();
        Assert.False(menu.IsOpen, "Alt alone opened the hidden menu bar");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await ShellFixture.PumpUntil(() => f.Shell.Workbench.Context.GetValue("toastsVisible") is not true, 10, () => $"menu open {menu.IsOpen}");
    }

    /// <summary>
    /// Alt+[ and Alt+] belong to Step Back and Step Forward for the whole debug session: where they can't go (another
    /// engine, no recording), the key isn't left to the editor, which typed the bracket into the source (the 1.4 QA
    /// pass), and the status bar says why nothing happened.
    /// </summary>
    [AvaloniaFact]
    public async Task Alt_brackets_say_Step_Back_is_unavailable_instead_of_typing_a_bracket()
    {
        await using var f = ShellFixture.Create();
        var window = f.Window;
        ShellFixture.Pump();
        string? CommandFor(string keys) => f.Shell.Workbench.Keybindings.Peek(KeyChord.Parse(keys, PlatformInfo.Current)).Rule?.Command;
        Assert.Null(CommandFor("alt+["));

        f.Shell.Workbench.Context.Set("debugActive", true);
        Assert.Equal(false, f.Shell.Workbench.Context.GetValue("debugCanStepBack") ?? false);
        Assert.Equal("debug.stepBack", CommandFor("alt+["));
        Assert.Equal("debug.stepForward", CommandFor("alt+]"));

        var menu = window.FindControl<Menu>("MenuBar")!;
        window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
        window.KeyPress(Key.OemOpenBrackets, RawInputModifiers.Alt, PhysicalKey.BracketLeft, "[");
        window.KeyRelease(Key.OemOpenBrackets, RawInputModifiers.Alt, PhysicalKey.BracketLeft, "[");
        window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
        await ShellFixture.PumpUntil(() => f.Shell.StatusBar.Message?.Contains("is not available right now", StringComparison.Ordinal) == true, 10, () => f.Shell.StatusBar.Message ?? "(no message)");
        Assert.Contains("Step Back", f.Shell.StatusBar.Message, StringComparison.Ordinal);
        Assert.False(menu.IsOpen);
        f.Shell.Workbench.Context.Set("debugActive", false);
    }
}
