using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using static Codalus.Windows.LiveAgent.LiveRecords;

namespace Codalus.Windows.LiveAgent;

/// <summary>
/// The live agent in a running WinUI 3 app (M72c, ADR 0136), with the commands and replies of the other agents (ADR 0052).
/// WinUI is the app's own Windows App SDK, reached by reflection (<see cref="WinUI"/>), so the agent references nothing
/// of it and works with any version the app has:
/// <list type="bullet">
/// <item><c>windows</c> → the app's windows: WinUI has no list of them, so they're the windows the app's
/// <c>Application</c> keeps in its fields (as a new app's <c>App</c> keeps its main window), and the windows those keep</item>
/// <item><c>tree id logical|visual</c> → logical: the elements the XAML declares (a window's content, a content control's
/// content, a panel's children, a border's child, an items control's element items); visual: <c>VisualTreeHelper</c>'s
/// children, the templates' parts marked templated</item>
/// <item><c>props id</c> → the element's dependency properties (its type's static <c>…Property</c> properties) and the
/// attached ones set on it, with their source: <c>Binding</c>, <c>Local</c>, <c>Style</c> or <c>Default</c></item>
/// <item><c>set id property value</c> → the value converted as XAML would (<c>XamlBindingHelper.ConvertValue</c>)</item>
/// <item><c>highlight</c>, <c>pick</c> → <see cref="Overlay"/>, in the window's pixels (its rasterization scale)</item>
/// <item><c>path id</c> → the nearest XAML class around the element (a window, page or user control the XAML compiler
/// made) and the element's steps from it, as the C# host's XAML tree names them</item>
/// </list>
/// Every command runs on the UI thread of the app's first window (its <c>DispatcherQueue</c>).
/// </summary>
internal sealed class WinUIAgent(Action<string> send)
{
    private readonly ConditionalWeakTable<object, object> _ids = new();
    private readonly Dictionary<int, WeakReference<object>> _elements = [];
    private int _next;

    public string Handle(string[] request)
    {
        var command = request[1];
        string Arg(int index) => request.Length > index ? request[index] : string.Empty;
        switch (command)
        {
            case "ping":
                return "pong";
            case "xbreaks":
            case "bindings":
                return string.Empty;
            case "reload":
                return "none";
        }

        var application = WinUI.CurrentApplication() ?? throw new InvalidOperationException("The app hasn't started WinUI yet.");

        // The windows the app keeps, found in fields: a window's own members (its AppWindow, its content) answer only on
        // its thread, and read from this one they threw, so every window looked closed and the tree stayed empty
        // (WinUIShellTests on Windows CI, PR #768's run 49916130862). Its DispatcherQueue answers on any thread.
        var kept = WinUI.WindowsOf(application);
        if (kept.Count == 0)
        {
            return command == "windows" ? string.Empty : throw new InvalidOperationException("The app has no window yet.");
        }

        var queue = WinUI.DispatcherQueueOf(kept[0]) ?? throw new InvalidOperationException("The app's window has no dispatcher queue.");
        return AgentLink.OnUiThread(WinUI.HasThreadAccess(queue), work => WinUI.TryEnqueue(queue, work), () => WinUI.Open(kept) is { Count: > 0 } windows ? command switch
        {
            "windows" => Windows(windows),
            "tree" => Tree(Element(Arg(2)), Arg(3) == "visual"),
            "props" => Props(Element(Arg(2))),
            "set" => Set(Element(Arg(2)), Arg(3), Arg(4)),
            "highlight" => Highlight(windows, Arg(2) == "none" ? null : Element(Arg(2))),
            "pick" => Pick(windows, Arg(2) == "on"),
            "path" => Path(windows, Element(Arg(2))),
            "watch" or "styles" or "controls" or "picture" or "input" =>
                // TODO(issue): Break When Value Changes, the style explanation and the desktop-app tools for agents in WinUI apps.
                throw new NotSupportedException("WinUI apps don't have this yet (" + command + ")."),
            _ => throw new InvalidOperationException("Unknown command " + command),
        } : command == "windows" ? string.Empty : throw new InvalidOperationException("The app has no window open."));
    }

    // ------------------------------------------------------------------ ids

