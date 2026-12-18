using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Internals;
using Microsoft.Maui.Controls.Xaml;
using Microsoft.Maui.Controls.Xaml.Diagnostics;
using static Codalus.Maui.LiveAgent.MauiLiveTree;
using MauiApplication = Microsoft.Maui.Controls.Application;

namespace Codalus.Maui.LiveAgent;

/// <summary>
/// Failed bindings in a running MAUI app (M72b, ADR 0135): MAUI's <see cref="BindingDiagnostics.BindingFailed"/> (with
/// its diagnostics switched on by the startup hook), kept for the IDE's <c>bindings</c> request as the Avalonia and WPF
/// agents keep theirs; <c>event bindings</c> says new ones came.
/// </summary>
internal static class MauiBindings
{
    private const int MaxFailures = 500;
    private static readonly object s_gate = new();
    private static readonly List<string[]> s_failures = [];
    private static readonly HashSet<string> s_seen = new(StringComparer.Ordinal);
    private static Action<string>? s_send;
    private static bool s_notified;
    private static int s_installed;

    /// <summary>Listens from the startup hook on; <paramref name="send"/> once connected.</summary>
    public static void Install(Action<string>? send)
    {
        Action<string>? pending;
        lock (s_gate)
        {
            s_send = send ?? s_send;
            pending = s_failures.Count > 0 ? Notify() : null;
        }

        Tell(pending);
        if (Interlocked.Exchange(ref s_installed, 1) == 0)
        {
            BindingDiagnostics.BindingFailed += OnBindingFailed;
        }
    }

    private static void OnBindingFailed(object? sender, BindingBaseErrorEventArgs e) => Add(Record(e));

    /// <summary>The agent's record of a failure: property, path, message, element type, element name, ancestors.</summary>
    internal static string[] Record(BindingBaseErrorEventArgs e)
    {
        var message = e.MessageArgs is { Length: > 0 } args ? SafeFormat(e.Message, args) : e.Message;
        var target = (e as BindingErrorEventArgs)?.Target as Element;
        var ancestors = new List<string>();
        for (var current = target?.Parent; current is not null; current = current.Parent)
        {
            ancestors.Add(Codalus.Maui.MauiElements.TypeName(current));
        }

        return
        [
            (e as BindingErrorEventArgs)?.TargetProperty?.PropertyName ?? string.Empty,
            e.Binding is Binding binding ? binding.Path ?? string.Empty : string.Empty,
            message,
            target is null ? string.Empty : Codalus.Maui.MauiElements.TypeName(target),
            target is null ? string.Empty : Codalus.Maui.MauiElements.NameOf(target),
            string.Join("|", ancestors),
        ];
    }

    private static string SafeFormat(string format, object[] args)
    {
        try
        {
            return string.Format(CultureInfo.InvariantCulture, format, args);
        }
        catch (FormatException)
        {
            return format;
        }
    }

    internal static void Add(string[] failure)
    {
        Action<string>? send;
        lock (s_gate)
        {
            if (s_failures.Count >= MaxFailures || !s_seen.Add(string.Join("\u001f", failure)))
            {
                return;
            }

            s_failures.Add(failure);
            send = Notify();
        }

        Tell(send);
    }

    private static Action<string>? Notify()
    {
        if (s_notified || s_send is null)
        {
            return null;
        }

        s_notified = true;
        return s_send;
    }

