using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;

namespace Codalus.Shell.Tests;

/// <summary>
/// The caret on the line before a CodeLens row: the row is drawn as the end of that line's visual line (under its text),
/// so the caret commands that go to "the end of the line" must stop at the line's text, not at the row's end (issue 693).
/// On an empty line above a property, Up put the caret after the row's titles, where <c>///</c> then went to the line's
/// first column, and Down stopped on that line's end before the property (issue 694): Up and Down step over the row.
/// </summary>
public sealed class CodeLensCaretTests
{
    private const string Source = """
        namespace Contoso;

        public interface IWorker
        {
            /// <summary>
            /// Do something
            /// </summary>
            Task DoSomethingAsync();
        }

        """;

    private const string Members = """
        namespace Contoso;

        public class MyClass
        {

            public bool IsExecuting { get; set; }

            /// <summary>Runs the job.</summary>
            public void Run() { }
        }

        """;

    [AvaloniaFact]
    public async Task End_on_the_line_before_a_CodeLens_row_stops_at_its_text()
    {
        await using var f = ShellFixture.Create();
        var (editor, summary) = await OpenAsync(f);
        var line = editor.Model.Text.GetLineByNumber(summary);

        // End, from the middle of "/// </summary>": after its '>', drawn on the line's own row.
        editor.Editor.CaretOffset = line.Offset + line.Length / 2;
        f.Press(Key.End);
        AssertAtEnd(editor, summary);

        // Shift+End selects to the same place, and End again stays there.
        editor.Editor.CaretOffset = line.Offset + line.Length / 2;
        f.Press(Key.End, RawInputModifiers.Shift);
        Assert.Equal(line.EndOffset, editor.Editor.SelectionStart + editor.Editor.SelectionLength);
        AssertAtEnd(editor, summary);
        editor.Editor.TextArea.ClearSelection();
        f.Press(Key.End);
        AssertAtEnd(editor, summary);

        // The keyboard schemes' Cursor to Line End command (Emacs's Ctrl+E) moves the same way.
        editor.Editor.CaretOffset = line.Offset;
        editor.MoveCaret(Editor.CaretMove.LineEnd);
        AssertAtEnd(editor, summary);

        // Right from the end goes on to the next line's start, Left comes back to the end.
        f.Press(Key.Right);
        Assert.Equal(summary + 1, editor.Editor.TextArea.Caret.Line);
        Assert.Equal(1, editor.Editor.TextArea.Caret.Column);
        f.Press(Key.Left);
        AssertAtEnd(editor, summary);
    }

    [AvaloniaFact]
    public async Task Up_onto_an_empty_line_above_a_property_puts_the_caret_before_its_CodeLens_row()
    {
        await using var f = ShellFixture.Create();
        var editor = await OpenMembersAsync(f);
        var property = Line("IsExecuting");
        editor.Editor.CaretOffset = Members.IndexOf("set; }", StringComparison.Ordinal) + "set;".Length;

        editor.MoveCaret(Editor.CaretMove.Up);
        ShellFixture.Pump();
        Assert.True(editor.Editor.TextArea.Caret.Line == property - 1 && editor.Editor.TextArea.Caret.VisualColumn == 0 && CaretRow(editor) == 0, Describe(editor));

        // Down from it goes to the property in one press (not to the row, and back to the empty line's end).
        editor.MoveCaret(Editor.CaretMove.Down);
        Assert.True(editor.Editor.TextArea.Caret.Line == property, Describe(editor));
        editor.MoveCaret(Editor.CaretMove.Up);
        editor.MoveCaret(Editor.CaretMove.Up);
        Assert.True(editor.Editor.TextArea.Caret.Line == property - 2, Describe(editor));
    }

    [AvaloniaFact]
    public async Task Up_and_Down_over_a_CodeLens_row_keep_their_column()
    {
        await using var f = ShellFixture.Create();
        var editor = await OpenMembersAsync(f);
        var run = Line("void Run");
        var comment = editor.Model.Text.GetLineByNumber(run - 1);

        // Down and Up keep the column they started from, past the row in one press each way.
        editor.Editor.CaretOffset = comment.Offset + 6;
        var caret = editor.Editor.TextArea.Caret;
        editor.MoveCaret(Editor.CaretMove.Down);
        Assert.True(caret.Line == run && caret.Column == 7, Describe(editor));
        editor.MoveCaret(Editor.CaretMove.Up);
        Assert.True(caret.Line == run - 1 && caret.Column == 7, Describe(editor));

        // Shift+Down selects to the same column on the member's line.
        editor.SetMark();
        editor.MoveCaret(Editor.CaretMove.Down);
        var member = editor.Model.Text.GetLineByNumber(run);
        Assert.Equal(editor.Model.Text.GetText(comment.Offset + 6, member.Offset + 6 - (comment.Offset + 6)), editor.Editor.SelectedText);
        editor.CancelMark();
    }