    private int IdOf(object element)
    {
        if (_ids.TryGetValue(element, out var boxed))
        {
            return (int)boxed;
        }

        var id = ++_next;
        _ids.Add(element, id);
        _elements[id] = new WeakReference<object>(element);
        return id;
    }

    private object Element(string id) =>
        int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
        && _elements.TryGetValue(number, out var reference) && reference.TryGetTarget(out var element)
            ? element
            : throw new InvalidOperationException("The element is gone (" + id + ").");

    // ------------------------------------------------------------------ windows and trees

    private string Windows(List<object> windows) =>
        Join(windows.Select(w =>
        {
            var (width, height) = WinUI.WindowSize(w);
            return new[] { Text(IdOf(w)), WinUI.Get(w, "Title") as string ?? string.Empty, w.GetType().FullName ?? w.GetType().Name, Number(width), Number(height) };
        }));

    private string Tree(object root, bool visual)
    {
        var records = new List<string[]>();
        var declared = visual ? Declared(root) : null;
        void Visit(object element, int parent)
        {
            var id = IdOf(element);
            var templated = declared is not null && !WinUI.IsWindow(element) && !declared.ContainsKey(element);
            records.Add([Text(id), Text(parent), element.GetType().Name, WinUI.NameOf(element), templated ? "1" : "0"]);
            foreach (var child in visual ? WinUI.VisualChildren(element) : WinUI.DeclaredChildren(element))
            {
                Visit(child, id);
            }
        }

        Visit(root, 0);
        return Join(records);
    }

    /// <summary>Every declared element under <paramref name="root"/>, with its declared parent (the root's is null).</summary>
    internal static Dictionary<object, object?> Declared(object root)
    {
        var result = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [root] = null };
        var stack = new Stack<object>([root]);
        while (stack.Count > 0)
        {
            var element = stack.Pop();
            foreach (var child in WinUI.DeclaredChildren(element))
            {
                if (result.TryAdd(child, element))
                {
                    stack.Push(child);
                }
            }
        }

