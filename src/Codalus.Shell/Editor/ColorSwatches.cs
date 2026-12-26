using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Codalus.Shell.Controls;
using Codalus.Workbench.Languages;

namespace Codalus.Shell.Editor;

/// <summary>A color of the document to edit: where it is, and the point under its square in the text view, for the picker.</summary>
public sealed record ColorPick(int Offset, int Length, CssColor Color, CssColorSyntax Syntax, Point Anchor);

/// <summary>
/// The square of its color before each CSS color (issue 903): in style sheets, and in the CSS of HTML and Razor. A click
/// on one opens the color picker, a Shift+click writes the color in the next format, as a browser's inspector does. The
/// colors come from the text (<see cref="CssColorScanner"/>), with no language server: at once for a text of usual
/// length, off the UI thread for a longer one, whose squares follow the edits meanwhile. The squares aren't part of the
/// document: the caret steps over them. UI thread only.
/// </summary>
public sealed class ColorSwatches : VisualLineElementGenerator, IDisposable
{
    /// <summary>The longest text scanned on the UI thread at each edit (about a millisecond).</summary>
    private const int ScanOnUiThreadLength = 128 * 1024;

    /// <summary>What Shift+click goes through.</summary>
    private static readonly CssColorFormat[] s_cycle = [CssColorFormat.Hex, CssColorFormat.Rgb, CssColorFormat.Hsl, CssColorFormat.Hwb, CssColorFormat.Lab, CssColorFormat.Lch, CssColorFormat.Oklab, CssColorFormat.Oklch, CssColorFormat.Name];

    private readonly TextEditor _editor;
    private readonly Func<CodeDocument> _model;
    private readonly IEditorServices _services;
    private readonly TextDocument _document;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private TextSegmentCollection<ColorSegment> _colors;
    private CancellationTokenSource? _scan;
    private bool _queued;
    private bool _disposed;

    public ColorSwatches(TextEditor editor, Func<CodeDocument> model, IEditorServices services)
    {
        _editor = editor;
        _model = model;
        _services = services;
        _document = editor.Document;
        _colors = new TextSegmentCollection<ColorSegment>(_document);
        _timer.Tick += (_, _) => Update();
        editor.TextArea.TextView.ElementGenerators.Add(this);
        _document.Changed += OnDocumentChanged;
        services.Options.PropertyChanged += OnOptionsChanged;
        services.ThemeChanged += OnThemeChanged;
        Update();
    }

    /// <summary>A square was clicked (or Edit Color ran on its color): the editor's view opens the picker.</summary>
    public event EventHandler<ColorPick>? PickRequested;

    /// <summary>The document's colors, in order, whether their squares show or not.</summary>
    internal IEnumerable<CssColorSpan> Colors => _colors.Select(c => new CssColorSpan(c.StartOffset, c.Length, c.Color, c.Syntax));

    /// <summary>Whether the squares are drawn (the option); Edit Color finds the document's colors either way.</summary>
    private bool _shown;

    private bool CanEdit => !_model().IsReadOnly && !_editor.IsReadOnly;

    // ------------------------------------------------------------------ finding the colors

