using System.Globalization;
using Avalonia;
using Codalus.Maui;
using Microsoft.Maui.Controls;

namespace Codalus.Previewer.Maui;

/// <summary>
/// Selection over a MAUI page (ADR 0048's model, ADR 0134): the declared elements and their paths are
/// <see cref="MauiElements"/>' (shared with the live agent, ADR 0135); here, where they are on the preview's picture.
/// A hit on an items view's items or a control template's parts selects the view that has them.
/// </summary>
internal static class MauiTree
{
    public static IReadOnlyList<VisualElement> Children(Element element) => MauiElements.Children(element);

    public static Dictionary<Element, Element?> Declared(Element root) => MauiElements.Declared(root);

    public static string PathOf(Element element, Dictionary<Element, Element?> declared, string? rootType) => MauiElements.PathOf(element, declared, rootType);

    public static Element? Find(Element root, string path) => MauiElements.Find(root, path);

    /// <summary>The Avalonia visual MAUI's handler made for <paramref name="element"/>.</summary>
    public static Visual? PlatformView(Element element) => (element as VisualElement)?.Handler?.PlatformView as Visual;

    /// <summary>
    /// The declared element a click at <paramref name="point"/> selects: the deepest shown one whose bounds hold it, the
    /// later of two siblings first (it's drawn on top). By the declared elements' bounds, not Avalonia's hit test, which
    /// passes through a layout without a background, as MAUI's layouts are.
    /// </summary>
    public static Element? At(Element root, Point point, Visual window)
    {
        if (BoundsIn(root, window) is not { } bounds || !bounds.Contains(point))
        {
            return null;
        }

        var current = root;
        while (Children(current).Reverse().FirstOrDefault(c => c.IsVisible && BoundsIn(c, window) is { Width: > 0, Height: > 0 } b && b.Contains(point)) is { } child)
        {
            current = child;
        }

        return current;
    }

    public static Rect? BoundsIn(Element element, Visual ancestor)
    {
        if (PlatformView(element) is not { } view)
        {
            return null;
        }

        return view.TransformToVisual(ancestor) is { } transform ? new Rect(view.Bounds.Size).TransformToAABB(transform) : null;
    }

    public static string Format(Rect bounds) =>
        string.Join(",", new[] { bounds.X, bounds.Y, bounds.Width, bounds.Height }.Select(v => v.ToString("0.##", CultureInfo.InvariantCulture)));

    public static string Clean(string? text) =>
        (text ?? string.Empty).Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
}
