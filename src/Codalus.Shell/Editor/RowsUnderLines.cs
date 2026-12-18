using Avalonia;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using LogicalDirection = AvaloniaEdit.Document.LogicalDirection;

namespace Codalus.Shell.Editor;

/// <summary>
/// An element that draws rows under its line's text (the next line's CodeLens row, the room kept for the
/// change peek): text lines of the visual line that hold none of the document.
/// </summary>
internal interface IRowsUnderLine
{
    /// <summary>The visual column of the line break that ends the line's own text, the rows after it; -1 without rows.</summary>
    int BreakColumn { get; }
}

/// <summary>
/// Up and Down (and Shift+Up, Shift+Down) step over the rows under a line (<see cref="IRowsUnderLine"/>): AvaloniaEdit moves
/// to the visual line's next text line, which is such a row, and the caret only has the line's end there, so Down went no
/// further than the line's end, and Up from the line below stopped on the line above's end, not at its column (issue 694).
/// Other moves, and lines without such rows, are AvaloniaEdit's own.
/// </summary>
internal static class RowsUnderLines
{
    /// <summary>
    /// Puts the moves ahead of AvaloniaEdit's in <paramref name="area"/>'s command bindings, each executable only where it
    /// steps over rows (a binding that runs is the command's last), so AvaloniaEdit's binding moves everywhere else;
    /// disposing takes them out.
    /// </summary>
    public static IDisposable Attach(TextArea area)
    {
        RoutedCommandBinding[] bindings =
        [
            Binding(EditingCommands.MoveUpByLine, down: false, extend: false),
            Binding(EditingCommands.MoveDownByLine, down: true, extend: false),
            Binding(EditingCommands.SelectUpByLine, down: false, extend: true),
            Binding(EditingCommands.SelectDownByLine, down: true, extend: true),
        ];
        foreach (var binding in bindings.Reverse())
        {
            area.CommandBindings.Insert(0, binding);
        }

        return new Detach(area, bindings);
    }

    /// <summary>How many of a visual line's text lines hold the document's text (the rest are rows under it).</summary>
    internal static int TextRows(VisualLine line) =>
        line.Elements.Count > 0 && line.Elements[^1] is IRowsUnderLine { BreakColumn: >= 0 and var column }
            ? line.TextLines.IndexOf(line.GetTextLine(column)) + 1
            : line.TextLines.Count;

    /// <summary>
    /// The caret stop of an element that isn't part of the document but is where a line starts or ends: the one column
    /// <paramref name="stop"/>, whichever way the caret comes; -1 when it moves away from it. With the element's
    /// <c>HandlesLineBorders</c>, it is the line's own start or end, so the caret is never drawn in the element.
    /// </summary>
    internal static int StopAt(int stop, int visualColumn, LogicalDirection direction) =>
        direction == LogicalDirection.Forward ? (visualColumn < stop ? stop : -1) : (visualColumn > stop ? stop : -1);

    private static RoutedCommandBinding Binding(RoutedCommand command, bool down, bool extend) => new(
        command,
        (sender, _) =>
        {
            if (sender is TextArea area && Target(area, down) is { } target)
            {
                Move(area, target, extend);
            }
        },
        (sender, e) => e.CanExecute = sender is TextArea area && Target(area, down) is not null);

    /// <summary>
    /// Where a line up or down goes when AvaloniaEdit's move would put the caret on rows under a line: the text line past
    /// them, and the caret's own; null where AvaloniaEdit's move is right.
    /// </summary>
    private static Step? Target(TextArea area, bool down)
    {
        if (area.Document is not { } document || area.Selection is RectangleSelection)
        {
            return null;
        }

        var view = area.TextView;
        var caret = area.Caret.Position;
        var visualLine = view.GetOrConstructVisualLine(document.GetLineByNumber(caret.Line));
        var textLine = visualLine.GetTextLine(caret.VisualColumn, caret.IsAtEndOfLine);
        var index = visualLine.TextLines.IndexOf(textLine);
        VisualLine targetLine;
        TextLine target;
        if (down)
        {
            // From the line's last text line onto its rows: on to the next line's first.
            if (index + 1 != TextRows(visualLine) || index + 1 >= visualLine.TextLines.Count || visualLine.LastDocumentLine.NextLine is not { } next)
            {
                return null;
            }

            targetLine = view.GetOrConstructVisualLine(next);
            target = targetLine.TextLines[0];
        }
        else
        {
            // From the line's first text line onto the rows under the line above: on to that line's last text line.
            if (index != 0 || visualLine.FirstDocumentLine.PreviousLine is not { } previous)
            {
                return null;
            }

            targetLine = view.GetOrConstructVisualLine(previous);
            var rows = TextRows(targetLine);
            if (rows == targetLine.TextLines.Count)
            {
                return null;
            }

            target = targetLine.TextLines[rows - 1];
        }

        return new Step(targetLine, target, visualLine, textLine);
    }

    /// <summary>Moves the caret to <paramref name="target"/>, or extends the selection to it.</summary>
    private static void Move(TextArea area, Step target, bool extend)
    {
        var caret = area.Caret.Position;
        var (targetLine, row, visualLine, textLine) = target;

        // As AvaloniaEdit moves: to the column under the desired x, kept for the next move, not past the text line's end.
        var x = area.Caret.DesiredXPos;
        if (double.IsNaN(x))
        {
            x = visualLine.GetTextLineVisualXPosition(textLine, caret.VisualColumn);
        }

        var y = targetLine.GetTextLineVisualYPosition(row, VisualYPosition.LineMiddle);
        var column = targetLine.GetVisualColumn(new Point(x, y), area.Selection.EnableVirtualSpace);
        var start = targetLine.GetTextLineVisualStartColumn(row);
        if (column >= start + row.Length && column <= targetLine.VisualLength)
        {
            column = start + row.Length - 1;
        }

        if (!extend)
        {
            area.ClearSelection();
        }

        area.Caret.Position = targetLine.GetTextViewPosition(column);
        area.Caret.DesiredXPos = x;
        if (extend)
        {
            area.Selection = area.Selection.StartSelectionOrSetEndpoint(caret, area.Caret.Position);
        }

        area.Caret.BringCaretToView();
    }

    /// <summary>A move's target text line and visual line, and the caret's own.</summary>
    private readonly record struct Step(VisualLine Line, TextLine Row, VisualLine From, TextLine FromRow);

    private sealed class Detach(TextArea area, RoutedCommandBinding[] bindings) : IDisposable
    {
        public void Dispose()
        {
            foreach (var binding in bindings)
            {
                area.CommandBindings.Remove(binding);
            }
        }
    }
}