        return result;
    }

    // ------------------------------------------------------------------ properties

    private static string Props(object element)
    {
        if (WinUI.IsWindow(element))
        {
            return Join([["Title", WinUI.Get(element, "Title") as string ?? string.Empty, "String", "Local", "0"]]);
        }

        var records = new List<string[]>();
        foreach (var (name, property, type, readOnly) in WinUI.DependencyProperties(element))
        {
            string value, source;
            try
            {
                value = WinUI.Format(WinUI.GetValue(element, property));
                source = WinUI.SourceOf(element, property);
            }
            catch (Exception ex) when (ex is TargetInvocationException or InvalidOperationException or ArgumentException or NotSupportedException or System.Runtime.InteropServices.COMException)
            {
                value = "(" + (ex.InnerException ?? ex).Message + ")";
                source = "Default";
            }

            records.Add([name, value, type?.Name ?? string.Empty, source, readOnly ? "1" : "0"]);
        }

        return Join(records.OrderBy(r => r[0], StringComparer.Ordinal));
    }

    private static string Set(object element, string name, string text)
    {
        var (_, property, type, readOnly) = WinUI.DependencyProperties(element).FirstOrDefault(p => p.Name == name);
        if (property is null)
        {
            throw new InvalidOperationException("No property " + name + ".");
        }

        if (readOnly)
        {
            throw new InvalidOperationException(name + " is read-only.");
        }

        object? value;
        try
        {
            value = WinUI.Convert(type ?? typeof(string), text);
        }
        catch (Exception ex) when (ex is TargetInvocationException or FormatException or ArgumentException or InvalidCastException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            throw new InvalidOperationException("'" + text + "' isn't a " + (type?.Name ?? "value") + ": " + (ex.InnerException ?? ex).Message);
        }

        WinUI.SetValue(element, property, value);
        return "ok";
    }

    // ------------------------------------------------------------------ highlight, pick, path

    private static string Highlight(List<object> windows, object? element)
    {
        Overlay.Highlight(element is null ? null : WinUI.ScreenBounds(windows, element));
        return "ok";
    }

    private string Pick(List<object> windows, bool on)
    {
        if (!on)
        {
            Overlay.StopPick();
            return "ok";
        }

        var targets = windows.Select(w => (Window: w, Handle: WinUI.HandleOf(w))).Where(w => w.Handle != IntPtr.Zero).ToList();
        Overlay.StartPick(targets.Select(t =>
        {
            var (x, y, width, height) = Overlay.ClientOnScreen(t.Handle);
            return (t.Handle, x, y, width, height);
        }), (x, y) =>
        {
            foreach (var (window, handle) in targets)
            {
                if (WinUI.At(window, handle, x, y) is { } hit)
                {
                    var logical = NearestDeclared(window, hit) ?? hit;
                    send("event\tpicked\t" + Text(IdOf(hit)) + "\t" + Text(IdOf(logical)));
                    return;
                }
            }
        });
        return "ok";
    }

    /// <summary>The element itself when the window's XAML (or a XAML it contains) declares it, else its nearest ancestor that is.</summary>
    private static object? NearestDeclared(object window, object element)
    {
        var declared = Declared(window);
        for (object? current = element; current is not null; current = WinUI.VisualParent(current))
        {
            if (declared.ContainsKey(current))
            {
                return current;
            }
        }

        return null;
    }

    /// <summary>
    /// The XAML class around the element (itself when it is one) and the steps from it to the element, through the
    /// declared tree of the window that has it; an element a template made goes to the declared element around it.
    /// </summary>
    private static string Path(List<object> windows, object element)
    {
        foreach (var window in windows)
        {
            var declared = Declared(window);
            var target = element;
            if (!declared.ContainsKey(target))
            {
                target = NearestDeclaredIn(declared, element);
                if (target is null)
                {
                    continue;
                }
            }

            // The nearest XAML class, self included: its file is where the element is declared.
            var root = target;
            while (!WinUI.HasXaml(root.GetType()) && declared.GetValueOrDefault(root) is { } parent)
            {
                root = parent;
            }

            var steps = new List<string>();
            for (object? current = target; current is not null; current = ReferenceEquals(current, root) ? null : declared.GetValueOrDefault(current))
            {
                var parent = ReferenceEquals(current, root) ? null : declared.GetValueOrDefault(current);
                var type = current.GetType().Name;
                var ordinal = parent is null ? 0 : WinUI.DeclaredChildren(parent).Where(c => c.GetType().Name == type).TakeWhile(c => !ReferenceEquals(c, current)).Count();
                steps.Add(Step(type, ordinal, WinUI.NameOf(current)));
            }

            steps.Reverse();
            return (root.GetType().FullName ?? root.GetType().Name) + "\t" + string.Join("/", steps);
        }

        throw new InvalidOperationException("The element isn't in an open window.");
    }

    private static object? NearestDeclaredIn(Dictionary<object, object?> declared, object element)
    {
        for (object? current = element; current is not null; current = WinUI.VisualParent(current))
        {
            if (declared.ContainsKey(current))
            {
                return current;
            }
        }

        return null;
    }
}

