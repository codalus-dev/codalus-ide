using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;

namespace Codalus.Shell.Docking;

/// <summary>
/// Floating windows across a restart: the ones with tool windows are the layout's (<see cref="LayoutSnapshot.Floating"/>),
/// and the documents in a floating window are the solution session's (<see cref="EditorSession.FloatingWindows"/>), as
/// the main window's are. A window with both is found again by its id.
/// </summary>
public sealed partial class LayoutManager
{
    private readonly ConditionalWeakTable<IDockWindow, string> _windowIds = [];

    /// <summary>The restored layout's floating windows, until the main window shows (<see cref="ShowFloatingWindows"/>).</summary>
    private IReadOnlyList<FloatingWindow>? _pendingWindows;

    /// <summary>Whether a saved position is still on a screen (a monitor may be gone): the main window answers.</summary>
    public Func<WindowPlacement, bool> IsOnScreen { get; set; } = _ => true;

    /// <summary>Dock can make a window's host once the main window's dock control has set up the factory.</summary>
    private bool CanFloat => Factory.HostWindowLocator is not null || Factory.DefaultHostWindowLocator is not null;

    /// <summary>The main window shows: the restored layout's floating windows open now, not before it.</summary>
    public void ShowFloatingWindows()
    {
        if (_pendingWindows is { } pending && CanFloat)
        {
            var open = OpenToolWindows.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            _pendingWindows = null;
            ShowWindows(pending);
            RaiseToolWindowChanges(open);
        }
    }

    private void ShowWindows(IReadOnlyList<FloatingWindow> windows)
    {
        // Dock focuses what it makes active: the restored windows don't take it from the main window's group.
        var focused = _root.FocusedDockable;
        foreach (var saved in windows)
        {
            // A tool window the main window has (the user opened it before this window did) stays there.
            var shown = OpenToolWindows.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            if (BuildNode(Without(saved.Root, shown)) is not { } content || !Flatten(content).OfType<ToolWindowDockable>().Any())
            {
                continue;
            }

            foreach (var documents in Flatten(content).OfType<IDocumentDock>())
            {
                documents.IsCollapsable = true; // a floating window's documents group goes with its last tab
            }

            ShowWindow(content, saved.Id, saved.Window);
        }

        if (focused is { Owner: IDock owner })
        {
            Factory.SetFocusedDockable(owner, focused);
        }
    }

    private static LayoutNode Without(LayoutNode node, HashSet<string> tools) => node with
    {
        Tools = node.Tools?.Where(t => !tools.Contains(t)).ToList(),
        Children = node.Children?.Select(c => Without(c, tools)).ToList(),
    };

    private void ShowWindow(IDockable content, string id, WindowPlacement placement)
    {
        if (Factory.CreateWindowFrom(content) is not { } window)
        {
            return;
        }

        _windowIds.AddOrUpdate(window, id);
        Factory.AddWindow(_root, window);
        window.Width = placement.Width;
        window.Height = placement.Height;
        var onScreen = placement is { X: not null, Y: not null } && IsOnScreen(placement);
        window.X = onScreen ? placement.X!.Value : double.NaN; // NaN: where the system puts a new window
        window.Y = onScreen ? placement.Y!.Value : double.NaN;
        window.WindowState = placement.Maximized ? DockWindowState.Maximized : DockWindowState.Normal;
        window.Present(false);
        OnWindowOpened(window.Host as Window);
        UpdateWindowTitles();
    }

    /// <summary>
    /// The taskbar and Alt+Tab show a floating window by its active tab. Dock names it only once it gets the focus,
    /// and "Window" until then.
    /// </summary>
    private void UpdateWindowTitles()
    {
        foreach (var window in _root.Windows ?? [])
        {
            if (window is { Host: Window host, Layout: { } layout }
                && Flatten(layout).OfType<IDock>().Select(d => d.ActiveDockable).FirstOrDefault(d => d is ShellDocument or ToolWindowDockable) is { Title.Length: > 0 } tab)
            {
                window.Title = tab.Title;
                host.Title = tab.Title;
            }
        }
    }

    private readonly ConditionalWeakTable<Window, object> _shownHosts = [];

    /// <summary>A floating window showed for the first time, by a drag or from the restored layout.</summary>
    public event EventHandler<Window>? FloatingWindowShown;

    /// <summary>The floating windows on screen.</summary>
    public IEnumerable<Window> FloatingHosts => (_root.Windows ?? []).Select(w => w.Host).OfType<Window>().Where(w => w.IsVisible);

    private void OnWindowOpened(Window? host)
    {
        if (host is not null && _shownHosts.TryAdd(host, this))
        {
            FloatingWindowShown?.Invoke(this, host);
        }
    }

    private string IdOf(IDockWindow window) => _windowIds.GetValue(window, _ => Guid.NewGuid().ToString("N")[..8]);

