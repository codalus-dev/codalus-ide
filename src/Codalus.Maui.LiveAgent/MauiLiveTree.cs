using System.Globalization;
using System.Reflection;
using Codalus.Maui;
using Microsoft.Maui;
using Microsoft.Maui.Controls;

namespace Codalus.Maui.LiveAgent;

/// <summary>
/// A running MAUI app's trees (M72b, ADR 0135) in the live agent's terms (ADR 0052): the logical tree is MAUI's
/// logical children (<see cref="IElementController.LogicalChildren"/>: a window's page, a shell's items, a layout's children, an items view's items),
/// the visual tree its <see cref="IVisualTreeElement"/> children (with a control template's parts). An element is
/// templated when no XAML file declares it (<see cref="Templated"/>).
/// </summary>
internal static class MauiLiveTree
{
    public const char Record = '\u001e';
    public const char Field = '\u001f';

    public static string Clean(string? text) =>
        (text ?? string.Empty).Replace(Record, ' ').Replace(Field, ' ').Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    public static string Join(IEnumerable<IEnumerable<string>> records) =>
        string.Join(Record.ToString(), records.Select(r => string.Join(Field.ToString(), r.Select(Clean))));

    public static string Number(double value) =>
        double.IsFinite(value) ? value.ToString("0.##", CultureInfo.InvariantCulture) : "0";

    public static IEnumerable<Element> LogicalChildren(Element element) => ((IElementController)element).LogicalChildren;

    public static IEnumerable<Element> VisualChildren(Element element) =>
        element is IVisualTreeElement visual ? visual.GetVisualChildren().OfType<Element>() : [];

    /// <summary>
    /// Whether a template or code made an element rather than a XAML file declaring it: it isn't one of its XAML root's
    /// declared elements, nor the app's frame (a window, a page, a shell's items). An items view's items are templated.
    /// </summary>
    public sealed class Templated
    {
        private readonly Dictionary<Element, Dictionary<Element, Element?>> _declared = new(ReferenceEqualityComparer.Instance);

        public bool Is(Element element)
        {
            if (element is Window or Page or BaseShellItem or Application)
            {
                return false;
            }

            var root = RootOf(element);
            if (!_declared.TryGetValue(root, out var declared))
            {
                declared = _declared[root] = MauiElements.Declared(root);
            }

            return !declared.ContainsKey(element);
        }
    }

    /// <summary>Whether <paramref name="type"/> is a XAML file's class: MAUI's XAML generator marks it with the file.</summary>
    public static bool HasXaml(Type type) =>
        type.GetCustomAttributesData().Any(a => a.AttributeType.Name == "XamlFilePathAttribute");

    /// <summary>
    /// The root a path starts from (ADR 0135): the nearest element up from <paramref name="element"/>, itself included,
    /// whose class is a XAML file's (its <c>x:Class</c>), else the page it's on.
    /// </summary>
    public static Element RootOf(Element element)
    {
        Element? page = null;
        for (Element? current = element; current is not null; current = current.Parent)
        {
            if (HasXaml(current.GetType()))
            {
                return current;
            }

            page ??= current as Page;
        }

        return page ?? element;
    }

    /// <summary>
    /// The XAML root's class and the element's declared path from it: an element a template or code made is reported as
    /// its nearest declared ancestor.
    /// </summary>
    public static (string Type, string Path) PathOf(Element element)
    {
        var root = RootOf(element);
        var declared = MauiElements.Declared(root);
        var current = element;
        while (!declared.ContainsKey(current) && current.Parent is { } parent)
        {
            current = parent;
        }

        if (!declared.ContainsKey(current))
        {
            current = root;
        }

        return (root.GetType().FullName ?? MauiElements.TypeName(root), MauiElements.PathOf(current, declared, null));
    }

    /// <summary>The element a selection reports for a hit: the nearest one up that a XAML file declares.</summary>
    public static Element OutOfTemplates(Element element)
    {
        var declared = MauiElements.Declared(RootOf(element));
        for (Element? current = element; current is not null; current = current.Parent)
        {
            if (declared.ContainsKey(current))
            {
                return current;
            }
        }

        return element;
    }

    /// <summary>
    /// Of the elements MAUI found under a tap (<c>WindowOverlay.Tapped</c>), the one the tap selects: the deepest, the
    /// last drawn of two at the same depth.
    /// </summary>
    public static Element? Deepest(IEnumerable<IVisualTreeElement> hits)
    {
        Element? best = null;
        var bestDepth = -1;
        foreach (var hit in hits)
        {
            if (hit is not Element element || element is VisualElement { IsVisible: false })
            {
                continue;
            }

            var depth = 0;
            for (var current = element.Parent; current is not null; current = current.Parent)
            {
                depth++;
            }

            if (depth >= bestDepth)
            {
                best = element;
                bestDepth = depth;
            }
        }

        return best;
    }

    /// <summary>The types a reload finds its class in: the app's own assemblies, not MAUI's or the framework's.</summary>
    public static Type? FindType(string className) =>
        AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic)
            .Select(a => SafeType(a, className))
            .FirstOrDefault(t => t is not null);

    private static Type? SafeType(Assembly assembly, string name)
    {
        try
        {
            return assembly.GetType(name, throwOnError: false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            return null;
        }
    }
}
