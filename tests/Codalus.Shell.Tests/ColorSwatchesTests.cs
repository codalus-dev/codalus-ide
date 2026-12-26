using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Codalus.Shell.Editor;
using Codalus.Workbench.Languages;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Tests;

/// <summary>The squares before CSS colors and the color picker they open (issue 903).</summary>
public sealed class ColorSwatchesTests
{
    private const string Css = ".a {\n  color: #1e90ff;\n  border: 1px solid rgba(255, 0, 0, 0.5);\n}\n#add { background: tan; }\n";

    private static async Task<CodeEditorController> OpenAsync(ShellFixture f, string name = "site.css", string text = Css)
    {
        f.Window.Width = 1200;
        f.Window.Height = 800;
        var path = Path.Combine(f.UserData, name);
        await File.WriteAllTextAsync(path, text, TestContext.Current.CancellationToken);
        await f.Shell.OpenFileAsync(path, preview: false, null);
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Model.Path == path && f.Shell.ActiveEditor.Controller?.Editor.TextArea.TextView.VisualLinesValid == true);
        return f.Shell.ActiveEditor!.Controller!;
    }

    private static string[] Texts(CodeEditorController editor) => [.. editor.ColorSwatches!.Colors.Select(c => editor.Model.Text.GetText(c.Offset, c.Length))];

    /// <summary>How many squares a line draws: its zero-length elements.</summary>
    private static int Squares(CodeEditorController editor, int line)
    {
        var view = editor.Editor.TextArea.TextView;
        view.EnsureVisualLines();
        return view.GetOrConstructVisualLine(editor.Model.Text.GetLineByNumber(line)).Elements.Count(e => e is { DocumentLength: 0, VisualLength: 1 });
    }

    /// <summary>The middle of the square before the text <paramref name="color"/>, in the window.</summary>
    private static Point SquareOf(ShellFixture f, CodeEditorController editor, string color)
    {
        var view = editor.Editor.TextArea.TextView;
        view.EnsureVisualLines();
        var offset = editor.Model.Text.Text.IndexOf(color, StringComparison.Ordinal);
        var middle = view.GetVisualPosition(new TextViewPosition(editor.Model.Text.GetLocation(offset)), VisualYPosition.TextMiddle) - view.ScrollOffset;
        return view.TranslatePoint(new Point(middle.X + 6, middle.Y), f.Window)!.Value;
    }

    private static ColorPicker Picker(ShellFixture f) => f.Window.GetVisualDescendants().OfType<CodeEditorView>().Select(v => v.ColorPicker).OfType<ColorPicker>().FirstOrDefault()!;

    private static async Task<ColorPicker> ClickAsync(ShellFixture f, CodeEditorController editor, string color)
    {
        var at = SquareOf(f, editor, color);
        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseUp(at, MouseButton.Left);
        await ShellFixture.PumpUntil(() => Picker(f) is { IsOpen: true });
        return Picker(f);
    }

    [AvaloniaFact]
    public async Task Each_color_has_a_square_that_follows_the_text_and_isnt_part_of_it()
    {
        await using var f = ShellFixture.Create();
        var editor = await OpenAsync(f);
        Assert.Equal(["#1e90ff", "rgba(255, 0, 0, 0.5)", "tan"], Texts(editor));
        Assert.Equal([0, 1, 1, 0, 1], Enumerable.Range(1, 5).Select(l => Squares(editor, l)));

        // Typing: a new color gets its square, a broken one loses it, and the rest move.
        editor.Model.Text.Insert(0, "b { color: gold }\n");
        editor.Model.Text.Replace(editor.Model.Text.Text.IndexOf("#1e90ff", StringComparison.Ordinal), 7, "#1e90f");
        await ShellFixture.PumpUntil(() => Texts(editor).SequenceEqual(["gold", "rgba(255, 0, 0, 0.5)", "tan"]));
        Assert.Equal([1, 0, 0, 1], Enumerable.Range(1, 4).Select(l => Squares(editor, l)));

        // The arrow keys stop at each letter once, each way: a square is no stop of its own.
        var line = editor.Model.Text.GetLineByNumber(1);
        editor.Editor.TextArea.Focus();
        editor.Editor.CaretOffset = 0;
        for (var i = 1; i <= line.Length; i++)
        {
            f.Window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            Assert.Equal(i, editor.Editor.CaretOffset);
        }

        for (var i = line.Length - 1; i >= 0; i--)
        {
            f.Window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            Assert.Equal(i, editor.Editor.CaretOffset);
        }
    }

    [AvaloniaFact]
    public async Task The_setting_turns_the_squares_off_and_other_languages_have_none()
    {
        await using var f = ShellFixture.Create();
        var code = await OpenAsync(f, "a.js", "var a = { color: '#fff' }; a: red;\n");
        Assert.Empty(code.ColorSwatches!.Colors);
        var editor = await OpenAsync(f);
        await f.Shell.Workbench.Settings.SetAsync(EditorOptions.ColorSwatchesKey, false, SettingScope.User, TestContext.Current.CancellationToken);
        await ShellFixture.PumpUntil(() => Squares(editor, 2) == 0);

        // Edit Color still finds them.
        editor.Editor.CaretOffset = editor.Model.Text.GetLineByNumber(2).Offset;
        await f.Shell.Workbench.Commands.ExecuteAsync("editor.action.editColor", TestContext.Current.CancellationToken);
        await ShellFixture.PumpUntil(() => Picker(f) is { IsOpen: true });
        Assert.Equal(CssColorFormat.Hex, Picker(f).Current.Syntax.Format);
    }

    [AvaloniaFact]
    public async Task A_long_text_is_scanned_off_the_UI_thread_and_a_minified_line_has_no_squares_but_its_colors_can_be_edited()
    {
        await using var f = ShellFixture.Create();
        var editor = await OpenAsync(f, "site.min.css", string.Concat(Enumerable.Repeat("a{color:#fff}", 20_000)));
        await ShellFixture.PumpUntil(() => editor.ColorSwatches!.Colors.Any());
        Assert.Equal(20_000, editor.ColorSwatches!.Colors.Count());
        Assert.Equal(0, Squares(editor, 1)); // AvaloniaEdit draws a line this long as plain text

        editor.Editor.CaretOffset = 0;
        Assert.True(editor.ColorSwatches.PickAtCaret());
        Picker(f).HueBar.Value = 10;
        Assert.StartsWith("a{color:#fff}a{", editor.Model.Text.Text, StringComparison.Ordinal); // white has no hue
        Picker(f).Values[0].Text = "red";
        Assert.StartsWith("a{color:#f00}a{", editor.Model.Text.Text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_click_opens_the_picker_whose_changes_are_one_undo_step()
    {
        await using var f = ShellFixture.Create();
        var editor = await OpenAsync(f);
        var picker = await ClickAsync(f, editor, "#1e90ff");
        Assert.Equal(3, picker.FileColors.Count);

        picker.Area.Focus();
        f.Window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null);
        f.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Assert.Contains("color: #1b80e3;", editor.Model.Text.Text, StringComparison.Ordinal);
        picker.OpacityBar.Value = 50;
        Assert.Contains("color: #1b80e380;", editor.Model.Text.Text, StringComparison.Ordinal);
        await ShellFixture.PumpUntil(() => Texts(editor)[0] == "#1b80e380"); // the square follows

        // Enter keeps the color and gives the focus back.
        f.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await ShellFixture.PumpUntil(() => !picker.IsOpen && editor.Editor.TextArea.IsFocused);
        Assert.Contains("color: #1b80e380;", editor.Model.Text.Text, StringComparison.Ordinal);
        editor.Model.Text.UndoStack.Undo();
        Assert.Equal(Css, editor.Model.Text.Text);
        Assert.False(editor.Model.Text.UndoStack.CanUndo);
    }

    [AvaloniaFact]
    public async Task Escape_puts_the_color_back()
    {
        await using var f = ShellFixture.Create();
        var editor = await OpenAsync(f);
        var picker = await ClickAsync(f, editor, "tan");
        picker.HueBar.Value = 200;
        Assert.DoesNotContain("tan", editor.Model.Text.Text, StringComparison.Ordinal);
        Assert.Equal(CssColorFormat.Hex, picker.Current.Syntax.Format); // no name for the new one

        picker.Values[0].Focus();
        f.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await ShellFixture.PumpUntil(() => !picker.IsOpen);
        Assert.Equal(Css, editor.Model.Text.Text);
        Assert.False(editor.Model.IsModified);
    }

    [AvaloniaFact]
    public async Task The_format_list_converts_the_color_and_the_boxes_take_its_numbers()
    {
        await using var f = ShellFixture.Create();
        var editor = await OpenAsync(f);
        var picker = await ClickAsync(f, editor, "#1e90ff");
        Assert.Single(picker.Values);

        picker.Formats.SelectedIndex = (int)CssColorFormat.Hsl;
        Assert.Contains("color: hsl(209.6 100% 55.9%);", editor.Model.Text.Text, StringComparison.Ordinal);
        Assert.Equal(["209.6", "100", "55.9", "100"], picker.Values.Select(v => v.Text));

        picker.Values[0].Text = "120";
        Assert.Contains("color: hsl(120 100% 55.9%);", editor.Model.Text.Text, StringComparison.Ordinal);
        picker.Values[1].Focus();
        f.Window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null);
        Assert.Contains("color: hsl(120 90% 55.9%);", editor.Model.Text.Text, StringComparison.Ordinal);
        picker.Values[3].Text = "25";
        Assert.Contains("color: hsl(120 90% 55.9% / 25%);", editor.Model.Text.Text, StringComparison.Ordinal);

        // The list, closed with Escape, gives the focus back to the picker, which stays open; what's typed doesn't reach the code.
        picker.Formats.Focus();
        f.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        await ShellFixture.PumpUntil(() => picker.Formats.IsDropDownOpen);
        f.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await ShellFixture.PumpUntil(() => !picker.Formats.IsDropDownOpen && picker.Formats.IsFocused);
        Assert.True(picker.IsOpen);

        // Text that isn't a number changes nothing; a whole color pasted does.
        picker.Values[1].Text = "x";
        Assert.Contains("invalid", picker.Values[1].Classes);
        Assert.Contains("color: hsl(120 90% 55.9% / 25%);", editor.Model.Text.Text, StringComparison.Ordinal);
        picker.Values[1].Text = "rgb(255 0 0)";
        Assert.Contains("color: hsl(0 100% 50%);", editor.Model.Text.Text, StringComparison.Ordinal);

        // Down to a gray and back, the hue stays.
        picker.HueBar.Value = 200;
        picker.Area.Focus();
        for (var i = 0; i < 11; i++)
        {
            f.Window.KeyPress(Key.Left, RawInputModifiers.Shift, PhysicalKey.ArrowLeft, null);
        }

        Assert.Contains("color: hsl(200 0% 100%);", editor.Model.Text.Text, StringComparison.Ordinal);
        f.Window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
        Assert.Contains("color: hsl(200 100% 95%);", editor.Model.Text.Text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task An_edit_from_elsewhere_closes_the_picker()
    {
        await using var f = ShellFixture.Create();
        var editor = await OpenAsync(f);
        var picker = await ClickAsync(f, editor, "#1e90ff");
        editor.Model.Text.Insert(0, "/* x */\n");
        Assert.False(picker.IsOpen);
        picker.HueBar.Value = 10;
        Assert.Equal("/* x */\n" + Css, editor.Model.Text.Text);
    }

    [AvaloniaFact]
    public async Task Read_only_text_shows_its_colors_but_doesnt_change_them()
    {
        await using var f = ShellFixture.Create();
        var editor = await OpenAsync(f);
        editor.Editor.IsReadOnly = true;
        var at = SquareOf(f, editor, "#1e90ff");
        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseUp(at, MouseButton.Left);
        Assert.Equal(1, Squares(editor, 2));
        Assert.False(editor.ColorSwatches!.PickAtCaret());
        Assert.False(Picker(f) is { IsOpen: true });
        Assert.Equal(Css, editor.Model.Text.Text);
    }

    [AvaloniaFact]
    public async Task Shift_click_writes_the_color_in_the_next_format()
    {
        await using var f = ShellFixture.Create();
        var editor = await OpenAsync(f);
        foreach (var expected in new[] { "rgb(30 144 255)", "hsl(209.6 100% 55.9%)", "hwb(209.6 11.8% 0%)" })
        {
            var at = SquareOf(f, editor, Texts(editor)[0]);
            f.Window.MouseDown(at, MouseButton.Left, RawInputModifiers.Shift);
            f.Window.MouseUp(at, MouseButton.Left, RawInputModifiers.Shift);
            await ShellFixture.PumpUntil(() => Texts(editor)[0] == expected, describe: () => string.Join(" | ", Texts(editor)));
        }

        Assert.DoesNotContain(f.Window.GetVisualDescendants().OfType<CodeEditorView>(), v => v.ColorPicker is { IsOpen: true });
    }
}