    private void OnOptionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_shown != _services.Options.For(_model().LanguageId).ColorSwatches)
        {
            Update();
            _editor.TextArea.TextView.Redraw();
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e) => _editor.TextArea.TextView.Redraw();

    private void OnDocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (_document.TextLength > ScanOnUiThreadLength)
        {
            _timer.Stop();
            _timer.Start(); // after a pause: the squares move with their text until then
        }
        else if (!_queued)
        {
            // Once for all of an update's changes, before the next frame is drawn.
            _queued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _queued = false;
                Update();
            }, DispatcherPriority.Send);
        }
    }

    /// <summary>Finds the document's colors again: its text, language or options changed.</summary>
    public void Update()
    {
        _timer.Stop();
        _scan?.Cancel();
        if (_disposed)
        {
            return;
        }

        _shown = _services.Options.For(_model().LanguageId).ColorSwatches;
        if (_model().IsLarge || !CssColorScanner.Supports(_model().LanguageId))
        {
            Set([]);
        }
        else if (_document.TextLength <= ScanOnUiThreadLength)
        {
            Set(CssColorScanner.Scan(_model().LanguageId, _document.Text));
        }
        else
        {
            _scan = new CancellationTokenSource();
            _ = ScanOffThreadAsync(_document.CreateSnapshot(), _model().LanguageId, _scan.Token);
        }
    }

    private async Task ScanOffThreadAsync(AvaloniaEdit.Document.ITextSource snapshot, string? languageId, CancellationToken cancellationToken)
    {
        var colors = await Task.Run(() => CssColorScanner.Scan(languageId, snapshot.Text), CancellationToken.None).ConfigureAwait(true);
        if (!cancellationToken.IsCancellationRequested && !_disposed && snapshot.Version?.CompareAge(_document.Version) == 0)
        {
            Set(colors);
        }
    }

    private void Set(List<CssColorSpan> colors)
    {
        if (Colors.SequenceEqual(colors))
        {
            return;
        }

        _colors.Disconnect(_document);
        _colors = new TextSegmentCollection<ColorSegment>(_document);
        foreach (var color in colors)
        {
            _colors.Add(new ColorSegment(color.Color, color.Syntax) { StartOffset = color.Offset, Length = color.Length });
        }

        _editor.TextArea.TextView.Redraw();
    }

    private sealed class ColorSegment(CssColor color, CssColorSyntax syntax) : TextSegment
    {
        public CssColor Color { get; } = color;

        public CssColorSyntax Syntax { get; } = syntax;
    }

    // ------------------------------------------------------------------ editing them

    /// <summary>
    /// Asks for the picker on the color at the caret, or else the first after it on its line, or the line's first; false
    /// when the line has none or the document is read-only.
    /// </summary>
    public bool PickAtCaret()
    {
        var caret = _editor.CaretOffset;
        var line = _document.GetLineByOffset(caret);
        var onLine = _colors.FindOverlappingSegments(line.Offset, line.Length).Where(c => c.Length > 0).OrderBy(c => c.StartOffset).ToList();
        return CanEdit && (onLine.FirstOrDefault(c => c.EndOffset >= caret) ?? onLine.FirstOrDefault()) is { } color && Pick(color);
    }

    private bool Pick(ColorSegment color)
    {
        var view = _editor.TextArea.TextView;
        _editor.CaretOffset = color.StartOffset;
        _editor.TextArea.Caret.BringCaretToView();
        view.EnsureVisualLines();
        var position = new TextViewPosition(_document.GetLocation(color.StartOffset));
        var bottom = view.GetVisualPosition(position, VisualYPosition.TextBottom) - view.ScrollOffset;
        PickRequested?.Invoke(this, new ColorPick(color.StartOffset, color.Length, color.Color, color.Syntax, new Point(bottom.X, bottom.Y + 2)));
        return true;
    }

    /// <summary>Writes a color in the next format that writes it otherwise.</summary>
    private void WriteInNextFormat(ColorSegment color)
    {
        var text = _document.GetText(color);
        var at = Array.IndexOf(s_cycle, color.Syntax.Format);
        for (var i = 1; i < s_cycle.Length; i++)
        {
            var format = s_cycle[(at + i) % s_cycle.Length];
            if (format != CssColorFormat.Name || CssColorNames.Find(color.Color) is not null)
            {
                var next = color.Color.Format(color.Syntax with { Format = format });
                if (next != text)
                {
                    _document.Replace(color.StartOffset, color.Length, next);
                    return;
                }
            }
        }
    }

    private void OnClick(ColorSegment color, KeyModifiers modifiers)
    {
        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            WriteInNextFormat(color);
        }
        else
        {
            Pick(color);
        }
    }

    // ------------------------------------------------------------------ drawing

    private double SwatchSize() => Math.Max(6, Math.Round(_editor.FontSize * 0.75));

    private double SwatchWidth() => SwatchSize() + 4;

    public override int GetFirstInterestedOffset(int startOffset)
    {
        // AvaloniaEdit doesn't ask for a line of thousands of characters (a minified style sheet): it is drawn as plain text.
        var color = _shown ? Next(startOffset) : null;
        return color is not null && color.StartOffset < CurrentContext.VisualLine.LastDocumentLine.EndOffset ? color.StartOffset : -1;
    }

    public override VisualLineElement? ConstructElement(int offset) =>
        Next(offset) is { } color && color.StartOffset == offset ? new SwatchElement(this, color, CurrentContext.VisualLine) : null;

    /// <summary>The first color from an offset on; one whose text was deleted (until the next scan) isn't one.</summary>
    private ColorSegment? Next(int offset)
    {
        var color = _colors.FindFirstSegmentWithStartAfter(offset);
        while (color is { Length: 0 })
        {
            color = _colors.GetNextSegment(color);
        }

        return color;
    }

    private sealed class SwatchElement(ColorSwatches owner, ColorSegment color, VisualLine line) : VisualLineElement(1, 0)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) =>
            new SwatchRun(TextRunProperties, color.Color, owner.SwatchSize(), owner.SwatchWidth(), Border());

        private IBrush Border() =>
            owner._editor.TryFindResource("Shell.MutedForeground", owner._editor.ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;

        /// <summary>
        /// The square's two sides are the same place in the text, the color's start. The text on either side stops the caret
        /// at its own, so the square takes it from the one on to the letter past the other: a key moves one letter.
        /// </summary>
        public override bool HandlesLineBorders => true;

        public override int GetNextCaretPosition(int visualColumn, AvaloniaEdit.Document.LogicalDirection direction, CaretPositioningMode mode)
        {
            var forward = direction == AvaloniaEdit.Document.LogicalDirection.Forward;
            if (forward ? visualColumn < VisualColumn : visualColumn > VisualColumn + VisualLength)
            {
                return VisualColumn; // from further away
            }

            if (!forward && visualColumn <= VisualColumn)
            {
                return -1;
            }

            var next = TextUtilities.GetNextCaretPosition(line.Document, line.StartOffset + RelativeTextOffset, direction, mode);
            return next < line.StartOffset || next > line.LastDocumentLine.EndOffset ? -1 : line.GetVisualColumn(next - line.StartOffset);
        }

        public override bool IsWhitespace(int visualColumn) => true;

        protected override void OnQueryCursor(PointerEventArgs e)
        {
            if (owner.CanEdit && e.Source is InputElement element)
            {
                element.Cursor = new Cursor(StandardCursorType.Hand);
                e.Handled = true;
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (owner.CanEdit && e.GetCurrentPoint(null).Properties.IsLeftButtonPressed && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None)
            {
                e.Handled = true;
                owner.OnClick(color, e.KeyModifiers);
            }
        }
    }

    /// <summary>The square, standing on the text's baseline as a capital does, and the space after it.</summary>
    private sealed class SwatchRun(TextRunProperties properties, CssColor color, double size, double width, IBrush border) : DrawableTextRun
    {
        public override TextRunProperties? Properties => properties;

        public override Size Size => new(width, size);

        public override double Baseline => size;

        public override void Draw(DrawingContext drawingContext, Point origin) =>
            ColorDrawing.Swatch(drawingContext, new Rect(origin.X, origin.Y, size, size), ColorDrawing.ToColor(color), new Pen(border));
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _scan?.Cancel();
        _document.Changed -= OnDocumentChanged;
        _services.Options.PropertyChanged -= OnOptionsChanged;
        _services.ThemeChanged -= OnThemeChanged;
        _colors.Disconnect(_document);
        _editor.TextArea.TextView.ElementGenerators.Remove(this);
    }
}
