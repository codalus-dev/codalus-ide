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

        // Alt pressed alone still opens the menu bar, and Esc closes it.
        window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
        window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
        ShellFixture.Pump();
        Assert.True(menu.IsOpen, "Alt alone didn't open the menu bar after Alt+F6");

        // Esc left the menu bar open on macOS alone (develop's run 50232387652, the test's first macOS run): the menu
        // closes on an Esc that reaches it from the focused item, so the failure says where the focus was, where Esc went
        // and what took it.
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
