using Avalonia;
using Avalonia.Controls;

namespace Codalus.Shell.Controls;

/// <summary>
/// Secondary text beside a name, which goes away in a narrow pane rather than shrink to a letter and an ellipsis: it's
/// trimmed only down to <see cref="Narrowest"/>. The row's tooltip has to say the same.
/// </summary>
public sealed class YieldingText : Decorator
{
    /// <summary>The narrowest trimmed text that still says something.</summary>
    public const double Narrowest = 72;

    static YieldingText() => ClipToBoundsProperty.OverrideDefaultValue<YieldingText>(true);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { } child)
        {
            return default;
        }

        child.Measure(availableSize.WithWidth(double.PositiveInfinity));
        if (child.DesiredSize.Width <= availableSize.Width)
        {
            return child.DesiredSize;
        }

        child.Measure(availableSize);
        return availableSize.Width < Narrowest ? child.DesiredSize.WithWidth(0) : child.DesiredSize;
    }
}
