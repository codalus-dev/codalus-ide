using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using static Codalus.Maui.LiveAgent.MauiLiveTree;
using MauiApplication = Microsoft.Maui.Controls.Application;
using MauiWindow = Microsoft.Maui.Controls.Window;

namespace Codalus.Maui.LiveAgent;

/// <summary>
/// The live agent for .NET MAUI apps (M72b, ADR 0135): the Live Visual Tree and Live Property Explorer's view of a
/// running MAUI app, with the commands and replies of the Avalonia and WPF agents (ADR 0052, 0072), so the IDE's
/// <c>LiveSession</c> and tool windows serve all three. Lists are records separated by <see cref="MauiLiveTree.Record"/>,
/// fields by <see cref="MauiLiveTree.Field"/>; element ids stay the same while the elements live. Every command runs on
/// the app's dispatcher:
/// <list type="bullet">
/// <item><c>windows</c> → id, title, type (the page's class), width, height per open window</item>
/// <item><c>tree id logical|visual</c> → id, parent id, type, name, templated per element, depth first</item>
/// <item><c>props id</c> → name, value, type, source, read-only per bindable property: the element type's, and the
/// attached ones set on it</item>
/// <item><c>set id property value</c> → <c>ok</c>: the value converted as XAML would, set as a local value</item>
/// <item><c>highlight id|none</c> → <c>ok</c>: MAUI's diagnostics adorner over the element</item>
/// <item><c>pick on|off</c> → <c>ok</c>: the next tap in the app selects its element (<c>event picked id logicalId</c>)
/// instead of reaching it</item>
/// <item><c>path id</c> → the XAML root's class and the element's declared path from it</item>
/// <item><c>bindings</c> → the bindings that failed since the last request (<see cref="MauiBindings"/>)</item>
/// <item><c>reload loader assembly uri compiled base64</c> → XAML Hot Reload (<see cref="MauiReload"/>; the loader,
/// assembly, URI and compiled arguments are Avalonia's and unused here)</item>
/// </list>
/// The rest (XAML breakpoints, Break When Value Changes, the style explanation, the agents' app tools) answer that MAUI
/// apps don't have them yet.
/// </summary>
internal sealed class LiveAgent
{
    private readonly ConditionalWeakTable<Element, object> _ids = new();
    private readonly Dictionary<int, WeakReference<Element>> _elements = [];
    private readonly HashSet<IWindowOverlay> _hooked = new(ReferenceEqualityComparer.Instance);
    private readonly AvaloniaOverlay _avalonia;
    private int _next;
    private bool _picking;

    public LiveAgent(Action<string> send)
    {
        _send = send;
        _avalonia = new AvaloniaOverlay(() => _picking, Picked);
    }

    private readonly Action<string> _send;

    public string Handle(string[] request)
    {
        var command = request[1];
        string Arg(int index) => request.Length > index ? request[index] : string.Empty;
        if (command == "ping")
        {
            return "pong";
        }

        if (command == "xbreaks")
        {
            // The IDE sends its XAML breakpoints to every agent: MAUI's aren't bound (none told as bound).
            return string.Empty;
        }

        // Application.Current is set once the app's own Application exists; until then the IDE asks again.
        var application = MauiApplication.Current ?? throw new InvalidOperationException("The app hasn't started MAUI yet.");
        return AgentLink.OnUiThread(application.Dispatcher, () => command switch
        {
            "windows" => Windows(application),
            "tree" => Tree(Element(Arg(2)), Arg(3) == "visual"),
            "props" => Props(Element(Arg(2))),
            "set" => Set(Element(Arg(2)), Arg(3), Arg(4)),
            "highlight" => Highlight(application, Arg(2) == "none" ? null : Element(Arg(2))),
            "pick" => Pick(application, Arg(2) == "on"),
            "path" => Path(Element(Arg(2))),
            "bindings" => MauiBindings.Take(),
            "reload" => MauiReload.Reload(application, MauiReload.Decode(Arg(6))),
            // TODO(issue): Break When Value Changes, the style explanation and the desktop-app tools for agents.
            "watch" or "styles" or "controls" or "picture" or "input" =>
                throw new NotSupportedException("MAUI apps don't have this yet (" + command + ")."),
            _ => throw new InvalidOperationException("Unknown command " + command),
        });
    }

