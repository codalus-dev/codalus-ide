using System.Globalization;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Codalus.Workbench.Previewer;
using Microsoft.Maui;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Hosting;
using Microsoft.Maui.Controls.Internals;
using Microsoft.Maui.Hosting;
using Microsoft.Maui.Platform;
using MauiApplication = Microsoft.Maui.Controls.Application;
using Window = Avalonia.Controls.Window;

namespace Codalus.Previewer.Maui;

/// <summary>
/// One .NET MAUI designer host (M72a, ADR 0134). The edited XAML is loaded by MAUI's own loader in design mode, as
/// MAUI's previewers load it: <c>d:</c> properties apply, <c>x:Class</c> is ignored, and what only the compiled class
/// has (event handlers, its own types when the project isn't built) is reported and skipped instead of failing the
/// load. The page is drawn by Avalonia's MAUI handlers (Avalonia.Controls.Maui) in a headless Avalonia window with
/// Skia, and sent as frames over Avalonia's remote protocol. The app's <c>App.xaml</c> (its colors and styles) is
/// loaded from its text first, with the dictionaries it merges read from the app's project folder.
/// </summary>
internal sealed class MauiDesigner(string? assemblyPath)
{
    public const string AgentPortVariable = "CODALUS_PREVIEW_AGENT_PORT";
    public const string AgentTokenVariable = "CODALUS_PREVIEW_AGENT_TOKEN";

    /// <summary>The app's <c>App.xaml</c>, whose resources every preview uses (optional).</summary>
    public const string AppXamlVariable = "CODALUS_MAUI_APP_XAML";

    /// <summary>The previewed file's project folder: where its merged dictionaries' <c>Source</c> paths are read.</summary>
    public const string ProjectFolderVariable = "CODALUS_MAUI_PROJECT_FOLDER";

    /// <summary>The assemblies of the libraries an app's own page can use, separated as in <c>PATH</c> (optional; the app isn't built).</summary>
    public const string LibrariesVariable = "CODALUS_MAUI_LIBRARIES";

    /// <summary>A phone's size, as most MAUI pages are designed for one, when the XAML has no <c>d:DesignWidth</c>/<c>d:DesignHeight</c>.</summary>
    public const double DefaultWidth = 390;
    public const double DefaultHeight = 844;

    private const double MaxSize = 4096;
    private const int MaxPixels = 8192;

    private readonly Dictionary<string, Assembly> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _probe = [];
    private readonly List<string> _libraries = [];
    private readonly List<Exception> _problems = [];
    private readonly object _sendGate = new();
    private Stream? _stream;
    private Assembly? _assembly;
    private IMauiContext _context = null!;
    private Window _window = null!;
    private Element? _root;
    private string? _rootType;
    private string? _projectFolder;
    private string? _appFolder;
    private double _scale = 1;
    private bool _bgra;
    private long _sequence;
    private Avalonia.Platform.PixelFormat? _drawnFormat;
    private byte[]? _lastPixels;
    private int _generation;

    public int Run(string host, int port, string? sessionId)
    {
        AssemblyLoadContext.Default.Resolving += (_, name) => ResolveAssembly(name);
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) => ResolveNative(name);
        if (assemblyPath is { } path && File.Exists(path))
        {
            try
            {
                _assembly = Load(path);
            }
            catch (Exception ex) when (ex is FileLoadException or BadImageFormatException)
            {
                Log($"{Path.GetFileName(path)} didn't load ({ex.Message}): the XAML may use MAUI's own types only.");
            }
        }

        _libraries.AddRange((Environment.GetEnvironmentVariable(LibrariesVariable) ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        _projectFolder = Environment.GetEnvironmentVariable(ProjectFolderVariable);
        AppBuilder.Configure<HostApplication>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            // The user's code failed after the load (a binding, a timer, an animation): the preview goes on.
            Log("The previewed XAML's code failed: " + e.Exception);
            e.Handled = true;
        };

        StartMaui();
        _window = new Window
        {
            Width = DefaultWidth,
            Height = DefaultHeight,
            SizeToContent = SizeToContent.Manual,
            Background = Avalonia.Media.Brushes.White,
        };
        _window.Show();

        using var client = new TcpClient();
        client.Connect(host, port);
        client.NoDelay = true;
        _stream = client.GetStream();
        Send(new StartDesignerSessionMessage(sessionId));
        using var stop = new CancellationTokenSource();
        new Thread(() => ReadLoop(stop)) { IsBackground = true, Name = "Codalus MAUI previewer protocol" }.Start();
        StartAgent();
        Dispatcher.UIThread.MainLoop(stop.Token);
        return 0;
    }

