using Avalonia.Input;
using AvaloniaEdit.Editing;
using Codalus.Shell.Editor;

namespace Codalus.Shell.Tests;

/// <summary>
/// Regression tests for rectangular (box) selection modifier configuration: AvaloniaEdit defaults
/// <see cref="HotkeyConfiguration.BoxSelectionModifiers"/> to <see cref="KeyModifiers.Control"/> on macOS,
/// which collides with Go to Definition and leaves Option (<see cref="KeyModifiers.Alt"/>)+Drag doing a normal selection.
/// </summary>
public sealed class BoxSelectionTests
{
    [Fact]
    public void Box_selection_uses_Alt_modifier_on_every_platform()
    {
        AvaloniaEditBoxSelection.Configure();

        Assert.Equal(KeyModifiers.Alt, HotkeyConfiguration.BoxSelectionModifiers);
    }
}
