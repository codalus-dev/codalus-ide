using System.Collections;
using System.Reflection;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using MauiWindow = Microsoft.Maui.Controls.Window;

namespace Codalus.Maui.LiveAgent;

/// <summary>
/// The highlight and pick mode of a MAUI app on Avalonia's MAUI backend. MAUI's window overlay draws its adorner and
/// takes the taps on Android, iOS, Mac Catalyst and Windows; on Avalonia's backend (a plain .NET target) it has no
/// platform side, so it draws nothing and no tap reaches it (1.4 hand checks). There the highlight is an Avalonia
/// adorner over the element's platform view and pick mode listens to the window's pointer presses, as the Avalonia
/// agent does (ADR 0052). By reflection: the agent ships without Avalonia, and only such an app has it.
/// </summary>
internal sealed class AvaloniaOverlay(Func<bool> picking, Action<Element> picked)
{
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.Instance;
    private const BindingFlags Static = BindingFlags.Public | BindingFlags.Static;

    private readonly HashSet<object> _hooked = new(ReferenceEqualityComparer.Instance);
    private object? _adorner;
    private IList? _layerChildren;

    /// <summary>Whether an element is drawn by Avalonia's MAUI backend: its platform view is an Avalonia control.</summary>
    public static bool Draws(Element element) => IsAvalonia(PlatformView(element));

    private static object? PlatformView(Element element) => (element as IElement)?.Handler?.PlatformView;

    private static bool IsAvalonia(object? view) =>
        view?.GetType().Assembly.GetName().Name?.StartsWith("Avalonia", StringComparison.Ordinal) == true;

    /// <summary>Puts the adorner over the element (or none), as the Avalonia agent's: a translucent blue rectangle.</summary>
    public void Highlight(Element? element)
    {
        _layerChildren?.Remove(_adorner);
        _adorner = null;
        _layerChildren = null;
        if (element is null || PlatformView(element) is not { } view || !IsAvalonia(view))
        {
            return;
        }

        var layerType = AvaloniaType(view, "Avalonia.Controls.Primitives.AdornerLayer");
        if (layerType.GetMethod("GetAdornerLayer", Static)?.Invoke(null, [view]) is not { } layer
            || layer.GetType().GetProperty("Children", Instance)?.GetValue(layer) is not IList children)
        {
            return; // a view not on screen, or a window without an adorner layer: no highlight
        }

        var brush = AvaloniaType(view, "Avalonia.Media.Brush").GetMethod("Parse", Static, null, [typeof(string)], null)!;
        var border = Activator.CreateInstance(AvaloniaType(view, "Avalonia.Controls.Border"))!;
        border.GetType().GetProperty("Background")!.SetValue(border, brush.Invoke(null, ["#406495ED"]));
        border.GetType().GetProperty("BorderBrush")!.SetValue(border, brush.Invoke(null, ["#FF6495ED"]));
        border.GetType().GetProperty("BorderThickness")!.SetValue(border, Activator.CreateInstance(AvaloniaType(view, "Avalonia.Thickness"), 1d));
        border.GetType().GetProperty("IsHitTestVisible")!.SetValue(border, false);
        layerType.GetMethod("SetAdornedElement", Static)!.Invoke(null, [border, view]);
        children.Add(border);
        _adorner = border;
        _layerChildren = children;
    }

    /// <summary>While picking, the next press in the window selects the MAUI element under it instead of reaching it.</summary>
    public void Pick(MauiWindow window, bool on)
    {
        if (!on || window.Page is not { } page || PlatformView(page) is not { } view || !IsAvalonia(view)
            || AvaloniaType(view, "Avalonia.Controls.TopLevel").GetMethod("GetTopLevel", Static)?.Invoke(null, [view]) is not { } topLevel
            || !_hooked.Add(topLevel))
        {
            return;
        }

        // Tunneling, handled presses too: the press is taken before the control under it sees it.
        var pressed = AvaloniaType(view, "Avalonia.Input.InputElement").GetField("PointerPressedEvent", Static)!.GetValue(null)!;
        var argsType = AvaloniaType(view, "Avalonia.Input.PointerPressedEventArgs");
        var handler = Delegate.CreateDelegate(typeof(EventHandler<>).MakeGenericType(argsType), new Hook(this, window),
            typeof(Hook).GetMethod(nameof(Hook.OnPointerPressed), Instance)!);
        var addHandler = topLevel.GetType().GetMethods(Instance).First(m => m.Name == "AddHandler" && m.GetParameters() is
            [{ ParameterType.Name: "RoutedEvent" }, { ParameterType.Name: "Delegate" }, _, _]);
        var routes = Enum.Parse(addHandler.GetParameters()[2].ParameterType, "Tunnel");
        addHandler.Invoke(topLevel, [pressed, handler, routes, true]);
    }

    private void OnPointerPressed(MauiWindow window, EventArgs e)
    {
        if (!picking() || e.GetType().GetProperty("Source")?.GetValue(e) is not { } source || Under(window, source) is not { } hit)
        {
            return;
        }

        e.GetType().GetProperty("Handled")?.SetValue(e, true); // the press selects; it doesn't press the button
        picked(hit);
    }

    /// <summary>The MAUI element a pressed Avalonia control belongs to: the nearest of its ancestors that is one's platform view.</summary>
    internal static Element? Under(MauiWindow window, object source)
    {
        var views = new Dictionary<object, Element>(ReferenceEqualityComparer.Instance);
        Collect(window, views);
        var parentOf = AvaloniaType(source, "Avalonia.VisualTree.VisualExtensions").GetMethods(Static)
            .First(m => m.Name == "GetVisualParent" && !m.IsGenericMethod && m.GetParameters().Length == 1);
        for (var current = source; current is not null; current = parentOf.Invoke(null, [current]))
        {
            if (views.TryGetValue(current, out var element) && element is not MauiWindow)
            {
                return element;
            }
        }

        return null;
    }

    /// <summary>Every element of the window's visual tree (template parts and list items too) by its platform view.</summary>
    private static void Collect(IVisualTreeElement element, Dictionary<object, Element> views)
    {
        if (element is Element { } mauiElement && PlatformView(mauiElement) is { } view)
        {
            views.TryAdd(view, mauiElement);
        }

        foreach (var child in element.GetVisualChildren())
        {
            Collect(child, views);
        }
    }

    /// <summary>An Avalonia type, from the assemblies of the app's Avalonia (the one the given object's type is from first).</summary>
    private static Type AvaloniaType(object from, string fullName) =>
        from.GetType().Assembly.GetType(fullName, throwOnError: false)
        ?? AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.GetName().Name?.StartsWith("Avalonia", StringComparison.Ordinal) == true)
            .Select(a => a.GetType(fullName, throwOnError: false))
            .FirstOrDefault(t => t is not null)
        ?? throw new InvalidOperationException(fullName + " not found in the app's Avalonia.");

    /// <summary>A window's press handler: which window it listens to, for the elements under the press.</summary>
    private sealed class Hook(AvaloniaOverlay overlay, MauiWindow window)
    {
        public void OnPointerPressed(object? sender, EventArgs e) => overlay.OnPointerPressed(window, e);
    }
}