    private static WindowPlacement PlacementOf(IDockWindow window)
    {
        window.Save();
        var bounds = (window.Host as Window)?.Bounds;
        return new WindowPlacement(
            IsSize(window.Width) ? window.Width : bounds is { Width: > 0 } w ? w.Width : DefaultFloatingWidth,
            IsSize(window.Height) ? window.Height : bounds is { Height: > 0 } h ? h.Height : DefaultFloatingHeight,
            double.IsFinite(window.X) ? (int)window.X : null,
            double.IsFinite(window.Y) ? (int)window.Y : null,
            window.WindowState == DockWindowState.Maximized);
    }

    private const double DefaultFloatingWidth = 640;
    private const double DefaultFloatingHeight = 480;

    /// <summary>The floating windows that hold tool windows, with their groups.</summary>
    private List<FloatingWindow>? CaptureFloating()
    {
        var windows = new List<FloatingWindow>(_pendingWindows ?? []);
        foreach (var window in _root.Windows ?? [])
        {
            if (Content(window) is { } content && Flatten(content).OfType<ToolWindowDockable>().Any(t => _registry.Find(t.Id) is not null) && CaptureNode(content) is { } node)
            {
                windows.Add(new FloatingWindow(IdOf(window), PlacementOf(window), node));
            }
        }

        return windows.Count > 0 ? windows : null;
    }

    private static IDockable? Content(IDockWindow window) => window.Layout?.VisibleDockables?.FirstOrDefault();

    /// <summary>The documents in floating windows, by window, each window's active document with them.</summary>
    public IReadOnlyList<(string Id, WindowPlacement Placement, IReadOnlyList<ShellDocument> Documents, ShellDocument? Active)> FloatingDocuments() =>
        [.. (_root.Windows ?? []).Select(w => (Window: w, Documents: w.Layout is { } layout ? Flatten(layout).OfType<ShellDocument>().ToList() : []))
            .Where(w => w.Documents.Count > 0)
            .Select(w => (IdOf(w.Window), PlacementOf(w.Window), (IReadOnlyList<ShellDocument>)w.Documents, w.Documents.FirstOrDefault(d => d.Owner is IDock { ActiveDockable: var active } && active == d)))];

    /// <summary>
    /// Moves <paramref name="documents"/> out of the main window into the floating window <paramref name="id"/>: the
    /// restored layout's one when it's there (it has tool windows too), else a new one at <paramref name="placement"/>.
    /// </summary>
    public void FloatDocuments(string id, WindowPlacement placement, IReadOnlyList<ShellDocument> documents, ShellDocument? active)
    {
        if (documents.Count == 0 || !CanFloat)
        {
            return;
        }

        using (DeferActiveDocument())
        {
            var window = (_root.Windows ?? []).FirstOrDefault(w => _windowIds.TryGetValue(w, out var known) && known == id);
            var group = window?.Layout is { } layout ? Flatten(layout).OfType<IDocumentDock>().FirstOrDefault() : null;
            var target = group;
            if (target is null)
            {
                target = Factory.CreateDocumentDock();
                target.CanCreateDocument = false;
                target.VisibleDockables = Factory.CreateList<IDockable>();
                Factory.InitDockable(target, null); // the tabs' placement, before it has a window
            }

            foreach (var document in documents)
            {
                if (document.Owner is IDock { IsCollapsable: var collapse })
                {
                    Factory.RemoveDockable(document, collapse);
                }

                Factory.AddDockable(target, document);
            }

            target.ActiveDockable = active is not null && documents.Contains(active) ? active : documents[0];
            if (group is null)
            {
                ShowWindow(target, window is null ? id : Guid.NewGuid().ToString("N")[..8], placement);
            }
        }
    }

    /// <summary>
    /// Another layout replaces <paramref name="old"/>: a floating window with documents only moves to the new one as it
    /// is, and the others close, without closing what they held (it's in the new layout, or goes there).
    /// </summary>
    private void ReplaceWindows(IRootDock old, bool keepDocumentWindows)
    {
        foreach (var window in old.Windows?.ToList() ?? [])
        {
            if (keepDocumentWindows && IsDocumentsOnly(window))
            {
                old.Windows!.Remove(window);
                _root.Windows ??= Factory.CreateList<IDockWindow>();
                _root.Windows.Add(window);
                window.Owner = _root;
                continue;
            }

            foreach (var dock in window.Layout is { } layout ? Flatten(layout).OfType<IDock>().ToList() : [])
            {
                dock.VisibleDockables?.Clear();
            }

            Factory.RemoveWindow(window);
        }
    }

    private static bool IsDocumentsOnly(IDockWindow window) =>
        window.Layout is { } layout && Flatten(layout).Where(d => d is ShellDocument or ToolWindowDockable).ToList() is { Count: > 0 } tabs && tabs.TrueForAll(t => t is ShellDocument);
}