    // ------------------------------------------------------------------ ids

    internal int IdOf(Element element)
    {
        if (_ids.TryGetValue(element, out var boxed))
        {
            return (int)boxed;
        }

        var id = ++_next;
        _ids.Add(element, id);
        _elements[id] = new WeakReference<Element>(element);
        return id;
    }

    internal Element Element(string id) =>
        int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
        && _elements.TryGetValue(number, out var reference) && reference.TryGetTarget(out var element)
            ? element
            : throw new InvalidOperationException("The element is gone (" + id + ").");

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ windows and trees

    internal string Windows(MauiApplication application) =>
        Join(application.Windows.Select(w => new[]
        {
            Text(IdOf(w)),
            w.Title is { Length: > 0 } title ? title : w.Page?.Title ?? string.Empty,
            (w.Page is { } page ? CurrentPage(page) : (Element)w).GetType().FullName ?? string.Empty,
            Number(w.Width > 0 ? w.Width : w.Page?.Width ?? 0),
            Number(w.Height > 0 ? w.Height : w.Page?.Height ?? 0),
        }));

    /// <summary>The page a window shows: its shell's, navigation page's or tabbed page's current page.</summary>
    private static Page CurrentPage(Page page) => page switch
    {
        Shell { CurrentPage: { } current } => CurrentPage(current),
        NavigationPage { CurrentPage: { } current } => CurrentPage(current),
        TabbedPage { CurrentPage: { } current } => CurrentPage(current),
        FlyoutPage { Detail: { } detail } => CurrentPage(detail),
        _ => page,
    };

    internal string Tree(Element root, bool visual)
    {
        var records = new List<string[]>();
        var templated = new Templated();
        var seen = new HashSet<Element>(ReferenceEqualityComparer.Instance);
        void Walk(Element element, int parent)
        {
            if (!seen.Add(element))
            {
                return;
            }

            var id = IdOf(element);
            records.Add([Text(id), Text(parent), MauiElements.TypeName(element), MauiElements.NameOf(element), templated.Is(element) ? "1" : "0"]);
            foreach (var child in visual ? VisualChildren(element) : LogicalChildren(element).Concat(MauiElements.Children(element)))
            {
                Walk(child, id);
            }
        }

        Walk(root, 0);
        return Join(records);
    }

    // ------------------------------------------------------------------ properties