    private static async Task<(Editor.CodeEditorController Editor, int Summary)> OpenAsync(ShellFixture f)
    {
        var path = Path.Combine(f.UserData, "IWorker.cs");
        await File.WriteAllTextAsync(path, Source.ReplaceLineEndings("\n"), TestContext.Current.CancellationToken);
        var document = await f.Shell.OpenFileAsync(path, preview: false, null);
        await ShellFixture.PumpUntil(() => document?.Controller is not null);
        var editor = document!.Controller!;
        const int Summary = 7; // "/// </summary>", the line before the method's
        await ShellFixture.PumpUntil(() => editor.Insights.LensRowAbove(Summary + 1) is not null, seconds: 60, describe: () => editor.Insights.DescribeLenses());
        var view = editor.Editor.TextArea.TextView;
        await ShellFixture.PumpUntil(() =>
        {
            view.EnsureVisualLines();
            return view.GetVisualLine(Summary) is { TextLines.Count: > 1 };
        }, describe: () => $"lines {view.GetVisualLine(Summary)?.TextLines.Count}");
        editor.Editor.Focus();
        ShellFixture.Pump();
        return (editor, Summary);
    }

    /// <summary>The caret is at the end of <paramref name="number"/>'s text, and drawn on its first row (not the CodeLens row).</summary>
    private static void AssertAtEnd(Editor.CodeEditorController editor, int number)
    {
        var area = editor.Editor.TextArea;
        var line = editor.Model.Text.GetLineByNumber(number);
        Assert.Equal(line.EndOffset, area.Caret.Offset);
        var view = area.TextView;
        view.EnsureVisualLines();
        var visual = view.GetVisualLine(number)!;
        var position = area.Caret.Position;
        Assert.Same(visual.TextLines[0], visual.GetTextLine(position.VisualColumn, position.IsAtEndOfLine));
        var drawn = view.GetVisualPosition(position, VisualYPosition.LineTop);
        Assert.Equal(visual.VisualTop, drawn.Y, 3);
        Assert.Equal(visual.GetVisualPosition(visual.GetVisualColumn(line.Length), VisualYPosition.LineTop).X, drawn.X, 3);
    }

    private static async Task<Editor.CodeEditorController> OpenMembersAsync(ShellFixture f)
    {
        var path = Path.Combine(f.UserData, "MyClass.cs");
        await File.WriteAllTextAsync(path, Members, TestContext.Current.CancellationToken);
        var document = await f.Shell.OpenFileAsync(path, preview: false, null);
        Assert.NotNull(document);
        await ShellFixture.PumpUntil(() => document.Controller is not null);
        var editor = document.Controller!;
        editor.Editor.TextArea.Focus();
        await ShellFixture.PumpUntil(() => editor.Insights.LensRowAbove(Line("IsExecuting")) is not null && editor.Insights.LensRowAbove(Line("void Run")) is not null,
            seconds: 30, describe: () => editor.Insights.DescribeLenses());
        return editor;
    }

    /// <summary>The one-based line holding <paramref name="marker"/>.</summary>
    private static int Line(string marker) => Members[..Members.IndexOf(marker, StringComparison.Ordinal)].Count(c => c == '\n') + 1;

    /// <summary>Which of its visual line's text lines the caret is drawn on: 0 is the line's own text, the CodeLens row is after it.</summary>
    private static int CaretRow(Editor.CodeEditorController editor)
    {
        var caret = editor.Editor.TextArea.Caret.Position;
        var visualLine = editor.Editor.TextArea.TextView.GetOrConstructVisualLine(editor.Model.Text.GetLineByNumber(caret.Line));
        return visualLine.TextLines.IndexOf(visualLine.GetTextLine(caret.VisualColumn, caret.IsAtEndOfLine));
    }

    private static string Describe(Editor.CodeEditorController editor)
    {
        var caret = editor.Editor.TextArea.Caret.Position;
        var visualLine = editor.Editor.TextArea.TextView.GetOrConstructVisualLine(editor.Model.Text.GetLineByNumber(caret.Line));
        return $"caret line {caret.Line}, column {caret.Column}, visual column {caret.VisualColumn} of {visualLine.VisualLength}, row {CaretRow(editor)} of {visualLine.TextLines.Count}";
    }
}
