using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using Codalus.Shell.Controls;
using Codalus.Shell.Editor;

namespace Codalus.Shell.Tests;

/// <summary>
/// Dragging with Alt (Option on macOS) selects a box on every platform. AvaloniaEdit's own modifier is Control on macOS,
/// which is Go to Definition here, so Option+drag made a normal selection.
/// </summary>
public sealed class BoxSelectionTests
{
    [AvaloniaFact]
    public void The_app_sets_Alt_at_startup() => Assert.Equal(KeyModifiers.Alt, HotkeyConfiguration.BoxSelectionModifiers);

    [AvaloniaTheory]
    [InlineData(RawInputModifiers.Alt, true)]
    [InlineData(RawInputModifiers.Alt | RawInputModifiers.Shift, true)]
    [InlineData(RawInputModifiers.None, false)]
    public void Dragging_with_Alt_selects_a_box_where_the_editor_component_defaults_to_Control(RawInputModifiers modifiers, bool box)
    {
        var editor = new TextEditor { Document = new TextDocument("abcdefghijkl\nabcdefghijkl\nabcdefghijkl\n"), FontFamily = MarkdownRenderer.Monospace };
        var window = new Window { Content = editor, Width = 600, Height = 300 };
        try
        {
            // As AvaloniaEdit starts on macOS, whichever platform the test runs on.
            typeof(HotkeyConfiguration).GetProperty(nameof(HotkeyConfiguration.BoxSelectionModifiers))!.GetSetMethod(nonPublic: true)!.Invoke(null, [KeyModifiers.Control]);
            AvaloniaEditBoxSelection.Configure();

            window.Show();
            ShellFixture.RenderFrame(window);
            var view = editor.TextArea.TextView;
            view.EnsureVisualLines();
            Point At(int line, int column) =>
                view.TranslatePoint(view.GetVisualPosition(new TextViewPosition(line, column), AvaloniaEdit.Rendering.VisualYPosition.LineMiddle) - view.ScrollOffset, window)!.Value;

            window.MouseDown(At(1, 4), MouseButton.Left, modifiers);
            window.MouseMove(At(2, 6), modifiers | RawInputModifiers.LeftMouseButton);
            window.MouseMove(At(3, 9), modifiers | RawInputModifiers.LeftMouseButton);
            window.MouseUp(At(3, 9), MouseButton.Left, modifiers);

            Assert.Equal(box, editor.TextArea.Selection is RectangleSelection);
            Assert.Equal(box ? "defgh\ndefgh\ndefgh" : "defghijkl\nabcdefghijkl\nabcdefgh", editor.TextArea.Selection.GetText().ReplaceLineEndings("\n"));
        }
        finally
        {
            AvaloniaEditBoxSelection.Configure();
            window.Close();
        }
    }
}
