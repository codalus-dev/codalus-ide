using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Codalus.Shell.Controls;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Testing;

namespace Codalus.Shell.Editor;

/// <summary>
/// The mutation margin (M81, ADR 0164): a glyph on each line with a change that no test noticed, the last run's. A click
/// offers the change as a diff and the tests that run it. The glyphs move with the edits around them, and one goes once
/// its own code is edited: what the run said is no longer about that code.
/// </summary>
public sealed class MutationMargin : AbstractMargin
{
    private const double Size = 16;

    private readonly TextDocument _document;
    private readonly Func<string> _path;
    private readonly MutationStore _mutations;
    private readonly Action<IReadOnlyList<Mutant>, Control> _onClick;
    private List<Mark> _marks = [];
    private bool _refreshQueued;

    /// <summary>A change, with where its code is now.</summary>
    private sealed record Mark(Mutant Mutant, TextAnchor Start, TextAnchor End);

    public MutationMargin(TextDocument document, Func<string> path, MutationStore mutations, Action<IReadOnlyList<Mutant>, Control> onClick)
    {
        _document = document;
        _path = path;
        _mutations = mutations;
        _onClick = onClick;
        Cursor = new Cursor(StandardCursorType.Hand);
        mutations.Changed += OnMutationsChanged;
        Refresh();
    }

    /// <summary>The changes by the one-based line their code begins on.</summary>
    internal IReadOnlyDictionary<int, IReadOnlyList<Mutant>> Glyphs =>
        _marks.GroupBy(m => m.Start.Line).ToDictionary(g => g.Key, g => (IReadOnlyList<Mutant>)[.. g.Select(m => m.Mutant)]);

    /// <summary>Stops listening to the results (the editor closed).</summary>
    public void Detach() => _mutations.Changed -= OnMutationsChanged;

    private void OnMutationsChanged(object? sender, EventArgs e)
    {
        if (_refreshQueued)
        {
            return;
        }

        _refreshQueued = true;
        Ui.Post(() =>
        {
            _refreshQueued = false;
            Refresh();
        });
    }

    /// <summary>The results changed, or the document was read again from disk.</summary>
    public void Refresh()
    {
        var mutants = _mutations.UndetectedIn(_path());
        if (mutants.Count == 0 && _marks.Count == 0)
        {
            return;
        }

        var text = mutants.Count == 0 ? string.Empty : _document.Text;
        _marks = [.. from mutant in mutants
                     let at = mutant.Find(text) // not there: the file was edited since the run
                     where at is not null
                     select new Mark(mutant, Anchor(at.Value.Start, AnchorMovementType.AfterInsertion), Anchor(at.Value.End, AnchorMovementType.BeforeInsertion))];
        InvalidateMeasure();
        InvalidateVisual();

        TextAnchor Anchor(int offset, AnchorMovementType movement)
        {
            var anchor = _document.CreateAnchor(offset);
            anchor.MovementType = movement;
            anchor.SurviveDeletion = true;
            return anchor;
        }
    }

    /// <summary>The document was edited: the glyphs of the code it changed go.</summary>
    public void MarkEdited()
    {
        if (_marks.RemoveAll(m => m.End.Offset < m.Start.Offset
            || _document.GetText(m.Start.Offset, m.End.Offset - m.Start.Offset).ReplaceLineEndings("\n") != m.Mutant.Original) > 0)
        {
            InvalidateMeasure();
        }

        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(_marks.Count == 0 ? 0 : Size, 0);

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null)
        {
            oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
        }

        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null)
        {
            newTextView.VisualLinesChanged += OnVisualLinesChanged;
        }

        InvalidateVisual();
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (TextView is not { VisualLinesValid: true } view || _marks.Count == 0)
        {
            return;
        }

        var glyphs = Glyphs;
        foreach (var line in view.VisualLines)
        {
            if (!glyphs.TryGetValue(line.FirstDocumentLine.LineNumber, out var mutants))
            {
                continue;
            }

            // A survivor is what a better assertion fixes: it's shown before code that has no test at all, or only failing ones.
            var survived = mutants.Any(m => m is { Status: MutantStatus.Survived, OnlyFailingTests: false });
            var top = line.GetTextLineVisualYPosition(line.TextLines[0], VisualYPosition.LineTop) - view.VerticalOffset;
            var height = line.TextLines[0].Height;
            var size = Math.Min(14, height);
            Icon.Draw(context, this, survived ? "warning" : "eye-off", new Rect(1, top + ((height - size) / 2), size, size), Brush(survived ? "Shell.Warning" : "Shell.MutedForeground"));
        }
    }

    private IBrush Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var resource) && resource is IBrush brush ? brush : Brushes.Gray;

    private IReadOnlyList<Mutant>? At(PointerEventArgs e) =>
        TextView is { VisualLinesValid: true } view && view.GetVisualLineFromVisualTop(e.GetPosition(view).Y + view.VerticalOffset) is { } line
            ? Glyphs.GetValueOrDefault(line.FirstDocumentLine.LineNumber)
            : null;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && At(e) is { } mutants)
        {
            e.Handled = true;
            ToolTip.SetIsOpen(this, false);
            _onClick(mutants, this);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var tip = At(e) is { } mutants ? string.Join('\n', mutants.Select(m => $"{MutationResultsViewModel.Describe(m)} · {MutationResultsViewModel.StatusText(m)}")) : null;
        if (!Equals(ToolTip.GetTip(this), tip))
        {
            ToolTip.SetTip(this, tip);
        }

        ToolTip.SetIsOpen(this, tip is not null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        ToolTip.SetIsOpen(this, false);
    }
}