    internal static string Props(Element element) =>
        Join(MauiProperties.Of(element)
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => new[]
            {
                p.Name,
                MauiProperties.Format(MauiProperties.SafeValue(element, p.Property)),
                p.Property.ReturnType.Name,
                MauiProperties.Source(element, p.Property),
                p.Property.IsReadOnly ? "1" : "0",
            }));

    internal static string Set(Element element, string name, string text)
    {
        var (property, _) = MauiProperties.Of(element).FirstOrDefault(p => p.Name == name);
        if (property is null)
        {
            throw new InvalidOperationException("No property " + name + ".");
        }

        if (property.IsReadOnly)
        {
            throw new InvalidOperationException(name + " is read-only.");
        }

        element.SetValue(property, MauiProperties.Parse(element, property, text));
        return "ok";
    }

    // ------------------------------------------------------------------ highlight, pick, path

    private string Highlight(MauiApplication application, Element? element)
    {
        foreach (var window in application.Windows)
        {
            window.VisualDiagnosticsOverlay?.RemoveAdorners();
        }

        _avalonia.Highlight(null);
        if (element is not null && AvaloniaOverlay.Draws(element))
        {
            _avalonia.Highlight(element); // Avalonia's MAUI backend: MAUI's overlay draws nothing there
        }
        else if (element is IVisualTreeElement visual && WindowOf(element) is { VisualDiagnosticsOverlay: { } overlay })
        {
            // MAUI's own adorner (a rectangle over the element), drawn by the window's overlay on each platform.
            overlay.Initialize();
            overlay.AddAdorner(visual, false); // without scrolling to it
        }

        return "ok";
    }

    private static MauiWindow? WindowOf(Element element)
    {
        for (Element? current = element; current is not null; current = current.Parent)
        {
            if (current is MauiWindow window)
            {
                return window;
            }
        }

        return null;
    }

    private string Pick(MauiApplication application, bool on)
    {
        _picking = on;
        foreach (var window in application.Windows)
        {
            if (window.Page is { } page && AvaloniaOverlay.Draws(page))
            {
                _avalonia.Pick(window, on); // Avalonia's MAUI backend: no tap reaches MAUI's overlay there
                continue;
            }

            if (window.VisualDiagnosticsOverlay is not IWindowOverlay overlay)
            {
                continue;
            }

            if (on)
            {
                overlay.Initialize();
                if (_hooked.Add(overlay))
                {
                    overlay.Tapped += OnTapped;
                }
            }

            // While picking, the overlay takes the taps: the tap selects, it doesn't press the button.
            overlay.DisableUITouchEventPassthrough = on;
            overlay.EnableDrawableTouchHandling = on;
        }

        return "ok";
    }

    private void OnTapped(object? sender, WindowOverlayTappedEventArgs e)
    {
        if (_picking && Deepest(e.VisualTreeElements) is { } hit)
        {
            Picked(hit);
        }
    }

    /// <summary>A pick's element: pick mode ends, and the IDE selects it (and the element its XAML declares).</summary>
    private void Picked(Element hit)
    {
        if (MauiApplication.Current is { } application)
        {
            Pick(application, on: false);
        }

        _send("event\tpicked\t" + Text(IdOf(hit)) + "\t" + Text(IdOf(OutOfTemplates(hit))));
    }

    private static string Path(Element element)
    {
        var (type, path) = PathOf(element);
        return type + "\t" + path;
    }
}

/// <summary>A MAUI element's bindable properties, their values, where they come from, and values from text.</summary>
internal static class MauiProperties
{
    /// <summary>The element's bindable properties: its type's (and its bases'), and the attached ones set on it.</summary>
    public static List<(BindableProperty Property, string Name)> Of(BindableObject element)
    {
        var type = element.GetType();
        var seen = new HashSet<BindableProperty>(ReferenceEqualityComparer.Instance);
        var result = new List<(BindableProperty, string)>();
        for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            foreach (var field in current.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (field.FieldType != typeof(BindableProperty) || field.GetValue(null) is not BindableProperty property || !seen.Add(property))
                {
                    continue;
                }

                // An attached property (Grid.Row): a static Get method and no instance property of its name.
                var attached = type.GetProperty(property.PropertyName, BindingFlags.Public | BindingFlags.Instance) is null
                    && property.DeclaringType.GetMethod("Get" + property.PropertyName, BindingFlags.Public | BindingFlags.Static) is not null;
                if (attached)
                {
                    continue;
                }

                result.Add((property, property.PropertyName));
            }
        }

        // The attached properties set on it, from the types whose properties it uses most: the layouts.
        foreach (var owner in AttachedOwners(element))
        {
            foreach (var field in owner.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (field.FieldType == typeof(BindableProperty) && field.GetValue(null) is BindableProperty property
                    && !seen.Contains(property) && owner.GetMethod("Get" + property.PropertyName, BindingFlags.Public | BindingFlags.Static) is not null
                    && element.IsSet(property) && seen.Add(property))
                {
                    result.Add((property, owner.Name + "." + property.PropertyName));
                }
            }
        }

