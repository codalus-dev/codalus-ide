using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Codalus.Workbench.Git;

namespace Codalus.Shell.Editor;

/// <summary>
/// The lines a running agent just changed in an open editor (M91), lit for a moment and faded out: the changed lines
/// themselves, not everything between two changes made at once. High contrast themes get an outline as well.
/// </summary>
public sealed class AgentFlash : IBackgroundRenderer
{
    /// <summary>The longest inserted text whose lines are compared; more is a new file or a whole rewrite.</summary>
    private const int MaxCompared = 400_000;

    private static readonly TimeSpan s_hold = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan s_fade = TimeSpan.FromMilliseconds(900);

    private readonly TextEditor _editor;
    private readonly TextSegmentCollection<TextSegment> _lines;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private long _started;

    public AgentFlash(TextEditor editor)
    {
        _editor = editor;
        _lines = new TextSegmentCollection<TextSegment>(editor.Document);
        _timer.Tick += (_, _) => OnTick();
    }

    public KnownLayer Layer => KnownLayer.Background;

    /// <summary>The lit lines, 1-based (tests).</summary>
    internal IReadOnlyList<(int First, int Last)> Lit =>
        [.. _lines.Select(s => (_editor.Document.GetLineByOffset(s.StartOffset).LineNumber, _editor.Document.GetLineByOffset(s.EndOffset).LineNumber))];

    /// <summary>Lights the lines a change of the document wrote; the first one's number, or null when it only removed text.</summary>
    public int? Show(DocumentChangeEventArgs change)
    {
        var document = _editor.Document;
        var first = document.GetLineByOffset(change.Offset);
        var last = document.GetLineByOffset(change.Offset + change.InsertionLength);
        return Show(Changed(change, first, last));
    }

    /// <summary>Lights lines (1-based, both ends included); the first one's number, or null for none.</summary>
    public int? Show(IEnumerable<(int From, int To)> lines)
    {
        var document = _editor.Document;
        int? shown = null;
        foreach (var (from, to) in lines)
        {
            var start = document.GetLineByNumber(from);
            _lines.Add(new TextSegment { StartOffset = start.Offset, EndOffset = document.GetLineByNumber(to).EndOffset });
            shown = shown is { } line ? Math.Min(line, from) : from;
        }

        if (shown is not null)
        {
            _started = Environment.TickCount64;
            _timer.Start();
            Redraw();
        }

        return shown;
    }

    private IEnumerable<(int From, int To)> Changed(DocumentChangeEventArgs change, DocumentLine first, DocumentLine last)
    {
        if (change.InsertionLength == 0)
        {
            yield break;
        }

        if (change.RemovalLength == 0 || first == last || change.InsertionLength > MaxCompared || change.RemovalLength > MaxCompared)
        {
            // Whole lines put in before a line don't write that one. A file read again changes from the first letter that
            // differs, so they can start after the indentation they share with it, and end with its.
            var end = change.Offset + change.InsertionLength;
            var whole = change.RemovalLength == 0 && last.LineNumber > first.LineNumber
                && _editor.Document.GetText(last.Offset, end - last.Offset) == _editor.Document.GetText(first.Offset, change.Offset - first.Offset);
            var to = whole || (last.LineNumber > first.LineNumber && last.Offset == end) ? last.LineNumber - 1 : last.LineNumber;
            yield return (first.LineNumber, to);
            yield break;
        }

        foreach (var block in LineDiff.Changes(LineDiff.Lines(change.RemovedText.Text), LineDiff.Lines(change.InsertedText.Text)))
        {
            if (block.Kind != LineChangeKind.Deleted && block.Count > 0)
            {
                var from = first.LineNumber + block.Line - 1;
                yield return (Math.Min(from, last.LineNumber), Math.Min(from + block.Count - 1, last.LineNumber));
            }
        }
    }

    public void Stop()
    {
        _timer.Stop();
        _lines.Clear();
        _lines.Disconnect(_editor.Document);
    }

    private void OnTick()
    {
        if (Environment.TickCount64 - _started >= (s_hold + s_fade).TotalMilliseconds)
        {
            _timer.Stop();
            _lines.Clear();
        }

        Redraw();
    }

    private void Redraw() => _editor.TextArea.TextView.InvalidateLayer(Layer);

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_lines.Count == 0 || !textView.VisualLinesValid || textView.VisualLines.Count == 0)
        {
            return;
        }

        var color = _editor.TryFindResource("Shell.Icon.Purple", _editor.ActualThemeVariant, out var value) && value is ISolidColorBrush purple ? purple.Color : Colors.MediumPurple;
        var fading = Math.Clamp((Environment.TickCount64 - _started - s_hold.TotalMilliseconds) / s_fade.TotalMilliseconds, 0, 1);
        using (drawingContext.PushOpacity(1 - fading))
        {
            var outline = _editor.TryFindResource("Shell.Chip.BorderThickness", _editor.ActualThemeVariant, out var thickness) && thickness is Thickness { Top: > 0 } ? new Pen(new SolidColorBrush(color)) : null;
            var fill = new SolidColorBrush(color, 0.28);
            foreach (var line in textView.VisualLines)
            {
                if (_lines.FindOverlappingSegments(line.FirstDocumentLine.Offset, line.LastDocumentLine.EndOffset - line.FirstDocumentLine.Offset).Count > 0)
                {
                    drawingContext.DrawRectangle(fill, outline, new Rect(0, line.VisualTop - textView.VerticalOffset, textView.Bounds.Width, line.Height));
                }
            }
        }
    }
}
