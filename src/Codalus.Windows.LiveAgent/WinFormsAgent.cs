using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using static Codalus.Windows.LiveAgent.LiveRecords;

namespace Codalus.Windows.LiveAgent;

/// <summary>
/// The live agent in a running Windows Forms app (M72c, ADR 0136), with the commands and replies of the other agents
/// (ADR 0052), so the IDE's <c>LiveSession</c> and tool windows serve it too:
/// <list type="bullet">
/// <item><c>windows</c> → id, title, type (the form's class), width, height per open form</item>
/// <item><c>tree id logical|visual</c> → the form's controls, and a tool strip's items (both trees are the same: Windows
/// Forms has no templates)</item>
/// <item><c>props id</c> → the properties the Properties window shows (<see cref="TypeDescriptor"/>, browsable), with
/// their value's source: <c>Binding</c> (the control's data bindings), <c>Local</c> (a value the designer would write,
/// <see cref="PropertyDescriptor.ShouldSerializeValue"/>) or <c>Default</c></item>
/// <item><c>set id property value</c> → the value through the property's type converter</item>
/// <item><c>highlight id|none</c>, <c>pick on|off</c> → <see cref="Overlay"/></item>
/// <item><c>path id</c> → the class whose <c>InitializeComponent</c> creates the control (its form or user control) and
/// the control's name, which the IDE finds in that method</item>
/// </list>
/// Every command runs on the UI thread of the app's first open form.
/// </summary>
internal sealed class WinFormsAgent(Action<string> send)
{
    private readonly ConditionalWeakTable<object, object> _ids = new();
    private readonly Dictionary<int, WeakReference<object>> _components = [];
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

        var forms = OpenForms();
        if (forms.Count == 0)
        {
            // Before the first form (and after the last), there's nothing to show; the IDE asks again.
            return command == "windows" ? string.Empty : throw new InvalidOperationException("The app has no open form.");
        }