        return result;
    }

    private static IEnumerable<Type> AttachedOwners(BindableObject element)
    {
        yield return typeof(Grid);
        yield return typeof(AbsoluteLayout);
        yield return typeof(FlexLayout);
        yield return typeof(SemanticProperties);
        yield return typeof(AutomationProperties);
        yield return typeof(ToolTipProperties);
        yield return typeof(Shell);
        yield return typeof(NavigationPage);
        yield return typeof(VisualStateManager);
        if (element is Element { Parent: { } parent } && parent.GetType().Assembly != typeof(Element).Assembly)
        {
            yield return parent.GetType();
        }
    }

    public static object? SafeValue(BindableObject element, BindableProperty property)
    {
        try
        {
            return element.GetValue(property);
        }
        catch (Exception ex)
        {
            return "(" + ex.Message + ")";
        }
    }

    public static string Format(object? value) => value switch
    {
        null => "(null)",
        string text => text,
        Microsoft.Maui.Graphics.Color color => color.ToArgbHex(includeAlpha: true),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static readonly MethodInfo? s_getContext = typeof(BindableObject).GetMethod("GetContext", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(BindableProperty)]);

    /// <summary>
    /// Where the value comes from, in the words of the Avalonia and WPF agents where they match: MAUI keeps each value
    /// with its setter's specificity (internal, read by reflection; <c>Local</c> or <c>Default</c> when it can't be).
    /// </summary>
    public static string Source(BindableObject element, BindableProperty property)
    {
        try
        {
            if (s_getContext?.Invoke(element, [property]) is { } context
                && context.GetType().GetField("Values", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(context) is { } values
                && values.GetType().GetMethod("GetSpecificity", Type.EmptyTypes)?.Invoke(values, null) is { } specificity)
            {
                bool Is(string name) => specificity.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(specificity) is true;
                if (Is("IsDefault"))
                {
                    return "Default";
                }

                if (Is("IsBinding"))
                {
                    return "Binding";
                }

                if (Is("IsDynamicResource"))
                {
                    return "Dynamic resource";
                }

                if (Is("IsVsm"))
                {
                    return "Visual state";
                }

                if (Is("IsHandler"))
                {
                    return "Platform";
                }

                if (Is("IsManual"))
                {
                    return "Local";
                }

                var triggers = specificity.GetType().GetProperty("TriggerIndex", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(specificity);
                return triggers is ushort index && index > 0 ? "Trigger" : "Style";
            }
        }
        catch (Exception ex) when (ex is TargetInvocationException or MemberAccessException or ArgumentException)
        {
        }

        return element.IsSet(property) ? "Local" : "Default";
    }

    /// <summary>A value from text as XAML converts it: the property's own type converter, else its type's.</summary>
    public static object? Parse(BindableObject element, BindableProperty property, string text)
    {
        var type = property.ReturnType;
        if (text == "(null)" && (!type.IsValueType || Nullable.GetUnderlyingType(type) is not null))
        {
            return null;
        }

        if (type == typeof(string) || type == typeof(object))
        {
            return text;
        }

        var declared = element.GetType().GetProperty(property.PropertyName, BindingFlags.Public | BindingFlags.Instance);
        var converterType = declared?.GetCustomAttribute<TypeConverterAttribute>()?.ConverterTypeName is { Length: > 0 } name
            ? Type.GetType(name, throwOnError: false)
            : null;
        var converter = converterType is not null && Activator.CreateInstance(converterType) is TypeConverter own ? own : TypeDescriptor.GetConverter(type);
        if (converter.CanConvertFrom(typeof(string)))
        {
            return converter.ConvertFromInvariantString(text);
        }

        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying.IsEnum
            ? Enum.Parse(underlying, text, ignoreCase: true)
            : Convert.ChangeType(text, underlying, CultureInfo.InvariantCulture);
    }
}
