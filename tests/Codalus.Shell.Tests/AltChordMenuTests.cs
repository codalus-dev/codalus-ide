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
/// tunneling handlers newest first, so the key bindings took the key before its access key handler heard of it. On
/// macOS, where the menus are in the global menu bar, Option alone leaves the window's hidden menu bar alone.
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

        // On macOS the menus are in the global menu bar and the window's is hidden: Option alone neither underlines access
        // keys nor opens the hidden menu bar, which Esc then couldn't close (develop's run 50232387652).
        var mac = OperatingSystem.IsMacOS();

        // Alt+F6 (Next Pane) runs its command, and on Alt's release the menu stays shut with no underlined letters.
        window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
        Assert.True(window.GetValue(Avalonia.Controls.Primitives.AccessText.ShowAccessKeyProperty) != mac, mac ? "Option underlined access keys on macOS" : "Alt shows the menu's access keys");
        window.KeyPress(Key.F6, RawInputModifiers.Alt, PhysicalKey.F6, null);
        window.KeyRelease(Key.F6, RawInputModifiers.Alt, PhysicalKey.F6, null);
        window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
        ShellFixture.Pump();
        Assert.Equal(1, ran);
        Assert.False(menu.IsOpen, "Alt+F6 opened the menu bar on Alt's release");
        Assert.False(window.GetValue(Avalonia.Controls.Primitives.AccessText.ShowAccessKeyProperty), "the access keys stayed underlined after Alt+F6");

        // Alt pressed alone still opens the menu bar, and Esc closes it, even while a toast shows: its Esc binding
        // (Hide Notifications) took the key and left the menu open (macOS nightly, run 50232387652). On macOS Option
        // alone leaves the hidden menu bar closed.
        f.Shell.Workbench.Notifications.Info("Done.");
        await ShellFixture.PumpUntil(() => f.Shell.Workbench.Context.GetValue("toastsVisible") is true);
        window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
        window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
        ShellFixture.Pump();
        if (mac)
        {
            Assert.False(menu.IsOpen, "Option alone opened the hidden menu bar on macOS");
            Assert.False(window.GetValue(Avalonia.Controls.Primitives.AccessText.ShowAccessKeyProperty), "Option alone underlined access keys on macOS");
            return;
        }

        Assert.True(menu.IsOpen, "Alt alone didn't open the menu bar after Alt+F6");

        // The menu closes on an Esc that reaches it from its focused item: should it stay open, the failure says where the
        // focus was, where Esc went and what took it (how macOS's hidden menu bar was found, develop's run 50232387652).
        static string Name(object? o) => o is Control c ? $"{c.GetType().Name}{(string.IsNullOrEmpty(c.Name) ? "" : "#" + c.Name)}" : o?.GetType().Name ?? "nothing";
        var focusBefore = Name(window.FocusManager?.GetFocusedElement());
        var route = new List<string>();
        void Heard(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                route.Add($"{e.Route}: {Name(sender)} (source {Name(e.Source)}, handled {e.Handled})");
            }
        }

        var commands = new List<string>();
        f.Shell.Workbench.Commands.Executed += (_, e) => commands.Add(e.CommandId);
        window.AddHandler(InputElement.KeyDownEvent, Heard, Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        menu.AddHandler(InputElement.KeyDownEvent, Heard, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        ShellFixture.Pump();
        var first = menu.Items.OfType<MenuItem>().FirstOrDefault();
        Assert.False(menu.IsOpen, $"Esc left the menu bar open. The focus before Esc: {focusBefore}; Esc went: [{string.Join("; ", route)}]; "
            + $"commands run: [{string.Join(", ", commands)}]; toasts shown: {f.Shell.Workbench.Context.GetValue("toastsVisible") ?? false}; "
            + $"the first menu: {(first is null ? "none" : $"focusable {first.Focusable}, visible {first.IsEffectivelyVisible}, enabled {first.IsEffectivelyEnabled}, selected {menu.SelectedItem == first}")}; "
            + $"the focus now: {Name(window.FocusManager?.GetFocusedElement())}");
    }

    /// <summary>
    /// Alt+drag selects a box in the editor, and on Alt's release the menu bar opened as if Alt had been pressed alone: the
    /// next letter typed ran a menu instead of replacing the box. The same for Alt pressed in the middle of a drag.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_drag_with_Alt_leaves_the_menu_closed_and_Alt_alone_still_opens_it(bool altFirst)
    {
        await using var f = ShellFixture.Create();
        var window = f.Window;
        ShellFixture.Pump();
        var menu = window.FindControl<Menu>("MenuBar")!;
        var from = new Avalonia.Point(window.Bounds.Width / 2, window.Bounds.Height / 2);
        var to = from + new Avalonia.Point(40, 30);

        if (altFirst)
        {
            window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.Alt);
        }
        else
        {
            window.MouseDown(from, MouseButton.Left);
            window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
        }

        window.MouseMove(to, RawInputModifiers.Alt | RawInputModifiers.LeftMouseButton);
        window.MouseUp(to, MouseButton.Left, RawInputModifiers.Alt);
        window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
        ShellFixture.Pump();
        Assert.False(menu.IsOpen, "Alt+drag opened the menu bar on Alt's release");
        Assert.False(window.GetValue(Avalonia.Controls.Primitives.AccessText.ShowAccessKeyProperty), "the access keys stayed underlined after Alt+drag");

        // Moving the pointer with no button down isn't a drag: Alt alone still opens the menu bar (never on macOS).
        window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
        window.MouseMove(from, RawInputModifiers.Alt);
        window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
        ShellFixture.Pump();
        Assert.Equal(!OperatingSystem.IsMacOS(), menu.IsOpen);
    }

    /// <summary>
    /// A menu opened and closed item by item (as the smoke test's menu steps do) leaves the menu bar marked open: the
    /// key bindings still run, where the check that lets an open menu bar keep Esc took every key from them (PR #807's
    /// smoke, run 50246397167: Ctrl+Space and every chord timed out).
    /// </summary>
    [AvaloniaFact]
    public async Task A_menu_bar_left_marked_open_leaves_the_keys_but_Esc_to_their_bindings()
    {
        // The window's menu bar is hidden and empty on macOS, where the menus are in the global menu bar (MenuBuilder).
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "The window's menu bar has no items on macOS: its menus are in the global menu bar.");
        await using var f = ShellFixture.Create();
        var window = f.Window;
        ShellFixture.Pump();
        var menu = window.FindControl<Menu>("MenuBar")!;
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