    private static void Log(string line) => Console.Error.WriteLine("[maui previewer] " + line);

    private sealed class HostApplication : Avalonia.Application
    {
        // Fluent, and the MAUI backend's own control styles (its entry, editor, pages), as its desktop bootstrap adds them.
        public override void Initialize()
        {
            Styles.Add(new FluentTheme());
            Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://Avalonia.Controls.Maui/"))
            {
                Source = new Uri("avares://Avalonia.Controls.Maui/Styles/Controls.axaml"),
            });
        }
    }

    /// <summary>The MAUI application the previews belong to: a plain one, with the app's <c>App.xaml</c> loaded into it.</summary>
    private sealed class PreviewApplication : MauiApplication;

    // ------------------------------------------------------------------ MAUI

    private void StartMaui()
    {
        // MAUI's design mode: the loader applies d: properties and reports what it can't do instead of throwing.
        SetInternal(typeof(DesignMode), "IsDesignModeEnabled", true);
        Action<(Exception, string)> handler = e => _problems.Add(e.Item1);
        SetInternal(typeof(ResourceLoader), "ExceptionHandler2", handler);
        SetInternal(typeof(ResourceLoader), "ResourceProvider2", new Func<ResourceLoader.ResourceLoadingQuery, ResourceLoader.ResourceLoadingResponse?>(ProvideResource));

        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<PreviewApplication>().UseAvaloniaApp();
        var app = builder.Build();
        _context = new MauiContext(app.Services);
        var application = app.Services.GetService(typeof(IApplication)) as MauiApplication ?? new PreviewApplication();
        if (MauiApplication.Current is null)
        {
            SetInternal(typeof(MauiApplication), "Current", application);
        }

        if (Environment.GetEnvironmentVariable(AppXamlVariable) is { Length: > 0 } appXaml && File.Exists(appXaml))
        {
            _appFolder = Path.GetDirectoryName(appXaml);
            try
            {
                LoadXaml(application, File.ReadAllText(appXaml));
                ReportProblems(Path.GetFileName(appXaml));
            }
            catch (Exception ex)
            {
                Log($"{Path.GetFileName(appXaml)} didn't load ({Describe(ex)}): previews miss its colors and styles.");
            }
        }
    }

    private static void SetInternal(Type type, string property, object? value)
    {
        var info = type.GetProperty(property, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        if (info?.SetMethod is { } setter)
        {
            setter.Invoke(null, [value]);
        }
        else
        {
            Log($"{type.Name}.{property} isn't settable in this MAUI: previews may differ.");
        }
    }

    /// <summary>
    /// A merged dictionary's or an image's XAML by its <c>Source</c>: read from the previewed file's project folder,
    /// else the app's, as the build would have embedded it.
    /// </summary>
    private ResourceLoader.ResourceLoadingResponse? ProvideResource(ResourceLoader.ResourceLoadingQuery query)
    {
        var relative = (query.ResourcePath ?? string.Empty).TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        foreach (var folder in new[] { _projectFolder, _appFolder })
        {
            if (folder is { Length: > 0 } && Path.Combine(folder, relative) is var candidate && File.Exists(candidate)
                && candidate.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            {
                return new ResourceLoader.ResourceLoadingResponse { ResourceContent = File.ReadAllText(candidate), UseDesignProperties = true };
            }
        }

        return null;
    }

    private static readonly MethodInfo s_load = typeof(Microsoft.Maui.Controls.Xaml.Extensions).Assembly
        .GetType("Microsoft.Maui.Controls.Xaml.XamlLoader")?
        .GetMethod("Load", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, [typeof(object), typeof(string), typeof(Assembly), typeof(bool)])
        ?? throw new MissingMethodException("This MAUI has no XamlLoader.Load(object, string, Assembly, bool).");

    /// <summary>Loads <paramref name="xaml"/> into <paramref name="target"/> with MAUI's loader, its design-time properties applied.</summary>
    private void LoadXaml(object target, string xaml)
    {
        try
        {
            s_load.Invoke(null, [target, xaml, _assembly ?? typeof(MauiDesigner).Assembly, true]);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is { } inner)
        {
            ExceptionDispatchInfoThrow(inner);
        }
    }

    private static void ExceptionDispatchInfoThrow(Exception ex) => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();

    private void ReportProblems(string what)
    {
        foreach (var problem in _problems.Where(p => !IsDesignSize(p)).Select(Describe).Distinct())
        {
            Log(what + ": " + problem);
        }

        _problems.Clear();
    }

    /// <summary>
    /// The first of the loader's problems that is the XAML's error. A <c>{DataTemplate local:MainPage}</c> whose type
    /// isn't here gives its property no value, which the loader reports next as one that can't be assigned: both are
    /// what only the app's build supplies.
    /// </summary>
    internal static Exception? FirstError(IReadOnlyList<Exception> problems) => problems
        .Where((p, i) => IsError(p) && !(i > 0 && IsUnknownTypeName(problems[i - 1]) && p.Message.Contains("Cannot assign property", StringComparison.Ordinal)))
        .FirstOrDefault();

    /// <summary>A markup extension that names a type the loaded assemblies don't have.</summary>
    private static bool IsUnknownTypeName(Exception problem) => problem.Message.Contains("Could not locate type for ", StringComparison.Ordinal);

    /// <summary>
    /// Whether a problem MAUI's loader reported in design mode fails the preview. What only the app's build supplies
    /// is skipped (a type of the project's when its assembly isn't loaded, an event handler the class doesn't have), as
    /// MAUI's previewers skip it; the rest (a property the type doesn't have, a value it can't take, a resource that
    /// isn't there) is the XAML's error, as in the other previewers.
    /// </summary>
    internal static bool IsError(Exception problem)
    {
        var message = problem.Message;
        return !IsDesignSize(problem)
            && !(message.Contains("Type ", StringComparison.Ordinal) && message.Contains(" not found in xmlns", StringComparison.Ordinal))
            && !IsUnknownTypeName(problem)
            && !(message.Contains("No method ", StringComparison.Ordinal) && message.Contains("signature found", StringComparison.Ordinal));
    }

    /// <summary><c>d:DesignWidth</c> and <c>d:DesignHeight</c> size the preview: no MAUI type has them.</summary>
    private static bool IsDesignSize(Exception problem) =>
        problem.Message.Contains("\"DesignWidth\"", StringComparison.Ordinal) || problem.Message.Contains("\"DesignHeight\"", StringComparison.Ordinal);

    // ------------------------------------------------------------------ the app's assemblies

    private Assembly? ResolveAssembly(AssemblyName name)
    {
        foreach (var directory in _probe.ToArray())
        {
            var candidate = Path.Combine(directory, name.Name + ".dll");
            if (File.Exists(candidate))
            {
                return AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate);
            }
        }

        // An app's libraries, read and not held: on Windows a loaded file is locked, and the app's builds replace them
        // while its page is previewed (the IDE starts this host again when they have).
        foreach (var directory in _libraries.Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var candidate = Path.Combine(directory, name.Name + ".dll");
            if (File.Exists(candidate))
            {
                try
                {
                    return AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(File.ReadAllBytes(candidate)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
                {
                    Log($"{Path.GetFileName(candidate)} didn't load ({ex.Message}).");
                }
            }
        }

        return null;
    }

    private IntPtr ResolveNative(string name)
    {
        foreach (var directory in _probe.ToArray())
        {
            foreach (var candidate in new[] { Path.Combine(directory, name), Path.Combine(directory, name + ".dll") })
            {
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
                {
                    return handle;
                }
            }
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// An assembly of the preview, from its path; its folder is searched for its references. MAUI's own assemblies
    /// are this host's: a reference to an older MAUI binds to them.
    /// </summary>
    private Assembly Load(string path)
    {
        var full = Path.GetFullPath(path);
        if (_loaded.TryGetValue(full, out var cached))
        {
            return cached;
        }

        if (Path.GetDirectoryName(full) is { } directory && !_probe.Contains(directory, StringComparer.OrdinalIgnoreCase))
        {
            _probe.Add(directory);
        }

        var name = AssemblyName.GetAssemblyName(full);
        var assembly = AssemblyLoadContext.Default.Assemblies.FirstOrDefault(a => string.Equals(a.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase))
            ?? AssemblyLoadContext.Default.LoadFromAssemblyPath(full);
        _loaded[full] = assembly;
        return assembly;
    }

    // ------------------------------------------------------------------ the protocol

    private void ReadLoop(CancellationTokenSource stop)
    {
        try
        {
            while (RemoteProtocol.ReadAsync(_stream!, CancellationToken.None).GetAwaiter().GetResult() is { } message)
            {
                Dispatcher.UIThread.Post(() => Handle(message));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException or SocketException)
        {
            Log(ex.Message);
        }

        // The IDE closed the session: so ends this process.
        Dispatcher.UIThread.Post(stop.Cancel);
    }

    private void Send(PreviewMessage message)
    {
        var bytes = RemoteProtocol.Serialize(message);
        try
        {
            lock (_sendGate)
            {
                _stream!.Write(bytes);
                _stream.Flush();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            Log(ex.Message);
            Environment.Exit(0);
        }
    }

    private void Handle(PreviewMessage message)
    {
        switch (message)
        {
            case ClientSupportedPixelFormatsMessage formats:
                _bgra = formats.Formats.Contains(PreviewPixelFormat.Bgra8888);
                break;
            case ClientRenderInfoMessage render when render.DpiX > 0:
                _scale = render.DpiX / 96;
                if (_root is not null)
                {
                    RenderSoon();
                }

                break;
            case UpdateXamlMessage update:
                Update(update);
                break;
        }
    }

    // ------------------------------------------------------------------ loading

    private void Update(UpdateXamlMessage update)
    {
        var design = DesignSize.Read(update.Xaml);
        _problems.Clear();
        try
        {
            if (update.AssemblyPath is { Length: > 0 } path && File.Exists(path) && _assembly is null)
            {
                _assembly = Load(path);
            }

            if (design.RootName is "Application")
            {
                Show(Message("App.xaml draws nothing: its resources show in the previews of the app's pages and views."), null, design);
            }
            else if (design.RootName is "ResourceDictionary")
            {
                var dictionary = new Microsoft.Maui.Controls.ResourceDictionary();
                LoadXaml(dictionary, update.Xaml);
                Show(Message($"A resource dictionary: {dictionary.Count} resources, {dictionary.MergedDictionaries.Count} merged dictionaries. Its resources show in the previews that use them."), null, design);
            }
            else
            {
                var root = Create(design);
                LoadXaml(root, update.Xaml);
                if (FirstError(_problems) is { } error)
                {
                    ExceptionDispatchInfoThrow(error);
                }

                if (root is Shell shell)
                {
                    StandInForPages(shell);
                }

                Show(Present(root), root, design);
            }
        }
        catch (Exception ex)
        {
            // The last good preview stays; the error says why this one didn't load.
            _problems.Clear();
            SendResult(ex);
            return;
        }

        ReportProblems(Path.GetFileName(update.XamlFileProjectPath ?? "the XAML"));
        SendResult(null);
        RenderSoon();
    }

    /// <summary>
    /// What the XAML's root element is created as: its <c>x:Class</c> when the project's assembly has it, else MAUI's
    /// type of the root's name, else the project's own type of that name.
    /// </summary>
    private Element Create(DesignSize design)
    {
        if (Designed(design.ClassName) is { } designed)
        {
            return designed;
        }

        var type = design.RootName switch
        {
            "ContentPage" => typeof(Microsoft.Maui.Controls.ContentPage),
            "ContentView" => typeof(Microsoft.Maui.Controls.ContentView),
            "Shell" => typeof(Microsoft.Maui.Controls.Shell),
            "TabbedPage" => typeof(Microsoft.Maui.Controls.TabbedPage),
            "FlyoutPage" => typeof(Microsoft.Maui.Controls.FlyoutPage),
            "NavigationPage" => typeof(Microsoft.Maui.Controls.NavigationPage),
            _ => typeof(MauiApplication).Assembly.GetType("Microsoft.Maui.Controls." + design.RootName),
        };
        if (type is not null && typeof(Element).IsAssignableFrom(type) && !type.IsAbstract && type.GetConstructor(Type.EmptyTypes) is not null)
        {
            return (Element)Activator.CreateInstance(type)!;
        }

        // A root of the project's own type (a control of its own as the root): the compiled class, when it loads.
        if (design.RootNamespace is { } ns && DesignSize.ClrNamespace(ns) is { } clr && _assembly is { } local)
        {
            var assembly = clr.Assembly is { Length: > 0 } other ? Assembly.Load(new AssemblyName(other)) : local;
            if (assembly.GetType(clr.Namespace.Length > 0 ? clr.Namespace + "." + design.RootName : design.RootName!) is { } own
                && typeof(Element).IsAssignableFrom(own) && own.GetConstructor(Type.EmptyTypes) is not null)
            {
                return (Element)Activator.CreateInstance(own)!;
            }
        }

        throw new InvalidOperationException($"A {design.RootName} isn't previewed: the previewer shows pages, views and resource dictionaries.");
    }

    /// <summary>
    /// The page's own class, made as MAUI's previewers make it: its MAUI base type's constructor runs, its own doesn't
    /// (its <c>InitializeComponent</c> would load the compiled XAML, and its other work, such as services it asks for,
    /// isn't the preview's). Being of the class matters to the loader: a <c>clr-namespace</c> without an assembly is
    /// the root's assembly, and the root's event handlers are the class's methods.
    /// </summary>
    private Element? Designed(string? className)
    {
        if (className is not { Length: > 0 } || _assembly?.GetType(className) is not { } type || !typeof(Element).IsAssignableFrom(type) || type.IsAbstract)
        {
            return null;
        }

        var maui = type;
        while (maui is not null && !IsMauiType(maui))
        {
            maui = maui.BaseType;
        }

        if (maui?.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes) is not { } constructor)
        {
            return null;
        }

        try
        {
            var instance = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            constructor.Invoke(instance, null);
            return (Element)instance;
        }
        catch (Exception ex) when (ex is TargetInvocationException or MemberAccessException or ArgumentException or NotSupportedException)
        {
            Log($"{type.Name} couldn't be made for the preview ({Describe(ex)}): a {maui.Name} stands in for it.");
            return null;
        }
    }

    private static bool IsMauiType(Type type) => type.Assembly.GetName().Name?.StartsWith("Microsoft.Maui", StringComparison.Ordinal) == true;

    /// <summary>
    /// A shell draws the page it shows first, and one without a page fails it. A page that isn't here (the app's own:
    /// the app isn't built) or that can't be made without the app (its constructor asks for the app's services) gets a
    /// stand-in that says so, and the shell's own tabs, flyout, titles and colors preview.
    /// </summary>
    private static void StandInForPages(Shell shell)
    {
        foreach (var content in shell.Items.SelectMany(i => i.Items).SelectMany(s => s.Items))
        {
            if (content.Content is not null)
            {
                continue;
            }

            var name = content.Title is { Length: > 0 } title ? title : content.Route;
            var template = content.ContentTemplate;
            content.ContentTemplate = new Microsoft.Maui.Controls.DataTemplate(() =>
            {
                if (template is null)
                {
                    return StandIn(content.Title, $"{name}: this page isn't shown here, as the app isn't built for the preview. Open its own XAML to preview it. A library's page shows once the library is built.");
                }

                try
                {
                    return template.CreateContent();
                }
                catch (Exception ex)
                {
                    var error = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
                    Log($"The page of {name} couldn't be made: {Describe(error)}");
                    return StandIn(content.Title, $"{name}: this page needs the running app ({error.GetType().Name}). Open its own XAML to preview it.");
                }
            });
        }
    }

    private static Microsoft.Maui.Controls.ContentPage StandIn(string? title, string text) => new()
    {
        Title = title,
        Content = new Microsoft.Maui.Controls.Label { Text = text, Margin = new Microsoft.Maui.Thickness(24) },
    };

    /// <summary>The Avalonia control MAUI's handlers make for <paramref name="root"/>.</summary>
    private Control Present(Element root)
    {
        if (root is Microsoft.Maui.Controls.Page { Parent: null } page)
        {
            // Pages get their window's services (the dispatcher, the theme) through their window.
            _ = new Microsoft.Maui.Controls.Window(page);
        }

        return root switch
        {
            Microsoft.Maui.Controls.Page page2 => page2.ToPlatform(_context) as Control,
            IView view => view.ToPlatform(_context) as Control,
            _ => null,
        } ?? throw new InvalidOperationException($"MAUI made no view for the {root.GetType().Name}.");
    }

    private void Show(Control content, Element? root, DesignSize design)
    {
        var width = Math.Clamp(design.Width ?? DefaultWidth, 1, MaxSize);
        var height = Math.Clamp(design.Height ?? DefaultHeight, 1, MaxSize);
        _window.Content = null;
        _window.Width = width;
        _window.Height = height;
        _window.Content = content;
        _root = root;
        _rootType = design.RootType;
        Dispatcher.UIThread.RunJobs();
    }

    private static TextBlock Message(string text) => new()
    {
        Text = text,
        Margin = new Avalonia.Thickness(12),
        MaxWidth = 360,
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        Foreground = Avalonia.Media.Brushes.Black,
    };

    private void SendResult(Exception? error)
    {
        if (error is null)
        {
            Send(new UpdateXamlResultMessage(null, null, null));
            return;
        }

        var (line, column) = Position(error);
        var message = Describe(error);
        Send(new UpdateXamlResultMessage(message, null, new PreviewExceptionDetails(error.GetType().Name, message, line, column)));
    }

    internal static string Describe(Exception error)
    {
        var parts = new List<string>();
        for (var current = error; current is not null && parts.Count < 3; current = current.InnerException)
        {
            if (current is TargetInvocationException)
            {
                continue;
            }

            // MAUI's parse errors start with their position, which the IDE shows apart.
            var text = System.Text.RegularExpressions.Regex.Replace(current.Message.Trim(), @"^Position \d+:\d+\.\s*", string.Empty);
            if (!parts.Any(p => p.Contains(text, StringComparison.Ordinal)))
            {
                parts.Add(text);
            }
        }

        return string.Join(" ", parts);
    }

    internal static (int? Line, int? Column) Position(Exception error)
    {
        for (var current = error; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case Microsoft.Maui.Controls.Xaml.XamlParseException { XmlInfo: { } info } when info.HasLineInfo():
                    return (info.LineNumber, info.LinePosition);
                case XmlException xml when xml.LineNumber > 0:
                    return (xml.LineNumber, xml.LinePosition);
            }
        }

        return (null, null);
    }

    // ------------------------------------------------------------------ frames

    private void RenderSoon()
    {
        var generation = ++_generation;
        Dispatcher.UIThread.Post(() => Render(force: true), DispatcherPriority.Background);
        DispatcherTimer.RunOnce(() =>
        {
            if (generation == _generation)
            {
                Render(force: false);
            }
        }, TimeSpan.FromMilliseconds(500), DispatcherPriority.Background);
    }

    private void Render(bool force)
    {
        try
        {
            if (_window.Content is not Control content)
            {
                return;
            }

            _window.UpdateLayout();
            var size = new Size(_window.Width, _window.Height);
            var pixelSize = new PixelSize(Pixels(size.Width), Pixels(size.Height));
            using var bitmap = new RenderTargetBitmap(pixelSize, new Vector(96 * _scale, 96 * _scale));
            bitmap.Render(_window);
            var stride = pixelSize.Width * 4;
            var pixels = new byte[stride * pixelSize.Height];
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                bitmap.CopyPixels(new PixelRect(pixelSize), handle.AddrOfPinnedObject(), pixels.Length, stride);
            }
            finally
            {
                handle.Free();
            }

            if (!force && _lastPixels is { } last && last.AsSpan().SequenceEqual(pixels))
            {
                return;
            }

            _lastPixels = pixels;

            // Skia draws in its platform's byte order: BGRA on Windows and Linux. The frame says which order it sends, so
            // the pixels are turned only when Skia's order isn't the one the client asked for. The first macOS run of the
            // tests found no button of App.xaml's color (run 49798391907): the log says which order Skia drew in there.
            if (_drawnFormat != bitmap.Format)
            {
                _drawnFormat = bitmap.Format;
                Log($"Frames are drawn in {bitmap.Format?.ToString() ?? "an unknown pixel format"}.");
            }

            var data = pixels;
            if (_bgra == (bitmap.Format == Avalonia.Platform.PixelFormat.Rgba8888))
            {
                data = (byte[])pixels.Clone();
                for (var i = 0; i + 3 < data.Length; i += 4)
                {
                    (data[i], data[i + 2]) = (data[i + 2], data[i]);
                }
            }

            Send(new FrameMessage(++_sequence, _bgra ? PreviewPixelFormat.Bgra8888 : PreviewPixelFormat.Rgba8888, data, pixelSize.Width, pixelSize.Height, stride, 96 * _scale, 96 * _scale));
        }
        catch (Exception ex)
        {
            // A control of the user's that fails to draw: the preview keeps its last frame and the log says why.
            Log("The preview couldn't be drawn: " + ex);
        }
    }

    private int Pixels(double dips) => (int)Math.Clamp(Math.Ceiling(Math.Max(1, dips) * _scale), 1, MaxPixels);

    // ------------------------------------------------------------------ the agent (selection, theme)

    private void StartAgent()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable(AgentPortVariable), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) || port <= 0)
        {
            Log("No agent port: the preview renders without selection.");
            return;
        }

        var token = Environment.GetEnvironmentVariable(AgentTokenVariable) ?? string.Empty;
        Environment.SetEnvironmentVariable(AgentPortVariable, null);
        Environment.SetEnvironmentVariable(AgentTokenVariable, null);
        new Thread(() => AgentLink.Serve(port, token, HandleAgent)) { IsBackground = true, Name = "Codalus MAUI previewer agent" }.Start();
    }

    private string HandleAgent(string[] request)
    {
        string Arg(int index) => request.Length > index ? request[index] : string.Empty;
        double Number(int index) => double.Parse(Arg(index), NumberStyles.Float, CultureInfo.InvariantCulture);
        return request[1] switch
        {
            "ping" => "pong",
            "hit" => AgentLink.OnUiThread(() => Hit(Number(2), Number(3))),
            "bounds" => AgentLink.OnUiThread(() => Bounds(Arg(2))),
            "theme" => AgentLink.OnUiThread(() => Theme(Arg(2))),
            var other => throw new InvalidOperationException("Unknown command " + other),
        };
    }

    private string Hit(double x, double y)
    {
        var root = _root ?? throw new InvalidOperationException("Nothing is previewed.");
        _window.UpdateLayout();
        var declared = MauiTree.Declared(root);
        if (MauiTree.At(root, new Point(x, y), _window) is not { } element)
        {
            return string.Empty;
        }

        var bounds = MauiTree.BoundsIn(element, _window) ?? default;
        return MauiTree.Format(bounds) + "\t" + MauiTree.PathOf(element, declared, _rootType);
    }

    private string Bounds(string path)
    {
        var root = _root ?? throw new InvalidOperationException("Nothing is previewed.");
        _window.UpdateLayout();
        return MauiTree.Find(root, path) is { } element && MauiTree.BoundsIn(element, _window) is { } bounds ? MauiTree.Format(bounds) : "none";
    }

    /// <summary>Light or dark: MAUI's <c>AppThemeBinding</c>s follow <c>UserAppTheme</c>, Avalonia's drawing its theme variant.</summary>
    private string Theme(string variant)
    {
        var (maui, avalonia) = variant switch
        {
            "Dark" => (AppTheme.Dark, ThemeVariant.Dark),
            "Light" => (AppTheme.Light, ThemeVariant.Light),
            _ => (AppTheme.Unspecified, ThemeVariant.Default),
        };
        if (MauiApplication.Current is { } application)
        {
            application.UserAppTheme = maui;
        }

        if (Avalonia.Application.Current is { } host)
        {
            host.RequestedThemeVariant = avalonia;
        }

        _window.Background = variant == "Dark" ? Avalonia.Media.Brushes.Black : Avalonia.Media.Brushes.White;
        RenderSoon();
        return string.Empty;
    }
}