/// <summary>
/// WinUI 3 by reflection over the app's own Windows App SDK projection (<c>Microsoft.WinUI</c>): its types are found
/// among the loaded assemblies by name, and their members called through reflection.
/// </summary>
internal static class WinUI
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Dictionary<string, Type?> s_types = new(StringComparer.Ordinal);
    private static readonly Dictionary<Type, List<(string Name, object Property, Type? Type, bool ReadOnly)>> s_properties = [];

    public static Type? TypeOf(string fullName)
    {
        lock (s_types)
        {
            if (s_types.TryGetValue(fullName, out var cached) && cached is not null)
            {
                return cached;
            }

            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName, throwOnError: false)).FirstOrDefault(t => t is not null);
            s_types[fullName] = type;
            return type;
        }
    }

    private static Type Required(string fullName) => TypeOf(fullName) ?? throw new InvalidOperationException("The app has no " + fullName + ".");

    public static object? Get(object target, string property)
    {
        try
        {
            return target.GetType().GetProperty(property, BindingFlags.Instance | BindingFlags.Public)?.GetValue(target);
        }
        catch (TargetInvocationException)
        {
            return null;
        }
    }

    private static object? CallStatic(string type, string method, params object?[] arguments)
    {
        var found = Required(type).GetMethods(BindingFlags.Static | BindingFlags.Public)
            .FirstOrDefault(m => m.Name == method && m.GetParameters().Length == arguments.Length) ?? throw new InvalidOperationException("No " + type + "." + method + ".");
        return found.Invoke(null, arguments);
    }

    // ------------------------------------------------------------------ application, windows, dispatcher

    public static object? CurrentApplication() =>
        TypeOf("Microsoft.UI.Xaml.Application")?.GetProperty("Current", BindingFlags.Static | BindingFlags.Public)?.GetValue(null);

    public static bool IsWindow(object value) => TypeOf("Microsoft.UI.Xaml.Window") is { } window && window.IsInstanceOfType(value);

    /// <summary>
    /// The windows the app keeps: in the application's fields, and in those windows' fields, once each, closed ones too.
    /// Only managed fields are read, so it works on any thread; <see cref="Open"/> leaves out the closed ones.
    /// </summary>
    public static List<object> WindowsOf(object application)
    {
        var result = new List<object>();
        var queue = new Queue<object>([application]);
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance) { application };
        while (queue.Count > 0)
        {
            var owner = queue.Dequeue();
            foreach (var value in FieldValues(owner))
            {
                foreach (var item in value is IEnumerable list and not string ? list.Cast<object?>() : [value])
                {
                    if (item is not null && IsWindow(item) && seen.Add(item))
                    {
                        result.Add(item);
                        queue.Enqueue(item);
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// The open ones of <paramref name="windows"/>, on their UI thread: closed windows stay in fields, and a closed window's
    /// content is gone (its AppWindow is null). Off that thread every window reads as closed.
    /// </summary>
    public static List<object> Open(List<object> windows) => [.. windows.Where(w => Get(w, "AppWindow") is not null)];

    private static IEnumerable<object?> FieldValues(object owner)
    {
        for (var type = owner.GetType(); type is not null && type.Assembly != typeof(object).Assembly && !(type.Namespace ?? string.Empty).StartsWith("Microsoft.UI", StringComparison.Ordinal); type = type.BaseType)
        {
            foreach (var field in type.GetFields(Instance | BindingFlags.DeclaredOnly))
            {
                yield return field.GetValue(owner);
            }

            foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                yield return field.GetValue(null);
            }
        }
    }

    public static object? DispatcherQueueOf(object window) => Get(window, "DispatcherQueue");

    public static bool HasThreadAccess(object queue) => Get(queue, "HasThreadAccess") is true;

    public static bool TryEnqueue(object queue, Action work)
    {
        var handlerType = Required("Microsoft.UI.Dispatching.DispatcherQueueHandler");
        var handler = Delegate.CreateDelegate(handlerType, work.Target, work.Method);
        var method = queue.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .First(m => m.Name == "TryEnqueue" && m.GetParameters().Length == 1);
        return method.Invoke(queue, [handler]) is true;
    }

    public static (double Width, double Height) WindowSize(object window) =>
        Get(window, "Bounds") is { } bounds ? (Number(Get(bounds, "Width")), Number(Get(bounds, "Height"))) : (0, 0);

    private static double Number(object? value) => value is null ? 0 : System.Convert.ToDouble(value, CultureInfo.InvariantCulture);

    public static IntPtr HandleOf(object window)
    {
        if (TypeOf("WinRT.Interop.WindowNative")?.GetMethod("GetWindowHandle", BindingFlags.Static | BindingFlags.Public) is { } native
            && native.Invoke(null, [window]) is IntPtr handle && handle != IntPtr.Zero)
        {
            return handle;
        }

        // Microsoft.UI.Win32Interop.GetWindowFromWindowId(window.AppWindow.Id)
        if (Get(window, "AppWindow") is { } appWindow && Get(appWindow, "Id") is { } id
            && TypeOf("Microsoft.UI.Win32Interop")?.GetMethod("GetWindowFromWindowId", BindingFlags.Static | BindingFlags.Public) is { } fromId
            && fromId.Invoke(null, [id]) is IntPtr fromIdHandle)
        {
            return fromIdHandle;
        }

        return IntPtr.Zero;
    }

    // ------------------------------------------------------------------ trees

    public static string NameOf(object element) => IsWindow(element) ? string.Empty : Get(element, "Name") as string ?? string.Empty;

    /// <summary>
    /// The children the XAML declares: a window's content, a content control's or user control's content (when it's an
    /// element), a panel's children, a border's or viewbox's child, an items control's items that are elements.
    /// </summary>
    public static IEnumerable<object> DeclaredChildren(object element)
    {
        var uiElement = TypeOf("Microsoft.UI.Xaml.UIElement");
        bool IsElement(object? value) => value is not null && uiElement?.IsInstanceOfType(value) == true;
        var result = new List<object>();
        void Add(object? value)
        {
            if (IsElement(value) && !result.Contains(value!, ReferenceEqualityComparer.Instance))
            {
                result.Add(value!);
            }
        }

        if (IsWindow(element))
        {
            Add(Get(element, "Content"));
            return result;
        }

        var type = element.GetType();
        bool Is(string fullName) => TypeOf(fullName)?.IsAssignableFrom(type) == true;
        if (Is("Microsoft.UI.Xaml.Controls.Panel") && Get(element, "Children") is IEnumerable children)
        {
            foreach (var child in children)
            {
                Add(child);
            }
        }

        if (Is("Microsoft.UI.Xaml.Controls.ItemsControl") && Get(element, "Items") is IEnumerable items)
        {
            foreach (var item in items)
            {
                Add(item);
            }
        }

        if (Is("Microsoft.UI.Xaml.Controls.ContentControl") || Is("Microsoft.UI.Xaml.Controls.UserControl"))
        {
            Add(Get(element, "Content"));
        }

        if (Is("Microsoft.UI.Xaml.Controls.Border") || Is("Microsoft.UI.Xaml.Controls.Viewbox"))
        {
            Add(Get(element, "Child"));
        }

        return result;
    }

    public static IEnumerable<object> VisualChildren(object element)
    {
        if (IsWindow(element))
        {
            return Get(element, "Content") is { } content ? [content] : [];
        }

        var count = CallStatic("Microsoft.UI.Xaml.Media.VisualTreeHelper", "GetChildrenCount", element) is int n ? n : 0;
        var result = new List<object>(count);
        for (var i = 0; i < count; i++)
        {
            if (CallStatic("Microsoft.UI.Xaml.Media.VisualTreeHelper", "GetChild", element, i) is { } child)
            {
                result.Add(child);
            }
        }

        return result;
    }

    public static object? VisualParent(object element) =>
        IsWindow(element) ? null : CallStatic("Microsoft.UI.Xaml.Media.VisualTreeHelper", "GetParent", element);

    /// <summary>Whether a class is a XAML file's: WinUI's XAML compiler makes it connect its named elements (<c>IComponentConnector</c>).</summary>
    public static bool HasXaml(Type type) =>
        type.GetInterfaces().Any(i => i.FullName == "Microsoft.UI.Xaml.Markup.IComponentConnector");

    // ------------------------------------------------------------------ properties

    /// <summary>
    /// An element's dependency properties: its type's static <c>…Property</c> properties (WinUI's projection has them as
    /// properties), each with its CLR property's type and whether that has no setter; then the attached properties of
    /// the common owners that are set on it locally.
    /// </summary>
    public static IEnumerable<(string Name, object Property, Type? Type, bool ReadOnly)> DependencyProperties(object element)
    {
        var dependencyProperty = Required("Microsoft.UI.Xaml.DependencyProperty");
        List<(string Name, object Property, Type? Type, bool ReadOnly)> own;
        lock (s_properties)
        {
            if (!s_properties.TryGetValue(element.GetType(), out own!))
            {
                own = [];
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (var type = element.GetType(); type is not null; type = type.BaseType)
                {
                    foreach (var field in type.GetProperties(BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly))
                    {
                        if (field.PropertyType != dependencyProperty || !field.Name.EndsWith("Property", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        var name = field.Name[..^"Property".Length];
                        var clr = element.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
                        if (clr is null || !seen.Add(name))
                        {
                            continue; // an attached property's owner (Grid.RowProperty on a Grid), or one a subclass hides
                        }

                        try
                        {
                            if (field.GetValue(null) is { } property)
                            {
                                own.Add((name, property, clr.PropertyType, clr.SetMethod is not { IsPublic: true }));
                            }
                        }
                        catch (TargetInvocationException)
                        {
                            // a property this version of WinUI doesn't have at run time
                        }
                    }
                }

                s_properties[element.GetType()] = own;
            }
        }

        foreach (var property in own)
        {
            yield return property;
        }

        foreach (var (owner, name, type) in s_attached)
        {
            if (TypeOf(owner)?.GetProperty(name + "Property", BindingFlags.Static | BindingFlags.Public)?.GetValue(null) is { } attached
                && !IsUnset(ReadLocalValue(element, attached)))
            {
                yield return (owner[(owner.LastIndexOf('.') + 1)..] + "." + name, attached, type, false);
            }
        }
    }

    private static readonly (string Owner, string Name, Type Type)[] s_attached =
    [
        ("Microsoft.UI.Xaml.Controls.Grid", "Row", typeof(int)),
        ("Microsoft.UI.Xaml.Controls.Grid", "Column", typeof(int)),
        ("Microsoft.UI.Xaml.Controls.Grid", "RowSpan", typeof(int)),
        ("Microsoft.UI.Xaml.Controls.Grid", "ColumnSpan", typeof(int)),
        ("Microsoft.UI.Xaml.Controls.Canvas", "Left", typeof(double)),
        ("Microsoft.UI.Xaml.Controls.Canvas", "Top", typeof(double)),
        ("Microsoft.UI.Xaml.Controls.Canvas", "ZIndex", typeof(int)),
        ("Microsoft.UI.Xaml.Controls.ToolTipService", "ToolTip", typeof(string)),
        ("Microsoft.UI.Xaml.Automation.AutomationProperties", "Name", typeof(string)),
        ("Microsoft.UI.Xaml.Automation.AutomationProperties", "AutomationId", typeof(string)),
    ];

    public static object? GetValue(object element, object property) => FindMethod(element, "GetValue")?.Invoke(element, [property]);

    public static object? ReadLocalValue(object element, object property) => FindMethod(element, "ReadLocalValue")?.Invoke(element, [property]);

    public static void SetValue(object element, object property, object? value) =>
        (FindMethod(element, "SetValue", 2) ?? throw new InvalidOperationException("The element has no SetValue.")).Invoke(element, [property, value]);

    private static MethodInfo? FindMethod(object element, string name, int parameters = 1) =>
        element.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == parameters);

    private static bool IsUnset(object? value) =>
        value is null
        || ReferenceEquals(value, TypeOf("Microsoft.UI.Xaml.DependencyProperty")?.GetProperty("UnsetValue", BindingFlags.Static | BindingFlags.Public)?.GetValue(null));

    /// <summary>
    /// Where a value comes from: a binding (the local value is a binding expression), a local value, the element's style
    /// (a setter of its <c>Style</c> for the property), else the default (a template, a theme, inheritance, the default).
    /// </summary>
    public static string SourceOf(object element, object property)
    {
        var local = ReadLocalValue(element, property);
        if (!IsUnset(local))
        {
            return local!.GetType().Name.Contains("BindingExpression", StringComparison.Ordinal) ? "Binding" : "Local";
        }

        for (var style = Get(element, "Style"); style is not null; style = Get(style, "BasedOn"))
        {
            if (Get(style, "Setters") is IEnumerable setters
                && setters.Cast<object>().Any(s => Get(s, "Property") is { } p && ReferenceEquals(p, property)))
            {
                return "Style";
            }
        }

        return "Default";
    }

    private static readonly string[] s_argb = ["A", "R", "G", "B"];

    /// <summary>A value as text: numbers invariant, colors <c>#AARRGGBB</c>, a solid brush by its color, WinUI's structs by their fields.</summary>
    public static string Format(object? value)
    {
        switch (value)
        {
            case null:
                return string.Empty;
            case string text:
                return text;
            case IFormattable formattable when value.GetType().IsPrimitive || value is decimal:
                return formattable.ToString(null, CultureInfo.InvariantCulture);
            case Enum:
                return value.ToString() ?? string.Empty;
        }

        var type = value.GetType();
        if (type.FullName == "Windows.UI.Color")
        {
            return "#" + string.Concat(s_argb.Select(f => System.Convert.ToByte(type.GetField(f)?.GetValue(value) ?? Get(value, f), CultureInfo.InvariantCulture).ToString("X2", CultureInfo.InvariantCulture)));
        }

        if (type.Name == "SolidColorBrush" && Get(value, "Color") is { } color)
        {
            return Format(color);
        }

        if (type.IsValueType && (type.Namespace ?? string.Empty).StartsWith("Microsoft.UI", StringComparison.Ordinal) || type.Namespace == "Windows.Foundation")
        {
            var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public);
            if (fields.Length > 0)
            {
                return string.Join(",", fields.Select(f => Format(f.GetValue(value))));
            }
        }

        return value.ToString() ?? string.Empty;
    }

    /// <summary>Text to a property's type: strings as they are, numbers and enums by .NET, the rest as XAML converts it.</summary>
    public static object? Convert(Type type, string text)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;
        if (target == typeof(string) || target == typeof(object))
        {
            return text;
        }

        if (target.IsEnum)
        {
            return Enum.Parse(target, text, ignoreCase: true);
        }

        if (target.IsPrimitive || target == typeof(decimal))
        {
            return System.Convert.ChangeType(text, target, CultureInfo.InvariantCulture);
        }

        return CallStatic("Microsoft.UI.Xaml.Markup.XamlBindingHelper", "ConvertValue", target, text);
    }

    // ------------------------------------------------------------------ bounds and hits

    private static double Scale(object element) =>
        Get(element, "XamlRoot") is { } root && Get(root, "RasterizationScale") is { } scale ? Number(scale) : 1.0;

    /// <summary>An element's rectangle on the screen, in pixels: its bounds in its window's content, scaled, from the window's client origin.</summary>
    public static (int X, int Y, int Width, int Height)? ScreenBounds(List<object> windows, object element)
    {
        if (IsWindow(element))
        {
            var handle = HandleOf(element);
            return handle == IntPtr.Zero ? null : Overlay.ClientOnScreen(handle);
        }

        var transform = element.GetType().GetMethod("TransformToVisual", BindingFlags.Instance | BindingFlags.Public)?.Invoke(element, [null]);
        var rectType = Required("Windows.Foundation.Rect");
        var size = Activator.CreateInstance(rectType, 0.0, 0.0, Number(Get(element, "ActualWidth")), Number(Get(element, "ActualHeight")));
        if (transform?.GetType().GetMethod("TransformBounds", BindingFlags.Instance | BindingFlags.Public)?.Invoke(transform, [size]) is not { } bounds)
        {
            return null;
        }

        var window = windows.FirstOrDefault(w => Get(Get(w, "Content") ?? new object(), "XamlRoot") is { } root && ReferenceEquals(root, Get(element, "XamlRoot"))) ?? windows[0];
        var handleOfWindow = HandleOf(window);
        var scale = Scale(element);
        var (x, y) = Overlay.ToScreen(handleOfWindow, (int)Math.Round(Number(Get(bounds, "X")) * scale), (int)Math.Round(Number(Get(bounds, "Y")) * scale));
        return (x, y, (int)Math.Round(Number(Get(bounds, "Width")) * scale), (int)Math.Round(Number(Get(bounds, "Height")) * scale));
    }

    /// <summary>The topmost element at a screen point in a window, or null when the point isn't in its content.</summary>
    public static object? At(object window, IntPtr handle, int screenX, int screenY)
    {
        if (Get(window, "Content") is not { } content)
        {
            return null;
        }

        var (x, y) = Overlay.ToClient(handle, screenX, screenY);
        var (_, _, width, height) = Overlay.ClientOnScreen(handle);
        if (x < 0 || y < 0 || x >= width || y >= height)
        {
            return null;
        }

        var scale = Scale(content);
        var point = Activator.CreateInstance(Required("Windows.Foundation.Point"), x / scale, y / scale);
        var find = Required("Microsoft.UI.Xaml.Media.VisualTreeHelper").GetMethods(BindingFlags.Static | BindingFlags.Public)
            .First(m => m.Name == "FindElementsInHostCoordinates" && m.GetParameters() is { Length: 2 } p && p[0].ParameterType.Name == "Point");
        return find.Invoke(null, [point, content]) is IEnumerable hits ? hits.Cast<object>().FirstOrDefault() : null;
    }
}
