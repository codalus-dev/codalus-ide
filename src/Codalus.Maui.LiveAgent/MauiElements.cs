using System.Globalization;
using Microsoft.Maui.Controls;

namespace Codalus.Maui;

/// <summary>
/// The declared elements of a MAUI page or view (ADR 0048's model, ADR 0134, 0135), shared by the MAUI previewer and the
/// live agent: a path is the declared elements from the XAML's root, each step <c>Type:ordinal:name</c>, the ordinal
/// counting siblings of the same type, as the C# host's <c>codalus/xaml/logicalTree</c> names them from the XAML text.
/// The declared children are a page's, a content view's, a border's or a scroll view's <c>Content</c> and a layout's
/// <c>Children</c>: an items view's items and a control template's parts come from templates.
/// </summary>
internal static class MauiElements
{
    public static string TypeName(object element)
    {
        var name = element.GetType().Name;
        var tick = name.IndexOf('`', StringComparison.Ordinal);
        return tick < 0 ? name : name[..tick];
    }

    public static IReadOnlyList<VisualElement> Children(Element element)
    {
        object? content = element switch
        {
            ContentPage page => page.Content,
            ContentView view => view.Content,
            Border border => border.Content,
            ScrollView scroll => scroll.Content,
            _ => null,
        };
        if (content is VisualElement single)
        {
            return [single];
        }

        if (element is Layout layout)
        {
            return [.. layout.Children.OfType<VisualElement>()];
        }

        return [];
    }

    /// <summary>Every declared element under <paramref name="root"/> with its parent (the root's is null).</summary>
    public static Dictionary<Element, Element?> Declared(Element root)
    {
        var result = new Dictionary<Element, Element?>(ReferenceEqualityComparer.Instance) { [root] = null };
        var stack = new Stack<Element>([root]);
        while (stack.Count > 0)
        {
            var element = stack.Pop();
            foreach (var child in Children(element))
            {
                if (result.TryAdd(child, element))
                {
                    stack.Push(child);
                }
            }
        }

        return result;
    }

    public static string PathOf(Element element, Dictionary<Element, Element?> declared, string? rootType)
    {
        var steps = new List<string>();
        for (Element? current = element; current is not null; current = declared.GetValueOrDefault(current))
        {
            var parent = declared.GetValueOrDefault(current);
            var type = parent is null && rootType is { Length: > 0 } ? rootType : TypeName(current);
            var ordinal = parent is null ? 0 : Children(parent).Where(c => TypeName(c) == TypeName(current)).TakeWhile(c => !ReferenceEquals(c, current)).Count();
            steps.Add(type + ":" + ordinal.ToString(CultureInfo.InvariantCulture) + ":" + NameOf(current));
        }

        steps.Reverse();
        return string.Join("/", steps);
    }

    /// <summary>An element's <c>x:Name</c>: MAUI's loader gives it to the element as its <c>StyleId</c> too.</summary>
    public static string NameOf(Element element) => element.StyleId ?? string.Empty;

    public static Element? Find(Element root, string path)
    {
        var steps = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split(':')).ToList();
        if (steps.Count == 0)
        {
            return null;
        }

        Element? element = root;
        foreach (var step in steps.Skip(1))
        {
            var ordinal = step.Length > 1 && int.TryParse(step[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var o) ? o : 0;
            element = Children(element).Where(c => TypeName(c) == step[0]).Skip(ordinal).FirstOrDefault();
            if (element is null)
            {
                return null;
            }
        }

        return element;
    }
}
