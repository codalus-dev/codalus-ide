using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Git;

namespace Codalus.Shell.Tests;

/// <summary>How a diff's panes lay their rows out and scroll.</summary>
public sealed class DiffPaneLayoutTests
{
    /// <summary>
    /// A run of added lines is one band of fill: each row's fill is as tall as the text view lays the row out, not
    /// only as tall as its text (a font whose text is shorter than the editor's line height left a dark gap between
    /// each added line and the next).
    /// </summary>
    [AvaloniaFact]
    public async Task A_run_of_added_lines_has_no_gaps_between_its_rows()
    {
        // The run near the top, in view at a line height of 1.6 in any code font (after line 10, Noto Sans Mono's rows
        // ran past the bottom of the view, where the pixels are the window's).
        var original = string.Concat(Enumerable.Range(1, 20).Select(i => $"line {i}\n"));
        var changed = original.Replace("line 3\n", "line 3\nadded A\nadded B\nadded C\n", StringComparison.Ordinal);
        var (f, _, file) = await DiffDocumentTests.RepositoryAsync(original);
        await using var fixture = f;
        f.Window.Width = 1500;
        await File.WriteAllTextAsync(file, changed, TestContext.Current.CancellationToken);
        await f.Shell.Git.RefreshAsync(TestContext.Current.CancellationToken);
        var document = await f.Shell.OpenDiffAsync(file, staged: false);
        Assert.NotNull(document);
        var vm = document.ViewModel;
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<DiffView>().Any() && vm.State == DiffState.Lines && vm.Changes.Count == 1);
        var view = f.Window.GetVisualDescendants().OfType<DiffView>().Single();
        var added = Enumerable.Range(0, vm.Rows.Count).Where(i => vm.Rows[i].Kind == '+').ToList();
        Assert.Equal(3, added.Count);