    private static void Tell(Action<string>? send)
    {
        try
        {
            send?.Invoke("event\tbindings");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    /// <summary>The failures since the last request.</summary>
    public static string Take()
    {
        lock (s_gate)
        {
            var records = s_failures.ToList();
            s_failures.Clear();
            s_notified = false;
            return Join(records);
        }
    }
}

/// <summary>
/// XAML Hot Reload in a running MAUI app (M72b, ADR 0135): a saved <c>.xaml</c> file's text is loaded again into each
/// live instance of its <c>x:Class</c> with MAUI's public runtime loader (<c>LoadFromXaml</c>), as a Debug build
/// inflates its XAML. It's tried first on a fresh instance of the class made without its constructor, so XAML that
/// doesn't load leaves the app as it was and comes back with its line. The instance keeps its binding context and what
/// XAML doesn't set; its resources, content and children are new, and its named fields point at the new elements.
/// </summary>
internal static partial class MauiReload
{
    [GeneratedRegex(@"\bx:Class\s*=\s*""(?<name>[^""]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex ClassRegex();

    public static string Decode(string base64) =>
        base64.Length == 0 ? string.Empty : Encoding.UTF8.GetString(Convert.FromBase64String(base64));

    /// <summary><c>applied count</c>, <c>failed line column message</c>, or <c>none</c> without <c>x:Class</c>.</summary>
    public static string Reload(MauiApplication application, string xaml)
    {
        var className = ClassRegex().Match(xaml) is { Success: true } match ? match.Groups["name"].Value.Trim() : null;
        if (className is null)
        {
            return "none";
        }

        if (FindType(className) is not { } type || !typeof(BindableObject).IsAssignableFrom(type))
        {
            return Failed(0, 0, $"The running app has no class {className} (x:Class): restart it to apply this XAML.");
        }

        // A trial load first: an error leaves the live instances as they were.
        if (Fresh(type) is { } trial && Populate(trial, xaml) is { } failure)
        {
            return failure;
        }

        var instances = Instances(application, type);
        foreach (var instance in instances)
        {
            if (Populate(instance, xaml) is { } error)
            {
                return error;
            }
        }

        return "applied\t" + instances.Count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The live instances of <paramref name="type"/>: the application, and its windows' elements.</summary>
    internal static List<BindableObject> Instances(MauiApplication application, Type type)
    {
        var result = new List<BindableObject>();
        if (application.GetType() == type)
        {
            result.Add(application);
        }

        var seen = new HashSet<Element>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<Element>(application.Windows);
        while (stack.Count > 0)
        {
            var element = stack.Pop();
            if (!seen.Add(element))
            {
                continue;
            }

            if (element.GetType() == type)
            {
                result.Add(element);
            }

            foreach (var child in LogicalChildren(element).Concat(VisualChildren(element)).Concat(Codalus.Maui.MauiElements.Children(element)))
            {
                stack.Push(child);
            }

            // A shell's or navigation page's pages that aren't shown now are still the app's: the stack below the top.
            if (element is Page page)
            {
                foreach (var pushed in page.Navigation.NavigationStack.Concat(page.Navigation.ModalStack).OfType<Page>())
                {
                    stack.Push(pushed);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// An instance of the class without its constructor (which would load the XAML it was built with, and run the
    /// app's code): MAUI's nearest base class constructs it.
    /// </summary>
    internal static BindableObject? Fresh(Type type)
    {
        try
        {
            var instance = RuntimeHelpers.GetUninitializedObject(type);
            for (var current = type.BaseType; current is not null; current = current.BaseType)
            {
                if (current.Assembly.GetName().Name?.StartsWith("Microsoft.Maui", StringComparison.Ordinal) == true
                    && current.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes) is { } constructor)
                {
                    constructor.Invoke(instance, null);
                    return instance as BindableObject;
                }
            }
        }
        catch (Exception ex) when (ex is TargetInvocationException or MemberAccessException or ArgumentException or NotSupportedException)
        {
        }

        return null;
    }

    /// <summary>Loads <paramref name="xaml"/> into <paramref name="instance"/>; null, or the failure's reply.</summary>
    private static string? Populate(BindableObject instance, string xaml)
    {
        var restore = new List<Action>();
        try
        {
            // What XAML adds to rather than replaces: emptied first, so the load doesn't add twice.
            switch (instance)
            {
                case VisualElement visual:
                    var resources = visual.Resources;
                    visual.Resources = [];
                    restore.Add(() => visual.Resources = resources);
                    break;
                case MauiApplication app:
                    var appResources = app.Resources;
                    app.Resources = [];
                    restore.Add(() => app.Resources = appResources);
                    break;
            }

            if (instance is Layout layout)
            {
                var children = layout.Children.ToList();
                layout.Children.Clear();
                restore.Add(() =>
                {
                    layout.Children.Clear();
                    foreach (var child in children)
                    {
                        layout.Children.Add(child);
                    }
                });
            }

            switch (instance)
            {
                case ContentPage page:
                    var content = page.Content;
                    restore.Add(() => page.Content = content);
                    break;
                case ContentView view:
                    var viewContent = view.Content;
                    restore.Add(() => view.Content = viewContent);
                    break;
            }

            // The load registers the XAML's names again: in a scope of their own, the old elements' names gone with them.
            // (SetNameScope keeps a scope that's set: it's cleared first.)
            var scope = NameScope.GetNameScope(instance);
            instance.ClearValue(NameScope.NameScopeProperty);
            NameScope.SetNameScope(instance, new NameScope());
            restore.Add(() =>
            {
                instance.ClearValue(NameScope.NameScopeProperty);
                NameScope.SetNameScope(instance, scope);
            });

            instance.LoadFromXaml(xaml);
            UpdateNamedFields(instance);
            return null;
        }
        catch (Exception ex)
        {
            for (var i = restore.Count - 1; i >= 0; i--)
            {
                restore[i]();
            }

            var error = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
            var line = error is XamlParseException { XmlInfo: { } info } ? info : error as IXmlLineInfo;
            return Failed(line?.LineNumber ?? 0, line?.LinePosition ?? 0, StripPosition(error.Message));
        }
    }

    /// <summary>The class's <c>x:Name</c> fields (the XAML generator's): the elements the new load made.</summary>
    private static void UpdateNamedFields(BindableObject instance)
    {
        if (instance is not Element element)
        {
            return;
        }

        var local = instance.GetType().Assembly;
        for (var type = instance.GetType(); type is not null && type.Assembly == local; type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (field.IsInitOnly && field.Name.StartsWith('<'))
                {
                    continue;
                }

                object? named;
                try
                {
                    named = element.FindByName(field.Name);
                }
                catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException)
                {
                    named = null;
                }

                if (named is not null && field.FieldType.IsInstanceOfType(named))
                {
                    field.SetValue(instance, named);
                }
            }
        }
    }

    /// <summary>MAUI's messages start with their position (<c>Position 12:8. …</c>), which the reply carries apart.</summary>
    private static string StripPosition(string message) =>
        Regex.Replace(message, @"^Position \d+:\d+\.\s*", string.Empty, RegexOptions.CultureInvariant);

    private static string Failed(int line, int column, string message) =>
        "failed\t" + line.ToString(CultureInfo.InvariantCulture) + "\t" + column.ToString(CultureInfo.InvariantCulture) + "\t" + Clean(message);
}
