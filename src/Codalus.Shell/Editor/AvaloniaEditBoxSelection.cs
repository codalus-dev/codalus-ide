using System.Runtime.CompilerServices;
using Avalonia.Input;
using AvaloniaEdit.Editing;

namespace Codalus.Shell.Editor;

/// <summary>
/// AvaloniaEdit sets <see cref="HotkeyConfiguration.BoxSelectionModifiers"/> to <see cref="KeyModifiers.Control"/> on
/// macOS (with a non-public setter), which conflicts with Codalus's <c>Ctrl</c>/<c>Cmd</c>+Click Go to Definition and
/// leaves Option (<c>Alt</c>)+Drag doing a normal selection. Set it to <see cref="KeyModifiers.Alt"/> on all platforms
/// so <c>Alt</c>+Drag (Option+Drag on macOS) performs rectangular selection, as in the classic IDE and as
/// <see cref="MultiCaretController"/> expects. The modifiers are a static of AvaloniaEdit's: once, at startup, is enough.
/// </summary>
internal static class AvaloniaEditBoxSelection
{
    public static void Configure()
    {
        if (HotkeyConfiguration.BoxSelectionModifiers == KeyModifiers.Alt)
        {
            return;
        }

        try
        {
            SetBoxSelectionModifiers(null, KeyModifiers.Alt);
        }
        catch (MissingMethodException)
        {
            // Another AvaloniaEdit without that setter.
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "set_BoxSelectionModifiers")]
    private static extern void SetBoxSelectionModifiers(
        [UnsafeAccessorType("AvaloniaEdit.Editing.HotkeyConfiguration, AvaloniaEdit")] object? target,
        KeyModifiers value);
}