        foreach (var inline in new[] { false, true })
        {
            vm.SideBySide = !inline;
            var side = inline ? DiffPaneSide.Inline : DiffPaneSide.New;
            var editor = view.EditorOf(side);

            // A line height taller than the text, as some fonts lay out on some platforms.
            editor.Options.LineHeightFactor = 1.6;
            await ShellFixture.PumpUntil(() =>
            {
                ShellFixture.RenderFrame(f.Window);
                return editor.IsEffectivelyVisible && view.RowBandOf(side, added[0]) is not null;
            });

            var textView = editor.TextArea.TextView;
            var bands = added.Select(row => view.RowBandOf(side, row)!.Value).ToList();
            Assert.True(bands[^1].Top + bands[^1].Height <= textView.Bounds.Height, $"{side}: the run of added rows ends at {bands[^1].Top + bands[^1].Height}, below the view's {textView.Bounds.Height}.");
            for (var i = 0; i < bands.Count; i++)
            {
                Assert.True(
                    Math.Abs(bands[i].Height - textView.DefaultLineHeight) < 0.01,
                    $"{side}: the added row {added[i]}'s fill is {bands[i].Height} px tall; the line height is {textView.DefaultLineHeight}.");
                if (i > 0)
                {
                    var gap = bands[i].Top - (bands[i - 1].Top + bands[i - 1].Height);
                    Assert.True(Math.Abs(gap) < 0.01, $"{side}: {gap} px between the added rows {added[i - 1]} and {added[i]}.");
                }
            }

            // As drawn: every pixel down the run, right of its short lines, is the added lines' fill, the rows'
            // edges included (a line height of no whole pixels left a faint line of the background between rows).
            var fill = ((ISolidColorBrush)Application.Current!.FindResource(f.Window.ActualThemeVariant, "Shell.Diff.Added.Line")!).Color;
            using var frame = f.Window.CaptureRenderedFrame()!;
            var x = textView.Bounds.Width - 40;
            for (var y = Math.Ceiling(bands[0].Top); y < Math.Floor(bands[^1].Top + bands[^1].Height); y++)
            {
                var color = PixelAt(frame, textView, x, y);
                Assert.True(color == fill, $"{side}: the pixel at y {y} in the run of added rows (from {bands[0].Top} to {bands[^1].Top + bands[^1].Height}) is {color}, not the fill {fill}.");
            }
        }
    }

    /// <summary>
    /// A CodeLens row takes the fill of the line under it but is none of the pane's lines: no number and no sign of its
    /// own (they showed twice, on the row and on its line), side by side and inline.
    /// </summary>
    [AvaloniaFact]
    public async Task A_codelens_row_has_no_line_number_or_sign()
    {
        const string original = "namespace Contoso.Web;\n\npublic class Greeter\n{\n    public string Greet() => \"hi\";\n}\n";
        var changed = original.Replace(
            "    public string Greet() => \"hi\";\n",
            "    public string Greet() => \"hi\";\n\n    public string Wave() => \"o/\";\n\n    public int Count { get; set; }\n",
            StringComparison.Ordinal);
        var (f, _, file) = await DiffDocumentTests.RepositoryAsync(original);
        await using var fixture = f;
        f.Window.Width = 1500;
        await File.WriteAllTextAsync(file, changed, TestContext.Current.CancellationToken);
        await f.Shell.Git.RefreshAsync(TestContext.Current.CancellationToken);
        var document = await f.Shell.OpenDiffAsync(file, staged: false);
        Assert.NotNull(document);
        var vm = document.ViewModel;
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<DiffView>().Any() && vm.State == DiffState.Lines);
        var view = f.Window.GetVisualDescendants().OfType<DiffView>().Single();
        var lines = changed.Split('\n');
        var wave = Array.FindIndex(lines, l => l.Contains("Wave()", StringComparison.Ordinal)) + 1;
        var count = Array.FindIndex(lines, l => l.Contains("Count {", StringComparison.Ordinal)) + 1;
        var added = vm.Rows.Count(r => r.Kind == '+');

        foreach (var inline in new[] { false, true })
        {
            vm.SideBySide = !inline;
            var side = inline ? DiffPaneSide.Inline : DiffPaneSide.New;
            var textView = view.EditorOf(side).TextArea.TextView;
            int PaneLine(string contains) => Array.FindIndex(view.EditorOf(side).Text.Split('\n'), l => l.Contains(contains, StringComparison.Ordinal)) + 1;
            await ShellFixture.PumpUntil(
                () =>
                {
                    ShellFixture.RenderFrame(f.Window);
                    return view.LensRowAbove(side, PaneLine("Wave()")) is not null && view.LensRowAbove(side, PaneLine("Count {")) is not null;
                },
                seconds: 60,
                describe: () => $"{side}: CodeLens rows above Wave '{view.LensRowAbove(side, PaneLine("Wave()"))}' and Count '{view.LensRowAbove(side, PaneLine("Count {"))}'");

            // Each line's number once, on its own row: the row under its CodeLens row.
            var numbers = view.DrawnNumbersOf(side);
            var news = numbers.Where(n => n.New > 0).Select(n => n.New).ToList();
            Assert.True(news.Count == news.Distinct().Count(), $"{side}: the new numbers drawn are {string.Join(", ", news)}.");
            foreach (var (contains, line) in new[] { ("Wave()", wave), ("Count {", count) })
            {
                var top = textView.GetVisualTopByDocumentLine(PaneLine(contains)) - textView.VerticalOffset;
                var drawn = Assert.Single(numbers, n => n.New == line);
                Assert.True(drawn.Top >= top - 0.01, $"{side}: line {line}'s number is drawn at {drawn.Top}, above its line's top {top} (on its CodeLens row).");
            }

            // A sign for each added line, none for a CodeLens row.
            var signs = view.DrawnSignsOf(side);
            Assert.Equal(added, signs.Count(s => s.Sign == '+'));
        }
    }

    private static Color PixelAt(WriteableBitmap frame, Visual view, double x, double y)
    {
        var point = view.TranslatePoint(new Point(x, y), TopLevel.GetTopLevel(view)!)!.Value;
        using var buffer = frame.Lock();
        var offset = ((int)point.Y * buffer.RowBytes) + ((int)point.X * 4);
        var (b0, b1, b2, b3) = (Marshal.ReadByte(buffer.Address, offset), Marshal.ReadByte(buffer.Address, offset + 1), Marshal.ReadByte(buffer.Address, offset + 2), Marshal.ReadByte(buffer.Address, offset + 3));
        return buffer.Format == PixelFormat.Rgba8888 ? Color.FromArgb(b3, b0, b1, b2) : Color.FromArgb(b3, b2, b1, b0);
    }

    /// <summary>
    /// A side whose lines are longer than the other's scrolls right by its own scroll bar and stays there: the other
    /// side, which can't go as far, took the new side back to its first column on the next layout (an added file's
    /// empty old side kept the new side's horizontal scroll bar from working).
    /// </summary>
    [AvaloniaFact]
    public async Task A_side_scrolls_further_right_than_the_other_can()
    {
        // The long line near the top, in view in any code font: a text view is as wide as the lines it shows, and on
        // row 20 Noto Sans Mono's line height put it below the view.
        var original = string.Concat(Enumerable.Range(1, 40).Select(i => $"line {i}\n"));
        var changed = string.Concat(Enumerable.Range(1, 40).Select(i => $"line {i} {new string('x', i == 3 ? 400 : 0)}\n"));
        var (f, _, file) = await DiffDocumentTests.RepositoryAsync(original);
        await using var fixture = f;
        f.Window.Width = 1500;
        await File.WriteAllTextAsync(file, changed, TestContext.Current.CancellationToken);
        await f.Shell.Git.RefreshAsync(TestContext.Current.CancellationToken);
        var document = await f.Shell.OpenDiffAsync(file, staged: false);
        Assert.NotNull(document);
        var vm = document.ViewModel;
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<DiffView>().Any() && vm.State == DiffState.Lines);
        var view = f.Window.GetVisualDescendants().OfType<DiffView>().Single();
        var oldSide = view.EditorOf(DiffPaneSide.Old);
        var newSide = view.EditorOf(DiffPaneSide.New);
        var scroll = newSide.GetVisualDescendants().OfType<ScrollViewer>().First();
        await ShellFixture.PumpUntil(() =>
        {
            ShellFixture.RenderFrame(f.Window);
            return scroll.Extent.Width > scroll.Viewport.Width + 1000;
        });

        // Drag the new side's horizontal scroll bar's thumb to the right.
        var bar = scroll.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Orientation == Orientation.Horizontal);
        var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
        var start = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), f.Window)!.Value;
        f.Window.MouseDown(start, MouseButton.Left);
        for (var step = 1; step <= 10; step++)
        {
            f.Window.MouseMove(start + new Point(step * 10, 0));
            ShellFixture.RenderFrame(f.Window);
        }

        f.Window.MouseUp(start + new Point(100, 0), MouseButton.Left);
        var dragged = newSide.TextArea.TextView.ScrollOffset.X;
        Assert.True(dragged > 100, $"The drag scrolled the new side to {dragged}.");

        // A layout later (both sides measured again), the new side is still where it was dragged to, its scroll bar
        // with it; the old side, which has no column that far, is at its last one.
        oldSide.TextArea.TextView.InvalidateMeasure();
        newSide.TextArea.TextView.InvalidateMeasure();
        for (var frame = 0; frame < 5; frame++)
        {
            ShellFixture.RenderFrame(f.Window);
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Equal(dragged, newSide.TextArea.TextView.ScrollOffset.X, 3);
        Assert.Equal(dragged, scroll.Offset.X, 3);
        Assert.Equal(dragged, bar.Value, 3);
        var oldScroll = oldSide.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.Equal(oldScroll.Offset.X, oldSide.TextArea.TextView.ScrollOffset.X, 3);

        // The sides still scroll down together.
        scroll.Offset = new Vector(scroll.Offset.X, 120);
        ShellFixture.RenderFrame(f.Window);
        Assert.Equal(120, oldSide.TextArea.TextView.ScrollOffset.Y, 3);
        Assert.Equal(120, oldScroll.Offset.Y, 3);
    }

    /// <summary>
    /// A side scrolled right past where the other side can go stays there when the other side stops shorter still:
    /// its long lines scroll out of view (a text view is as wide as the lines it shows) or its pane gets wider. The
    /// other side stopping at its last column brought this side back with it, to its first column when it had no
    /// long line left in view, so the side with the longer lines couldn't be scrolled to see their ends.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("scroll down")]
    [InlineData("wider window")]
    public async Task A_side_stays_right_when_the_other_side_stops_short(string then)
    {
        // The old side's long line is row 5; the new side has one there and one further down.
        var original = string.Concat(Enumerable.Range(1, 40).Select(i => $"line {i} {new string('o', i == 5 ? 70 : 0)}\n"));
        var changed = string.Concat(Enumerable.Range(1, 40).Select(i => $"line {i} {new string('x', i is 5 or 35 ? 300 : 0)}\n"));
        var (f, _, file) = await DiffDocumentTests.RepositoryAsync(original);
        await using var fixture = f;
        // The old side's long line (77 columns) outgrows its pane at 1400 (about 483 wide) and fits it at 2000 (about
        // 717) in any code font from 6.3 to 9.3 px a column: Ubuntu Mono's 7.3 to DejaVu Sans Mono's and Cascadia
        // Mono's 7.8. At 1500 a 67-column line fit Windows's pane, 513 in 522 (run 50719788125).
        f.Window.Width = 1400;
        await File.WriteAllTextAsync(file, changed, TestContext.Current.CancellationToken);
        await f.Shell.Git.RefreshAsync(TestContext.Current.CancellationToken);
        var document = await f.Shell.OpenDiffAsync(file, staged: false);
        Assert.NotNull(document);
        var vm = document.ViewModel;
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<DiffView>().Any() && vm.State == DiffState.Lines);
        var view = f.Window.GetVisualDescendants().OfType<DiffView>().Single();
        var oldSide = view.EditorOf(DiffPaneSide.Old);
        var newSide = view.EditorOf(DiffPaneSide.New);
        var scroll = newSide.GetVisualDescendants().OfType<ScrollViewer>().First();
        var oldScroll = oldSide.GetVisualDescendants().OfType<ScrollViewer>().First();
        await ShellFixture.PumpUntil(() =>
        {
            ShellFixture.RenderFrame(f.Window);
            return scroll.Extent.Width > scroll.Viewport.Width + 300 && oldScroll.Extent.Width > oldScroll.Viewport.Width;
        }, describe: () =>
            // It timed out in both cases on Windows (PR #860's runs 50708255462 and 50713843574, develop since 2026-12-20;
            // the nightly of 379c7ca4 passed it there): what each side measured, and what could keep its lines short.
            $"the new side's extent is {scroll.Extent.Width:0} wide in a viewport of {scroll.Viewport.Width:0}, the old side's {oldScroll.Extent.Width:0} in {oldScroll.Viewport.Width:0}; "
            + $"word wrap {oldSide.WordWrap}/{newSide.WordWrap}; font {newSide.FontFamily} {newSide.FontSize}; "
            + $"the window {f.Window.Bounds.Width:0} wide, the view {view.Bounds.Width:0} wide and {(view.IsEffectivelyVisible ? "visible" : "hidden")}; "
            + $"the active document {f.Shell.Layout.ActiveDocument?.GetType().Name} of {f.Shell.Layout.Documents.Count()} ({string.Join(", ", f.Shell.Layout.Documents.Select(d => d.GetType().Name))}); "
            + $"the diff's state {vm.State}, its rows {newSide.Document.LineCount}/{oldSide.Document.LineCount}");

        // Drag the new side's thumb right, past the old side's last column: the old side stops there.
        var bar = scroll.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Orientation == Orientation.Horizontal);
        var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
        var start = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), f.Window)!.Value;
        f.Window.MouseDown(start, MouseButton.Left);
        for (var step = 1; step <= 10; step++)
        {
            f.Window.MouseMove(start + new Point(step * 10, 0));
            ShellFixture.RenderFrame(f.Window);
        }

        f.Window.MouseUp(start + new Point(100, 0), MouseButton.Left);
        var dragged = newSide.TextArea.TextView.ScrollOffset.X;
        var oldLast = oldScroll.Extent.Width - oldScroll.Viewport.Width;
        Assert.True(oldLast > 0 && dragged > oldLast + 100, $"The drag scrolled the new side to {dragged}; the old side's last column is at {oldLast}.");
        Assert.Equal(oldLast, oldSide.TextArea.TextView.ScrollOffset.X, 3);

        if (then == "scroll down")
        {
            // Row 5 leaves both sides' view, row 35 comes in: the old side has no long line left, the new side has one.
            // Row 35's middle in the middle of the view, wherever the font's line height puts it (an offset of 600
            // took DejaVu Sans Mono's row 35 into view and scrolled Liberation Mono's out over its top).
            var textView = newSide.TextArea.TextView;
            var row35 = textView.GetVisualTopByDocumentLine(35) + (textView.DefaultLineHeight / 2);
            scroll.Offset = new Vector(scroll.Offset.X, row35 - (scroll.Viewport.Height / 2));
        }
        else
        {
            f.Window.Width = 2000;
        }

        for (var frame = 0; frame < 5; frame++)
        {
            ShellFixture.RenderFrame(f.Window);
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.True(oldSide.TextArea.TextView.ScrollOffset.X < oldLast, $"{then}: the old side is at {oldSide.TextArea.TextView.ScrollOffset.X}, its last column was {oldLast}.");
        Assert.Equal(dragged, newSide.TextArea.TextView.ScrollOffset.X, 3);
        Assert.Equal(dragged, scroll.Offset.X, 3);
        Assert.Equal(dragged, bar.Value, 3);

        // Scrolled back left, the old side follows as far as it can go.
        scroll.Offset = new Vector(10, scroll.Offset.Y);
        ShellFixture.RenderFrame(f.Window);
        Assert.Equal(Math.Clamp(oldScroll.Extent.Width - oldScroll.Viewport.Width, 0, 10), oldSide.TextArea.TextView.ScrollOffset.X, 3);
    }
}