        var ui = forms[0];
        return AgentLink.OnUiThread(!ui.InvokeRequired, work =>
        {
            try
            {
                ui.BeginInvoke(work);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false; // the form's handle is gone
            }
        }, () => command switch
        {
            "windows" => Windows(),
            "tree" => Tree(Component(Arg(2))),
            "props" => Props(Component(Arg(2))),
            "set" => Set(Component(Arg(2)), Arg(3), Arg(4)),
            "highlight" => Highlight(Arg(2) == "none" ? null : Component(Arg(2))),
            "pick" => Pick(Arg(2) == "on"),
            "path" => Path(Component(Arg(2))),
            "watch" or "styles" or "controls" or "picture" or "input" =>
                // TODO(issue): the desktop-app tools for agents in Windows Forms apps.
                throw new NotSupportedException("Windows Forms apps don't have this yet (" + command + ")."),
            _ => throw new InvalidOperationException("Unknown command " + command),
        });
    }

    private static List<Form> OpenForms()
    {
        try
        {
            return [.. Application.OpenForms.Cast<Form>().Where(f => !f.IsDisposed && f.IsHandleCreated)];
        }
        catch (InvalidOperationException)
        {
            return []; // the collection changed while it was read (off the UI thread)
        }
    }

    // ------------------------------------------------------------------ ids

    private int IdOf(object component)
    {
        if (_ids.TryGetValue(component, out var boxed))
        {
            return (int)boxed;
        }

        var id = ++_next;
        _ids.Add(component, id);
        _components[id] = new WeakReference<object>(component);
        return id;
    }

    private object Component(string id) =>
        int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
        && _components.TryGetValue(number, out var reference) && reference.TryGetTarget(out var component)
        && component is not Control { IsDisposed: true }
            ? component
            : throw new InvalidOperationException("The control is gone (" + id + ").");

    // ------------------------------------------------------------------ windows and trees

    private string Windows() =>
        Join(OpenForms().Select(f => new[] { Text(IdOf(f)), f.Text, f.GetType().FullName ?? f.GetType().Name, Text(f.Width), Text(f.Height) }));

    /// <summary>A control's children: its controls, then a tool strip's items and a drop-down item's items.</summary>
    internal static IEnumerable<object> Children(object component) => component switch
    {
        ToolStrip strip => strip.Items.Cast<ToolStripItem>(), // a hosted control is its item's (ToolStripControlHost)
        ToolStripDropDownItem item => item.HasDropDownItems ? item.DropDownItems.Cast<ToolStripItem>() : [],
        Control control => control.Controls.Cast<Control>(),
        _ => [],
    };

    internal static string NameOf(object component) => component switch
    {
        Control control => control.Name,
        ToolStripItem item => item.Name ?? string.Empty,
        _ => string.Empty,
    };

    internal static object? ParentOf(object component) => component switch
    {
        ToolStripItem item => (object?)item.OwnerItem ?? item.Owner,
        Control control => control.Parent,
        _ => null,
    };

    private string Tree(object root)
    {
        var records = new List<string[]>();
        void Visit(object component, int parent)
        {
            var id = IdOf(component);
            records.Add([Text(id), Text(parent), component.GetType().Name, NameOf(component), "0"]);
            foreach (var child in Children(component))
            {
                Visit(child, id);
            }
        }

        Visit(root, 0);
        return Join(records);
    }

    // ------------------------------------------------------------------ properties

    private static PropertyDescriptorCollection Properties(object component) =>
        TypeDescriptor.GetProperties(component, [BrowsableAttribute.Yes]);

    private string Props(object component)
    {
        var bindings = component is IBindableComponent bindable ? bindable.DataBindings : null;
        var records = new List<string[]>();
        foreach (PropertyDescriptor property in Properties(component))
        {
            string value, source;
            try
            {
                value = Format(property, property.GetValue(component));
                source = bindings?[property.Name] is not null ? "Binding"
                    : property.ShouldSerializeValue(component) ? "Local"
                    : "Default";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                value = "(" + (ex.InnerException ?? ex).Message + ")";
                source = "Default";
            }

            records.Add([property.Name, value, property.PropertyType.Name, source, property.IsReadOnly ? "1" : "0"]);
        }

        return Join(records.OrderBy(r => r[0], StringComparer.Ordinal));
    }

    private static string Format(PropertyDescriptor property, object? value)
    {
        if (value is null)
        {
            return string.Empty;
        }

        try
        {
            if (property.Converter is { } converter && converter.CanConvertTo(typeof(string)))
            {
                return converter.ConvertToInvariantString(value) ?? string.Empty;
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException)
        {
        }

        return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private string Set(object component, string name, string text)
    {
        var property = Properties(component).Find(name, ignoreCase: false) ?? throw new InvalidOperationException("No property " + name + ".");
        if (property.IsReadOnly)
        {
            throw new InvalidOperationException(name + " is read-only.");
        }

        object? value;
        try
        {
            value = property.PropertyType == typeof(string) ? text : property.Converter.ConvertFromInvariantString(text);
        }
        catch (Exception ex) when (ex is NotSupportedException or FormatException or ArgumentException)
        {
            throw new InvalidOperationException("'" + text + "' isn't a " + property.PropertyType.Name + ": " + (ex.InnerException ?? ex).Message);
        }

        property.SetValue(component, value);
        return "ok";
    }

    // ------------------------------------------------------------------ highlight, pick, path

    private string Highlight(object? component)
    {
        Overlay.Highlight(component is null ? null : ScreenBounds(component));
        return "ok";
    }

    internal static (int X, int Y, int Width, int Height)? ScreenBounds(object component)
    {
        switch (component)
        {
            case Form form:
                return (form.Left, form.Top, form.Width, form.Height);
            case Control control when control.Parent is { } parent:
                var bounds = parent.RectangleToScreen(control.Bounds);
                return (bounds.X, bounds.Y, bounds.Width, bounds.Height);
            case Control control:
                var own = control.RectangleToScreen(control.ClientRectangle);
                return (own.X, own.Y, own.Width, own.Height);
            case ToolStripItem { Owner: { } owner } item when item.Visible:
                var itemBounds = owner.RectangleToScreen(item.Bounds);
                return (itemBounds.X, itemBounds.Y, itemBounds.Width, itemBounds.Height);
            default:
                return null;
        }
    }

    private string Pick(bool on)
    {
        if (!on)
        {
            Overlay.StopPick();
            return "ok";
        }

        Overlay.StartPick(OpenForms().Where(f => f.Visible).Select(f => (f.Handle, f.Left, f.Top, f.Width, f.Height)), (x, y) =>
        {
            if (At(new System.Drawing.Point(x, y)) is { } hit)
            {
                var id = Text(IdOf(hit));
                send("event\tpicked\t" + id + "\t" + id);
            }
        });
        return "ok";
    }

    /// <summary>The deepest visible control (or tool strip item) at a screen point, in the topmost form that has it.</summary>
    internal static object? At(System.Drawing.Point screen)
    {
        var form = OpenForms().Where(f => f.Visible && f.Bounds.Contains(screen)).OrderByDescending(f => f == Form.ActiveForm).FirstOrDefault();
        if (form is null)
        {
            return null;
        }

        Control control = form;
        while (control.GetChildAtPoint(control.PointToClient(screen), GetChildAtPointSkip.Invisible) is { } child)
        {
            control = child;
        }

        return control is ToolStrip strip && strip.GetItemAt(strip.PointToClient(screen)) is { } item ? item : control;
    }

    /// <summary>
    /// The class whose <c>InitializeComponent</c> creates the control, and the control's name: the nearest container
    /// around it with such a method (its form, or the user control it's in). A form, or a user control's own instance,
    /// goes to its own class (no name).
    /// </summary>
    internal static string Path(object component)
    {
        if (ParentOf(component) is null || component is Form)
        {
            return ClassName(component.GetType()) + "\t" + Step(component.GetType().Name, 0, null);
        }

        for (var container = ParentOf(component); container is not null; container = ParentOf(container))
        {
            if (HasInitializeComponent(container.GetType()))
            {
                return ClassName(container.GetType()) + "\t" + Step(container.GetType().Name, 0, null) + "/" + Step(component.GetType().Name, 0, NameOf(component));
            }
        }

        return ClassName(component.GetType()) + "\t" + Step(component.GetType().Name, 0, null);
    }

    private static string ClassName(Type type) => type.FullName ?? type.Name;

    /// <summary>Whether a class has a designer's <c>InitializeComponent</c> of its own (not only a base class's).</summary>
    internal static bool HasInitializeComponent(Type type) =>
        type.GetMethod("InitializeComponent", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, Type.EmptyTypes) is not null;
}
