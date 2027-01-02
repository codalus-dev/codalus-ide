using Avalonia;
using Avalonia.Controls;

namespace Codalus.Shell.Controls;

/// <summary>
/// A row's label (its first child) and its detail at the right edge (the second). When both don't fit, the detail is cut
/// first, down to a quarter of the row: the label is what the row is about (a package and its new version, whose detail
/// names its files).
/// </summary>
public sealed class LabelDetailPanel : Panel
{
    private const double DetailShare = 0.25;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0)
        {
            return default;
        }

        var (label, detail) = (Children[0], Children.Count > 1 ? Children[1] : null);
        detail?.Measure(availableSize.WithWidth(double.PositiveInfinity));
        var wanted = detail?.DesiredSize.Width ?? 0;
        label.Measure(availableSize.WithWidth(Math.Max(0, availableSize.Width - Math.Min(wanted, availableSize.Width * DetailShare))));
        detail?.Measure(availableSize.WithWidth(Math.Max(0, availableSize.Width - label.DesiredSize.Width)));
        return new Size(label.DesiredSize.Width + (detail?.DesiredSize.Width ?? 0), Math.Max(label.DesiredSize.Height, detail?.DesiredSize.Height ?? 0));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count > 0)
        {
            var detail = Children.Count > 1 ? Math.Min(finalSize.Width, Children[1].DesiredSize.Width) : 0;
            Children[0].Arrange(new Rect(0, 0, finalSize.Width - detail, finalSize.Height));
            if (Children.Count > 1)
            {
                Children[1].Arrange(new Rect(finalSize.Width - detail, 0, detail, finalSize.Height));
            }
        }

        return finalSize;
    }
}
