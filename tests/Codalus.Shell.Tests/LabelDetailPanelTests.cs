using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Codalus.Shell.Controls;

namespace Codalus.Shell.Tests;

/// <summary>A dialog's row keeps its label (a package and its new version) where its detail (the files) is the longer one.</summary>
public sealed class LabelDetailPanelTests
{
    private sealed class Shrinking(double wanted) : Control
    {
        protected override Size MeasureOverride(Size availableSize) => new(Math.Min(wanted, availableSize.Width), 10);
    }

    [AvaloniaTheory]
    [InlineData(100, 50, 200, 150, 50)] // both fit: the detail at the right edge
    [InlineData(150, 400, 200, 150, 50)] // the detail is cut, the label whole
    [InlineData(190, 400, 200, 150, 50)] // down to a quarter of the row
    [InlineData(190, 20, 200, 180, 20)] // a short detail stays whole
    public void The_detail_gives_way_first(double label, double detail, double width, double labelShown, double detailShown)
    {
        var panel = new LabelDetailPanel { Children = { new Shrinking(label), new Shrinking(detail) } };
        panel.Measure(new Size(width, 20));
        panel.Arrange(new Rect(0, 0, width, 20));
        Assert.Equal((labelShown, detailShown), (panel.Children[0].Bounds.Width, panel.Children[1].Bounds.Width));
    }
}
